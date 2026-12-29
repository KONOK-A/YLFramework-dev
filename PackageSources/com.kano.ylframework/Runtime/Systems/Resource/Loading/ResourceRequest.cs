using System;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;

namespace YLFramework.Resource
{
    /// <summary>一次资源请求的等待状态。结果是否已领取、请求是否已释放需分别判断。</summary>
    public enum ResourceRequestStatus
    {
        /// <summary>仍在等待结果。</summary>
        Pending,
        /// <summary>已产生结果。即使已领取或随后失效，仍保留成功状态。</summary>
        Succeeded,
        /// <summary>取得失败，原因保存在请求错误中。</summary>
        Failed,
        /// <summary>已取消本次等待。其他调用方共享的加载可能仍在继续。</summary>
        Canceled,
        /// <summary>等待期间资源服务停止或原执行会话失效，不再交付结果。</summary>
        Invalidated
    }

    // 适配后的请求结果借出底层租约身份供诊断比对，不授予领取或归还权。
    internal interface IResourceLeaseResult
    {
        IResourceLease Lease
        {
            get;
        }
    }

    /// <summary>供资源会话批量冻结请求、释放未交付责任并通知观察者的内部协议。</summary>
    internal interface IResourceRequest : IDisposable
    {
        void DisposeFromScope();
        bool IsDone
        {
            get;
        }
        ResourceRequestDiagnostics CaptureDiagnostics();
        IResourceLease UnclaimedLease
        {
            get;
        }
        /// <summary>冻结待完成请求的失效终态，并暂存解绑及通知责任。</summary>
        void PrepareInvalidation();
        /// <summary>解除本请求的等待，归还未领取结果并结束请求持有责任。</summary>
        void ReleaseInvalidatedResult();
        /// <summary>通知冻结时捕获的完成观察者。</summary>
        void NotifyInvalidation();
    }

    /// <summary>代表一次独立等待。yield 仅等待终态，await 或 <see cref="TakeResult"/> 才领取结果。</summary>
    /// <remarks>
    /// 在接受请求的 Unity 主线程操作。await 会预约唯一领取权，并在领取或终态抛错后自动关闭请求。
    /// 使用协程时应自行释放请求。释放会取消在途等待或归还未领取的结果，已经领取的租约由领取者负责。
    /// <para>完成与领取之间，作用域或会话可能已关闭。即使状态为成功，领取时也可能因结果失效而抛错。</para>
    /// </remarks>
    /// <typeparam name="T">成功时交付的结果类型；其释放规则由创建请求的入口指定。</typeparam>
    public class ResourceRequest<T> : CustomYieldInstruction, IDisposable, IResourceRequest
    {
        private readonly int _threadId = Thread.CurrentThread.ManagedThreadId;
        private readonly Action<T> _releaseResult;
        private T _result;
        private Action _cancel;
        private Func<float> _progressReader;
        private Action<ResourceRequest<T>> _observers;
        private Action<ResourceRequest<T>> _invalidationObservers;
        private Action _invalidationDetach;
        private ResourceException _reservedAwaitError;
        private bool _isClaimed;
        private bool _isAwaitReserved;
        private bool _hasAwaitContinuation;
        private float _progress;
        private bool _isReadingProgress;
        internal Action OwnershipEnded;
        internal Action Terminal;
        internal Action ValidateBeforeTake;
        internal CancellationToken Cancellation;
        internal ResourceEventTrace EventTrace;
        internal int DiagnosticId;
        internal (string Operation, string Key, string Owner) DiagnosticIdentity;
        private ResourceException _assetContentError;
        private bool _isMissingLocation;

        /// <summary>本次资产定位无结果，或内容提供者已确认加载失败。取消、会话失效、提交和清理错误不属于此类。</summary>
        public bool IsAssetContentFailure => Status == ResourceRequestStatus.Failed &&
            _assetContentError != null && ReferenceEquals(Error, _assetContentError);

        internal bool IsAssetLocationMissing => _isMissingLocation && IsAssetContentFailure;

        // Provider 可能转发其他请求的异常，且归还句柄时可能出现新的错误。只认本次操作标记且实际交付的原因。
        internal void MarkAssetContentFailure(ResourceException error, bool missingLocation)
        {
            _assetContentError = error;
            _isMissingLocation = missingLocation;
        }

        ResourceRequestDiagnostics IResourceRequest.CaptureDiagnostics() => new(DiagnosticId, DiagnosticIdentity, Status, Error?.ToString());

        // 预约 await 不等于领取。只观察本请求仍负有归还责任的结果，借用值没有释放委托。
        IResourceLease IResourceRequest.UnclaimedLease
        {
            get
            {
                if (Status != ResourceRequestStatus.Succeeded || _isClaimed || _releaseResult == null)
                {
                    return null;
                }
                return _result is IResourceLeaseResult wrapper ? wrapper.Lease : _result as IResourceLease;
            }
        }

        /// <summary>本次等待的状态。成功后再释放请求，状态仍保持成功。</summary>
        public ResourceRequestStatus Status
        {
            get; private set;
        }
        /// <summary>失败、取消或会话失效的原因；等待中及成功时为 null。</summary>
        public ResourceException Error
        {
            get; private set;
        }
        /// <summary>等待是否已经结束。为 true 时可能仍未领取结果，也可能已经失败或取消。</summary>
        public bool IsDone => Status != ResourceRequestStatus.Pending;
        /// <summary>请求是否已释放或被会话关闭；释放后不能再领取结果。</summary>
        public bool IsDisposed
        {
            get; private set;
        }
        /// <summary>供协程判断是否还需等待。等待结束不会自动领取结果。</summary>
        public override bool keepWaiting => !IsDone;
        /// <summary>从 0 到 1 的进度。成功时为 1，失败、取消或失效时保留最后一次采样值。</summary>
        /// <remarks>若采样时重入并结束请求，沿用上次已返回的值。首次采样前为零。</remarks>
        public float Progress
        {
            get
            {
                CheckThread();
                if (IsDone)
                {
                    FreezeProgress();
                    return _progress;
                }
                SampleProgress(_progressReader, terminalSample: false);
                return _progress;
            }
        }

        /// <summary>建立独立请求，并指定迟到或未领取结果的归还动作。</summary>
        internal ResourceRequest(Action<T> releaseResult = null) => this._releaseResult = releaseResult;

        /// <summary>在主线程按订阅顺序通知本次请求已结束。终态后订阅会在添加时立即回调。</summary>
        /// <remarks>
        /// 回调参数为当前请求。可用原委托退订。通知中退订或释放请求不会移除已捕获的其他回调。
        /// 单个回调抛错会被记录，后续回调仍执行。此事件只通知状态，不为各观察者分别保留结果。
        /// </remarks>
        /// <exception cref="ObjectDisposedException">向已关闭的请求添加观察者。</exception>
        /// <exception cref="InvalidOperationException">不在接受请求的线程订阅或退订。</exception>
        public event Action<ResourceRequest<T>> Completed
        {
            add
            {
                CheckThread();
                if (IsDisposed)
                {
                    throw new ObjectDisposedException(nameof(ResourceRequest<T>));
                }

                if (value == null)
                {
                    return;
                }

                if (IsDone)
                {
                    foreach (Action<ResourceRequest<T>> observer in value.GetInvocationList())
                    {
                        Invoke(observer);
                    }
                }
                else
                {
                    _observers += value;
                }
            }
            remove
            {
                CheckThread();
                _observers -= value;
            }
        }

        /// <summary>绑定本消费者退出等待时的解绑动作及在途进度读取器。</summary>
        internal void Attach(Action onCancel, Func<float> getProgress)
        {
            _cancel = onCancel;
            _progressReader = getProgress;
        }

        /// <summary>工作启动后更新进度来源，不覆盖已经登记的取消解绑责任。</summary>
        internal void SetProgressReader(Func<float> progress)
        {
            CheckThread();
            if (!IsDone)
            {
                _progressReader = progress;
            }
        }

        /// <summary>暂存成功结果；请求已结束时立即归还迟到结果，不覆盖原终态。</summary>
        internal bool SetSuccess(T value)
        {
            if (IsDone || IsDisposed)
            {
                _releaseResult?.Invoke(value);
                return false;
            }
            _result = value;
            SetTerminal(ResourceRequestStatus.Succeeded, null);
            return true;
        }

        /// <summary>在尚未结束时登记错误终态，通知由调用方另行触发。</summary>
        internal void SetFailure(ResourceRequestStatus status, ResourceException error)
        {
            if (IsDone)
            {
                return;
            }

            SetTerminal(status, error);
        }

        /// <summary>冻结进度和终态，解除在途绑定并结算终态跟踪。</summary>
        private void SetTerminal(ResourceRequestStatus status, ResourceException error)
        {
            Status = status;
            Error = error;
            EventTrace.Record(ResourceEventKind.Terminal, status, error?.Kind);
            _cancel = null;
            if (status == ResourceRequestStatus.Succeeded)
            {
                _progress = 1;
                _progressReader = null;
            }
            var terminal = Terminal;
            Terminal = null;
            terminal?.Invoke();
        }

        // Provider 的进度读取器可以同步回调用户代码；先摘下读取器以免再次取样。
        private void FreezeProgress()
        {
            var read = _progressReader;
            _progressReader = null;
            SampleProgress(read, terminalSample: true);
        }

        private void SampleProgress(Func<float> read, bool terminalSample)
        {
            if (read == null || _isReadingProgress)
            {
                return;
            }
            _isReadingProgress = true;
            try
            {
                float value = read();
                if (terminalSample || !IsDone)
                {
                    _progress = float.IsNaN(value) ? 0 : Mathf.Clamp01(value);
                }
            }
            finally
            {
                _isReadingProgress = false;
            }
        }

        private void FreezeProgressAndDetach(Action detach)
        {
            try
            {
                FreezeProgress();
            }
            finally
            {
                detach?.Invoke();
            }
        }

        /// <summary>移走当前观察者快照后逐个通知，避免重入重复派发。</summary>
        internal void NotifyCompletion()
        {
            var snapshot = _observers;
            _observers = null;
            try
            {
                if (IsDone)
                {
                    FreezeProgress();
                }
            }
            finally
            {
                NotifyObservers(snapshot);
            }
        }

        /// <summary>逐个调用已捕获的观察者，不受通知期间退订影响。</summary>
        private void NotifyObservers(Action<ResourceRequest<T>> snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            foreach (Action<ResourceRequest<T>> observer in snapshot.GetInvocationList())
            {
                Invoke(observer);
            }
        }

        /// <summary>执行单个完成观察者并记录其异常，继续通知其他观察者。</summary>
        private void Invoke(Action<ResourceRequest<T>> observer)
        {
            try
            {
                observer(this);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
            }
        }

        /// <summary>手动领取一次结果，不自动关闭请求。取消时也抛出资源错误，与 await 的取消异常不同。</summary>
        /// <returns>由调用方接管的结果；后续释放本请求不再归还它。</returns>
        /// <exception cref="ObjectDisposedException">请求已关闭或领取时所依赖的对象已释放。</exception>
        /// <exception cref="InvalidOperationException">线程不符、请求尚未完成、结果已领取或已由 await 预约。</exception>
        /// <exception cref="ResourceException">请求失败、取消，或交付时结果已失效。</exception>
        public T TakeResult()
        {
            CheckThread();
            if (_isAwaitReserved)
            {
                throw new InvalidOperationException("The result is reserved by this request's single awaiter.");
            }
            return ClaimResult();
        }

        /// <summary>为唯一领取者保留结果；完成后领取结果并关闭请求，不依赖平台特定的 Handle.Task。</summary>
        /// <returns>仅对应本次请求的一次结果交割，不创建新的消费者。</returns>
        /// <exception cref="ObjectDisposedException">请求已关闭。</exception>
        /// <exception cref="InvalidOperationException">线程不符、已有等待者预约或结果已领取。</exception>
        public Awaiter GetAwaiter()
        {
            CheckThread();
            if (IsDisposed)
            {
                throw new ObjectDisposedException(nameof(ResourceRequest<T>));
            }
            if (_isAwaitReserved || _isClaimed)
            {
                throw new InvalidOperationException("A resource request can transfer its result only once.");
            }
            _isAwaitReserved = true;
            return new Awaiter(this);
        }

        /// <summary>同一请求的单次 await 状态；复制此值不会产生第二份领取权。</summary>
        public readonly struct Awaiter : INotifyCompletion
        {
            private readonly ResourceRequest<T> _request;

            internal Awaiter(ResourceRequest<T> request) => _request = request;

            /// <summary>只观察终态，不领取或关闭请求。</summary>
            public bool IsCompleted
            {
                get
                {
                    _request.CheckThread();
                    return _request.IsDone;
                }
            }

            /// <summary>在接受请求的线程登记一次续体；终态已到达时按完成事件规则即时通知。</summary>
            /// <param name="continuation">由编译器或调用者提供的唯一后续操作。</param>
            /// <exception cref="ArgumentNullException">续体为 null。</exception>
            /// <exception cref="InvalidOperationException">线程不符或已为本次请求登记过续体。</exception>
            /// <exception cref="ObjectDisposedException">登记时请求已关闭。</exception>
            public void OnCompleted(Action continuation)
            {
                _request.CheckThread();
                if (continuation == null)
                {
                    throw new ArgumentNullException(nameof(continuation));
                }
                if (_request._hasAwaitContinuation)
                {
                    throw new InvalidOperationException("The resource await continuation was already registered.");
                }
                _request._hasAwaitContinuation = true;
                _request.Completed += _ => continuation();
            }

            /// <summary>等待结束后领取唯一结果并关闭请求。取消时抛出取消异常，失败时保留资源异常。</summary>
            /// <returns>由调用方或所属 Scope 接管的成功结果。</returns>
            /// <exception cref="InvalidOperationException">线程不符或请求尚未完成。提前读取不会取消请求。</exception>
            /// <exception cref="OperationCanceledException">等待已取消，包括在等待中主动释放请求。</exception>
            /// <exception cref="ResourceException">请求失败、会话失效，或领取时结果无法再交付。</exception>
            /// <exception cref="ObjectDisposedException">领取时请求或结果已释放，且没有保留的取消或失败原因。</exception>
            public T GetResult()
            {
                _request.CheckThread();
                if (!_request.IsDone)
                {
                    throw new InvalidOperationException("The resource request has not completed.");
                }
                try
                {
                    var reservedError = _request._reservedAwaitError;
                    if (reservedError != null)
                    {
                        _request._reservedAwaitError = null;
                        throw reservedError;
                    }
                    if (_request.Status == ResourceRequestStatus.Canceled && !_request._isClaimed)
                    {
                        _request._isClaimed = true;
                        throw new OperationCanceledException(_request.Error?.Message, _request.Error, _request.Cancellation);
                    }
                    if (_request.Status == ResourceRequestStatus.Invalidated && !_request._isClaimed)
                    {
                        _request._isClaimed = true;
                        throw _request.Error;
                    }
                    return _request.ClaimResult();
                }
                finally
                {
                    _request.Dispose();
                }
            }
        }

        /// <summary>由已确定的唯一领取入口交割责任，其他观察者不能争抢已预约的结果。</summary>
        private T ClaimResult()
        {
            CheckThread();
            if (IsDisposed)
            {
                throw new ObjectDisposedException(nameof(ResourceRequest<T>));
            }

            if (Status != ResourceRequestStatus.Succeeded)
            {
                if (Error != null)
                {
                    throw Error;
                }

                throw new InvalidOperationException("The resource request has not succeeded.");
            }
            if (_isClaimed)
            {
                throw new InvalidOperationException("The resource result was already taken.");
            }

            ValidateBeforeTake?.Invoke();
            ValidateBeforeTake = null;
            _isClaimed = true;
            var value = _result;
            _result = default;
            EndOwnership();
            return value;
        }

        /// <summary>取消本次等待，不影响其他调用方共享的加载。请求结束后调用无影响。</summary>
        /// <remarks>在途时同步通知完成观察者。已开始的底层加载仍可继续，迟到结果不会再次交付。</remarks>
        /// <exception cref="InvalidOperationException">不在接受请求的线程调用。</exception>
        public void Cancel() => Cancel(ResourceEventRole.Caller);

        internal void Cancel(ResourceEventRole role)
        {
            CheckThread();
            if (IsDone)
            {
                return;
            }

            EventTrace = EventTrace.WithRole(role);
            var detach = _cancel;
            var observers = _observers;
            _observers = null;
            SetTerminal(ResourceRequestStatus.Canceled, new ResourceException(ResourceError.Canceled, "The resource consumer canceled its wait."));
            try
            {
                FreezeProgressAndDetach(detach);
            }
            finally
            {
                NotifyObservers(observers);
            }
        }

        /// <summary>先冻结本请求，防止退出回调重入改写同批请求的结束原因。</summary>
        void IResourceRequest.PrepareInvalidation()
        {
            if (IsDisposed)
            {
                return;
            }

            if (!IsDone)
            {
                EventTrace = EventTrace.WithRole(ResourceEventRole.Session);
                _invalidationDetach = _cancel;
                SetTerminal(ResourceRequestStatus.Invalidated, new ResourceException(ResourceError.SessionUnavailable, "The resource session ended."));
            }
            else if (_isAwaitReserved && !_isClaimed)
            {
                // 生产终态不变；更早的观察者可能在已预约的续体领取前结束会话。
                if (Status == ResourceRequestStatus.Succeeded)
                {
                    EventTrace.WithRole(ResourceEventRole.Session).Record(ResourceEventKind.ClaimInvalidated, ResourceRequestStatus.Invalidated, ResourceError.SessionUnavailable);
                    _reservedAwaitError = new ResourceException(ResourceError.SessionUnavailable, "The resource session ended before the result was delivered.");
                }
                else if (Status == ResourceRequestStatus.Failed)
                {
                    _reservedAwaitError = Error;
                }
            }
            IsDisposed = true;
            _invalidationObservers = _observers;
            _observers = null;
        }

        /// <summary>履行会话冻结时暂存的解绑和结果归还责任。</summary>
        void IResourceRequest.ReleaseInvalidatedResult()
        {
            var detach = _invalidationDetach;
            _invalidationDetach = null;
            try
            {
                FreezeProgressAndDetach(detach);
            }
            finally
            {
                try
                {
                    ReleaseUnclaimedResult();
                }
                finally
                {
                    EndOwnership();
                }
            }
        }

        /// <summary>派发会话冻结时捕获的观察者，不重新读取订阅列表。</summary>
        void IResourceRequest.NotifyInvalidation()
        {
            var snapshot = _invalidationObservers;
            _invalidationObservers = null;
            ValidateBeforeTake = null;
            NotifyObservers(snapshot);
        }

        /// <summary>关闭请求。仍在等待时只取消本次等待，已成功时只归还尚未领取的结果。</summary>
        /// <remarks>先标记关闭再清理，防止重入重复释放；结果归还动作的异常会向外传播。</remarks>
        /// <exception cref="InvalidOperationException">未在接受请求的 Unity 主线程调用。</exception>
        public void Dispose() => Dispose(ResourceEventRole.Caller);

        void IResourceRequest.DisposeFromScope() => Dispose(ResourceEventRole.ScopeClose);

        internal void Dispose(ResourceEventRole role)
        {
            CheckThread();
            if (IsDisposed)
            {
                return;
            }

            IsDisposed = true;
            try
            {
                if (!IsDone)
                {
                    Cancel(role);
                }
                else
                {
                    ReleaseUnclaimedResult();
                }
            }
            finally
            {
                ValidateBeforeTake = null;
                _observers = null;
                EndOwnership();
            }
        }

        /// <summary>先移走未领取结果，再执行其归还动作，确保同一责任只归还一次。</summary>
        private void ReleaseUnclaimedResult()
        {
            if (Status != ResourceRequestStatus.Succeeded || _isClaimed)
            {
                return;
            }

            var value = _result;
            _result = default;
            _isClaimed = true;
            _releaseResult?.Invoke(value);
        }

        /// <summary>单次通知资源系统，本请求不再保有可交付结果。</summary>
        private void EndOwnership()
        {
            var ended = OwnershipEnded;
            OwnershipEnded = null;
            ended?.Invoke();
        }

        /// <summary>拒绝跨越请求创建线程的操作。</summary>
        internal void CheckThread()
        {
            if (Thread.CurrentThread.ManagedThreadId != _threadId)
            {
                throw new InvalidOperationException("Resource requests must be used on their accepting Unity thread.");
            }
        }
    }
}

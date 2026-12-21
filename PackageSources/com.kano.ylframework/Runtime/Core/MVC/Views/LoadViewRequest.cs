using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;
using YLFramework.Async;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace YLFramework.Core
{
    /// <summary>单次 View 加载请求的状态，与交付后 View 自身的会话状态分离。</summary>
    public enum LoadViewStatus
    {
        /// <summary>尚未提交终态，包含等待、同步初始化及其回滚阶段。</summary>
        Pending,
        /// <summary>加载已成功提交；之后关闭 View 不会改写请求结果。</summary>
        Succeeded,
        /// <summary>资源、初始化或收尾发生错误，具体原因见请求的 Exception。</summary>
        Failed,
        /// <summary>调用方通过 Abort 逻辑取消本次请求，不代表共享后端加载已停止。</summary>
        Canceled,
        /// <summary>所属模块、父会话或目标场景等接受请求时的上下文已经失效。</summary>
        Invalidated
    }

    /// <summary>将模块关闭时的输入释放与完成通知分开，允许关闭管线先撤销全部业务归属。</summary>
    internal interface IPendingViewRequest
    {
        /// <summary>冻结所属模块的失效结果；本阶段不可调用业务或后端。</summary>
        void MarkOwnerClosed();
        /// <summary>同批请求全部标记后，释放可以立即交还的输入。</summary>
        void ReleaseInvalidatedInputs();
        /// <summary>在模块收尾后提交此前保存的失效结果。</summary>
        void PublishInvalidation();
    }

    /// <summary>通过 Module.LoadViewAsync 创建的独立请求。在主线程检查 Status，成功后取得 View。</summary>
    /// <typeparam name="T">要求根 View 可赋给的组件类型。</typeparam>
    public sealed class LoadViewRequest<T> : YLFramework.Async.CustomAsyncOperation<LoadViewRequest<T>>, IPendingViewRequest where T : View
    {
        /// <summary>请求交付的实例引用；是否成功以 Status 为准，之后关闭该实例不会清空此引用。</summary>
        public T View
        {
            get; private set;
        }
        /// <summary>本次请求的稳定结果状态；初始化回调中的 Abort 要等事务回滚后才离开 Pending。</summary>
        public LoadViewStatus Status
        {
            get; private set;
        }
        /// <summary>失败、取消或失效的原因。清理错误附在 Data["YLFramework.Core.CleanupException"]，成功时为 null。</summary>
        public Exception Exception
        {
            get; private set;
        }

        private Module _owner;
        private Module _completionTransactionOwner;
        private object _lifecycle;
        private string _assetName;
        private CorePrefabLookup _source;
        private CoroutineStarter _host;
        private Transform _parent;
        private bool _hasParent;
        private Scene _targetScene;
        private readonly List<KeyValuePair<View, object>> _parentSessions = new List<KeyValuePair<View, object>>();
        private LoadViewArgs _args;
        private GameObject _directPrefab;
        private bool _hasDirectPrefab;
        private bool _isExecuting;
        private bool _isClosingOwner;
        private bool _isOwnerInvalidated;
        private bool _isTerminal;
        private Exception _interruption;
        private LoadViewStatus _interruptedStatus;
        private readonly int _threadId = Thread.CurrentThread.ManagedThreadId;

        /// <summary>捕获模块、父会话及资源查找上下文，接收已接管参数并登记退出监听，不立即加载实例。</summary>
        internal LoadViewRequest(Module module, string name, Transform target, LoadViewArgs claimedArgs, GameObject prefab = null)
        {
            _owner = module;
            _lifecycle = module.Registration;
            _assetName = name;
            _parent = target;
            _hasParent = !ReferenceEquals(target, null);
            _targetScene = _hasParent ? target.gameObject.scene : SceneManager.GetActiveScene();
            for (var ancestor = target; ancestor; ancestor = ancestor.parent)
            {
                var view = ancestor.GetComponent<View>();
                if (view && view.Session != null)
                {
                    _parentSessions.Add(new KeyValuePair<View, object>(view, view.Session));
                }
            }
            _args = claimedArgs;
            _directPrefab = prefab;
            _hasDirectPrefab = !ReferenceEquals(prefab, null);
            _source = _hasDirectPrefab ? null : new CorePrefabLookup(module, name);
            Validate();
            _owner.PendingViews.Add(this);
            Application.quitting += OnExecutionEnded;
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
#endif
        }

        /// <summary>执行会话结束时主动提交失效结果，不依赖 Unity 停止协程时执行迭代器的 finally。</summary>
        private void OnExecutionEnded() => Interrupt(LoadViewStatus.Invalidated);

        private void OnHostUnavailable(CoroutineStarter host)
        {
            if (ReferenceEquals(host, _host))
            {
                Interrupt(LoadViewStatus.Invalidated);
            }
        }

#if UNITY_EDITOR
        /// <summary>离开 Play Mode 时复用执行结束入口，释放尚未完成请求的监听与输入。</summary>
        private void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode)
            {
                OnExecutionEnded();
            }
        }
#endif

        /// <summary>复检接受请求时的模块和父会话身份，并确认目标场景仍可承载实例。</summary>
        private void Validate()
        {
            if (_interruption != null)
            {
                throw _interruption;
            }

            if (_isTerminal)
            {
                throw new InvalidOperationException("View request has already completed.");
            }

            if (_hasDirectPrefab && !_directPrefab)
            {
                throw new InvalidOperationException("View prefab has been destroyed.");
            }

            ViewManager.EnsureOwner(_owner);
            if (!ReferenceEquals(_owner.Registration, _lifecycle))
            {
                throw new InvalidOperationException("View owner lifecycle has ended.");
            }

            if (_hasParent)
            {
                if (!_parent)
                {
                    throw new InvalidOperationException("View parent has been destroyed.");
                }

                foreach (var entry in _parentSessions)
                {
                    if (!entry.Key || !ReferenceEquals(entry.Key.Session, entry.Value))
                    {
                        throw new InvalidOperationException("View parent session has ended.");
                    }
                }
                // 有父节点时跟随其合法场景迁移；无父节点时仍使用接受请求时捕获的场景。
                _targetScene = _parent.gameObject.scene;
            }
            if (!_targetScene.IsValid() || !_targetScene.isLoaded)
            {
                throw new InvalidOperationException("View target scene has unloaded.");
            }
        }

        /// <summary>取消本次等待。初始化中请求取消须等回滚后再通知，重复取消或完成后调用无效。</summary>
        /// <remarks>取消不保证共享后端加载停止。</remarks>
        /// <exception cref="InvalidOperationException">未在接受请求的线程调用。</exception>
        public void Abort()
        {
            if (Thread.CurrentThread.ManagedThreadId != _threadId)
            {
                throw new InvalidOperationException("View request Abort must run on its accepting thread.");
            }

            Interrupt(LoadViewStatus.Canceled);
        }

        private void Interrupt(LoadViewStatus status)
        {
            if (_isTerminal || _interruption != null)
            {
                return;
            }

            _interruption = status == LoadViewStatus.Canceled
                ? new OperationCanceledException("View request canceled.")
                : new InvalidOperationException("View execution session or coroutine host has ended.");
            _interruptedStatus = status;
            if (!_isExecuting)
            {
                Finish(null, _interruption, _interruptedStatus);
            }
        }

        // 这里只冻结结果，等同批请求全部标记后才允许归还资源，避免后端回调抢先改写结果。
        void IPendingViewRequest.MarkOwnerClosed()
        {
            if (_isTerminal)
            {
                return;
            }

            _isClosingOwner = true;
            _isOwnerInvalidated = true;
            _interruption ??= new InvalidOperationException("View owner lifecycle has ended.");
            _interruptedStatus = LoadViewStatus.Invalidated;
        }

        void IPendingViewRequest.ReleaseInvalidatedInputs()
        {
            if (_isTerminal || _isExecuting)
            {
                return;
            }
            try
            {
                ReleaseInputs();
            }
            catch (Exception cleanupError)
            {
                RequestErrors.AttachCleanupError(_interruption, cleanupError);
                throw;
            }
        }

        /// <summary>在所属模块清理后发布已记录的失效终态。</summary>
        void IPendingViewRequest.PublishInvalidation()
        {
            _isClosingOwner = false;
            if (!_isExecuting)
            {
                Finish(null, _interruption, _interruptedStatus);
            }
        }

        /// <summary>先撤销监听和持有引用，再释放本请求的资源租约及参数；不接管已交付实例的退出。</summary>
        private void ReleaseInputs()
        {
            CoroutineStarter.HostUnavailable -= OnHostUnavailable;
            _host = null;
            Application.quitting -= OnExecutionEnded;
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
#endif
            if (_owner != null)
            {
                _owner.PendingViews.Remove(this);
            }

            var previousArgs = _args;
            var source = _source;
            _source = null;
            _args = null;
            _owner = null;
            _lifecycle = null;
            _parent = null;
            _parentSessions.Clear();
            _assetName = null;
            _directPrefab = null;
            _targetScene = default;
            try
            {
                source?.Dispose();
            }
            finally
            {
                previousArgs?.Release();
            }
        }

        /// <summary>至多提交一次终态，在释放输入后通知完成；通知异常只记录，不改写已提交结果。</summary>
        private void Finish(T result, Exception failure, LoadViewStatus status)
        {
            if (_isTerminal || _isClosingOwner)
            {
                return;
            }

            _isTerminal = true;
            var transactionOwner = _completionTransactionOwner;
            _completionTransactionOwner = null;
            if (transactionOwner == null)
            {
                // 等待期 Abort/失败同样可能在 Dispose 回调里使启动失效。
                transactionOwner = _owner;
                transactionOwner?.BeginPresentationInput();
            }
            try
            {
                try
                {
                    ReleaseInputs();
                }
                catch (Exception cleanupError)
                {
                    if (failure != null)
                    {
                        RequestErrors.AttachCleanupError(failure, cleanupError);
                    }
                    else
                    {
                        failure = cleanupError;
                        status = LoadViewStatus.Failed;
                    }
                }
                View = result;
                Exception = failure;
                Status = status;
                try
                {
                    string message = FormatFailure(failure, out var formattingError);
                    RequestErrors.AttachCleanupError(failure, formattingError);
                    Complete(message);
                }
                catch (Exception notificationError)
                {
                    Debug.LogException(notificationError);
                }
            }
            finally
            {
                transactionOwner?.EndPresentationInput();
            }
        }

        /// <summary>推进加载迭代器并记录同步执行边界，使回调中的取消等待初始化回滚后再通知。</summary>
        internal IEnumerator Run()
        {
            // StartCoroutine 同栈执行首步。只观察实际启动本次请求的宿主。
            _host = CoroutineStarter.CurrentHost;
            CoroutineStarter.HostUnavailable += OnHostUnavailable;
            var routine = Load();
            Exception failure = null;
            try
            {
                while (!_isTerminal && !_isClosingOwner)
                {
                    bool next;
                    _isExecuting = true;
                    try
                    {
                        next = routine.MoveNext();
                    }
                    catch (Exception error)
                    {
                        failure = error;
                        break;
                    }
                    finally
                    {
                        _isExecuting = false;
                    }
                    if (!next || _interruption != null)
                    {
                        break;
                    }

                    yield return routine.Current;
                }
            }
            finally
            {
                try
                {
                    (routine as IDisposable)?.Dispose();
                }
                catch (Exception cleanup)
                {
                    RequestErrors.Record(ref failure, cleanup);
                }
            }
            if (!_isTerminal && !_isClosingOwner)
            {
                if (_isOwnerInvalidated && failure != null && !ReferenceEquals(failure, _interruption))
                {
                    RequestErrors.AttachCleanupError(_interruption, failure);
                    failure = _interruption;
                }
                Finish(null, failure ?? _interruption ?? new InvalidOperationException("View producer stopped without a result."),
                    _interruption != null && (failure == null || ReferenceEquals(failure, _interruption))
                        ? _interruptedStatus : LoadViewStatus.Failed);
            }
        }

        /// <summary>从下一帧开始取得 Prefab，按允许的错误类别回退项目，最后同步初始化并交付实例。</summary>
        private IEnumerator Load()
        {
            GameObject prefab = _directPrefab;
            // 即时完成的后端与直接 Prefab 同样保留接受/取消边界。
            yield return null;
            ValidateWaiting();
            if (_source != null)
            {
                using var acquiring = _source.ResolveAsync(ValidateWaiting);
                while (acquiring.MoveNext())
                {
                    Progress = acquiring.Current;
                    yield return null;
                }
                prefab = _source.Lease.Prefab;
                if (!prefab)
                {
                    throw new InvalidOperationException($"View prefab is no longer valid: {_assetName}.");
                }
                ValidateWaiting();
            }

            // 同步初始化返回后输入仍由请求持有，保护持续到 Finish 归还参数与来源租约。
            _completionTransactionOwner = _owner;
            _completionTransactionOwner.BeginPresentationInput();
            var result = ViewManager.CompleteAsync<T>(_owner, prefab, _assetName, _parent, _targetScene, _args, ValidateWaiting, _source);
            // 初始化已结束再提交；完成通知可以关闭或开启下一笔会话。
            _isExecuting = false;
            Finish(result, null, LoadViewStatus.Succeeded);
        }

        /// <summary>将上下文校验失败记为首次失效中断，同时保留原异常交给初始化或等待管线回滚。</summary>
        private void ValidateWaiting()
        {
            try
            {
                Validate();
            }
            catch (Exception error)
            {
                if (_interruption == null)
                {
                    _interruption = error;
                    _interruptedStatus = LoadViewStatus.Invalidated;
                }
                throw;
            }
        }

        internal void FailToStart(Exception error) => Finish(null, error, LoadViewStatus.Failed);
    }
}

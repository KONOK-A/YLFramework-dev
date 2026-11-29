using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using YLFramework.Async;
using YLFramework.Singletons;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace YLFramework.Core
{
    public partial class PanelManager
    {
        /// <summary>一个消费者的输入、资源交割和终态。Module.PendingViews 仍负责请求的归属与仲裁。</summary>
        internal sealed class PanelOperation : IPendingViewRequest
        {
            private static readonly HashSet<PanelOperation> _observedHosts = new HashSet<PanelOperation>();
            private static bool _hasUnsettledHostInvalidation;
            internal Module Owner;
            private object _lifecycle;
            internal readonly UIRootContext Root;
            internal readonly string Name;
            internal GameObject Prefab;
            internal readonly PanelRuleSnapshot Rules;
            private readonly PanelOverrides _overrides;
            private readonly Type _expected;
            internal readonly long Sequence;
            internal readonly bool IsAsync;
            private readonly int _acceptedFrame = Time.frameCount;
            private readonly int _thread = Thread.CurrentThread.ManagedThreadId;
            private ICoreResourceProvider _provider;
            private readonly List<string> _projects;
            private readonly List<(GameObject Source, UIRootContext Root)> _closedScopes = new List<(GameObject, UIRootContext)>();
            internal PanelOpenData OpenData;
            internal CorePrefabLease Lease;
            private CoreResourceRequest<CorePrefabLease> _resource;
            private CoroutineStarter _host;
            private Coroutine _coroutine;
            internal PanelConfig Settings;
            private bool _isPrepared;
            private bool _isResolving;
            private bool _isRunning;
            private bool _isCommitting;
            private bool _isFailing;
            private bool _waitingForOwner;
            private bool _hostInvalidated;
            private bool _released;
            private bool _published;
            internal bool IsBatching;
            internal Action<float> ProgressChanged;
            internal Action BeforeCommit;
            internal Action<PanelBase, PanelHandle, Exception, PanelOpenStatus> Completed;
            internal PanelBase Result;
            private PanelHandle _handle;
            internal Exception Failure;
            internal PanelOpenStatus Status
            {
                get; private set;
            }
            internal bool IsPending => Status == PanelOpenStatus.Pending;
            internal bool CanCommitThisFrame => !IsAsync || Time.frameCount != _acceptedFrame;
            private bool CanSettle => !IsPending && !_isResolving && !IsBatching && !_waitingForOwner && !_published;

            static PanelOperation()
            {
                CoroutineStarter.HostUnavailable += OnHostUnavailable;
                Application.quitting += OnExecutionEnded;
                SingletonSessionState.RegisterSessionReset(OnExecutionEnded);
#if UNITY_EDITOR
                EditorApplication.playModeStateChanged += OnPlayChanged;
#endif
            }

            internal PanelOperation(Module owner, string name, GameObject prefab, PanelOpenData data, UIRootContext root,
                PanelRuleSnapshot rules, PanelOverrides overrides, Type expected, long sequence, bool asynchronous)
            {
                Owner = owner;
                _lifecycle = owner.ViewLifecycle;
                Name = name;
                Prefab = prefab;
                OpenData = data;
                Root = root;
                Rules = rules;
                _overrides = overrides;
                _expected = expected;
                Sequence = sequence;
                IsAsync = asynchronous;
                _provider = name != null ? CoreResourceAccess.Provider : null;
                _projects = ModuleManager.ViewResourceProjects(owner);
                if (asynchronous)
                {
                    owner.PendingViews.Add(this);
                }
            }

            private static void OnHostUnavailable(CoroutineStarter host) => InvalidateHosted(host, "Panel 协程宿主已失效。");

            private static void OnExecutionEnded() => InvalidateHosted(null, "Panel 执行会话已结束。");

#if UNITY_EDITOR
            private static void OnPlayChanged(PlayModeStateChange state)
            {
                if (state == PlayModeStateChange.ExitingPlayMode)
                {
                    OnExecutionEnded();
                }
            }
#endif

            private static void InvalidateHosted(CoroutineStarter host, string message)
            {
                foreach (var operation in _observedHosts)
                {
                    if (!ReferenceEquals(host, null) && !ReferenceEquals(host, operation._host))
                    {
                        continue;
                    }

                    operation.Invalidate(message);
                    operation._hostInvalidated = true;
                    _hasUnsettledHostInvalidation = true;
                }
                if (_hasUnsettledHostInvalidation)
                {
                    Settle(new List<PanelOperation>());
                }
            }

            internal void SetCoroutine(Coroutine coroutine)
            {
                if (!IsPending)
                {
                    CoroutineStarter.Stop(coroutine);
                }
                else if (coroutine == null)
                {
                    Invalidate("Panel 加载需要有效协程宿主。");
                    CompleteIfInterrupted();
                }
                else
                {
                    _coroutine = coroutine;
                }
            }

            /// <summary>复核 owner、根、来源和资源；在 lease 的外部 getter 重入后再检查中断记录。</summary>
            internal void Validate()
            {
                RequirePending();
                ValidateDependencies();
                RequirePending();
            }

            private void RequirePending()
            {
                if (!IsPending)
                {
                    throw Failure ?? new InvalidOperationException("Panel 请求已结束。");
                }
            }

            private void ValidateDependencies()
            {
                if (Owner == null || !ReferenceEquals(Owner.ViewLifecycle, _lifecycle))
                {
                    throw new InvalidOperationException("Panel 请求的 Module 代次已结束。");
                }
                ViewManager.EnsureOwner(Owner);

                if (IsAsync && (!_host || !ReferenceEquals(_host, CoroutineStarter.CurrentHost) || !_host.gameObject.activeInHierarchy))
                {
                    throw new InvalidOperationException("Panel 协程宿主已失效。");
                }
                if (!Root || !Root.HasValidStructure || !Root.gameObject.scene.isLoaded)
                {
                    throw new InvalidOperationException("Panel 请求的根已失效。");
                }
                if ((Name == null || _isPrepared) && !Prefab)
                {
                    throw new InvalidOperationException("Panel 来源 Prefab 已销毁。");
                }
                if (Lease != null && !Lease.IsValid)
                {
                    throw new InvalidOperationException("Panel 来源租约已失效。");
                }
                if (IsClosedScope(Prefab))
                {
                    throw new InvalidOperationException("Panel 请求接受后，其单实例范围已关闭。");
                }
            }

            private bool IsClosedScope(GameObject source)
            {
                foreach (var closed in _closedScopes)
                {
                    if (ReferenceEquals(closed.Source, source) && closed.Root == Root)
                    {
                        return true;
                    }
                }
                return false;
            }

            internal bool KnownSame(PanelOperation other)
            {
                if (Owner != other.Owner || Root != other.Root)
                {
                    return false;
                }
                // 已经过关闭边界的旧请求自行交付 Invalidated，不能参与新一代的同步首开保护或仲裁。
                var knownSource = Prefab ? Prefab : other.Prefab;
                if (knownSource && (IsClosedScope(knownSource) || other.IsClosedScope(knownSource)))
                {
                    return false;
                }
                if (Prefab && other.Prefab)
                {
                    return ReferenceEquals(Prefab, other.Prefab);
                }
                if (Name == null || other.Name == null || !ReferenceEquals(_provider, other._provider) ||
                    !StringComparer.Ordinal.Equals(Name, other.Name) || _projects.Count != other._projects.Count)
                {
                    return false;
                }
                for (int i = 0; i < _projects.Count; i++)
                {
                    if (!StringComparer.Ordinal.Equals(_projects[i], other._projects[i]))
                    {
                        return false;
                    }
                }
                return true;
            }

            internal void Prepare(GameObject resolved)
            {
                Validate();
                if (!_isPrepared || !ReferenceEquals(Prefab, resolved))
                {
                    if (!resolved || !(resolved.GetComponent<View>() is PanelBase panel))
                    {
                        throw new InvalidCastException("Panel 来源需要一个存活的根 PanelBase。");
                    }
                    if (!_expected.IsInstanceOfType(panel))
                    {
                        throw new InvalidCastException($"Panel {panel.GetType().FullName} cannot be loaded as {_expected.FullName}.");
                    }
                    panel.ValidateOpenData(OpenData);
                    Prefab = resolved;
                    Settings = _overrides.ApplyTo(Rules.Resolve(Name, Prefab).ApplyTo(panel.Defaults));
                    _isPrepared = true;
                }
                Validate();
            }

            internal void ResolveSync()
            {
                Validate();
                if (Name == null)
                {
                    Prepare(Prefab);
                    return;
                }

                CoreResourceAccess.RequireProvider(_provider);
                Exception failure = null;
                foreach (var project in _projects)
                {
                    try
                    {
                        Lease = _provider.AcquirePrefab(project, Name);
                    }
                    catch (Exception error) when (CoreResourceAccess.CanFallback(error))
                    {
                        failure = error;
                    }
                    Validate();
                    if (Lease != null)
                    {
                        Prepare(Lease.Prefab);
                        return;
                    }
                }
                throw new InvalidOperationException("Panel prefab not found: " + Name, failure);
            }

            internal void ValidateAcquired(View view)
            {
                if (!view || !_expected.IsInstanceOfType(view) || view.GetType() != Prefab.GetComponent<View>().GetType())
                {
                    throw new InvalidCastException("Panel 实例后端交付的根类型与已解析 Prefab/请求类型不匹配。");
                }
            }

            private IEnumerator ResolveAsync()
            {
                Validate();
                if (Name == null)
                {
                    Prepare(Prefab);
                    yield break;
                }

                CoreResourceAccess.RequireProvider(_provider);
                Exception failure = null;
                foreach (var project in _projects)
                {
                    try
                    {
                        _resource = _provider.AcquirePrefabAsync(project, Name) ?? throw new InvalidOperationException("Panel 资源请求为 null。");
                    }
                    catch (Exception error) when (CoreResourceAccess.CanFallback(error))
                    {
                        failure = error;
                        Validate();
                        continue;
                    }
                    CoreResourceStatus status;
                    do
                    {
                        Validate();
                        status = _resource.Status;
                        Validate();
                        if (status == CoreResourceStatus.Pending)
                        {
                            ProgressChanged?.Invoke(_resource.Progress);
                            yield return null;
                        }
                    } while (status == CoreResourceStatus.Pending);

                    if (status == CoreResourceStatus.Succeeded)
                    {
                        Lease = _resource.TakeResult() ?? throw new InvalidOperationException("Panel 来源租约为 null。");
                        DisposeRequest(null);
                        Validate();
                        Prepare(Lease.Prefab);
                        // 留出同帧其他请求的解析边界，解析完成后每次提交前仍重验依赖。
                        yield return null;
                        yield break;
                    }

                    failure = _resource.Error ?? new CoreResourceException(CoreResourceError.LoadFailed, "Panel 资源解析失败。");
                    if (status == CoreResourceStatus.Invalidated && IsPending)
                    {
                        Status = PanelOpenStatus.Invalidated;
                        Failure = failure;
                    }
                    DisposeRequest(failure);
                    if (status == CoreResourceStatus.Canceled || status == CoreResourceStatus.Invalidated || !CoreResourceAccess.CanFallback(failure))
                    {
                        throw failure;
                    }
                }
                throw new InvalidOperationException("Panel prefab not found: " + Name, failure);
            }

            private void DisposeRequest(Exception failure)
            {
                var resource = _resource;
                _resource = null;
                try
                {
                    resource?.Dispose();
                }
                catch (Exception cleanup) when (failure != null)
                {
                    StartUpModuleRequest.AttachCleanupError(failure, cleanup);
                    throw failure;
                }
            }

            internal IEnumerator Run()
            {
                // Unity 同步推进首步。这里锁定启动此迭代器的实际宿主，不依赖 Start 返回后的静态缓存。
                _host = CoroutineStarter.CurrentHost;
                _observedHosts.Add(this);
                yield return null;

                var routine = ResolveAsync();
                try
                {
                    bool resolved = false;
                    while (IsPending)
                    {
                        bool more = false;
                        var owner = Owner;
                        owner.BeginObjectTransaction();
                        _isRunning = true;
                        _isResolving = true;
                        try
                        {
                            if (!resolved)
                            {
                                more = routine.MoveNext();
                                resolved = !more;
                            }
                        }
                        catch (Exception error)
                        {
                            Fail(error);
                        }
                        finally
                        {
                            _isResolving = false;
                            try
                            {
                                if (IsPending && resolved)
                                {
                                    Instance.Execute(this);
                                }
                            }
                            catch (Exception error)
                            {
                                Fail(error);
                            }
                            finally
                            {
                                try
                                {
                                    CompleteIfInterrupted();
                                }
                                finally
                                {
                                    _isRunning = false;
                                    owner.EndObjectTransaction();
                                }
                            }
                        }
                        if (!IsPending)
                        {
                            yield break;
                        }
                        yield return more ? routine.Current : null;
                    }
                }
                finally
                {
                    (routine as IDisposable)?.Dispose();
                }
            }

            internal void BeginCommit()
            {
                Validate();
                BeforeCommit?.Invoke();
                BeforeCommit = null;
                RequirePending();
                _isCommitting = true;
            }

            internal void MarkFailing(Exception error)
            {
                if (error is PanelOpenDeferredException && error.Data.Count == 0)
                {
                    return;
                }
                _isFailing = true;
                Failure ??= error;
            }

            internal void Fail(Exception error)
            {
                if (!IsPending)
                {
                    if (Failure != null && !ReferenceEquals(Failure, error))
                    {
                        StartUpModuleRequest.AttachCleanupError(Failure, error);
                    }
                    return;
                }
                MarkFailing(error);
                try
                {
                    ValidateDependencies();
                    if (IsPending)
                    {
                        Status = PanelOpenStatus.Failed;
                    }
                }
                catch
                {
                    Status = PanelOpenStatus.Invalidated;
                }
            }

            internal void Succeed(PanelBase result, PanelHandle handle)
            {
                Status = PanelOpenStatus.Succeeded;
                Result = result;
                _handle = handle;
            }

            internal void Supersede() => Status = PanelOpenStatus.Superseded;

            internal void Abort()
            {
                if (Thread.CurrentThread.ManagedThreadId != _thread)
                {
                    throw new InvalidOperationException("Panel Abort 必须在接受线程执行。");
                }
                if (!IsPending || _isCommitting || _isFailing)
                {
                    return;
                }
                Status = PanelOpenStatus.Canceled;
                Failure = new OperationCanceledException("Panel 请求已取消。");
                CompleteIfInterrupted();
            }

            internal void Invalidate(string message)
            {
                if (!IsPending && Status != PanelOpenStatus.Succeeded)
                {
                    return;
                }
                Status = PanelOpenStatus.Invalidated;
                Failure ??= new InvalidOperationException(message);
                Result = null;
                _handle = default;
            }

            void IPendingViewRequest.MarkOwnerClosed()
            {
                _waitingForOwner = true;
                Invalidate("Panel owner 生命周期已结束。");
            }

            void IPendingViewRequest.ReleaseInvalidatedInputs()
            {
                if (!_isResolving && !IsBatching && !_hostInvalidated)
                {
                    ReleaseInputs();
                }
            }

            void IPendingViewRequest.PublishInvalidation()
            {
                _waitingForOwner = false;
                CompleteIfInterrupted();
            }

            internal void AddClosedScope(GameObject source, UIRootContext root) => _closedScopes.Add((source, root));

            internal void CompleteIfInterrupted()
            {
                if (CanSettle)
                {
                    IsBatching = true;
                    Settle(new List<PanelOperation> { this });
                }
            }

            private static HashSet<CoroutineStarter> IncludeHostedInvalidations(List<PanelOperation> operations)
            {
                if (!_hasUnsettledHostInvalidation)
                {
                    return null;
                }
                var busyHosts = new HashSet<CoroutineStarter>();
                foreach (var operation in _observedHosts)
                {
                    if (operation._isResolving || (operation.IsBatching && !operations.Contains(operation)))
                    {
                        busyHosts.Add(operation._host);
                    }
                }

                _hasUnsettledHostInvalidation = false;
                foreach (var operation in _observedHosts)
                {
                    if (!operation._hostInvalidated || operation._published || operations.Contains(operation))
                    {
                        continue;
                    }
                    if (busyHosts.Contains(operation._host) || !operation.CanSettle)
                    {
                        _hasUnsettledHostInvalidation = true;
                        continue;
                    }
                    operation.IsBatching = true;
                    operations.Add(operation);
                }
                return busyHosts;
            }

            internal static void Settle(List<PanelOperation> operations)
            {
                // 等待期 Abort 也能在外部 Dispose 中请求回滚 Module 启动；先还清请求输入并发布自己的终态。
                List<Module> transactionOwners = null;
                try
                {
                    ReleaseAndPublish(operations, ref transactionOwners);
                }
                finally
                {
                    if (transactionOwners != null)
                    {
                        foreach (var owner in transactionOwners)
                        {
                            owner.EndObjectTransaction();
                        }
                    }
                }
            }

            private static void ReleaseAndPublish(List<PanelOperation> operations, ref List<Module> transactionOwners)
            {
                // 宿主失效也覆盖回调中新接受的请求；等该宿主的生产栈退出，统一释放再通知。
                HashSet<CoroutineStarter> busyHosts;
                bool released;
                do
                {
                    busyHosts = IncludeHostedInvalidations(operations);
                    released = false;
                    foreach (var operation in operations)
                    {
                        if (!operation.IsPending && !operation._released && !operation._isResolving)
                        {
                            if (operation._hostInvalidated && busyHosts?.Contains(operation._host) == true)
                            {
                                _hasUnsettledHostInvalidation = true;
                                continue;
                            }
                            var owner = operation.Owner;
                            if (owner != null)
                            {
                                (transactionOwners ??= new List<Module>()).Add(owner);
                                owner.BeginObjectTransaction();
                            }
                            operation.ReleaseInputs();
                            released = true;
                        }
                    }
                } while (released);

                foreach (var operation in operations)
                {
                    operation.IsBatching = false;
                    if (operation._hostInvalidated && busyHosts?.Contains(operation._host) == true)
                    {
                        _hasUnsettledHostInvalidation = true;
                    }
                    else if (operation._released && operation.CanSettle)
                    {
                        operation.Publish();
                    }
                }
            }

            private void ReleaseInputs()
            {
                if (_released)
                {
                    return;
                }
                _released = true;
                Owner?.PendingViews.Remove(this);
                var coroutine = _coroutine;
                var lease = Lease;
                var resource = _resource;
                _coroutine = null;
                _resource = null;
                Lease = null;
                OpenData = null;
                _provider = null;
                _projects.Clear();
                ProgressChanged = null;
                BeforeCommit = null;

                if (!_isRunning && coroutine != null)
                {
                    Cleanup(() => CoroutineStarter.Stop(coroutine));
                }
                if (resource != null)
                {
                    Cleanup(resource.Dispose);
                }
                if (lease != null)
                {
                    Cleanup(lease.Dispose);
                }
            }

            private void Cleanup(Action release)
            {
                try
                {
                    release();
                }
                catch (Exception error)
                {
                    if (Failure == null)
                    {
                        Failure = error;
                        Status = PanelOpenStatus.Failed;
                        Result = null;
                        _handle = default;
                    }
                    else
                    {
                        StartUpModuleRequest.AttachCleanupError(Failure, error);
                    }
                }
            }

            private void Publish()
            {
                _published = true;
                if (Status == PanelOpenStatus.Succeeded)
                {
                    try
                    {
                        ValidateDependencies();
                        if (Status == PanelOpenStatus.Succeeded &&
                            (!Result || !IsPreparedValid(Result) || !_handle.IsValid || Result.Root != Root || !ReferenceEquals(Result.Module, Owner)))
                        {
                            throw new InvalidOperationException("Panel 交付前实际展示、原 Session 或资源责任已结束。");
                        }
                    }
                    catch (Exception error)
                    {
                        Failure ??= error;
                        Invalidate("Panel 交付的会话已失效。");
                    }
                }

                var notify = Completed;
                Completed = null;
                _observedHosts.Remove(this);
                _host = null;
                _lifecycle = null;
                _closedScopes.Clear();
                Prefab = null;
                Owner = null;
                notify?.Invoke(Result, _handle, Failure, Status);
            }
        }
    }
}

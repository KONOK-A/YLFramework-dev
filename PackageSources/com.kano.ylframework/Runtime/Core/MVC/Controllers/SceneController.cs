using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine.SceneManagement;

namespace YLFramework.Core
{
    /// <summary>通过已绑定的资源服务加载场景。控制器只跟踪尚未完成的请求，成功后的场景卸载由应用管理。</summary>
    /// <remarks>主线程使用。完成后调用方负责消费/释放原请求；退出会取消并释放仍在途的请求，不能回滚原生 Single。</remarks>
    public sealed class SceneController : Controller
    {
        /// <summary>一笔在途加载的占位与跟踪订阅，身份独立于相同地址的后续请求。</summary>
        private sealed class PendingLoad
        {
            internal readonly (string Project, string Address) Key;
            internal readonly string Context;
            internal CoreResourceRequest<CoreSceneResult> Request;
            internal Action<CoreResourceRequest<CoreSceneResult>> Tracker;
            internal bool IsSubscribed;

            /// <summary>捕获去重键和错误上下文，不在构造时请求后端。</summary>
            internal PendingLoad(string project, string address, LoadSceneMode mode, Module owner)
            {
                Key = (project, address);
                Context = $"Module={owner.ModuleName}, project={project}, address={address}, mode={mode}";
            }
        }

        private readonly Dictionary<(string Project, string Address), PendingLoad> _pendingLoads = new();
        private object _registration;
        private int _threadId;

        /// <summary>记录模块注册时的线程并生成本次注册标记，防止旧请求在重新注册后继续交付。</summary>
        protected override void OnInit()
        {
            CheckThread();
            if (Module == null || _registration != null)
            {
                throw new InvalidOperationException("SceneController requires a fresh Module registration.");
            }

            _threadId = Thread.CurrentThread.ManagedThreadId;
            _registration = new object();
        }

        /// <summary>使用所属模块当前的资源项目提交场景加载。</summary>
        /// <param name="address">项目内登记的场景地址或显式别名，不能为 null 或空白。</param>
        /// <param name="mode">默认 Single 替换原场景，Additive 追加场景。</param>
        /// <returns>Provider 返回的原请求。完成后由调用方领取结果并释放请求。</returns>
        /// <exception cref="ArgumentException">项目标识或地址为空白或 null。</exception>
        /// <exception cref="ArgumentOutOfRangeException">加载方式无效。</exception>
        /// <exception cref="CoreResourceException">未绑定 Provider，或此控制器已有同项目同地址的在途请求。</exception>
        /// <exception cref="InvalidOperationException">线程或登记无效，或交付前请求已失效。</exception>
        /// <exception cref="AggregateException">提交出错且清理也失败。</exception>
        public CoreResourceRequest<CoreSceneResult> LoadSceneAsync(string address, LoadSceneMode mode = LoadSceneMode.Single)
        {
            var owner = RequireOwner();
            var stamp = _registration;
            var project = owner.ProjectName;
            EnsureRegistration(stamp, owner);
            return LoadSceneAsync(project, address, mode);
        }

        /// <summary>按显式项目和地址加载场景。只拒绝本控制器内同项目同地址的在途请求，不按短名称合并。</summary>
        /// <param name="projectId">显式指定的资源项目，不读取模块默认项目。</param>
        /// <param name="address">项目内登记的场景地址或显式别名。</param>
        /// <param name="mode">默认 Single 替换原场景，Additive 追加场景。两种模式共用同一去重键。</param>
        /// <returns>Provider 返回的原请求。完成后由调用方领取结果并释放请求。</returns>
        /// <exception cref="ArgumentException">项目标识或地址为空白或 null。</exception>
        /// <exception cref="ArgumentOutOfRangeException">加载方式无效。</exception>
        /// <exception cref="CoreResourceException">未绑定 Provider 或同项目同地址的请求尚未结束。</exception>
        /// <exception cref="InvalidOperationException">线程或登记无效，或交付前请求已失效。</exception>
        /// <exception cref="AggregateException">提交出错且清理也失败。</exception>
        public CoreResourceRequest<CoreSceneResult> LoadSceneAsync(string projectId, string address,
            LoadSceneMode mode = LoadSceneMode.Single)
        {
            var owner = RequireOwner();
            var stamp = _registration;
            if (string.IsNullOrWhiteSpace(projectId))
            {
                throw new ArgumentException("A resource project is required.", nameof(projectId));
            }

            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("A scene address is required.", nameof(address));
            }

            if (mode != LoadSceneMode.Single && mode != LoadSceneMode.Additive)
            {
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported scene load mode.");
            }

            var entry = new PendingLoad(projectId, address, mode, owner);
            var provider = CoreResourceAccess.Provider ?? throw new CoreResourceException(CoreResourceError.Unavailable,
                "Scene loading requires an explicitly bound resource provider. " + entry.Context);
            if (_pendingLoads.TryGetValue(entry.Key, out var previous) && previous.Request != null &&
                (previous.Request.IsDisposed || previous.Request.Status != CoreResourceStatus.Pending))
            {
                Detach(previous);
            }

            EnsureRegistration(stamp, owner);
            if (_pendingLoads.ContainsKey(entry.Key))
            {
                throw new CoreResourceException(CoreResourceError.InProgress, "A scene load is already pending. " + entry.Context);
            }

            // 后端和 Completed 订阅都可能同步重入：先占位，后附请求，再订阅。
            _pendingLoads.Add(entry.Key, entry);
            try
            {
                entry.Request = provider.LoadSceneAsync(projectId, address, mode) ??
                    throw new InvalidOperationException("The scene provider returned null. " + entry.Context);
                EnsureRegistration(stamp, owner);
                if (!_pendingLoads.TryGetValue(entry.Key, out var current) || !ReferenceEquals(current, entry))
                {
                    throw new InvalidOperationException("The scene load reservation was canceled. " + entry.Context);
                }

                entry.Tracker = _ => Detach(entry);
                entry.IsSubscribed = true;
                entry.Request.Completed += entry.Tracker;
                EnsureRegistration(stamp, owner);
                if (entry.Request.IsDisposed)
                {
                    throw new InvalidOperationException("The scene request was disposed before delivery. " + entry.Context);
                }

                return entry.Request;
            }
            catch (Exception error)
            {
                error.Data["YLFramework.SceneController.Context"] = entry.Context;
                var cleanup = new List<Exception>();
                Release(entry, pendingOnly: false, cleanup);
                if (cleanup.Count == 0)
                {
                    throw;
                }

                cleanup.Insert(0, error);
                throw new AggregateException("Scene load and cleanup failed. " + entry.Context, cleanup);
            }
        }

        /// <summary>逐一取消并清理调用时尚未完成的请求，最后汇总异常。取消回调中新建的请求不受影响。</summary>
        /// <exception cref="InvalidOperationException">未在登记线程调用。</exception>
        /// <exception cref="AggregateException">退订、取消或释放请求时发生错误。</exception>
        public void CancelPendingLoads()
        {
            CheckThread();
            if (_pendingLoads.Count == 0)
            {
                return;
            }

            var snapshot = new List<PendingLoad>(_pendingLoads.Values);
            _pendingLoads.Clear();
            var errors = new List<Exception>();
            foreach (var entry in snapshot)
            {
                Release(entry, pendingOnly: true, errors);
            }

            if (errors.Count != 0)
            {
                throw new AggregateException("SceneController request cleanup failed.", errors);
            }
        }

        /// <summary>先使本次注册失效，再取消在途请求；已交付的完成结果仍由调用方负责。</summary>
        protected override void OnExit()
        {
            CheckThread();
            _registration = null;
            CancelPendingLoads();
        }

        /// <summary>在首次注册已确定线程后，拒绝从其他线程操作加载跟踪状态。</summary>
        private void CheckThread()
        {
            if (_threadId != 0 && _threadId != Thread.CurrentThread.ManagedThreadId)
            {
                throw new InvalidOperationException("SceneController must run on its Module registration thread.");
            }
        }

        /// <summary>取得仍可接收业务对象的有效归属，并拒绝未注册或正在退出的 Controller。</summary>
        private Module RequireOwner()
        {
            CheckThread();
            var owner = Module;
            if (_registration == null || owner == null || IsExiting)
            {
                throw new InvalidOperationException("SceneController is not in an active Module registration.");
            }

            owner.EnsureCanAddObjects();
            return owner;
        }

        /// <summary>跨越可能重入的后端或订阅调用后，确认仍属于接受请求时的同一次注册。</summary>
        private void EnsureRegistration(object stamp, Module owner)
        {
            if (!ReferenceEquals(_registration, stamp) || !ReferenceEquals(Module, owner) || IsExiting)
            {
                throw new InvalidOperationException("The scene Controller registration changed during loading. Module=" + owner.ModuleName);
            }

            owner.EnsureCanAddObjects();
        }

        /// <summary>仅移除匹配身份的占位并退订跟踪回调，不取消请求或消费结果。</summary>
        private void Detach(PendingLoad entry)
        {
            if (_pendingLoads.TryGetValue(entry.Key, out var current) && ReferenceEquals(current, entry))
            {
                _pendingLoads.Remove(entry.Key);
            }

            if (!entry.IsSubscribed)
            {
                return;
            }

            entry.IsSubscribed = false;
            entry.Request.Completed -= entry.Tracker;
        }

        /// <summary>解除跟踪后按策略取消并释放本笔请求，将各步失败写入共享错误列表。</summary>
        private void Release(PendingLoad entry, bool pendingOnly, List<Exception> errors)
        {
            try
            {
                Detach(entry);
            }
            catch (Exception error)
            {
                error.Data["YLFramework.SceneController.Context"] = entry.Context;
                errors.Add(error);
            }
            var request = entry.Request;
            if (request == null || request.IsDisposed || (pendingOnly && request.Status != CoreResourceStatus.Pending))
            {
                return;
            }

            try
            {
                request.Cancel();
            }
            catch (Exception error)
            {
                error.Data["YLFramework.SceneController.Context"] = entry.Context;
                errors.Add(error);
            }
            try
            {
                request.Dispose();
            }
            catch (Exception error)
            {
                error.Data["YLFramework.SceneController.Context"] = entry.Context;
                errors.Add(error);
            }
        }
    }
}

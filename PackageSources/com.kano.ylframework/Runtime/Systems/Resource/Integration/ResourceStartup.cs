using System;
using System.Collections.Generic;
using YLFramework.Core;

namespace YLFramework.Resource
{
    /// <summary>应用组合根唯一的启动/停止所有者；模块只借用 Resources 并创建自己的 Scope。</summary>
    public sealed class ResourceStartup : IDisposable
    {
        private readonly ResourceConfiguration _configuration;
        private readonly bool _bindCore;
        private readonly List<ResourceRequest<ResourceStartup>> _waiters = new();
        private bool _isStarting;

        /// <summary>初始化和所选装配均成功后，供业务借读的资源服务。</summary>
        public ResourceSystem Resources
        {
            get; private set;
        }
        /// <summary>本入口仍有启动、运行、失败待停止或旧会话排空中的资源服务。</summary>
        public bool OwnsResourceSystem => ResourceSystem.GetOwnedSystem(this) != null;
        /// <summary>本入口安装的 Core 适配器。当前绑定可能已由应用显式替换。</summary>
        public CoreResourceProvider CoreProvider
        {
            get; private set;
        }
        /// <summary>明确选择的官方 Catalog ID。未选择时不自动检查。</summary>
        public string StartupCatalogId
        {
            get;
        }
        /// <summary>成功启动后，指定目录发生变化为 true，已是最新为 false，未选择或尚未交付为 null。</summary>
        public bool? StartupCatalogUpdated => Resources?.StartupCatalogUpdated;

        /// <summary>只记录选项，不在构造或读取属性时初始化。</summary>
        public ResourceStartup(ResourceConfiguration configuration = null, bool bindCoreResourceProvider = true,
            string startupCatalogId = null)
        {
            _configuration = configuration ?? new ResourceConfiguration(enableStartupCatalogUpdates: startupCatalogId != null);
            if (startupCatalogId != null &&
                (string.IsNullOrWhiteSpace(startupCatalogId) || !_configuration.EnableStartupCatalogUpdates))
            {
                throw new ArgumentException("Select an exact catalog ID with controlled startup updates enabled.",
                    nameof(startupCatalogId));
            }
            _bindCore = bindCoreResourceProvider;
            StartupCatalogId = startupCatalogId;
        }

        /// <summary>应用组合根明确选择签名内容事务。须先于所有业务 Addressables 使用者启动。</summary>
        public ResourceStartup(ResourceConfiguration configuration, bool bindCoreResourceProvider,
            ResourceContentUpdates contentUpdates) : this(configuration, bindCoreResourceProvider)
        {
            ContentUpdates = contentUpdates ?? throw new ArgumentNullException(nameof(contentUpdates));
            if (_configuration.EnableStartupCatalogUpdates)
            {
                throw new ArgumentException($"Signed startup owns the Catalog. Set {nameof(ResourceConfiguration.EnableStartupCatalogUpdates)} to false.", nameof(configuration));
            }
        }

        /// <summary>应用显式启用的签名内容事务。</summary>
        public ResourceContentUpdates ContentUpdates
        {
            get;
        }

        /// <summary>同一入口共享一次启动工作，但每个等待者独立取消和领取观察值。</summary>
        public ResourceRequest<ResourceStartup> StartAsync()
        {
            ResourceSystem.CheckStartupThread();
            var request = new ResourceRequest<ResourceStartup>();
            if (Resources?.State == ResourceSystemState.Ready && Resources.IsSessionActive)
            {
                SetStartResult(request, Resources);
                return request;
            }
            _waiters.Add(request);
            request.Attach(() => _waiters.Remove(request), null);
            if (_isStarting)
            {
                return request;
            }
            _isStarting = true;
            var initialization = ResourceSystem.InitializeAsync(_configuration, this);
            initialization.Completed += done =>
            {
                Exception error = null;
                var failureStatus = done.Status == ResourceRequestStatus.Invalidated
                    ? ResourceRequestStatus.Invalidated : ResourceRequestStatus.Failed;
                try
                {
                    if (done.Status != ResourceRequestStatus.Succeeded)
                    {
                        throw done.Error;
                    }
                    var initialized = done.TakeResult();
                    if (_bindCore)
                    {
                        CoreProvider = initialized.BindCoreResourceProvider(replaceExisting: false);
                    }
                    Resources = initialized;
                }
                catch (Exception failure)
                {
                    error = failure;
                }
                finally
                {
                    done.Dispose();
                    _isStarting = false;
                }
                var waiters = _waiters.ToArray();
                _waiters.Clear();
                var service = Resources;
                foreach (var waiter in waiters)
                {
                    if (error == null)
                    {
                        SetStartResult(waiter, service);
                    }
                    else
                    {
                        waiter.SetFailure(failureStatus, ResourceSystem.Wrap(error));
                    }
                    waiter.NotifyCompletion();
                }
            };
            return request;
        }

        private void SetStartResult(ResourceRequest<ResourceStartup> request, ResourceSystem service)
        {
            if (request.IsDone)
            {
                return;
            }
            var error = GetDeliveryError(service);
            if (error != null)
            {
                var status = error.Kind == ResourceError.SessionUnavailable
                    ? ResourceRequestStatus.Invalidated : ResourceRequestStatus.Failed;
                request.SetFailure(status, error);
                return;
            }
            request.ValidateBeforeTake = () =>
            {
                if (GetDeliveryError(service) is { } failure)
                {
                    throw failure;
                }
            };
            request.SetSuccess(this);
        }

        private ResourceException GetDeliveryError(ResourceSystem service)
        {
            if (!ReferenceEquals(Resources, service) || service?.State != ResourceSystemState.Ready || !service.IsSessionActive)
            {
                return new ResourceException(ResourceError.SessionUnavailable,
                    "The resource service ended before its startup result was delivered.");
            }
            if (_bindCore && !ReferenceEquals(CoreResourceAccess.Provider, CoreProvider))
            {
                return new ResourceException(ResourceError.ConfigurationConflict,
                    "The Core resource provider installed by this startup is no longer bound.");
            }
            return null;
        }

        /// <summary>冻结新工作并请求停止，不强行销毁调用者仍持有的内容。</summary>
        /// <returns>独立租约未归还时请求失败，await 抛出 Kind 为 ResourceError.Busy 的 ResourceException。</returns>
        /// <remarks>由持有人归还阻塞租约后，在同一 ResourceStartup 上重试。</remarks>
        public ResourceRequest<bool> StopAsync()
        {
            ResourceSystem.CheckStartupThread();
            var service = ResourceSystem.GetOwnedSystem(this);
            return service == null ? ResourceSystem.Success(true) : service.ShutdownAsync(this);
        }

        internal void WithdrawResources(ResourceSystem system)
        {
            if (!ReferenceEquals(Resources, system))
            {
                return;
            }
            Resources = null;
            CoreProvider = null;
        }

        /// <summary>仅发起停止；需要确认清理完成或 Busy 时必须等待 StopAsync。</summary>
        public void Dispose()
        {
            var observer = StopAsync();
            observer.Dispose();
        }
    }
}

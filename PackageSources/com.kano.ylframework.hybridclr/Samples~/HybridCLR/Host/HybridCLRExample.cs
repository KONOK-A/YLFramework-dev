using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Scripting;
using YLFramework.Core;
using YLFramework.Integrations.HybridCLR;
using YLFramework.Resource;

namespace YLFramework.Samples.HybridCLR
{
    /// <summary>宿主传入项目标识，热更模块回填结果。所有样例实例共享这份状态，应逐次运行。</summary>
    [Preserve]
    public static class HybridCLRExampleState
    {
        /// <summary>本次运行由宿主明确传入的 Resource 项目身份。</summary>
        public static string ProjectId
        {
            get; set;
        }
        /// <summary>热更 Module 从 Core 配置和 Support 版本信息组合的同步结果。</summary>
        public static string Message
        {
            get; set;
        }
        /// <summary>热更 Module 发起的 Support 异步任务，由宿主等待并读取。</summary>
        public static Task<string> Async
        {
            get; set;
        }
    }

    /// <summary>由应用持有的示例入口。先在协程中等待 Run，观察版本和预制体标记，退出时等待 CloseAsync。</summary>
    public sealed class HybridCLRExample
    {
        /// <summary>热更入口程序集的精确简单名称。</summary>
        public const string EntryAssembly = "YLFramework.HybridCLR.Sample.Entry";
        /// <summary>入口程序集内待解析的 Module 完整类型名，仅作为字符串保存。</summary>
        public const string ModuleType = "YLFramework.Samples.HybridCLR.HotUpdate.ExampleModule";
        /// <summary>本样例创建并负责关闭的资源启动入口，同时绑定 Core provider。</summary>
        public ResourceStartup Startup
        {
            get; private set;
        }
        /// <summary>借用本样例资源服务的代码加载器，须先关闭其 Module 再释放。</summary>
        public HybridCLRLoader Loader
        {
            get; private set;
        }
        /// <summary>本次代码及 Module 启动请求，保留错误、模式及重启要求供调用方检查。</summary>
        public HybridCLRModuleRequest ModuleRequest
        {
            get; private set;
        }
        /// <summary>运行状态或组合验证结果，包含模拟标记、异步输出及热更 Prefab 标记。</summary>
        public string Result { get; private set; } = "Not started";
        /// <summary>最近一次从热更组件成功读取的标记。首次取得前为 null，新一轮加载时可能仍保留旧值。</summary>
        public string PrefabMarker
        {
            get; private set;
        }
        /// <summary>本轮是否在读取业务资源前应用了显式选择的官方 Catalog。</summary>
        public bool StartupCatalogUpdated
        {
            get; private set;
        }
        private InstanceLease _instance;
        private bool _isStarting;

        /// <summary>显式启动资源和热更 Module，等待异步示例后实例化并检查热更脚本 Prefab。</summary>
        /// <param name="configuration">资源服务策略。未指定目录更新时可传 null，采用默认策略。</param>
        /// <param name="projectId">本次代码及样例资源所在的项目身份。</param>
        /// <param name="compatibilityId">当前原生基座的内容兼容身份。</param>
        /// <param name="startupCatalogId">主动检查更新的官方 Catalog ID。省略时跳过样例的主动检查，初始化仍受 Addressables 设置和缓存影响。</param>
        /// <returns>由应用启动并等待的协程枚举器，不自动在 Awake 或 Start 执行。</returns>
        /// <remarks>迭代器在协程首次推进时才执行检查。加载代码后再实例化预制体，才能解析它引用的热更组件。
        /// 启动抛错时仍需关闭已创建的入口，不能用停止协程代替资源清理。</remarks>
        /// <exception cref="ArgumentException">指定了空白目录标识或未启用所需的启动更新策略。</exception>
        /// <exception cref="InvalidOperationException">上轮尚未关闭、热更模块未提供异步结果或预制体缺少预期组件。</exception>
        public IEnumerator Run(ResourceConfiguration configuration, string projectId, string compatibilityId, string startupCatalogId = null)
        {
            if (_isStarting || Startup?.OwnsResourceSystem == true || Loader != null)
            {
                throw new InvalidOperationException("Close this sample's prior responsibilities first.");
            }
            if (startupCatalogId != null && (string.IsNullOrWhiteSpace(startupCatalogId) || configuration?.EnableStartupCatalogUpdates != true))
            {
                throw new ArgumentException("Select an exact catalog ID with controlled startup updates enabled.", nameof(startupCatalogId));
            }

            _isStarting = true;
            Result = "Starting";
            StartupCatalogUpdated = false;
            try
            {
                HybridCLRExampleState.ProjectId = projectId;
                HybridCLRExampleState.Message = null;
                HybridCLRExampleState.Async = null;
                Startup = new ResourceStartup(configuration, bindCoreResourceProvider: true, startupCatalogId: startupCatalogId);
                using var initialized = Startup.StartAsync();
                yield return initialized;
                initialized.TakeResult();
                StartupCatalogUpdated = Startup.StartupCatalogUpdated == true;
                Loader = new HybridCLRLoader(Startup.Resources, compatibilityId);
                ModuleRequest = Loader.StartModuleAsync(new ResourceAddress(projectId, HybridCLRManifest.ManifestPath), EntryAssembly, ModuleType);
                yield return ModuleRequest;
                if (ModuleRequest.Exception != null)
                {
                    throw ModuleRequest.Exception;
                }

                var task = HybridCLRExampleState.Async ?? throw new InvalidOperationException("The hot Module did not start its async sample.");
                while (!task.IsCompleted)
                {
                    yield return null;
                }

                var asyncResult = task.GetAwaiter().GetResult();
                using var prefab = Startup.Resources.InstantiateAsync(projectId + "/sample/hot-view");
                yield return prefab;
                _instance = prefab.TakeResult();
                // 宿主不静态引用热更组件。按完整类型名从实例上读取版本标记，检查脚本是否确实挂接成功。
                var behaviour = _instance.GameObject.GetComponents<Component>().SingleOrDefault(c => c && c.GetType().FullName == "YLFramework.Samples.HybridCLR.HotUpdate.ExampleBehaviour");
                if (!behaviour)
                {
                    throw new InvalidOperationException("The instantiated prefab did not resolve its loaded hot-update script.");
                }

                PrefabMarker = (string)behaviour.GetType().GetProperty("Marker").GetValue(behaviour);
                Result = (ModuleRequest.Code.IsSimulation ? "Simulation: " : "Native: ") + HybridCLRExampleState.Message + "; async=" + asyncResult + "; prefab=" + PrefabMarker;
            }
            finally
            {
                _isStarting = false;
            }
        }

        /// <summary>启动结束后仅关闭本轮仍在运行的 Module，释放 Prefab 实例及加载器屏障，保留资源服务。</summary>
        /// <remarks>
        /// 不取消启动、不卸载 DLL；实例的延迟销毁仍须排空，运行另一代码版本须重启进程。
        /// </remarks>
        /// <exception cref="InvalidOperationException">仍在启动、尚未创建启动对象，或加载器还有不能释放的工作。</exception>
        public void CloseCode()
        {
            if (_isStarting || ModuleRequest != null && !ModuleRequest.IsDone)
            {
                throw new InvalidOperationException("Module startup cannot be canceled; wait for its terminal result.");
            }

            if (Startup == null)
            {
                throw new InvalidOperationException("The sample has not started.");
            }

            // 外部可能已关闭并重启同一个模块对象。只有本次请求的登记仍有效时，样例才有权关闭它。
            if (ModuleRequest?.IsCurrent == true && ModuleRequest.Module.State == ModuleState.Running)
            {
                ModuleRequest.Module.Close();
            }

            _instance?.Dispose();
            _instance = null;
            Loader?.Dispose();
            Loader = null;
        }

        /// <summary>先关闭样例代码职责，再请求停止本样例拥有的 ResourceStartup。</summary>
        /// <returns>供应用等待的资源关闭请求。成功时结果为 true，若仍有外部租约，归还后再重试。</returns>
        /// <exception cref="InvalidOperationException">尚未创建启动对象、启动未结束或加载器无法释放。</exception>
        public ResourceRequest<bool> CloseAsync()
        {
            CloseCode();
            return Startup.StopAsync();
        }
    }
}

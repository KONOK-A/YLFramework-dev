using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using YLFramework.Singletons;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace YLFramework.Core
{
    /// <summary>Core 资源请求的当前状态。等待结束后仍需单独领取成功结果。</summary>
    public enum CoreResourceStatus
    {
        /// <summary>本次请求仍在等待结果。</summary>
        Pending,
        /// <summary>加载成功，调用方可通过 TakeResult 领取一次结果。</summary>
        Succeeded,
        /// <summary>加载失败，原因由请求的 Error 提供。</summary>
        Failed,
        /// <summary>已取消本次等待。共享加载可能仍在进行，已经发生的场景变化也可能保留。</summary>
        Canceled,
        /// <summary>请求完成前资源服务会话已失效。</summary>
        Invalidated
    }
    /// <summary>Core 可识别的资源失败类别，不暴露具体后端的错误枚举。</summary>
    public enum CoreResourceError
    {
        /// <summary>资源地址未在指定项目中找到；View 搜索可继续尝试下一项目。</summary>
        Missing,
        /// <summary>操作尚未完成，当前入口无法立即返回结果。</summary>
        InProgress,
        /// <summary>加载资源失败。命名 View 和 Panel 可继续查找备用项目。</summary>
        LoadFailed,
        /// <summary>项目、地址或调用参数不符合后端要求。</summary>
        InvalidInput,
        /// <summary>未绑定后端、后端会话不可用或请求能力不受支持。</summary>
        Unavailable
    }

    /// <summary>供 Core 消费方判断如何处理的资源异常，InnerException 保留提供方传入的底层原因。</summary>
    public sealed class CoreResourceException : Exception
    {
        /// <summary>供 Core 决定是否继续资源项目搜索的失败类别。</summary>
        public CoreResourceError Kind
        {
            get;
        }
        /// <summary>保留 Core 失败分类、上下文和可选的底层异常。</summary>
        /// <param name="kind">Core 消费方可识别的失败类别。</param>
        /// <param name="message">本次失败的说明。</param>
        /// <param name="cause">作为 InnerException 保留的后端原因；可为 null。</param>
        public CoreResourceException(CoreResourceError kind, string message, Exception cause = null) : base(message, cause) => Kind = kind;
    }

    /// <summary>在 Unity 主线程观察一次资源请求。协程等待不会领取结果，TakeResult 只能成功交付一次。</summary>
    /// <typeparam name="T">请求交付的结果类型。若结果需要释放，领取后由调用方负责。</typeparam>
    /// <remarks>请在 Unity 主线程使用。派生类须保留请求的最终状态，并分别处理每个完成回调抛出的异常。</remarks>
    public abstract class CoreResourceRequest<T> : CustomYieldInstruction, IDisposable
    {
        /// <summary>请求状态；结果被领取或请求被释放后，既有终态保持不变。</summary>
        public abstract CoreResourceStatus Status
        {
            get;
        }
        /// <summary>供展示的 0 到 1 进度；不能用它代替 Status 判断完成。</summary>
        public abstract float Progress
        {
            get;
        }
        /// <summary>失败、取消或失效的原因；尚无错误时为 null。</summary>
        public abstract CoreResourceException Error
        {
            get;
        }
        /// <summary>请求是否已释放；已成功但未领取的请求也可能因会话退出而被释放。</summary>
        public abstract bool IsDisposed
        {
            get;
        }
        /// <summary>仅在 Pending 时让协程继续等待，不领取结果或替调用方释放请求。</summary>
        public override bool keepWaiting => Status == CoreResourceStatus.Pending;
        /// <summary>请求结束时通知。结束后订阅会立即执行回调，请求释放后不能再订阅。</summary>
        /// <remarks>订阅可能同步重入，回调收到原请求。完成前可用 -= 退订。各观察者异常分别报告，不改变结果或阻断后续通知。</remarks>
        /// <exception cref="ObjectDisposedException">释放后尝试添加观察者。</exception>
        public abstract event Action<CoreResourceRequest<T>> Completed;
        /// <summary>领取一次成功结果。结果需要释放时，由领取方负责。</summary>
        /// <returns>该请求持有的成功结果。</returns>
        /// <exception cref="ObjectDisposedException">请求已释放。</exception>
        /// <exception cref="InvalidOperationException">请求尚未完成或结果已被领取。</exception>
        /// <exception cref="CoreResourceException">请求以失败、取消或失效状态结束。</exception>
        public abstract T TakeResult();
        /// <summary>停止本次等待，不影响其他调用方。请求已结束时不改变结果。</summary>
        public abstract void Cancel();
        /// <summary>结束请求并释放未领取的结果。已领取的结果仍由调用方管理。</summary>
        public abstract void Dispose();
    }

    /// <summary>持有一份 Prefab 租约，可据此借出场景实例。实例和 Prefab 的租约须分别归还。</summary>
    public abstract class CorePrefabLease : IDisposable
    {
        /// <summary>有效租约内借读的 Prefab 资产；不可把资产当作可归还的场景实例。</summary>
        public abstract GameObject Prefab
        {
            get;
        }
        /// <summary>当前租约是否仍允许访问资产或借出实例。</summary>
        public abstract bool IsValid
        {
            get;
        }
        /// <summary>
        /// 自定义后端若会在交付前激活实例，在首次激活前调用此方法。只记录模板自带的 View，
        /// 使 OnEnable 借入的场景子树在归还前脱离。重复借出同一实例不会覆盖原记录。
        /// </summary>
        /// <param name="instance">刚实例化或首次交给 Core 的非激活对象。</param>
        protected internal static void RecordTemplate(GameObject instance)
        {
            if (instance.TryGetComponent<View>(out var root) && root.BackendTemplateViews == null)
            {
                root.RecordTemplateMembers(instance.GetComponentsInChildren<View>(true));
            }
        }

        /// <summary>从此 Prefab 借出一个实例，可复用空闲对象。借出后本租约仍有效。</summary>
        /// <param name="parent">实例父节点；非空时以其所在场景为准。</param>
        /// <param name="scene">无父节点时使用的已加载目标场景。</param>
        /// <returns>由调用方负责 Return 或 Discard 的独立实例租约。</returns>
        public abstract CoreInstanceLease Rent(Transform parent, Scene scene);
        /// <summary>释放当前持有的 Prefab 引用，已借出的实例仍须分别归还。</summary>
        public abstract void Dispose();
    }

    /// <summary>一次独立的实例借用。正常结束用 Return 或 Dispose，实例损坏时用 Discard。</summary>
    public abstract class CoreInstanceLease : IDisposable
    {
        /// <summary>仅在本次租约有效期间借读的场景实例。</summary>
        public abstract GameObject Instance
        {
            get;
        }
        /// <summary>租约、实例对象与所属资源会话是否仍有效。</summary>
        public abstract bool IsValid
        {
            get;
        }
        /// <summary>结束本次借用，由后端决定缓存或销毁，不影响后续借出的实例。</summary>
        public abstract void Return();
        /// <summary>将本次实例视为不可复用并交给后端清理，不放回可复用缓存。</summary>
        public abstract void Discard();
        /// <summary>按正常归还路径结束本次借用；损坏实例应显式使用 Discard。</summary>
        public void Dispose() => Return();
    }

    /// <summary>记录实际加载的场景及是否观察到加载副作用。关闭模块不会自动卸载此场景。</summary>
    public readonly struct CoreSceneResult
    {
        /// <summary>本次加载返回的真实 Scene，不按名称重新查找或隐式卸载。</summary>
        public Scene Scene
        {
            get;
        }
        /// <summary>本结果是否记录了场景加载副作用；不是卸载或回滚许可。</summary>
        public bool HasSceneSideEffects
        {
            get;
        }
        /// <summary>记录实际场景和本次加载是否已影响场景状态。</summary>
        /// <param name="scene">加载后实际返回的场景。</param>
        /// <param name="hasSceneSideEffects">是否已观察到场景加载副作用。</param>
        public CoreSceneResult(Scene scene, bool hasSceneSideEffects)
        {
            Scene = scene;
            HasSceneSideEffects = hasSceneSideEffects;
        }
    }

    /// <summary>为 Core 提供配置文本、命名 Prefab 和场景加载。直接使用 Prefab 打开窗口或加载 View 无需此服务。</summary>
    /// <remarks>由应用通过 CoreResourceAccess 绑定。在 Unity 主线程使用，提供方负责解析项目标识和项目内地址。</remarks>
    public interface ICoreResourceProvider
    {
        /// <summary>读取文本值，不向 Core 交付 TextAsset 或其资产租约。</summary>
        /// <param name="projectId">正式资源项目标识。</param>
        /// <param name="address">该项目内的文本资源地址。</param>
        /// <returns>调用方须领取结果并释放的独立请求；文本值本身无资源归还责任。</returns>
        CoreResourceRequest<string> ReadTextAsync(string projectId, string address);
        /// <summary>同步取得 Prefab 租约；不能立即交付时由后端明确报错，不在此阻塞等待。</summary>
        /// <param name="projectId">正式资源项目标识。</param>
        /// <param name="address">该项目内的 Prefab 地址。</param>
        /// <returns>由调用方独立释放的 Prefab 租约。</returns>
        CorePrefabLease AcquirePrefab(string projectId, string address);
        /// <summary>异步取得 Prefab 租约。领取结果后，请分别释放请求和取得的租约。</summary>
        /// <param name="projectId">正式资源项目标识。</param>
        /// <param name="address">该项目内的 Prefab 地址。</param>
        /// <returns>单次交割 Prefab 租约的请求；未领取的结果随请求释放。</returns>
        CoreResourceRequest<CorePrefabLease> AcquirePrefabAsync(string projectId, string address);
        /// <summary>提交场景加载意图；取消等待或释放请求不承诺回滚原生场景副作用。</summary>
        /// <param name="projectId">正式资源项目标识。</param>
        /// <param name="address">该项目内的场景地址。</param>
        /// <param name="mode">Single 或 Additive 加载方式。</param>
        /// <returns>交付场景观察结果的请求；结果不包含场景卸载所有权。</returns>
        CoreResourceRequest<CoreSceneResult> LoadSceneAsync(string projectId, string address, LoadSceneMode mode);
    }

    /// <summary>一次命名请求固定来源与项目顺序，持有当前请求和已领取但尚未转交的租约。</summary>
    internal sealed class CorePrefabLookup : IDisposable
    {
        private readonly ICoreResourceProvider _provider;
        private readonly string[] _projects;
        private readonly string _name;
        private CoreResourceRequest<CorePrefabLease> _pending;

        internal CorePrefabLease Lease
        {
            get; private set;
        }

        internal CorePrefabLookup(Module owner, string name)
        {
            _provider = CoreResourceAccess.Provider;
            _projects = owner.CaptureViewProjects();
            _name = name;
        }

        internal bool Matches(CorePrefabLookup other)
        {
            if (other == null || !ReferenceEquals(_provider, other._provider) ||
                _name != other._name || _projects.Length != other._projects.Length)
            {
                return false;
            }

            for (int i = 0; i < _projects.Length; i++)
            {
                if (_projects[i] != other._projects[i])
                {
                    return false;
                }
            }
            return true;
        }

        // 仅资源缺失和加载失败允许查下一个项目。资源尚未就绪时必须保留原选择，不能改用已缓存的备用资源。
        internal void Resolve(Action validate = null)
        {
            CoreResourceAccess.RequireProvider(_provider);
            Exception failure = null;
            foreach (string project in _projects)
            {
                try
                {
                    Lease = _provider.AcquirePrefab(project, _name) ??
                        throw new InvalidOperationException("The provider returned a null Prefab lease.");
                }
                catch (Exception error) when (CoreResourceAccess.CanFallback(error))
                {
                    failure = error;
                }
                validate?.Invoke();
                if (Lease != null)
                {
                    return;
                }
            }
            throw new InvalidOperationException($"Prefab not found: {_name}.", failure);
        }

        internal IEnumerator<float> ResolveAsync(Action validate, Action<Exception> invalidated = null)
        {
            CoreResourceAccess.RequireProvider(_provider);
            Exception failure = null;
            foreach (string project in _projects)
            {
                validate();
                try
                {
                    // 先接管返回值再复核。Acquire 内关闭 owner 时仍由该请求释放消费者。
                    _pending = _provider.AcquirePrefabAsync(project, _name) ??
                        throw new InvalidOperationException("The provider returned a null Prefab request.");
                }
                catch (Exception error) when (CoreResourceAccess.CanFallback(error))
                {
                    failure = error;
                    continue;
                }

                CoreResourceStatus status;
                do
                {
                    validate();
                    status = _pending.Status;
                    validate();
                    if (status == CoreResourceStatus.Pending)
                    {
                        yield return _pending.Progress;
                    }
                } while (status == CoreResourceStatus.Pending);

                if (status == CoreResourceStatus.Succeeded)
                {
                    // 先领取再释放请求。成功交付的来源租约由查找对象持有，直到调用方接走或查找对象释放。
                    Lease = _pending.TakeResult() ?? throw new InvalidOperationException("The Prefab lease is null.");
                    ReleaseRequest(null);
                    validate();
                    yield break;
                }

                failure = _pending.Error ?? new CoreResourceException(CoreResourceError.LoadFailed,
                    $"Prefab load failed: {project}/{_name}.");
                if (status == CoreResourceStatus.Invalidated)
                {
                    invalidated?.Invoke(failure);
                }
                ReleaseRequest(failure);
                if (status != CoreResourceStatus.Failed || !CoreResourceAccess.CanFallback(failure))
                {
                    throw failure;
                }
            }
            validate();
            throw new InvalidOperationException($"Prefab not found: {_name}.", failure);
        }

        internal CorePrefabLease TakeLease()
        {
            var lease = Lease;
            Lease = null;
            return lease;
        }

        private void ReleaseRequest(Exception primary)
        {
            var request = _pending;
            _pending = null;
            try
            {
                request?.Dispose();
            }
            catch (Exception cleanup) when (primary != null)
            {
                RequestErrors.AttachCleanupError(primary, cleanup);
                throw primary;
            }
        }

        public void Dispose()
        {
            var lease = TakeLease();
            try
            {
                ReleaseRequest(null);
            }
            finally
            {
                lease?.Dispose();
            }
        }
    }

    /// <summary>显式主线程绑定槽，无默认后端、隐式回退或加载表。</summary>
    public static class CoreResourceAccess
    {
        private static ICoreResourceProvider _provider;
        /// <summary>当前执行会话可用的显式绑定；非 Play/Player 执行期或尚未绑定时为 null。</summary>
        public static ICoreResourceProvider Provider => SingletonSessionState.CanRunExecution ? _provider : null;

        /// <summary>确认调用方捕获的后端存在；不重新查询绑定，避免在途消费静默换后端。</summary>
        internal static ICoreResourceProvider RequireProvider(ICoreResourceProvider value) => value ??
            throw new CoreResourceException(CoreResourceError.Unavailable, "Named Core resources require an explicitly bound resource provider.");

        /// <summary>仅允许 Missing/LoadFailed 继续尝试下一资源项目，不把缺后端或非法输入当作可回退错误。</summary>
        internal static bool CanFallback(Exception error) => error is CoreResourceException resource &&
            (resource.Kind == CoreResourceError.Missing || resource.Kind == CoreResourceError.LoadFailed);

        /// <summary>登记静态绑定的会话重置与退出清理；这些订阅与该静态类型同寿命。</summary>
        static CoreResourceAccess()
        {
            SingletonSessionState.RegisterSessionReset(Reset);
            Application.quitting += Reset;
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
#endif
        }

        /// <summary>在有效执行会话中替换显式后端，不释放旧后端或接管其在途请求。</summary>
        /// <param name="value">由装配方负责生命周期的非 null 后端。</param>
        /// <exception cref="InvalidOperationException">当前不在有效 Play/Player 执行会话。</exception>
        /// <exception cref="ArgumentNullException">value 为 null。</exception>
        public static void Bind(ICoreResourceProvider value)
        {
            if (!SingletonSessionState.CanRunExecution)
            {
                throw new InvalidOperationException("Core resource binding requires an active Play/Player session.");
            }

            _provider = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>仅当指定后端仍是当前绑定时解绑，避免旧服务退出时移除后来的绑定。</summary>
        /// <param name="value">尝试解除绑定的后端实例，按引用身份匹配。</param>
        /// <returns>当前绑定恰为该实例且已清空时为 true；null 或非当前后端返回 false。</returns>
        /// <remarks>只清空绑定槽，不释放后端、请求、资产租约或场景。</remarks>
        public static bool Unbind(ICoreResourceProvider value)
        {
            if (value == null || !ReferenceEquals(_provider, value))
            {
                return false;
            }

            _provider = null;
            return true;
        }

        /// <summary>清空当前会话的绑定引用；后端资源收尾仍由后端所有者执行。</summary>
        private static void Reset() => _provider = null;
#if UNITY_EDITOR
        /// <summary>在编辑与运行边界丢弃旧绑定，避免禁用 Domain Reload 时跨会话沿用。</summary>
        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.ExitingEditMode ||
                state == PlayModeStateChange.EnteredEditMode)
            {
                Reset();
            }
        }
#endif
    }
}

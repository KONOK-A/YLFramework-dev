using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Resource;

namespace YLFramework.DataAssets
{
    /// <summary>在主线程按登记名称或哈希借读共享配置根，不扫描资产或自动加载。</summary>
    /// <remarks>
    /// <para>外部持有的根用 AddConfig 登记，已由 YL 持有的根可用 Load 增持，冷资源用 LoadAsync。各调用方独立释放自己的句柄。</para>
    /// <para>登记期间保持资产对象名不变。RemoveConfig 会撤销匹配根的所有登记，Clear 还会结束在途加载及单例配置。</para>
    /// </remarks>
    public static class ScriptableObjectManager
    {
        private static readonly DataAssetRegistry<ScriptableObjectConfigs> _registry = new DataAssetRegistry<ScriptableObjectConfigs>(
            root =>
            {
                if (root)
                {
                    root.ClearCache();
                }
            });
        private static readonly HashSet<ScriptableObjectRegistration> _registrations = new HashSet<ScriptableObjectRegistration>();

        /// <summary>清除失效登记后的有效登记数，同一根的多份登记分别计数。</summary>
        public static int RegistrationCount
        {
            get
            {
                PruneInvalid();
                return _registrations.Count;
            }
        }

        /// <summary>登记外部持有的配置根，同一根可独立登记多次。</summary>
        /// <param name="config">由外部提供方负责保活的共享配置根。</param>
        /// <returns>本次登记句柄，停止借读后释放，不转移资产所有权。</returns>
        /// <exception cref="ArgumentNullException">根为空或已销毁。</exception>
        /// <exception cref="ArgumentException">根的资产对象名为空。</exception>
        /// <exception cref="InvalidOperationException">ID 重复、登记名称或哈希冲突、原根尚未注销就改名，或本域正在清理。</exception>
        public static ScriptableObjectRegistration AddConfig(ScriptableObjectConfigs config) => Register(config, null, null);

        /// <summary>先校验根内 ID 和名称身份，再建立独立登记及可选的资源释放责任。</summary>
        private static ScriptableObjectRegistration Register(ScriptableObjectConfigs config, Func<bool> valid, Action release)
        {
            if (!config)
            {
                throw new ArgumentNullException(nameof(config));
            }

            PruneInvalid();
            config.TryGetIdRange(out _, out _);
            var key = config.name;
            var entry = _registry.Register(key, StringToHash(key), config);
            var owner = new ScriptableObjectRegistration(config, key, entry, valid, release);
            try
            {
                DataAssetLifetime.Track(owner);
                _registrations.Add(owner);
            }
            catch
            {
                entry.Dispose();
                throw;
            }
            return owner;
        }

        /// <summary>只同步增持资源系统中已就绪的配置根并登记，不发起加载或阻塞等待。</summary>
        /// <param name="resource">持有该根有效单项租约的资源系统。</param>
        /// <param name="address">配置根主资产的精确地址。</param>
        /// <returns>负责本次登记和独立租约的句柄，停止借读后释放。登记失败会归还本次租约。</returns>
        /// <exception cref="ArgumentNullException">资源系统为 null。</exception>
        /// <exception cref="ArgumentException">根名为空。</exception>
        /// <exception cref="ResourceException">地址未初始化、资源系统不可用或尚未持有该根。未命中时错误种类为 InProgress。</exception>
        /// <exception cref="OperationCanceledException">同步取得租约期间 DataAssets 会话被清理。</exception>
        /// <exception cref="InvalidOperationException">不在主线程、本域正在清理或登记校验失败。</exception>
        public static ScriptableObjectRegistration Load(ResourceSystem resource, ResourceAddress address)
        {
            if (resource == null)
            {
                throw new ArgumentNullException(nameof(resource));
            }

            var generation = DataAssetLifetime.Generation;
            if (!resource.TryAcquireLoaded<ScriptableObjectConfigs>(address, out var lease))
            {
                throw new ResourceException(ResourceError.InProgress,
                    "The DataAssets root is not loaded. Use LoadAsync: " + address.ToKey());
            }
            try
            {
                if (generation != DataAssetLifetime.Generation)
                {
                    throw new OperationCanceledException("DataAssets closed during the synchronous load.");
                }

                return Register(lease.Asset, () => lease.IsValid, lease.Dispose);
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        /// <summary>异步取得配置根并登记，加载或登记失败时通过句柄报告。</summary>
        /// <param name="resource">提供独立资产租约的资源系统。</param>
        /// <param name="address">配置根主资产的精确地址。</param>
        /// <returns>由调用方持有至借读结束的句柄，失败或中断等待也应释放。</returns>
        /// <remarks>登记失败时归还本次租约，将状态置为 Failed 并保留异常。其他持有者的登记不受影响。</remarks>
        /// <exception cref="ArgumentNullException">资源系统为 null。</exception>
        /// <exception cref="ResourceException">地址未初始化。</exception>
        /// <exception cref="InvalidOperationException">不在主线程或本域正在清理。</exception>
        public static ScriptableObjectAsset<ScriptableObjectConfigs> LoadAsync(ResourceSystem resource, ResourceAddress address)
        {
            ScriptableObjectRegistration registration = null;
            var owner = new ScriptableObjectAsset<ScriptableObjectConfigs>();
            // 两个入口都能结束这次借用。登记被批量移除时关闭加载句柄，句柄主动释放时也撤销关联登记。
            owner.Start(resource, address,
                root => registration = Register(root, () => owner.IsValid, owner.Dispose),
                () => registration?.Dispose());
            return owner;
        }

        /// <summary>清理失效登记后按登记时的资产对象名查询。</summary>
        /// <param name="name">按 Ordinal 比较的对象名，不使用 displayName。</param>
        /// <returns>借读的配置根，名称为空或未找到有效匹配时为 null。</returns>
        public static ScriptableObjectConfigs GetConfig(string name)
        {
            PruneInvalid();
            var root = _registry.Get(name);
            return root ? root : null;
        }

        /// <summary>清理失效登记后按名称哈希查询。</summary>
        /// <param name="nameHash">由 StringToHash 计算的根名称哈希。</param>
        /// <returns>借读的配置根，未找到有效匹配时为 null。</returns>
        public static ScriptableObjectConfigs GetConfig(int nameHash)
        {
            PruneInvalid();
            var root = _registry.Get(nameHash);
            return root ? root : null;
        }

        /// <summary>计算管理器登记名称使用的哈希。</summary>
        /// <param name="value">根的资产对象名。</param>
        /// <returns>Animator.StringToHash 的结果，登记时会另外检查名称冲突。</returns>
        /// <exception cref="ArgumentException">名称为 null 或空串。</exception>
        public static int StringToHash(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                throw new ArgumentException("A root name is required.", nameof(value));
            }

            return Animator.StringToHash(value);
        }

        /// <summary>按引用撤销同一根的全部登记，归还关联租约，不直接销毁根。</summary>
        /// <param name="config">已登记的根引用，即使登记后改名仍可匹配。</param>
        public static void RemoveConfig(ScriptableObjectConfigs config)
        {
            foreach (var owner in new List<ScriptableObjectRegistration>(_registrations))
            {
                if (ReferenceEquals(owner.Root, config))
                {
                    owner.Dispose();
                }
            }
        }

        /// <summary>按登记时的名称撤销匹配根的全部登记及关联租约。</summary>
        /// <param name="name">区分大小写的登记名称，未找到时不处理。</param>
        public static void RemoveConfig(string name)
        {
            foreach (var owner in new List<ScriptableObjectRegistration>(_registrations))
            {
                if (StringComparer.Ordinal.Equals(owner.Name, name))
                {
                    owner.Dispose();
                }
            }
        }

        /// <summary>清理失效登记后撤销匹配根的全部登记及关联租约。</summary>
        /// <param name="nameHash">登记名称的哈希，未找到有效根时不处理。</param>
        public static void RemoveConfig(int nameHash)
        {
            PruneInvalid();
            var root = _registry.Get(nameHash);
            if (root)
            {
                RemoveConfig(root);
            }
        }

        /// <summary>先收集再释放失效登记，避免释放回调修改正在遍历的集合。</summary>
        private static void PruneInvalid()
        {
            List<ScriptableObjectRegistration> invalid = null;
            foreach (var owner in _registrations)
            {
                if (!owner.IsValid)
                {
                    (invalid ??= new List<ScriptableObjectRegistration>()).Add(owner);
                }
            }

            if (invalid != null)
            {
                foreach (var owner in invalid)
                {
                    owner.Dispose();
                }
            }
        }

        /// <summary>结束 DataAssets 的全部登记和加载，包括单例配置。共享资源服务仍由应用管理。</summary>
        /// <remarks>只在整个 DataAssets 域停止借读后调用。正在清理时的嵌套调用直接返回。</remarks>
        /// <exception cref="AggregateException">一项或多项清理失败，在尝试释放所有已跟踪句柄后汇总抛出。</exception>
        public static void Clear() => DataAssetLifetime.Clear();

        /// <summary>从管理器的登记集合移除已结束责任的句柄，不重复执行释放。</summary>
        internal static void Forget(ScriptableObjectRegistration owner) => _registrations.Remove(owner);
    }

    /// <summary>配置根的一份独立登记；只释放自身登记及绑定租约，配置对象本身供借读。</summary>
    public sealed class ScriptableObjectRegistration : IDisposable
    {
        private IDisposable _entry;
        private Func<bool> _valid;
        private Action _release;
        /// <summary>本登记引用的配置根，释放时清空。</summary>
        internal ScriptableObjectConfigs Root
        {
            get; private set;
        }
        /// <summary>登记时固定的根名称，不随资产对象改名自动变化。</summary>
        internal string Name
        {
            get;
        }
        /// <summary>是否已开始释放本次登记。资源释放回调运行前即为 true。</summary>
        public bool IsDisposed => _entry == null;
        /// <summary>登记未结束、根仍存活且可选租约校验通过时为真。</summary>
        public bool IsValid => !IsDisposed && Root && (_valid == null || _valid());
        /// <summary>借读本登记的共享根，停止使用后再释放登记。</summary>
        /// <exception cref="InvalidOperationException">登记已释放、根已销毁或绑定租约已失效。</exception>
        public ScriptableObjectConfigs Config => IsValid ? Root : throw new InvalidOperationException("The DataAssets registration is no longer valid.");

        /// <summary>绑定根身份、底层登记和可选租约校验及释放回调。</summary>
        internal ScriptableObjectRegistration(ScriptableObjectConfigs root, string name, IDisposable entry, Func<bool> valid, Action release)
        {
            Root = root;
            Name = name;
            this._entry = entry;
            this._valid = valid;
            this._release = release;
        }

        /// <summary>先让此登记失效，再撤销配置注册并调用资源释放回调。重复调用无影响。</summary>
        public void Dispose()
        {
            if (_entry == null)
            {
                return;
            }

            var owned = _entry;
            var onRelease = _release;
            // 先让本登记失效并退出跟踪，再释放租约。关联的加载句柄可能同步回调此处。
            _entry = null;
            _valid = null;
            _release = null;
            ScriptableObjectManager.Forget(this);
            DataAssetLifetime.Untrack(this);
            Root = null;
            try
            {
                owned.Dispose();
            }
            finally
            {
                onRelease?.Invoke();
            }
        }
    }
}

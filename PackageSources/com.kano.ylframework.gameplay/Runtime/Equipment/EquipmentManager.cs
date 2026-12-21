using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using UnityEngine;
using YLFramework.Pooling;
using YLFramework.Singletons;
using YLFramework.Foundation;
using YLFramework.Resource;

namespace YLFramework.Equipment
{
    /// <summary>主线程装备入口。创建结果由本域回收，直接 Equip 的外部对象只借用。</summary>
    /// <remarks>
    /// 配表登记期间保持资产和定义不变。首次通过加载入口登记时持有独立根租约，重复加载不改变登记责任。
    /// Asset 装备需要当前资源会话，Script 装备使用普通对象池。自有实例归还后可能以同一引用再次交付，
    /// 请在归还时停止使用旧引用。宿主退出调用 <see cref="CloseHost"/>，配表由首次登记者移除。
    /// <para>生命周期回调同步执行。嵌套操作请求的归还在最外层操作结束时处理。
    /// 业务异常会向调用方传播，清理不会自动还原背包或属性变化。</para>
    /// </remarks>
    public static class EquipmentManager
    {
        /// <summary>以引用身份区分宿主或装备，避免业务实现的值相等改变归属判定。</summary>
        private sealed class Identity<T> : IEqualityComparer<T> where T : class
        {
            internal static readonly Identity<T> Instance = new();

            /// <summary>判断两个参数是否为同一对象引用。</summary>
            public bool Equals(T a, T b) => ReferenceEquals(a, b);

            /// <summary>取得不受业务重写影响的引用哈希。</summary>
            public int GetHashCode(T value) => RuntimeHelpers.GetHashCode(value);
        }

        /// <summary>记录一次配表登记及管理器持有的可选资源租约。</summary>
        private sealed class Config
        {
            internal EquipmentsConfig Root;
            internal string Name;
            internal AssetLease<EquipmentsConfig> Lease;
            internal bool IsClosing;
        }

        private sealed class Definition
        {
            internal Config Owner;
            internal EquipmentConfigData Data;
            internal Type RuntimeType;
            internal int Slot;
            internal string ClassName;
            internal string ProjectName;
            internal string AssetName;
        }

        /// <summary>关联装备实例、定义来源、挂接状态与归还责任，不把这些运行状态写入共享定义。</summary>
        private sealed class Record
        {
            internal IEquipment Value;
            internal Config Config;
            internal EquipmentConfigData Definition;
            internal EquipmentsConfig DefinitionRoot;
            internal ObjectPool<IEquipment> Pool;
            internal InstanceLease Lease;
            internal IEquippable Host;
            internal IEquippable PendingHost;
            internal List<IEquipment> List;
            internal bool IsOwned;
            internal bool IsLoaded;
            internal bool IsAttached;
            internal bool IsNotified;
            internal bool IsEquipping;
            internal bool IsUnequipping;
            internal bool IsEquipCancelled;
            internal bool IsReleaseRequested;
            internal bool IsReturning;
            internal bool ShouldDiscard;
            internal long Revision;
        }

        private static readonly Dictionary<int, Definition> _definitions = new();
        private static readonly Dictionary<string, Config> _configs = new(StringComparer.Ordinal);
        private static readonly Dictionary<IEquipment, Record> _records = new(Identity<IEquipment>.Instance);
        private static readonly Dictionary<Type, ObjectPool<IEquipment>> _pools = new();
        private static readonly HashSet<IEquippable> _closingHosts = new(Identity<IEquippable>.Instance);
        private static readonly ConditionalWeakTable<IEquipment, object> _returnedEquipment = new();
        private static readonly object _returnedMarker = new();
        private static readonly Queue<Record> _pendingReturns = new();
        private static readonly List<Config> _retiredConfigs = new();
        private static readonly AssetLoadGroup<EquipmentsConfig> _configLoads = new(TryRegisterConfig,
            "Equipment config loading was cancelled by manager closure.");
        private static readonly Dictionary<ResourceRequest<AssetLease<GameObject>>, (Config Config, IEquippable Host)> _creating = new();
        private static int _depth;
        private static bool _isFlushing;
        private static bool _isStopping;
        private static bool _isQuitting;
        private static bool _aggregateReturns;

        /// <summary>接入执行会话重置与应用退出，分别维护退出门禁后清理装备。</summary>
        static EquipmentManager()
        {
            SingletonSessionState.RegisterSessionReset(() =>
            {
                _isQuitting = false;
                Shutdown();
            });
            Application.quitting += () =>
            {
                _isQuitting = true;
                Shutdown();
            };
        }

        /// <summary>同时检查普通引用与 Unity 原生对象的存活状态。</summary>
        private static bool IsAlive(object value) => value != null && (!(value is UnityEngine.Object obj) || obj);

        /// <summary>拒绝关闭流程中或运行退出后的新登记、创建与装备请求。</summary>
        private static void Admit()
        {
            if (_isStopping || _isQuitting && Application.isPlaying)
            {
                throw new InvalidOperationException("Equipment system is closing.");
            }
        }

        /// <summary>执行单项清理并收集异常，使后续独立清理仍可继续。</summary>
        private static void Attempt(List<Exception> errors, Action action)
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
        }

        /// <summary>按调用要求汇总错误，单个非聚合错误保留原始异常堆栈。</summary>
        private static void ThrowErrors(List<Exception> errors, bool aggregate = false)
        {
            if (errors.Count == 0)
            {
                return;
            }

            if (aggregate || errors.Count > 1)
            {
                throw new AggregateException(errors);
            }

            ExceptionDispatchInfo.Capture(errors[0]).Throw();
        }

        /// <summary>追踪嵌套操作深度，在最外层退出时执行延迟归还并合并操作与清理错误。</summary>
        private static T Run<T>(Func<T> operation)
        {
            _depth++;
            var errors = new List<Exception>();
            T result = default;
            try
            {
                result = operation();
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
            finally
            {
                if (--_depth == 0 && !_isFlushing)
                {
                    Attempt(errors, Flush);
                }
            }

            ThrowErrors(errors);
            return result;
        }

        /// <summary>使无返回值操作沿用统一的嵌套与归还边界。</summary>
        private static void Run(Action operation) => Run(() =>
        {
            operation();
            return 0;
        });

        /// <summary>确认记录仍是该实例当前登记的生命周期记录。</summary>
        private static bool IsCurrent(Record record) =>
            _records.TryGetValue(record.Value, out var current) && ReferenceEquals(current, record);

        /// <summary>按登记来源、定义根或条目引用识别装备是否依赖指定配表。</summary>
        private static bool DependsOn(Record record, Config config) =>
            ReferenceEquals(record.Config, config) ||
            ReferenceEquals(record.DefinitionRoot, config.Root) ||
            !ReferenceEquals(record.Definition, null) && config.Root &&
            config.Root.Equipments.Any(data => ReferenceEquals(data, record.Definition));

        /// <summary>记录外部借用实例当前的定义来源；自有实例保持创建时捕获的来源。</summary>
        private static void CaptureDefinition(Record record)
        {
            if (record.IsOwned)
            {
                return;
            }

            record.Definition = record.Value.EquipmentData;
            record.DefinitionRoot = record.Definition ? record.Definition.parent : null;
        }

        /// <summary>判断记录依赖的定义是否正随配表退出，防止回调中重新挂接。</summary>
        private static bool IsDefinitionClosing(Record record) =>
            record.Config != null && record.Config.IsClosing || _retiredConfigs.Any(config => DependsOn(record, config));

        /// <summary>校验后登记共享配表；直接传入的资产由调用方保活，不转移资产所有权。</summary>
        /// <param name="config">调用方持有的装备配表，根资产名称和装备 ID 在已登记配表中须唯一。</param>
        /// <returns>首次登记返回 true，由本次登记者负责移除。重复登记返回 false。</returns>
        /// <exception cref="ArgumentNullException">配表为空或已销毁。</exception>
        /// <exception cref="ArgumentException">Asset 定义的资源项目或路径无效。</exception>
        /// <exception cref="InvalidOperationException">正在关闭、名称或 ID 重复、条目缺失、来源模式或脚本类型无效。</exception>
        /// <exception cref="OperationCanceledException">登记期间装备管理器关闭，本次登记失效。</exception>
        public static bool AddConfig(EquipmentsConfig config) => Run(() => AddConfigCore(config) != null);

        /// <summary>检查配表名称、全局 ID 与创建配置，全部通过后才发布登记。</summary>
        private static Config AddConfigCore(EquipmentsConfig root)
        {
            Admit();
            if (!root)
            {
                throw new ArgumentNullException(nameof(root));
            }

            if (_retiredConfigs.Any(config => ReferenceEquals(config.Root, root)))
            {
                throw new InvalidOperationException("Equipment config is closing.");
            }

            if (_configs.Values.Any(config => ReferenceEquals(config.Root, root)))
            {
                return null;
            }

            if (_configs.ContainsKey(root.name))
            {
                throw new InvalidOperationException($"Equipment config name already registered: {root.name}");
            }

            int generation = _configLoads.Generation;
            var registration = new Config { Root = root, Name = root.name };
            var pending = new Dictionary<int, Definition>();
            foreach (var data in root.Equipments)
            {
                if (!data)
                {
                    throw new InvalidOperationException($"Equipment '{root.name}' contains a missing row.");
                }

                if (pending.ContainsKey(data.id) || _definitions.ContainsKey(data.id))
                {
                    throw new InvalidOperationException($"Equipment '{root.name}': duplicate ID {data.id}.");
                }

                pending.Add(data.id, new Definition
                {
                    Owner = registration,
                    Data = data,
                    RuntimeType = Validate(data),
                    Slot = pending.Count,
                    ClassName = data.equipmentClassFullName,
                    ProjectName = data.projectName,
                    AssetName = data.assetName
                });
            }

            _configLoads.RequireCurrent(generation);
            _configs.Add(registration.Name, registration);
            foreach (var pair in pending)
            {
                _definitions.Add(pair.Key, pair.Value);
            }
            return registration;
        }

        /// <summary>同步登记资源系统中已就绪的装备配表，不预加载装备 Prefab。</summary>
        /// <param name="resources">应用启动并持有的资源系统。</param>
        /// <param name="address">按 EquipmentsConfig 类型持有有效单项租约的项目地址。</param>
        /// <returns>登记期间可借读的源根。首次登记的租约保留到相关实例收尾。</returns>
        /// <exception cref="ArgumentNullException">资源系统为空。</exception>
        /// <exception cref="ResourceException">地址或会话无效。未就绪报 InProgress，可改用 <see cref="LoadConfigAsync"/>。</exception>
        /// <exception cref="InvalidOperationException">不在主线程或登记未通过 <see cref="AddConfig"/> 的校验。</exception>
        /// <exception cref="ArgumentException">配表中的 Prefab 地址格式无效。</exception>
        /// <exception cref="OperationCanceledException">取得租约或登记期间装备会话已结束。</exception>
        public static EquipmentsConfig LoadConfig(ResourceSystem resources, ResourceAddress address) => Run(() =>
        {
            Admit();
            return _configLoads.Load(resources, address,
                "The Equipment config is not loaded. Use LoadConfigAsync: ");
        });

        /// <summary>加载并登记装备配表。关闭装备管理器会取消本域等待。</summary>
        /// <param name="resources">由应用保活到相关装备和配表退出后的资源系统。</param>
        /// <param name="address">目标装备配表的项目地址。</param>
        /// <returns>成功后得到已登记的源根。加载或登记失败在等待时抛出异常，请求归还未接管的租约。</returns>
        /// <exception cref="ArgumentNullException">传入的资源系统为空，等待任务时抛出。</exception>
        /// <exception cref="InvalidOperationException">调用线程无效、管理器正在关闭或配表登记被拒绝。</exception>
        /// <exception cref="ResourceException">地址、资源会话或配表加载失败。</exception>
        /// <exception cref="OperationCanceledException">等待或登记期间本域会话已结束。</exception>
        /// <exception cref="ArgumentException">配表中的 Prefab 地址格式无效。</exception>
        public static async Task<EquipmentsConfig> LoadConfigAsync(ResourceSystem resources, ResourceAddress address)
        {
            Admit();
            if (resources == null)
            {
                throw new ArgumentNullException(nameof(resources));
            }
            return await _configLoads.LoadAsync(resources, address);
        }

        private static bool TryRegisterConfig(AssetLease<EquipmentsConfig> lease) => Run(() =>
        {
            var config = AddConfigCore(lease.Asset);
            if (config == null)
            {
                return false;
            }

            config.Lease = lease;
            return true;
        });

        /// <summary>按登记时的资产名称借读装备配表。</summary>
        /// <param name="name">区分大小写的资产名称，不使用显示名。</param>
        /// <returns>已登记的有效源根。名称为 null、未命中或根已销毁时返回 null。</returns>
        public static EquipmentsConfig GetConfig(string name) =>
            name != null && _configs.TryGetValue(name, out var config) && config.Root ? config.Root : null;

        /// <summary>查询已登记的共享装备定义，不创建实例。</summary>
        /// <param name="id">要查找的装备业务 ID。</param>
        /// <returns>仍与登记槽位和创建参数相符的源定义。未找到、已失效或不再相符时返回 null。</returns>
        public static EquipmentConfigData GetEquipmentInfo(int id) => Find(id, out _);

        /// <summary>运行查询只核对登记时的槽位、ID 与创建参数，改变定义后须重新登记。</summary>
        private static EquipmentConfigData Find(int id, out Config owner)
        {
            owner = null;
            if (!_definitions.TryGetValue(id, out var entry) || !entry.Data || !entry.Owner.Root)
            {
                return null;
            }

            var data = entry.Data;
            var rows = entry.Owner.Root.Equipments;
            if (data.id != id || entry.Slot >= rows.Count || !ReferenceEquals(rows[entry.Slot], data))
            {
                return null;
            }
            if (entry.RuntimeType == null
                ? data.equipmentType != EquipmentType.Asset || data.projectName != entry.ProjectName || data.assetName != entry.AssetName
                : data.equipmentType != EquipmentType.Script || data.equipmentClassFullName != entry.ClassName)
            {
                return null;
            }

            owner = entry.Owner;
            return data;
        }

        /// <summary>按登记名称撤销配表并收尾依赖装备，名称未命中时不处理。</summary>
        /// <param name="name">登记时的资产名。根已销毁时无法按名称查到，仍持有原引用可用实例重载。</param>
        /// <exception cref="AggregateException">取消创建、卸装或归还时出现错误。</exception>
        public static void RemoveConfig(string name) => RemoveConfig(GetConfig(name));

        /// <summary>撤销配表并卸下依赖实例，自有实例归还、外部实例仅解除挂接。</summary>
        /// <param name="root">原登记根的引用。未登记时无操作。</param>
        /// <remarks>同时取消依赖该根的 Prefab 等待。先撤销登记，再卸装，最后归还所持租约。</remarks>
        /// <exception cref="AggregateException">取消创建或收尾时出现错误。已执行的通知和业务变化不会回滚。</exception>
        public static void RemoveConfig(EquipmentsConfig root) => Run(() =>
        {
            var config = _configs.Values.FirstOrDefault(candidate => ReferenceEquals(candidate.Root, root));
            if (config == null)
            {
                return;
            }

            _aggregateReturns = true;
            config.IsClosing = true;
            _configs.Remove(config.Name);
            foreach (var pair in _definitions.Where(pair => pair.Value.Owner == config).ToArray())
            {
                _definitions.Remove(pair.Key);
            }
            _retiredConfigs.Add(config);
            var errors = new List<Exception>();
            foreach (var pending in _creating.ToArray())
            {
                if (ReferenceEquals(pending.Value.Config, config))
                {
                    Attempt(errors, pending.Key.Cancel);
                }
            }
            foreach (var record in _records.Values.ToArray())
            {
                Attempt(errors, () =>
                {
                    if (IsCurrent(record) && DependsOn(record, config))
                    {
                        record.IsEquipCancelled = true;
                        UnequipCore(record, true);
                    }
                });
            }

            ThrowErrors(errors, true);
        });

        /// <summary>检查 Asset 地址格式或 Script 构造条件，不预先加载 Prefab 检查组件。</summary>
        private static Type Validate(EquipmentConfigData data)
        {
            if (data.equipmentType == EquipmentType.Asset)
            {
                _ = new ResourceAddress(data.projectName, data.assetName);
                return null;
            }

            var type = AssemblyTool.GetType(data.equipmentClassFullName);
            if (data.equipmentType != EquipmentType.Script || type == null || !type.IsClass || type.IsAbstract ||
                type.ContainsGenericParameters || !typeof(IEquipment).IsAssignableFrom(type) ||
                typeof(UnityEngine.Object).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null)
            {
                throw new InvalidOperationException($"Invalid equipment type: ID={data.id}, mode={data.equipmentType}, class={data.equipmentClassFullName}");
            }

            return type;
        }

        /// <summary>取得未挂接的自有装备并调用 OnLoaded；Asset 模式只使用已加载 Prefab，冷资源明确抛 InProgress。</summary>
        /// <param name="equipmentId">已登记的装备定义 ID；Asset 冷资源使用 CreateEquipmentAsync，Script 模式不加载资源。</param>
        /// <returns>引用共享定义的运行实例；创建、组件检查或生命周期失败时抛出异常。</returns>
        /// <remarks>使用后调用 <see cref="DestroyEquipment"/> 归还，或交由默认卸装流程归还。</remarks>
        /// <exception cref="ResourceException">资源系统无法提供 Prefab。尚未就绪时错误类型为 InProgress。</exception>
        /// <exception cref="InvalidOperationException">定义失效、管理器关闭中、资源系统未启动、Prefab 根组件数量不符，或初始化中实例失效。</exception>
        /// <exception cref="AggregateException">多个操作或清理步骤同时失败。</exception>
        public static IEquipment CreateEquipment(int equipmentId) => Run(() => CreateEquipmentCore(equipmentId));

        /// <summary>创建自有装备并调用 OnLoaded。Asset 模式先异步取得 Prefab，Script 模式直接从池取得实例。</summary>
        /// <param name="equipmentId">已登记且创建参数未改变的装备 ID。</param>
        /// <returns>成功后取得自有实例，使用结束时调用 <see cref="DestroyEquipment"/>。创建失败在等待时抛出异常。</returns>
        /// <exception cref="OperationCanceledException">等待 Prefab 时关闭本域、移除配表，或交付时原登记已被替换。</exception>
        /// <exception cref="ResourceException">Prefab 加载或实例取得失败。</exception>
        /// <exception cref="InvalidOperationException">定义失效、管理器关闭中、资源系统未启动、Prefab 根组件数量不符，或初始化中实例失效。</exception>
        /// <exception cref="AggregateException">多个操作或清理步骤同时失败。</exception>
        public static Task<IEquipment> CreateEquipmentAsync(int equipmentId) => CreateAsync(equipmentId, null, false);

        /// <summary>先校验宿主，再创建并尝试挂接。Asset 模式可等待尚未加载的 Prefab。</summary>
        /// <param name="equipper">接收装备的有效宿主，须持有已初始化的稳定列表。</param>
        /// <param name="equipmentId">已登记的装备定义 ID。</param>
        /// <returns>挂接成功后交付实例。许可拒绝或挂接未成功时归还本次实例并返回 null。创建和回调异常由等待方接收。</returns>
        /// <exception cref="ArgumentException">宿主无效或未初始化装备列表。</exception>
        /// <exception cref="OperationCanceledException">等待 Prefab 时关闭本宿主或装备域、移除配表，或交付时原登记已被替换。</exception>
        /// <exception cref="ResourceException">Prefab 加载或实例取得失败。</exception>
        /// <exception cref="InvalidOperationException">宿主或装备域正在关闭、定义无效、创建条件不符或挂接时违反生命周期约束。</exception>
        /// <exception cref="AggregateException">多个操作或清理步骤同时失败。</exception>
        public static Task<IEquipment> CreateAndEquipAsync(IEquippable equipper, int equipmentId) => CreateAsync(equipmentId, equipper, true);

        private static async Task<IEquipment> CreateAsync(int equipmentId, IEquippable host, bool equip)
        {
            Admit();
            if (equip)
            {
                if (!IsAlive(host) || host.Equipments == null)
                    throw new ArgumentException("A live equipment host with an initialized list is required.", nameof(host));
                if (_closingHosts.Contains(host))
                    throw new InvalidOperationException("Equipment host is closing.");
            }
            var data = Find(equipmentId, out var config);
            if (!data)
                throw new InvalidOperationException($"Equipment definition not found: {equipmentId}");
            if (data.equipmentType == EquipmentType.Script)
                return equip ? CreateAndEquip(host, equipmentId) : CreateEquipment(equipmentId);

            var resources = ResourceSystem.Current ??
                throw new InvalidOperationException("Initialize ResourceSystem before creating Asset equipment.");
            // 等待期间配表可能被移除。有根租约时先增持，返回后再核对原登记，避免把旧 Prefab 用在同 ID 的新定义上。
            using var configPin = config.Lease?.Retain("Equipment.PendingCreation");
            using var request = resources.AcquireAssetAsync<GameObject>(
                new ResourceAddress(data.projectName, data.assetName));
            _creating.Add(request, (config, host));
            try
            {
                using var prefab = await request;
                return Run(() =>
                {
                    if (config.IsClosing || !ReferenceEquals(Find(equipmentId, out var current), data) || !ReferenceEquals(current, config))
                        throw new OperationCanceledException("Equipment creation was cancelled by config closure.");
                    var equipment = CreateEquipmentCore(equipmentId, prefab, host);
                    return equip ? EquipCreated(host, equipment) : equipment;
                });
            }
            finally
            {
                _creating.Remove(request);
            }
        }

        /// <summary>同步提交创建及 OnLoaded；异步入口可借用已取得的 Prefab，所有实例仍由本管理器归还。</summary>
        private static IEquipment CreateEquipmentCore(int equipmentId, AssetLease<GameObject> prefab = null, IEquippable pendingHost = null)
        {
            Admit();
            var data = Find(equipmentId, out var config);
            if (!data)
            {
                throw new InvalidOperationException($"Equipment definition not found: {equipmentId}");
            }

            var type = _definitions[equipmentId].RuntimeType;
            var record = new Record
            {
                Config = config,
                PendingHost = pendingHost,
                IsOwned = true,
                Definition = data,
                DefinitionRoot = config.Root
            };
            try
            {
                if (data.equipmentType == EquipmentType.Asset)
                {
                    var resources = ResourceSystem.Current ??
                        throw new InvalidOperationException("Initialize ResourceSystem before creating Asset equipment.");
                    if (prefab != null)
                    {
                        record.Lease = resources.Rent(prefab);
                    }
                    else
                    {
                        var address = new ResourceAddress(data.projectName, data.assetName);
                        if (!resources.TryAcquireLoaded<GameObject>(address, out var loaded))
                        {
                            throw new ResourceException(ResourceError.InProgress,
                                "The Equipment prefab is not loaded. Use CreateEquipmentAsync: " + address.ToKey());
                        }
                        using (loaded)
                        {
                            record.Lease = resources.Rent(loaded);
                        }
                    }
                    var components = record.Lease.GameObject.GetComponents<MonoBehaviour>().OfType<IEquipment>().ToArray();
                    if (components.Length != 1)
                    {
                        throw new InvalidOperationException($"Equipment {equipmentId} requires exactly one IEquipment component on its Prefab root.");
                    }

                    record.Value = components[0];
                }
                else
                {
                    if (!_pools.TryGetValue(type, out var pool))
                    {
                        pool = new ObjectPool<IEquipment>(() => (IEquipment)Activator.CreateInstance(type));
                        _pools.Add(type, pool);
                    }

                    record.Pool = pool;
                    record.Value = pool.Allocate();
                }

                _returnedEquipment.Remove(record.Value);
                _records.Add(record.Value, record);
                if (config.IsClosing || _isStopping || !ReferenceEquals(Find(equipmentId, out _), data))
                {
                    throw new InvalidOperationException("Equipment creation was cancelled by domain closure.");
                }

                record.Value.Equipper = null;
                record.Value.EquipmentData = data;
                // 在进入 OnLoaded 前记为已加载，使初始化回调失败时仍能尝试 OnUnloaded 清理。
                record.IsLoaded = true;
                record.Value.OnLoaded();
                if (config.IsClosing || record.IsReleaseRequested || record.IsEquipCancelled || _isStopping ||
                    !IsAlive(record.Value) || !ReferenceEquals(Find(equipmentId, out _), data))
                {
                    throw new InvalidOperationException("Equipment creation was cancelled during OnLoaded.");
                }

                record.PendingHost = null;
                return record.Value;
            }
            catch (Exception error)
            {
                var errors = new List<Exception> { error };
                if (record.Value != null)
                {
                    record.ShouldDiscard = true;
                    Attempt(errors, () => UnequipCore(record, true));
                }
                else if (record.Lease != null)
                {
                    Attempt(errors, record.Lease.Discard);
                }

                ThrowErrors(errors);
                throw;
            }
        }

        /// <summary>在宿主许可后挂接装备；外部传入且非本管理器创建的实例只借用，不触发加载或卸载钩子。</summary>
        /// <param name="equipper">有效且持有稳定、已初始化装备列表的宿主。</param>
        /// <param name="equipment">有效且未归还的装备实例；同一引用不能同时属于两个宿主。</param>
        /// <returns>成功返回 Success，实例已挂接时为 AlreadyEquipped，宿主拒绝或挂接被取消时为 CannotEquip。</returns>
        /// <remarks>按实例引用判断重复，同 ID 的不同实例可以同时装备。若仅因宿主拒绝而失败，自有实例仍由调用方保留或归还。</remarks>
        /// <exception cref="ArgumentException">宿主或装备无效，或宿主列表未初始化。</exception>
        /// <exception cref="InvalidOperationException">正在关闭、实例已归还或处于挂接或卸装流程，或宿主在许可检查中替换了列表。</exception>
        /// <exception cref="AggregateException">多个操作或清理步骤同时失败。</exception>
        public static EquipState Equip(IEquippable equipper, IEquipment equipment) => Run(() =>
        {
            Admit();
            if (!IsAlive(equipper))
            {
                throw new ArgumentException("A live equipment host is required.", nameof(equipper));
            }

            if (!IsAlive(equipment))
            {
                throw new ArgumentException("A live equipment instance is required.", nameof(equipment));
            }

            if (_closingHosts.Contains(equipper))
            {
                throw new InvalidOperationException("Equipment host is closing.");
            }

            var list = equipper.Equipments ?? throw new ArgumentException("Initialize IEquippable.Equipments.", nameof(equipper));
            _records.TryGetValue(equipment, out var record);
            if (record != null && (record.IsEquipping || record.IsUnequipping || record.IsReleaseRequested))
            {
                throw new InvalidOperationException("Equipment is inside a lifecycle transition.");
            }

            if (record != null && record.IsAttached || equipment.Equipper != null ||
                list.Any(value => ReferenceEquals(value, equipment)))
            {
                return EquipState.AlreadyEquipped;
            }

            if (_returnedEquipment.TryGetValue(equipment, out _))
            {
                throw new InvalidOperationException("Returned equipment references cannot be equipped.");
            }

            var isExternal = record == null;
            if (isExternal)
            {
                record = new Record { Value = equipment };
            }

            CaptureDefinition(record);
            if (IsDefinitionClosing(record))
            {
                throw new InvalidOperationException("Equipment definition is closing.");
            }

            if (isExternal)
            {
                _records.Add(equipment, record);
            }

            record.IsEquipCancelled = false;
            record.IsEquipping = true;
            record.PendingHost = equipper;
            try
            {
                var canEquip = equipper.CanEquip(equipment);
                // 外部对象的许可回调可改用另一份定义。再次捕获实际依赖，防止把正在退出的配表挂到宿主上。
                if (IsAlive(equipment))
                {
                    CaptureDefinition(record);
                }

                if (!canEquip || record.IsEquipCancelled || record.IsReleaseRequested || _isStopping ||
                    !IsAlive(equipper) || !IsAlive(equipment) || IsDefinitionClosing(record))
                {
                    return EquipState.CannotEquip;
                }

                if (!ReferenceEquals(list, equipper.Equipments))
                {
                    throw new InvalidOperationException("The equipment host replaced its list during Equip.");
                }

                record.Host = equipper;
                record.List = list;
                record.IsAttached = true;
                record.Revision++;
                list.Add(equipment);
                equipment.Equipper = equipper;
                if (!record.IsAttached || record.IsEquipCancelled)
                {
                    return EquipState.CannotEquip;
                }

                // 先标记通知已开始，OnEquip 抛错或重入卸下时也能配对尝试 OnUnequip，而非假定业务效果已回滚。
                record.IsNotified = true;
                equipment.OnEquip();
                return record.IsAttached && !record.IsReleaseRequested && !record.IsEquipCancelled
                    ? EquipState.Success
                    : EquipState.CannotEquip;
            }
            catch (Exception error)
            {
                record.ShouldDiscard = true;
                var errors = new List<Exception> { error };
                Attempt(errors, () => UnequipCore(record, false));
                ThrowErrors(errors);
                throw;
            }
            finally
            {
                record.IsEquipping = false;
                record.PendingHost = null;
                ForgetBorrowed(record);
            }
        });

        /// <summary>创建自有装备并尝试挂接；非成功结果会归还该实例，返回 null。</summary>
        /// <param name="equipper">接收装备的宿主。</param>
        /// <param name="equipmentId">已登记的装备定义 ID。</param>
        /// <returns>成功挂接的实例；许可拒绝或回调取消时返回 null，异常在清理后继续抛出。</returns>
        /// <remarks>先创建再校验挂接条件。需要等待 Prefab 时用 <see cref="CreateAndEquipAsync"/>。</remarks>
        /// <exception cref="ArgumentException">宿主无效或装备列表未初始化。</exception>
        /// <exception cref="ResourceException">资源系统无法提供 Prefab。尚未就绪时错误类型为 InProgress。</exception>
        /// <exception cref="InvalidOperationException">定义或资源会话不可用、创建条件不符，或挂接时违反生命周期约束。</exception>
        /// <exception cref="AggregateException">多个操作或清理步骤同时失败。</exception>
        public static IEquipment CreateAndEquip(IEquippable equipper, int equipmentId) => Run(() =>
        {
            var equipment = CreateEquipmentCore(equipmentId, pendingHost: equipper);
            return EquipCreated(equipper, equipment);
        });

        /// <summary>挂接失败归还刚创建的自有实例；资源失败和业务异常不转换为空结果。</summary>
        private static IEquipment EquipCreated(IEquippable equipper, IEquipment equipment)
        {
            try
            {
                if (Equip(equipper, equipment) == EquipState.Success)
                {
                    return equipment;
                }
            }
            catch (Exception error)
            {
                var errors = new List<Exception> { error };
                Attempt(errors, () => DestroyEquipment(equipment));
                ThrowErrors(errors);
            }

            DestroyEquipment(equipment);
            return null;
        }

        /// <summary>卸下已登记实例，并按选项请求归还；未登记或 null 的实例不处理。</summary>
        /// <param name="equipment">要卸下的运行实例。</param>
        /// <param name="destroy">是否归还自有实例；false 保留它以便再次装备，外部借用实例始终只卸下。</param>
        /// <remarks>默认归还，即使自有实例尚未穿戴也会归还。传入 false 时由调用方负责以后重装或显式归还。</remarks>
        /// <exception cref="AggregateException">多个操作或清理步骤同时失败。</exception>
        public static void Unequip(IEquipment equipment, bool destroy = true) => Run(() =>
        {
            if (equipment != null && _records.TryGetValue(equipment, out var record))
            {
                UnequipCore(record, destroy);
            }
        });

        /// <summary>解除当前挂接、配对装备通知，并根据所有权安排延迟归还。</summary>
        private static void UnequipCore(Record record, bool destroy)
        {
            if (!IsCurrent(record))
            {
                return;
            }

            var errors = new List<Exception>();
            if (record.IsAttached)
            {
                // 先撤销内部挂接和列表引用以阻止重复卸下；OnUnequip 仍可读旧 Equipper，随后才清除该属性。
                record.IsAttached = false;
                record.List?.RemoveAll(value => ReferenceEquals(value, record.Value));
                var wasNotified = record.IsNotified;
                record.IsNotified = false;
                record.IsUnequipping = true;
                if (record.IsEquipping)
                {
                    record.IsEquipCancelled = true;
                }

                try
                {
                    if (wasNotified && IsAlive(record.Value))
                    {
                        Attempt(errors, record.Value.OnUnequip);
                    }
                }
                finally
                {
                    if (IsAlive(record.Value))
                    {
                        Attempt(errors, () => record.Value.Equipper = null);
                    }

                    record.Host = null;
                    record.List = null;
                    record.IsUnequipping = false;
                }
            }

            if (errors.Count != 0)
            {
                record.ShouldDiscard = true;
            }

            if (destroy && record.IsOwned && !record.IsReleaseRequested)
            {
                record.IsReleaseRequested = true;
                _pendingReturns.Enqueue(record);
            }

            ForgetBorrowed(record);
            ThrowErrors(errors);
        }

        /// <summary>外部借用实例不再挂接且不处于通知中时，撤销管理记录而不归还或销毁对象。</summary>
        private static void ForgetBorrowed(Record record)
        {
            if (!record.IsOwned && !record.IsAttached && !record.IsEquipping && !record.IsUnequipping && IsCurrent(record))
            {
                _records.Remove(record.Value);
            }
        }

        /// <summary>卸下并归还本管理器创建的实例；已归还引用不重复处理，有效外部对象会被拒绝。</summary>
        /// <param name="equipment">要归还的自有实例，可处于已卸下状态。传入 null 时无操作。</param>
        /// <remarks>调用后立即停止使用该引用。若同一对象已被再次分配，旧引用无法区分两次使用。</remarks>
        /// <exception cref="InvalidOperationException">传入仍然有效的外部装备。</exception>
        /// <exception cref="AggregateException">多个操作或清理步骤同时失败。</exception>
        public static void DestroyEquipment(IEquipment equipment) => Run(() =>
        {
            if (equipment == null)
            {
                return;
            }

            if (_records.TryGetValue(equipment, out var record) && record.IsOwned)
            {
                UnequipCore(record, true);
                return;
            }

            if (_returnedEquipment.TryGetValue(equipment, out _) || !IsAlive(equipment))
            {
                return;
            }

            throw new InvalidOperationException("Cannot destroy equipment owned by an external caller.");
        });

        /// <summary>按挂接版本快照卸下宿主的已登记装备，继续处理其余项后汇总异常。</summary>
        /// <param name="equipper">待处理的宿主，null 时不处理。</param>
        /// <param name="destroy">是否一并归还自有实例；外部借用实例只卸下。</param>
        /// <remarks>此操作只处理快照中的挂接，不取消在途创建。宿主退出请使用 <see cref="CloseHost"/>。</remarks>
        /// <exception cref="AggregateException">卸装或归还过程中发生错误。</exception>
        public static void UnequipAll(IEquippable equipper, bool destroy = true) => Run(() =>
        {
            if (equipper == null)
            {
                return;
            }

            _aggregateReturns = true;
            var errors = new List<Exception>();
            // 较早的卸装回调可能转交或重新装备后面的实例。即使回到原宿主，也不能拆掉新一轮挂接。
            var records = _records.Values
                .Where(record => ReferenceEquals(record.Host, equipper))
                .Select(record => (Record: record, record.Revision))
                .ToArray();
            foreach (var snapshot in records)
            {
                if (IsCurrent(snapshot.Record) && snapshot.Record.Revision == snapshot.Revision &&
                    ReferenceEquals(snapshot.Record.Host, equipper))
                {
                    Attempt(errors, () => UnequipCore(snapshot.Record, destroy));
                }
            }

            if (IsAlive(equipper))
            {
                equipper.Equipments?.RemoveAll(value => !IsAlive(value));
            }

            ThrowErrors(errors, true);
        });

        /// <summary>取消宿主正在进行的装备请求并卸下当前装备，在本轮延迟收尾结束前拒绝再次向它装备。</summary>
        /// <param name="equipper">正在退出的宿主。传入 null 或重入关闭同一宿主时无操作。</param>
        /// <remarks>仅取消此宿主等待中的 Prefab 请求。已挂接的自有实例会归还，外部实例只卸下。先前卸下并保留的自有实例需另行归还。</remarks>
        /// <exception cref="AggregateException">取消请求、卸装或归还出现错误。</exception>
        public static void CloseHost(IEquippable equipper) => Run(() =>
        {
            if (equipper == null || !_closingHosts.Add(equipper))
            {
                return;
            }

            _aggregateReturns = true;
            var errors = new List<Exception>();
            foreach (var pending in _creating.ToArray())
            {
                if (ReferenceEquals(pending.Value.Host, equipper))
                {
                    Attempt(errors, pending.Key.Cancel);
                }
            }
            foreach (var snapshot in _records.Values
                .Where(record =>
                    ReferenceEquals(record.Host, equipper) || ReferenceEquals(record.PendingHost, equipper))
                .Select(record => (Record: record, record.Revision))
                .ToArray())
            {
                var record = snapshot.Record;
                if (!IsCurrent(record) || record.Revision != snapshot.Revision ||
                    !(ReferenceEquals(record.Host, equipper) || ReferenceEquals(record.PendingHost, equipper)))
                {
                    continue;
                }

                record.IsEquipCancelled = true;
                if (record.IsAttached || record.IsUnequipping)
                {
                    Attempt(errors, () => UnequipCore(record, true));
                }
            }

            if (IsAlive(equipper))
            {
                equipper.Equipments?.RemoveAll(value => !IsAlive(value));
            }

            ThrowErrors(errors, true);
        });

        /// <summary>撤销全部配表并收尾装备、对象池及所持租约；逐项清理后汇总错误，不回滚业务副作用。</summary>
        /// <remarks>取消本域内等待中的配表和 Prefab 请求。外部实例只卸下，已卸下并保留的自有实例也会归还。</remarks>
        /// <exception cref="AggregateException">取消、卸装、清理对象池或归还租约时发生错误。</exception>
        public static void Shutdown() => Run(() =>
        {
            if (_isStopping)
            {
                return;
            }

            _isStopping = true;
            _aggregateReturns = true;
            foreach (var config in _configs.Values)
            {
                config.IsClosing = true;
                _retiredConfigs.Add(config);
            }

            _definitions.Clear();
            _configs.Clear();
            var errors = new List<Exception>();
            _configLoads.CancelAll(errors);
            foreach (var request in _creating.Keys.ToArray())
            {
                Attempt(errors, request.Cancel);
            }
            foreach (var record in _records.Values.ToArray())
            {
                record.IsEquipCancelled = true;
                Attempt(errors, () => UnequipCore(record, true));
            }

            foreach (var pool in _pools.Values)
            {
                Attempt(errors, pool.Dispose);
            }

            _pools.Clear();
            ThrowErrors(errors, true);
        });

        /// <summary>所有外层回调退出后才真正归还，防止旧回调继续访问已被下一次创建复用的实例。</summary>
        private static void Flush()
        {
            _isFlushing = true;
            _depth++;
            var errors = new List<Exception>();
            var aggregate = false;
            try
            {
                // 卸载回调仍可读取共享定义，也可能追加其他归还请求。先清空实例队列，每释放一个根后再看是否又有实例等待处理。
                while (_pendingReturns.Count != 0 || _retiredConfigs.Count != 0)
                {
                    while (_pendingReturns.Count != 0)
                    {
                        var record = _pendingReturns.Dequeue();
                        if (record.IsReturning)
                        {
                            continue;
                        }

                        record.IsReturning = true;
                        var cleanup = new List<Exception>();
                        if (record.IsLoaded && IsAlive(record.Value))
                        {
                            Attempt(cleanup, record.Value.OnUnloaded);
                        }

                        if (IsAlive(record.Value))
                        {
                            Attempt(cleanup, () => record.Value.Equipper = null);
                            Attempt(cleanup, () => record.Value.EquipmentData = null);
                        }

                        _records.Remove(record.Value);
                        _returnedEquipment.Remove(record.Value);
                        _returnedEquipment.Add(record.Value, _returnedMarker);
                        // 清理抛错的对象可能还带着上次穿戴的业务状态，丢弃它，避免下一次创建时被复用。
                        var shouldDiscard = record.ShouldDiscard || cleanup.Count != 0;
                        if (record.Lease != null)
                        {
                            Attempt(cleanup, () =>
                            {
                                if (shouldDiscard)
                                {
                                    record.Lease.Discard();
                                }
                                else
                                {
                                    record.Lease.Return();
                                }
                            });
                        }

                        if (record.Pool != null)
                        {
                            Attempt(cleanup, () =>
                            {
                                if (shouldDiscard)
                                {
                                    record.Pool.Discard(record.Value);
                                }
                                else
                                {
                                    record.Pool.Recycle(record.Value);
                                }
                            });
                        }

                        errors.AddRange(cleanup);
                    }

                    if (_retiredConfigs.Count != 0)
                    {
                        var config = _retiredConfigs[0];
                        try
                        {
                            if (config.Lease != null)
                            {
                                Attempt(errors, config.Lease.Dispose);
                            }
                        }
                        finally
                        {
                            config.Lease = null;
                            _retiredConfigs.Remove(config);
                        }
                    }
                }
            }
            finally
            {
                aggregate = _aggregateReturns;
                _aggregateReturns = false;
                _depth--;
                _isFlushing = false;
                _isStopping = false;
                _closingHosts.Clear();
            }

            ThrowErrors(errors, aggregate);
        }
    }
}

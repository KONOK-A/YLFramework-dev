using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using YLFramework.Pooling;
using YLFramework.Singletons;
using YLFramework.Events;
using YLFramework.Foundation;
using YLFramework.Resource;
using YLFramework.Update;

namespace YLFramework.Skill
{
    /// <summary>在 Unity 主线程登记技能配表，为各宿主装备、更新和回收技能。</summary>
    /// <remarks>
    /// 每次装备分配池化实例和独立配置副本。宿主退出时调用 <see cref="CloseHost"/>。
    /// 配表由首次登记者负责移除。加载入口首次登记时持有独立资源租约，重复加载不改变原来的保活和移除责任。
    /// 批量操作逐项生效，中途异常不会回滚已成功项。
    /// <para>组件宿主所在的 GameObject 在层级中未激活时跳过更新。只禁用组件本身不会暂停技能。</para>
    /// </remarks>
    public static class SkillManager
    {
        private const int UpdatePhase = 0;
        private const int FixedUpdatePhase = 1;
        private const int LateUpdatePhase = 2;

        // 每次登记创建独立身份，即使回调撤销后登记了相同根和 ID，也不能继续交付旧实例。
        private sealed class Definition
        {
            internal SkillsConfig Root;
            internal SkillConfigData Data;
            internal Type RuntimeType;
            internal int Slot;
            internal string ClassName;
        }

        private static readonly Dictionary<int, Definition> _definitions = new();
        private static readonly Dictionary<string, SkillsConfig> _configs = new(StringComparer.Ordinal);
        private static readonly Dictionary<SkillsConfig, AssetLease<SkillsConfig>> _leases = new();
        private static readonly AssetLoadGroup<SkillsConfig> _configLoads = new(TryRegisterConfig,
            "Skill config loading was cancelled by manager closure.");
        private static readonly List<IEquippableSkill> _hosts = new();
        private static readonly HashSet<IEquippableSkill> _closing = new();
        private static readonly HashSet<SkillsConfig> _removingConfigs = new();
        private static readonly Dictionary<IEquippableSkill, int> _addingDepth = new();
        private static readonly HashSet<IEquippableSkill> _cancelledAdds = new();
        private static readonly Dictionary<Type, ObjectPool<SkillBase>> _pools = new();
        private static readonly List<(SkillBase skill, ObjectPool<SkillBase> pool)> _pending = new();
        private static IUnregister _update;
        private static IUnregister _fixed;
        private static IUnregister _late;
        // 管理器的遍历和增删流程嵌套时延后归还，防止同一派发快照中的旧实例过早复用。
        private static int _depth;
        private static bool _isStopping;
        /// <summary>已登记的技能源配表数量。</summary>
        public static int ConfigCount => _configs.Count;
        /// <summary>当前纳入更新派发的宿主数量，不包含尚未装备技能的宿主。</summary>
        public static int HostCount => _hosts.Count;

        /// <summary>登记执行会话重置和应用退出时的统一清理入口。</summary>
        static SkillManager()
        {
            SingletonSessionState.RegisterSessionReset(Shutdown);
            Application.quitting += Shutdown;
        }

        /// <summary>校验技能 ID 和运行类型后登记源配表；同一资产重复登记无操作，不同同名资产会抛错。</summary>
        /// <param name="config">由调用方保活的配表根。登记期间保持条目、ID、顺序和运行脚本不变。</param>
        /// <remarks>本入口不创建技能实例，也不接管调用方的资源租约。</remarks>
        /// <returns>首次登记返回 true，由本次登记者负责移除。重复登记返回 false。</returns>
        /// <exception cref="ArgumentNullException">配表为空或已销毁。</exception>
        /// <exception cref="InvalidOperationException">正在关闭、根名冲突、条目为空、技能 ID 在已登记根或本根中重复，或运行类型无效。</exception>
        /// <exception cref="OperationCanceledException">登记期间技能管理器关闭，本次登记失效。</exception>
        public static bool AddConfig(SkillsConfig config)
        {
            if (!config)
            {
                throw new ArgumentNullException(nameof(config));
            }

            if (_isStopping || _removingConfigs.Contains(config))
            {
                throw new InvalidOperationException("技能配表正在关闭。");
            }

            if (_configs.ContainsValue(config))
            {
                return false;
            }
            if (_configs.ContainsKey(config.name))
            {
                throw new InvalidOperationException($"技能配表名称重复: {config.name}");
            }
            int generation = _configLoads.Generation;
            var pending = new Dictionary<int, Definition>();
            foreach (var data in config.skills)
            {
                if (!data)
                {
                    throw new InvalidOperationException($"技能配表 {config.name} 存在空条目。");
                }

                if (pending.ContainsKey(data.id) || _definitions.ContainsKey(data.id))
                {
                    throw new InvalidOperationException($"技能ID重复: {data.id}, 配表: {config.name}");
                }

                pending.Add(data.id, new Definition
                {
                    Root = config,
                    Data = data,
                    RuntimeType = ResolveType(data.skillClassFullName, data.id, config.name),
                    Slot = pending.Count,
                    ClassName = data.skillClassFullName
                });
            }
            _configLoads.RequireCurrent(generation);
            _configs.Add(config.name, config);
            foreach (var pair in pending)
            {
                _definitions.Add(pair.Key, pair.Value);
            }
            return true;
        }

        /// <summary>同步登记已就绪的技能配表，不启动加载。</summary>
        /// <param name="resources">由应用启动并持有的资源系统。</param>
        /// <param name="address">按 <see cref="SkillsConfig"/> 类型持有有效单项租约的精确地址。</param>
        /// <returns>已登记的源根，供登记期间借读。</returns>
        /// <exception cref="ArgumentNullException">资源系统为空。</exception>
        /// <exception cref="ResourceException">地址或会话无效。未就绪报 InProgress，可改用 <see cref="LoadConfigAsync"/>。</exception>
        /// <exception cref="InvalidOperationException">不在主线程或登记未通过 <see cref="AddConfig"/> 的校验。</exception>
        /// <exception cref="OperationCanceledException">取得租约或登记期间技能会话已结束。</exception>
        public static SkillsConfig LoadConfig(ResourceSystem resources, ResourceAddress address)
        {
            return _configLoads.Load(resources, address,
                "The Skill config is not loaded. Use LoadConfigAsync: ");
        }

        /// <summary>加载技能配表并尝试登记。<see cref="Shutdown"/> 取消本域等待，不停止共享资源系统。</summary>
        /// <param name="resources">由应用保活到配表移除之后的资源系统。</param>
        /// <param name="address">技能配表根的精确项目地址。</param>
        /// <returns>等待成功后得到已登记的源根。加载或登记失败时由等待方接收异常，未接管的租约由本次请求归还。</returns>
        /// <exception cref="ArgumentNullException">传入的资源系统为空，等待任务时抛出。</exception>
        /// <exception cref="InvalidOperationException">调用线程无效、管理器正在关闭或配表登记被拒绝。</exception>
        /// <exception cref="ResourceException">地址、资源会话或配表加载失败。</exception>
        /// <exception cref="OperationCanceledException">等待或登记期间技能会话已结束。</exception>
        public static async Task<SkillsConfig> LoadConfigAsync(ResourceSystem resources, ResourceAddress address)
        {
            if (resources == null)
            {
                throw new ArgumentNullException(nameof(resources));
            }
            if (_isStopping)
            {
                throw new InvalidOperationException("技能配表正在关闭。");
            }
            return await _configLoads.LoadAsync(resources, address);
        }

        private static bool TryRegisterConfig(AssetLease<SkillsConfig> lease)
        {
            if (!AddConfig(lease.Asset))
            {
                return false;
            }
            _leases.Add(lease.Asset, lease);
            return true;
        }

        /// <summary>按登记时的资产名称借读技能配表。</summary>
        /// <param name="name">区分大小写的根资产名称，不使用显示名。</param>
        /// <returns>已登记的源根。名称为 null 或未找到时返回 null。</returns>
        public static SkillsConfig GetConfig(string name) => name != null && _configs.TryGetValue(name, out var config) ? config : null;
        /// <summary>先取消配表登记，再移除各宿主中归属该配表的技能，并释放管理器持有的资源租约。</summary>
        /// <param name="config">首次登记的配表实例。为空、已移除或正移除时无操作。</param>
        /// <remarks>逐宿主收集移除异常后继续清理，最后汇总抛出；不会恢复已移除的技能。</remarks>
        /// <exception cref="AggregateException">移除技能或归还租约时发生错误。</exception>
        public static void RemoveConfig(SkillsConfig config)
        {
            if (!config)
            {
                return;
            }

            string key = null;
            foreach (var pair in _configs)
            {
                if (ReferenceEquals(pair.Value, config))
                {
                    key = pair.Key;
                    break;
                }
            }

            if (key == null && !_leases.ContainsKey(config))
            {
                return;
            }
            if (!_removingConfigs.Add(config))
            {
                return;
            }

            if (key != null)
            {
                _configs.Remove(key);
            }

            // 回调中可以重新登记其他根，先撤销本根全部 ID，再执行宿主清理。
            foreach (var pair in new List<KeyValuePair<int, Definition>>(_definitions))
            {
                if (ReferenceEquals(pair.Value.Root, config))
                {
                    _definitions.Remove(pair.Key);
                }
            }

            var errors = new List<Exception>();
            _depth++;
            try
            {
                foreach (var host in _hosts.ToArray())
                {
                    try
                    {
                        ForEachOwnedSkill(host, (id, skill) =>
                        {
                            if (skill.SkillData && skill.SkillData.parent == config)
                            {
                                RemoveSkills(host, id);
                            }
                        });
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
            }
            finally
            {
                try
                {
                    if (--_depth == 0)
                    {
                        FlushReturns();
                    }
                }
                finally
                {
                    if (_leases.TryGetValue(config, out var lease))
                    {
                        _leases.Remove(config);
                        try
                        {
                            lease.Dispose();
                        }
                        catch (Exception error)
                        {
                            errors.Add(error);
                        }
                    }
                    _removingConfigs.Remove(config);
                }
            }
            if (errors.Count != 0)
            {
                throw new AggregateException(errors);
            }
        }

        private static bool IsCurrent(int id, Definition entry) =>
            entry != null && _definitions.TryGetValue(id, out var current) && ReferenceEquals(current, entry) &&
            entry.Root && entry.Data && entry.Data.id == id && entry.Data.skillClassFullName == entry.ClassName &&
            entry.Root.skills != null && entry.Slot < entry.Root.skills.Count &&
            ReferenceEquals(entry.Root.skills[entry.Slot], entry.Data);

        /// <summary>解析技能类型并要求其为带公共无参构造器的非抽象 SkillBase 派生类。</summary>
        private static Type ResolveType(string name, int id, string config)
        {
            var type = AssemblyTool.GetType(name);
            if (type == null || type.IsAbstract || type.ContainsGenericParameters || !typeof(SkillBase).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null)
            {
                throw new InvalidOperationException($"技能类型无效: ID={id}, 配表={config}, class={name}");
            }

            return type;
        }

        /// <summary>为宿主装备技能，建立独立配置副本和运行状态，登记字典与更新后调用 OnAdd。</summary>
        /// <param name="host">持有稳定且已初始化的技能字典的宿主。</param>
        /// <param name="skillId">已登记且该宿主尚未装备的技能 ID。</param>
        /// <returns>仍在宿主字典中的本次实例；添加期间被关闭或移除时可返回 null。</returns>
        /// <remarks>宿主须预先初始化 Skills；失败会清理本次实例，但不撤销构造器或 OnAdd 的外部业务副作用。</remarks>
        /// <exception cref="ArgumentException">宿主或其技能字典为空。</exception>
        /// <exception cref="InvalidOperationException">会话或宿主正在退出、技能已装备，或定义未登记或已改变。</exception>
        public static SkillBase AddSkills(IEquippableSkill host, int skillId)
        {
            if (host == null || host.Skills == null)
            {
                throw new ArgumentException("请初始化IEquippableSkill.Skills。", nameof(host));
            }

            if (_isStopping || _closing.Contains(host) || _cancelledAdds.Contains(host))
            {
                throw new InvalidOperationException("技能宿主正在退出。");
            }

            if (host.Skills.ContainsKey(skillId))
            {
                throw new InvalidOperationException($"技能已装备: {skillId}");
            }

            if (!_definitions.TryGetValue(skillId, out var entry) || !IsCurrent(skillId, entry))
            {
                throw new InvalidOperationException($"技能配置不存在或已改变，请重新登记: {skillId}");
            }

            var definition = entry.Data;
            var owner = entry.Root;
            var type = entry.RuntimeType;
            if (!_pools.TryGetValue(type, out var pool))
            {
                pool = new ObjectPool<SkillBase>(() => (SkillBase)Activator.CreateInstance(type), reset: skill => skill.ClearRuntime());
                _pools.Add(type, pool);
            }
            BeginAdd(host);
            SkillBase skill = null;
            _depth++;
            try
            {
                // 构造器和配置复制都可能触发业务代码。每一步返回后都要确认宿主和原登记仍接受本次装备。
                skill = pool.Allocate();
                if (_cancelledAdds.Contains(host) || !IsCurrent(skillId, entry))
                {
                    _pending.Add((skill, pool));
                    return null;
                }
                skill.SkillData = UnityEngine.Object.Instantiate(definition);
                skill.SkillData.parent = owner;
                skill.Releaser = host;
                skill.ResetData();
                if (_isStopping || _cancelledAdds.Contains(host) || !IsCurrent(skillId, entry))
                {
                    _pending.Add((skill, pool));
                    return null;
                }
                host.Skills.Add(skillId, skill);
                if (!_hosts.Contains(host))
                {
                    _hosts.Add(host);
                }

                EnsureUpdates();
                skill.OnAdd();
                return host.Skills.TryGetValue(skillId, out var current) && ReferenceEquals(current, skill) ? skill : null;
            }
            catch
            {
                if (skill != null)
                {
                    if (host.Skills.TryGetValue(skillId, out var current) && ReferenceEquals(current, skill))
                    {
                        host.Skills.Remove(skillId);
                    }

                    if (!_pending.Exists(entry => ReferenceEquals(entry.skill, skill)))
                    {
                        _pending.Add((skill, pool));
                    }
                }
                if (host.Skills.Count == 0)
                {
                    _hosts.Remove(host);
                }

                throw;
            }
            finally
            {
                EndAdd(host);
                if (--_depth == 0)
                {
                    FlushReturns();
                }
            }
        }

        /// <summary>按输入 ID 快照逐项装备；中途异常不会撤销已成功项，关闭宿主会停止剩余添加。</summary>
        /// <param name="host">接收整批技能的宿主，须预先初始化技能字典。</param>
        /// <param name="skills">按输入顺序装备的 ID 列表。重复 ID 也会再次尝试装备。</param>
        /// <exception cref="ArgumentNullException">宿主或 ID 列表为空。</exception>
        /// <exception cref="ArgumentException">装备时宿主的技能字典为空。</exception>
        /// <exception cref="InvalidOperationException">某项不满足单次装备的条件，例如已装备或定义无效。</exception>
        public static void AddSkills(IEquippableSkill host, IList<int> skills)
        {
            if (host == null)
            {
                throw new ArgumentNullException(nameof(host));
            }

            BeginAdd(host);
            _depth++;
            try
            {
                foreach (var id in new List<int>(skills))
                {
                    if (_cancelledAdds.Contains(host))
                    {
                        break;
                    }
                    AddSkills(host, id);
                }
            }
            finally
            {
                EndAdd(host);
                if (--_depth == 0)
                {
                    FlushReturns();
                }
            }
        }
        /// <summary>按宿主实例快照移除选中 ID，跳过回调中已失效或被替换的实例，并汇总逐项异常。</summary>
        /// <param name="host">拥有待移除技能的宿主。宿主或字典为空时无操作。</param>
        /// <param name="skills">要移除的 ID 集合。重复 ID 只处理一次，未装备的 ID 忽略。</param>
        /// <exception cref="ArgumentNullException">ID 列表为空。</exception>
        /// <exception cref="AggregateException">有技能移除失败，其他项已继续尝试。</exception>
        public static void RemoveSkills(IEquippableSkill host, IList<int> skills)
        {
            var selected = new HashSet<int>(skills);
            ForEachOwnedSkill(host, (id, _) =>
            {
                if (selected.Contains(id))
                {
                    RemoveSkills(host, id);
                }
            });
        }

        /// <summary>记录宿主的嵌套添加深度，让关闭流程能够取消当前添加链。</summary>
        private static void BeginAdd(IEquippableSkill host)
        {
            _addingDepth.TryGetValue(host, out var depth);
            _addingDepth[host] = depth + 1;
        }
        /// <summary>退出一层宿主添加流程，在最外层退出时清除该宿主的添加取消标记。</summary>
        private static void EndAdd(IEquippableSkill host)
        {
            if (_addingDepth[host] == 1)
            {
                _addingDepth.Remove(host);
                _cancelledAdds.Remove(host);
            }
            else
            {
                _addingDepth[host]--;
            }
        }

        /// <summary>按 ID、对象和版本快照遍历仍归属宿主的技能，逐项收集异常并延后归还实例。</summary>
        private static void ForEachOwnedSkill(IEquippableSkill host, Action<int, SkillBase> action)
        {
            if (host?.Skills == null)
            {
                return;
            }

            var snapshot = new List<(int id, SkillBase skill, int version)>();
            foreach (var pair in host.Skills)
            {
                snapshot.Add((pair.Key, pair.Value, pair.Value.Version));
            }

            var errors = new List<Exception>();
            _depth++;
            try
            {
                foreach (var entry in snapshot)
                {
                    if (entry.version != entry.skill.Version || !ReferenceEquals(entry.skill.Releaser, host) ||
                        !host.Skills.TryGetValue(entry.id, out var current) || !ReferenceEquals(current, entry.skill))
                    {
                        continue;
                    }

                    try
                    {
                        action(entry.id, entry.skill);
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
            }
            finally
            {
                if (--_depth == 0)
                {
                    FlushReturns();
                }
            }
            if (errors.Count != 0)
            {
                throw new AggregateException(errors);
            }
        }

        /// <summary>先从宿主字典摘除技能并标记移除，再尝试中断、调用 OnRemove，最后安排归还池。</summary>
        /// <param name="host">拥有该技能的宿主。宿主或字典为空时无操作。</param>
        /// <param name="id">宿主字典中的技能 ID。未装备时无操作。</param>
        /// <remarks>即使中断抛错也尝试 OnRemove；移除后不应继续持有实例，因为它可能被其他装备请求复用。</remarks>
        public static void RemoveSkills(IEquippableSkill host, int id)
        {
            if (host == null || host.Skills == null || !host.Skills.TryGetValue(id, out var skill))
            {
                return;
            }

            host.Skills.Remove(id);
            if (host.Skills.Count == 0)
            {
                _hosts.Remove(host);
            }

            skill.BeginRemove();
            _depth++;
            try
            {
                try
                {
                    skill.Interrupt();
                }
                finally
                {
                    skill.OnRemove();
                }
            }
            finally
            {
                _pending.Add((skill, _pools[skill.GetType()]));
                if (--_depth == 0)
                {
                    FlushReturns();
                }
            }
        }

        /// <summary>关闭宿主当前技能，取消该宿主尚在进行的添加链，并在无宿主时解除更新订阅。</summary>
        /// <param name="host">要结束使用的宿主。传入 null 或重入关闭同一宿主时无操作。</param>
        /// <remarks>关闭和已取消的添加链都退出后，仍可为有效宿主重新装备。</remarks>
        /// <exception cref="AggregateException">移除宿主技能时发生错误。</exception>
        public static void CloseHost(IEquippableSkill host)
        {
            if (host == null || !_closing.Add(host))
            {
                return;
            }

            if (_addingDepth.ContainsKey(host))
            {
                _cancelledAdds.Add(host);
            }

            try
            {
                ForEachOwnedSkill(host, (id, _) => RemoveSkills(host, id));
            }
            finally
            {
                _hosts.Remove(host);
                _closing.Remove(host);
                ReleaseIdleUpdates();
            }
        }

        /// <summary>中断快照中仍归属宿主的技能，不卸下技能；逐项异常在遍历后汇总抛出。</summary>
        /// <param name="host">要中断技能的宿主。宿主或字典为空时无操作。</param>
        /// <exception cref="AggregateException">一个或多个中断回调抛错。</exception>
        public static void InterruptAllSkill(IEquippableSkill host)
        {
            ForEachOwnedSkill(host, (_, skill) => skill.Interrupt());
        }
        /// <summary>查询当前是否有技能正在施放，不执行释放条件检查。</summary>
        /// <param name="host">要查询的宿主。</param>
        /// <returns>字典中至少一个技能在施放时为 true。宿主或字典为空时返回 false。</returns>
        public static bool IsAnySkillReleasing(IEquippableSkill host)
        {
            if (host?.Skills != null)
            {
                foreach (var skill in host.Skills.Values)
                {
                    if (skill.IsReleasing)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>首次装备时订阅帧更新、固定步和延迟更新的统一派发。</summary>
        private static void EnsureUpdates()
        {
            if (_update != null)
            {
                return;
            }

            _update = UpdateManager.AddUpdateEvent(() => Dispatch(UpdatePhase));
            _fixed = UpdateManager.AddFixedUpdateEvent(() => Dispatch(FixedUpdatePhase));
            _late = UpdateManager.AddLateUpdateEvent(() => Dispatch(LateUpdatePhase));
        }

        /// <summary>分阶段驱动技能，清理已销毁的宿主，跳过不再属于本轮的实例。</summary>
        private static void Dispatch(int phase)
        {
            if (_isStopping)
            {
                return;
            }

            _depth++;
            try
            {
                // 先固定宿主范围，轮到每个宿主时才读取其技能。嵌套派发各自租用列表，避免改写外层遍历。
                using var hostsRental = ListPool<IEquippableSkill>.Rent(out var hosts, _hosts.Count);
                hosts.AddRange(_hosts);
                foreach (var host in hosts)
                {
                    if (host is UnityEngine.Object obj && !obj)
                    {
                        CloseHost(host);
                        continue;
                    }
                    if (host is Component component && !component.gameObject.activeInHierarchy)
                    {
                        continue;
                    }

                    var skills = host.Skills;
                    using var snapshotRental = ListPool<(SkillBase skill, int version)>.Rent(out var snapshot, skills.Count);
                    foreach (var skill in skills.Values)
                    {
                        snapshot.Add((skill, skill.Version));
                    }

                    foreach (var entry in snapshot)
                    {
                        if (_isStopping || !entry.skill.IsAttached || entry.version != entry.skill.Version)
                        {
                            continue;
                        }

                        if (phase == UpdatePhase)
                        {
                            entry.skill.Update();
                        }
                        else if (entry.skill.IsReleasing && phase == FixedUpdatePhase)
                        {
                            entry.skill.FixedUpdate();
                        }
                        else if (entry.skill.IsReleasing)
                        {
                            entry.skill.OnLateUpdate();
                        }
                    }
                }
            }
            finally
            {
                if (--_depth == 0)
                {
                    FlushReturns();
                }
            }
        }

        /// <summary>归还待回收实例并销毁配置副本；会话停止时进一步释放池、租约与配置登记。</summary>
        private static void FlushReturns()
        {
            foreach (var entry in _pending)
            {
                var data = entry.skill.SkillData;
                entry.pool.Recycle(entry.skill);
                if (data)
                {
                    UnityEngine.Object.Destroy(data);
                }
            }
            _pending.Clear();
            ReleaseIdleUpdates();
            if (_isStopping)
            {
                foreach (var pool in _pools.Values)
                {
                    pool.Dispose();
                }

                _pools.Clear();
                foreach (var lease in _leases.Values)
                {
                    lease.Dispose();
                }

                _leases.Clear();
                _definitions.Clear();
                _configs.Clear();
                _isStopping = false;
            }
        }

        /// <summary>没有登记宿主时归还三阶段更新订阅。</summary>
        private static void ReleaseIdleUpdates()
        {
            if (_hosts.Count != 0)
            {
                return;
            }

            _update?.Unregister();
            _fixed?.Unregister();
            _late?.Unregister();
            _update = _fixed = _late = null;
        }

        /// <summary>关闭全部已登记宿主并请求释放整个技能会话；嵌套调用中会延后到最外层退出时完成归还。</summary>
        /// <remarks>取消本域尚在等待的配表加载。重复进入关闭流程时无操作，不会停止共享资源系统。</remarks>
        /// <exception cref="AggregateException">取消加载或关闭宿主时出现错误，其他宿主仍会尝试关闭。</exception>
        public static void Shutdown()
        {
            if (_isStopping)
            {
                return;
            }

            _isStopping = true;
            _depth++;
            var errors = new List<Exception>();
            try
            {
                _configLoads.CancelAll(errors);
                foreach (var host in _hosts.ToArray())
                {
                    try
                    {
                        CloseHost(host);
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
            }
            finally
            {
                if (--_depth == 0)
                {
                    FlushReturns();
                }
            }
            if (errors.Count != 0)
            {
                throw new AggregateException(errors);
            }
        }
    }
}

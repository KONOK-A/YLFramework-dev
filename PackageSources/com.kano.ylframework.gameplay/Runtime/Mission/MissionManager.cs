using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using YLFramework.Pooling;
using YLFramework.Singletons;
using YLFramework.Foundation;
using YLFramework.Resource;

namespace YLFramework.Mission
{
    /// <summary>在 Unity 主线程按配表管理运行任务、共享参数和条件订阅。</summary>
    /// <remarks>
    /// 配表全部构建成功后才可查询。运行值不回写源资产，奖励和存档由业务处理。
    /// 首次通过加载接口登记时接管独立根租约，重复加载不改变原登记的保活责任。
    /// 移除配表后不可再使用借出的任务和参数。
    /// <para>名称入口会核对原文，整数入口直接按哈希查找。Set 和 Add 方法受参数配置限制，
    /// 不满足执行状态或增大值要求时忽略写入。值改变后同步更新条件，可能在返回前完成任务。</para>
    /// </remarks>
    public static class MissionManager
    {
        /// <summary>一张配表的源资产、运行实例、参数引用关系及可选资源租约。</summary>
        private sealed class RuntimeConfig
        {
            /// <summary>登记时的配表名称。</summary>
            internal string Name;
            /// <summary>只作为定义来源保留的配表资产。</summary>
            internal MissionsConfig Source;
            // 构造期间保留名称和移除权，整表就绪后才向业务暴露实例。
            internal bool IsReady;
            /// <summary>由 LoadConfig 取得、随配表释放的资源租约。</summary>
            internal AssetLease<MissionsConfig> Lease;
            /// <summary>以任务 ID 索引的运行实例。</summary>
            internal readonly Dictionary<int, MissionBase> Missions = new();
            /// <summary>以名称哈希索引的独立运行参数。</summary>
            internal readonly Dictionary<int, MissionParameter> Parameters = new();
            /// <summary>参数到引用任务的关系，用于写入约束和完成后重置判定。</summary>
            internal readonly Dictionary<int, List<MissionBase>> References = new();
        }
        private static readonly Dictionary<int, RuntimeConfig> _configs = new();
        private static readonly Dictionary<int, string> _keys = new();
        private static readonly Dictionary<Type, ObjectPool<MissionBase>> _pools = new();
        private static readonly AssetLoadGroup<MissionsConfig> _configLoads = new(TryRegisterConfig,
            "Mission config loading was cancelled by manager closure.");
        private static bool _isStopping;
        /// <summary>已完成登记的任务配表数，不含仍在构造中的配表。</summary>
        public static int ConfigCount => _configs.Values.Count(state => state.IsReady);
        /// <summary>登记执行会话重置与应用退出时的统一清理入口。</summary>
        static MissionManager()
        {
            SingletonSessionState.RegisterSessionReset(Shutdown);
            Application.quitting += Shutdown;
        }

        /// <summary>计算任务配表名或参数名的查询键，不登记名称。</summary>
        /// <param name="text">按原始 UTF-16 代码单元处理的名称，区分大小写。</param>
        /// <returns>32 位 FNV-1a 变体的有符号结果。不同名称可能同值，登记时会检查冲突。</returns>
        /// <exception cref="ArgumentNullException">名称为 null。</exception>
        public static int StringToHash(string text)
        {
            if (text == null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            unchecked
            {
                var hash = 2166136261u;
                foreach (var value in text)
                {
                    hash ^= value;
                    hash *= 16777619u;
                }
                return (int)hash;
            }
        }
        /// <summary>记录非空名称与哈希的对应关系，拒绝不同名称占用同一哈希。</summary>
        private static int RememberKey(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new ArgumentException("任务配表/参数名称不能为空。", nameof(text));
            }

            var key = StringToHash(text);
            if (_keys.TryGetValue(key, out var existing) && !string.Equals(existing, text, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"任务键碰撞: '{existing}' / '{text}', hash={key}。请更名，不能混用状态。");
            }

            _keys[key] = text;
            return key;
        }
        /// <summary>按名称查找运行配表，同时核对原始名称以避免哈希误匹配。</summary>
        private static RuntimeConfig FindRegistration(string name)
        {
            if (name == null || !_configs.TryGetValue(StringToHash(name), out var state) ||
                !string.Equals(state.Name, name, StringComparison.Ordinal))
            {
                return null;
            }

            return state;
        }

        private static RuntimeConfig GetRuntime(string name) =>
            FindRegistration(name) is { IsReady: true } state ? state : null;

        private static RuntimeConfig GetRuntime(int hash) =>
            _configs.TryGetValue(hash, out var state) && state.IsReady ? state : null;

        /// <summary>校验并登记源配表，为参数和任务配置创建独立运行副本，并从类型池取得任务实例。</summary>
        /// <param name="source">由调用方保活的配表根。任务 ID 和参数名各自在表内唯一。</param>
        /// <remarks>不接管调用方的资源租约；失败会尝试释放已创建的运行内容，不保证撤销构造器等业务副作用。</remarks>
        /// <returns>首次登记返回 true，由本次登记者负责移除。同一根已就绪时返回 false。</returns>
        /// <exception cref="ArgumentNullException">根为空或已销毁。</exception>
        /// <exception cref="ArgumentException">配表或参数名称为空或全为空白。</exception>
        /// <exception cref="InvalidOperationException">正在关闭、重入登记、名称或哈希冲突，或任务、参数、条件和运行类型未通过校验。</exception>
        /// <exception cref="OperationCanceledException">构建期间登记被移除、替换或会话被关闭。</exception>
        public static bool AddConfig(MissionsConfig source) => AddConfigCore(source) != null;

        private static RuntimeConfig AddConfigCore(MissionsConfig source)
        {
            if (!source)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (_isStopping)
            {
                throw new InvalidOperationException("任务会话正在退出。");
            }

            foreach (var registered in _configs.Values)
            {
                if (ReferenceEquals(registered.Source, source))
                {
                    if (!registered.IsReady)
                    {
                        throw new InvalidOperationException($"任务配表正在登记，不能重复加载: {registered.Name}");
                    }
                    return null;
                }
            }

            var key = RememberKey(source.name);
            if (_configs.ContainsKey(key))
            {
                throw new InvalidOperationException($"任务配表重复: {source.name}");
            }

            var state = new RuntimeConfig { Name = source.name, Source = source };
            _configs.Add(key, state);
            int generation = _configLoads.Generation;
            try
            {
                CloneParameters(state);
                foreach (var data in source.missions)
                {
                    BuildMission(state, data, key, generation);
                }

                RequireRegistration(key, state, generation);
                state.IsReady = true;
                return state;
            }
            catch
            {
                if (_configs.TryGetValue(key, out var current) && ReferenceEquals(current, state))
                {
                    _configs.Remove(key);
                }
                try
                {
                    Release(state);
                }
                finally
                {
                    RebuildKeys();
                }
                throw;
            }
        }

        private static void CloneParameters(RuntimeConfig state)
        {
            var source = state.Source;
            foreach (var parameter in source.parameters)
            {
                if (parameter == null)
                {
                    throw new InvalidOperationException($"任务参数为空: {source.name}");
                }

                var parameterHash = RememberKey(parameter.name);
                if (state.Parameters.ContainsKey(parameterHash))
                {
                    throw new InvalidOperationException($"任务参数名称重复: {source.name}/{parameter.name}");
                }

                state.Parameters.Add(parameterHash, parameter.CloneConfiguration());
                state.References.Add(parameterHash, new List<MissionBase>());
            }
        }

        // 逐项校验并构造，整表完成后才对外可见。构造和复制过程中仍允许移除原登记。
        private static void BuildMission(RuntimeConfig state, MissionConfigData data, int key, int generation)
        {
            var source = state.Source;
            if (!data)
            {
                throw new InvalidOperationException($"任务条目为空: {source.name}");
            }

            if (state.Missions.ContainsKey(data.id))
            {
                throw new InvalidOperationException($"任务ID重复: {source.name}/{data.id}");
            }

            foreach (var condition in data.conditions)
            {
                if (condition == null ||
                    !state.Parameters.TryGetValue(StringToHash(condition.paramName ?? string.Empty), out var parameter) ||
                    !string.Equals(parameter.name, condition.paramName, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"任务条件参数不存在: 配表={source.name}, ID={data.id}, 参数={condition?.paramName}");
                }
            }

            var type = string.IsNullOrWhiteSpace(data.missionTypeClassFullName)
                ? null
                : AssemblyTool.GetType(data.missionTypeClassFullName);
            if (type == null || type.IsAbstract || type.ContainsGenericParameters ||
                !typeof(MissionBase).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null)
            {
                throw new InvalidOperationException($"任务类型无效: 配表={source.name}, ID={data.id}, class={data.missionTypeClassFullName}");
            }

            if (!_pools.TryGetValue(type, out var pool))
            {
                pool = new ObjectPool<MissionBase>(() => (MissionBase)Activator.CreateInstance(type),
                    reset: mission => mission.Reset());
                _pools.Add(type, pool);
            }

            var mission = pool.Allocate();
            // 加入 Missions 前失败，由本轮单独归还候选实例。加入后改由整表的 Release 收尾，避免同一对象归还两次。
            bool isRegistered = false;
            try
            {
                RequireRegistration(key, state, generation);
                mission.MissionConfig = UnityEngine.Object.Instantiate(data);
                RequireRegistration(key, state, generation);
                mission.MissionConfig.parent = source;
                mission.ConfigNameHash = key;
                state.Missions.Add(data.id, mission);
                isRegistered = true;

                mission.Init(state.Parameters);
                RequireRegistration(key, state, generation);

                foreach (var condition in mission.MissionConfig.conditions)
                {
                    var references = state.References[condition.ParamNameHash];
                    if (!references.Contains(mission))
                    {
                        references.Add(mission);
                    }
                }
            }
            catch
            {
                if (!isRegistered)
                {
                    var copy = mission.MissionConfig;
                    try
                    {
                        pool.Recycle(mission);
                    }
                    finally
                    {
                        mission.MissionConfig = null;
                        if (copy)
                        {
                            UnityEngine.Object.Destroy(copy);
                        }
                    }
                }

                throw;
            }
        }

        /// <summary>构造器和配置副本回调可关闭或替换登记；旧加载不能继续写入新同名配表。</summary>
        private static void RequireRegistration(int key, RuntimeConfig state, int generation)
        {
            if (_isStopping || generation != _configLoads.Generation ||
                !_configs.TryGetValue(key, out var current) || !ReferenceEquals(current, state))
            {
                throw new OperationCanceledException("Mission config registration was cancelled or replaced.");
            }
        }

        /// <summary>登记已就绪的任务配表并构建运行任务，不等待冷资源。</summary>
        /// <param name="resources">应用启动并持有的资源系统。</param>
        /// <param name="address">已有有效 MissionsConfig 单项租约的精确地址。</param>
        /// <returns>登记完成后的源配表，已有登记时借读原根。</returns>
        /// <exception cref="ArgumentNullException">资源系统为空。</exception>
        /// <exception cref="ResourceException">地址或会话无效。未就绪报 InProgress，可改用 <see cref="LoadConfigAsync"/>。</exception>
        /// <exception cref="InvalidOperationException">不在主线程或登记未通过 <see cref="AddConfig"/> 的校验。</exception>
        /// <exception cref="ArgumentException">配表或参数名称为空白。</exception>
        /// <exception cref="OperationCanceledException">构建任务时登记已被撤销或替换。</exception>
        public static MissionsConfig LoadConfig(ResourceSystem resources, ResourceAddress address)
        {
            return _configLoads.Load(resources, address,
                "The Mission config is not loaded. Use LoadConfigAsync: ");
        }

        /// <summary>异步加载配表并等待全部任务和条件绑定完成。</summary>
        /// <param name="resources">由应用保活到配表移除之后的资源系统。</param>
        /// <param name="address">任务配表根的精确项目地址。</param>
        /// <returns>已登记的源配表。失败时等待任务会抛出异常，本次未接管的租约由加载请求归还。</returns>
        /// <exception cref="ArgumentNullException">传入的资源系统为空，等待任务时抛出。</exception>
        /// <exception cref="InvalidOperationException">调用线程无效、管理器正在关闭或配表登记被拒绝。</exception>
        /// <exception cref="ResourceException">地址、资源会话或配表加载失败。</exception>
        /// <exception cref="OperationCanceledException">等待或登记期间登记被撤销、替换或本域会话已结束。</exception>
        /// <exception cref="ArgumentException">配表或参数名称为空白。</exception>
        public static async Task<MissionsConfig> LoadConfigAsync(ResourceSystem resources, ResourceAddress address)
        {
            if (resources == null)
            {
                throw new ArgumentNullException(nameof(resources));
            }
            if (_isStopping)
            {
                throw new InvalidOperationException("任务会话正在退出。");
            }
            return await _configLoads.LoadAsync(resources, address);
        }

        private static bool TryRegisterConfig(AssetLease<MissionsConfig> lease)
        {
            // 构造器可能改动源资产名称，始终交给本次通过身份校验的登记。
            var registration = AddConfigCore(lease.Asset);
            if (registration == null)
            {
                return false;
            }
            registration.Lease = lease;
            return true;
        }

        /// <summary>按登记名称借读已就绪的任务配表。</summary>
        /// <param name="name">登记时的资产名，区分大小写。</param>
        /// <returns>源根。名称为 null、未登记或仍在构建时为 null。</returns>
        public static MissionsConfig GetConfig(string name) => GetRuntime(name)?.Source;
        /// <summary>按配表名哈希借读已就绪的任务配表。</summary>
        /// <param name="hash">由 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <returns>源根。未登记或仍在构建时为 null。</returns>
        public static MissionsConfig GetConfig(int hash) => GetRuntime(hash)?.Source;
        /// <summary>移除指定名称的配表，清理运行实例、参数订阅与管理器持有的租约。</summary>
        /// <param name="name">登记时的资产名。未找到时无操作，也可撤销正在构建的配表。</param>
        public static void RemoveConfig(string name)
        {
            var state = FindRegistration(name);
            if (state != null)
            {
                RemoveConfig(StringToHash(state.Name));
            }
        }
        /// <summary>按名称哈希先取消配表登记，再释放其运行内容并重建名称索引。</summary>
        /// <param name="hash">登记名称的哈希。可撤销尚未就绪的登记，未找到时无操作。</param>
        public static void RemoveConfig(int hash)
        {
            if (_configs.TryGetValue(hash, out var state))
            {
                _configs.Remove(hash);
                try
                {
                    Release(state);
                }
                finally
                {
                    RebuildKeys();
                }
            }
        }

        /// <summary>依据仍登记的配表和参数重建名称索引，移除已释放配置占用的键。</summary>
        private static void RebuildKeys()
        {
            _keys.Clear();
            foreach (var state in _configs.Values)
            {
                RememberKey(state.Name);
                foreach (var parameter in state.Parameters.Values)
                {
                    RememberKey(parameter.name);
                }
            }
        }

        /// <summary>解除监听并归还任务实例，销毁任务配置副本，清理参数与配表租约。</summary>
        private static void Release(RuntimeConfig state)
        {
            foreach (var mission in state.Missions.Values)
            {
                var data = mission.MissionConfig;
                mission.RemoveListener();
                if (data)
                {
                    foreach (var condition in data.conditions)
                    {
                        condition.Dispose();
                    }
                }

                _pools[mission.GetType()].Recycle(mission);
                mission.MissionConfig = null;
                mission.UserData = null;
                if (data)
                {
                    UnityEngine.Object.Destroy(data);
                }
            }
            foreach (var parameter in state.Parameters.Values)
            {
                parameter.Reset();
            }

            state.Missions.Clear();
            state.Parameters.Clear();
            state.References.Clear();
            state.Lease?.Dispose();
            state.Lease = null;
        }

        /// <summary>按资产名称和表内 ID 借用任务。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="id">当前配表中的任务 ID。</param>
        /// <returns>已就绪的运行实例。配表未就绪或任务不存在时返回 null。</returns>
        public static MissionBase GetMission(string config, int id) => GetMission(GetRuntime(config), id);
        /// <summary>按配表名哈希和表内 ID 借用任务。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="id">当前配表中的任务 ID。</param>
        /// <returns>已就绪的运行实例。配表未就绪或任务不存在时返回 null。</returns>
        public static MissionBase GetMission(int config, int id) => GetMission(GetRuntime(config), id);
        /// <summary>从运行配表中查找任务，不存在时返回 null。</summary>
        private static MissionBase GetMission(RuntimeConfig state, int id) =>
            state != null && state.Missions.TryGetValue(id, out var mission) ? mission : null;

        /// <summary>按配表名取得运行任务列表。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <returns>仅复制列表，任务仍归管理器所有。配表未就绪时返回空列表。</returns>
        public static List<MissionBase> GetAllMissions(string config) => CopyMissions(GetRuntime(config));
        /// <summary>按配表名哈希取得运行任务列表。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <returns>指向现有任务的新列表。配表未就绪时返回空列表。</returns>
        public static List<MissionBase> GetAllMissions(int config) => CopyMissions(GetRuntime(config));

        private static List<MissionBase> CopyMissions(RuntimeConfig state) =>
            state == null ? new List<MissionBase>() : new List<MissionBase>(state.Missions.Values);

        /// <summary>清空调用方列表，再按配表名称填入任务引用；不复制任务实例。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="results">调用方提供的非 null 列表。配表未就绪时结果为空。</param>
        public static void GetAllMissionsNonAlloc(string config, List<MissionBase> results)
        {
            results.Clear();
            if (GetRuntime(config) is RuntimeConfig state)
            {
                results.AddRange(state.Missions.Values);
            }
        }
        /// <summary>清空调用方列表，再按配表名称哈希填入任务引用。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="results">调用方提供的非 null 列表。配表未就绪时结果为空。</param>
        public static void GetAllMissionsNonAlloc(int config, List<MissionBase> results)
        {
            results.Clear();
            if (GetRuntime(config) is RuntimeConfig state)
            {
                results.AddRange(state.Missions.Values);
            }
        }
        /// <summary>按配表名称复制运行参数引用列表；直接改写其中参数会绕过管理器的写入约束。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <returns>运行参数引用的新列表。配表未就绪时返回空列表。</returns>
        public static List<MissionParameter> GetAllParameters(string config) => CopyParameters(GetRuntime(config));
        /// <summary>按配表名哈希取得运行参数，不复制参数本身。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <returns>运行参数引用的新列表。配表未就绪时返回空列表。</returns>
        public static List<MissionParameter> GetAllParameters(int config) => CopyParameters(GetRuntime(config));

        private static List<MissionParameter> CopyParameters(RuntimeConfig state) =>
            state == null ? new List<MissionParameter>() : new List<MissionParameter>(state.Parameters.Values);

        /// <summary>清空调用方列表，再按配表名称填入运行参数引用。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="results">调用方提供的非 null 列表。配表未就绪时结果为空。</param>
        public static void GetAllParametersNonAlloc(string config, List<MissionParameter> results)
        {
            results.Clear();
            if (GetRuntime(config) is RuntimeConfig state)
            {
                results.AddRange(state.Parameters.Values);
            }
        }
        /// <summary>清空调用方列表，再按配表名称哈希填入运行参数引用。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="results">调用方提供的非 null 列表。配表未就绪时结果为空。</param>
        public static void GetAllParametersNonAlloc(int config, List<MissionParameter> results)
        {
            results.Clear();
            if (GetRuntime(config) is RuntimeConfig state)
            {
                results.AddRange(state.Parameters.Values);
            }
        }
        /// <summary>复制同配表中引用指定参数的任务列表，供完成后的参数重置检查使用。</summary>
        internal static List<MissionBase> GetMissionsReferencingParameter(int configHash, int parameterHash)
        {
            var state = GetRuntime(configHash);
            if (state == null || !state.References.TryGetValue(parameterHash, out var missions))
            {
                return new List<MissionBase>();
            }

            return new List<MissionBase>(missions);
        }

        /// <summary>在已定位的运行配表中按哈希取得参数。</summary>
        private static MissionParameter FindParameter(RuntimeConfig state, int hash) =>
            state != null && state.Parameters.TryGetValue(hash, out var parameter) ? parameter : null;

        /// <summary>按名称查询时还需核对原名，避免把哈希碰撞当作命中。</summary>
        private static MissionParameter FindParameter(RuntimeConfig state, string name)
        {
            if (state == null || name == null ||
                !state.Parameters.TryGetValue(StringToHash(name), out var parameter) ||
                !string.Equals(parameter.name, name, StringComparison.Ordinal))
            {
                return null;
            }

            return parameter;
        }

        /// <summary>校验参数存在及类型，应用执行中和增大值限制后同步写入运行值。</summary>
        private static void SetParameter(RuntimeConfig state, MissionParameter parameter, MissionParamType type, float value)
        {
            if (parameter == null || state == null)
            {
                throw new InvalidOperationException("任务配表/参数尚未登记或已经移除。");
            }

            if (parameter.type != type)
            {
                throw new InvalidOperationException($"任务参数类型不匹配: {state.Name}/{parameter.name}, actual={parameter.type}, requested={type}");
            }

            var references = state.References[StringToHash(parameter.name)];
            if (parameter.onlySetInProgress && !references.Exists(mission => mission.State == MissionState.InProgress))
            {
                return;
            }

            if (!parameter.onlySetLarger || value > parameter.Value)
            {
                parameter.Value = value;
            }
        }
        /// <summary>按名称设置布尔参数，不符合参数写入限制时忽略。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="parameter">同一配表中的参数名，区分大小写。</param>
        /// <param name="value">true 写入 1，false 写入 0。</param>
        /// <exception cref="InvalidOperationException">配表未就绪、参数不存在或类型不符。</exception>
        public static void SetBool(string config, string parameter, bool value)
        {
            var state = GetRuntime(config);
            SetParameter(state, FindParameter(state, parameter), MissionParamType.Bool, value ? 1 : 0);
        }
        /// <summary>按名称写入整数参数，应用参数配置的写入限制并同步更新条件。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="parameter">同一配表中的参数名，区分大小写。</param>
        /// <param name="value">目标整数，底层以单精度浮点数保存。</param>
        /// <exception cref="InvalidOperationException">配表未就绪、参数不存在或类型不符。</exception>
        public static void SetInt(string config, string parameter, int value)
        {
            var state = GetRuntime(config);
            SetParameter(state, FindParameter(state, parameter), MissionParamType.Int, value);
        }
        /// <summary>按名称写入浮点参数，应用参数配置的写入限制并同步更新条件。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="parameter">同一配表中的参数名，区分大小写。</param>
        /// <param name="value">目标浮点值。</param>
        /// <exception cref="InvalidOperationException">配表未就绪、参数不存在或类型不符。</exception>
        public static void SetFloat(string config, string parameter, float value)
        {
            var state = GetRuntime(config);
            SetParameter(state, FindParameter(state, parameter), MissionParamType.Float, value);
        }
        /// <summary>按名称哈希写入布尔参数，遵循与名称入口相同的校验和写入限制。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="parameter">由参数名称计算的哈希。</param>
        /// <param name="value">true 写入 1，false 写入 0。</param>
        /// <exception cref="InvalidOperationException">配表未就绪、参数不存在或类型不符。</exception>
        public static void SetBool(int config, int parameter, bool value)
        {
            var state = GetRuntime(config);
            SetParameter(state, FindParameter(state, parameter), MissionParamType.Bool, value ? 1 : 0);
        }
        /// <summary>按名称哈希写入整数参数，遵循参数配置的写入限制。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="parameter">由参数名称计算的哈希。</param>
        /// <param name="value">目标整数，底层以单精度浮点数保存。</param>
        /// <exception cref="InvalidOperationException">配表未就绪、参数不存在或类型不符。</exception>
        public static void SetInt(int config, int parameter, int value)
        {
            var state = GetRuntime(config);
            SetParameter(state, FindParameter(state, parameter), MissionParamType.Int, value);
        }
        /// <summary>按名称哈希写入浮点参数，遵循参数配置的写入限制。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="parameter">由参数名称计算的哈希。</param>
        /// <param name="value">目标浮点值。</param>
        /// <exception cref="InvalidOperationException">配表未就绪、参数不存在或类型不符。</exception>
        public static void SetFloat(int config, int parameter, float value)
        {
            var state = GetRuntime(config);
            SetParameter(state, FindParameter(state, parameter), MissionParamType.Float, value);
        }
        /// <summary>仅在参数存在且类型匹配时读取值，否则返回 0。</summary>
        private static float Read(MissionParameter parameter, MissionParamType type) =>
            parameter != null && parameter.type == type ? parameter.Value : 0;

        /// <summary>按名称读取布尔参数。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="parameter">同一配表中的参数名，区分大小写。</param>
        /// <returns>仅 Bool 参数的值恰好为 1 时返回 true。缺项或类型不符时返回 false。</returns>
        public static bool GetBool(string config, string parameter) =>
            Read(FindParameter(GetRuntime(config), parameter), MissionParamType.Bool) == 1;
        /// <summary>按名称读取整数参数。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="parameter">同一配表中的参数名，区分大小写。</param>
        /// <returns>对 Int 参数的运行值取最近整数，中点取偶数。缺项或类型不符时返回 0。</returns>
        public static int GetInt(string config, string parameter) =>
            (int)Math.Round(Read(FindParameter(GetRuntime(config), parameter), MissionParamType.Int));
        /// <summary>按名称读取浮点参数。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="parameter">同一配表中的参数名，区分大小写。</param>
        /// <returns>Float 参数的运行值。缺项或类型不符时返回 0。</returns>
        public static float GetFloat(string config, string parameter) =>
            Read(FindParameter(GetRuntime(config), parameter), MissionParamType.Float);
        /// <summary>按名称哈希读取布尔参数。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="parameter">由参数名称计算的哈希。</param>
        /// <returns>仅 Bool 参数的值恰好为 1 时返回 true。缺项或类型不符时返回 false。</returns>
        public static bool GetBool(int config, int parameter) =>
            Read(FindParameter(GetRuntime(config), parameter), MissionParamType.Bool) == 1;
        /// <summary>按名称哈希读取整数参数。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="parameter">由参数名称计算的哈希。</param>
        /// <returns>对 Int 参数的运行值取最近整数，中点取偶数。缺项或类型不符时返回 0。</returns>
        public static int GetInt(int config, int parameter) =>
            (int)Math.Round(Read(FindParameter(GetRuntime(config), parameter), MissionParamType.Int));
        /// <summary>按名称哈希读取浮点参数。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="parameter">由参数名称计算的哈希。</param>
        /// <returns>Float 参数的运行值。缺项或类型不符时返回 0。</returns>
        public static float GetFloat(int config, int parameter) =>
            Read(FindParameter(GetRuntime(config), parameter), MissionParamType.Float);
        /// <summary>按名称读取整数参数后加上增量，再通过受配置约束的写入入口保存。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="parameter">同一配表中的参数名，区分大小写。</param>
        /// <param name="value">加到取整后当前值上的整数增量。只允许增大时忽略未增长的结果。</param>
        /// <exception cref="InvalidOperationException">配表未就绪、参数不存在或类型不符。</exception>
        public static void AddInt(string config, string parameter, int value) =>
            SetInt(config, parameter, GetInt(config, parameter) + value);
        /// <summary>按名称读取浮点参数后加上增量，再通过受配置约束的写入入口保存。</summary>
        /// <param name="config">登记时的配表资产名，区分大小写。</param>
        /// <param name="parameter">同一配表中的参数名，区分大小写。</param>
        /// <param name="value">加到当前值上的浮点增量。只允许增大时忽略未增长的结果。</param>
        /// <exception cref="InvalidOperationException">配表未就绪、参数不存在或类型不符。</exception>
        public static void AddFloat(string config, string parameter, float value) =>
            SetFloat(config, parameter, GetFloat(config, parameter) + value);
        /// <summary>按名称哈希累加整数参数，写回时仍受执行中和增大值限制。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="parameter">由参数名称计算的哈希。</param>
        /// <param name="value">加到取整后当前值上的整数增量。</param>
        /// <exception cref="InvalidOperationException">配表未就绪、参数不存在或类型不符。</exception>
        public static void AddInt(int config, int parameter, int value) =>
            SetInt(config, parameter, GetInt(config, parameter) + value);
        /// <summary>按名称哈希累加浮点参数，写回时仍受执行中和增大值限制。</summary>
        /// <param name="config">用 <see cref="StringToHash"/> 计算的配表名哈希。</param>
        /// <param name="parameter">由参数名称计算的哈希。</param>
        /// <param name="value">加到当前值上的浮点增量。</param>
        /// <exception cref="InvalidOperationException">配表未就绪、参数不存在或类型不符。</exception>
        public static void AddFloat(int config, int parameter, float value) =>
            SetFloat(config, parameter, GetFloat(config, parameter) + value);

        /// <summary>重置全部已登记配表的运行状态，不移除配表或释放其资源租约。</summary>
        /// <remarks>任务恢复未开始状态，参数归零。清除业务数据引用和订阅后重绑条件，业务需重新订阅。</remarks>
        public static void Reset()
        {
            foreach (var key in new List<int>(_configs.Keys))
            {
                Reset(key);
            }
        }
        /// <summary>按名称重置任务状态、运行参数及全部订阅，随后重新绑定条件。</summary>
        /// <param name="name">登记时的配表名称。未就绪时无操作。</param>
        public static void Reset(string name)
        {
            if (GetRuntime(name) is RuntimeConfig state)
            {
                Reset(StringToHash(state.Name));
            }
        }
        /// <summary>按名称哈希重置任务和参数并重绑条件；业务订阅和任务自定义数据不会保留。</summary>
        /// <param name="hash">配表名称的哈希。未就绪时无操作。</param>
        public static void Reset(int hash)
        {
            var state = GetRuntime(hash);
            if (state == null)
            {
                return;
            }

            // 任务和参数两端都持有订阅。先全部解绑并重置参数，再让每个条件按归零后的值重新计算。
            foreach (var mission in state.Missions.Values)
            {
                mission.Reset();
            }

            foreach (var parameter in state.Parameters.Values)
            {
                parameter.Reset();
            }

            foreach (var mission in state.Missions.Values)
            {
                mission.Init(state.Parameters);
            }
        }
        /// <summary>移除所有任务配表并释放类型池和名称索引，作为执行会话与应用退出的清理入口。</summary>
        /// <remarks>取消本域的待加载请求，其他领域的资源等待不受影响。</remarks>
        /// <exception cref="AggregateException">取消配表加载时收集到错误。</exception>
        public static void Shutdown()
        {
            if (_isStopping)
            {
                return;
            }

            _isStopping = true;
            var errors = new List<Exception>();
            try
            {
                _configLoads.CancelAll(errors);
                foreach (var key in new List<int>(_configs.Keys))
                {
                    RemoveConfig(key);
                }

                foreach (var pool in _pools.Values)
                {
                    pool.Dispose();
                }

                _pools.Clear();
                _keys.Clear();
                if (errors.Count != 0)
                {
                    throw new AggregateException(errors);
                }
            }
            finally
            {
                _isStopping = false;
            }
        }
    }
}

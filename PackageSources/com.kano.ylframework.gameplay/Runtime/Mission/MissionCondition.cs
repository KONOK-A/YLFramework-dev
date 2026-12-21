using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using YLFramework.Events;
using YLFramework.Foundation;

namespace YLFramework.Mission
{

    /// <summary>决定数值参数与目标值的比较方式。布尔参数始终按相等判断。</summary>
    public enum CompareType
    {
        /// <summary>参数值严格大于目标值时满足。</summary>
        [Tooltip("大于")]
        [InspectorName(">")]
        Greater,
        /// <summary>参数值严格小于目标值时满足。</summary>
        [Tooltip("小于")]
        [InspectorName("<")]
        Less,
        /// <summary>两值相等时满足。浮点参数使用精确比较。</summary>
        [Tooltip("等于")]
        [InspectorName("==")]
        Equals,
        /// <summary>两值不等时满足。浮点参数不使用近似容差。</summary>
        [Tooltip("不等于")]
        [InspectorName("!=")]
        NotEquals,
        /// <summary>参数值达到或超过目标值时满足。</summary>
        [Tooltip("大于等于")]
        [InspectorName(">=")]
        GreaterEqual,
        /// <summary>参数值不超过目标值时满足。</summary>
        [Tooltip("小于等于")]
        [InspectorName("<=")]
        LessEqual
    }

    /// <summary>将同表的运行参数与目标值比较，为任务提供进度和满足通知。</summary>
    /// <remarks>
    /// 登记配表时绑定参数并计算初始状态。修改目标或比较方式不会主动重算。
    /// 事件同步执行，异常会阻断后续通知。订阅方退出时用 -= 解除监听，重置或移除配表会清空订阅。
    /// </remarks>
    [Serializable]
    public class MissionCondition
    {

        #region 字段
        /// <summary>要绑定的同表参数名称，须与参数定义完全一致。</summary>
        [Tooltip("参数名称")]
        [JsonProperty("param_name"), global::YLFramework.Excel.ExcelColumnName("param_name")] public string paramName;
        /// <summary>数值条件的比较运算符，布尔条件忽略此字段。</summary>
        [Tooltip("比较方式")]
        public CompareType compareType;
        /// <summary>比较目标。整数与布尔条件对两侧调用 Mathf.RoundToInt 后判断，布尔目标使用 0 或 1。</summary>
        [Tooltip("目标值")]
        public float target;


        private bool _isMet = false;

        private int _paramNameHash;
        [NonSerialized] private MissionParameter _parameter;
        [NonSerialized] private IUnregister _subscription;
        private int _version;

        #endregion

        #region 属性

        /// <summary>条件绑定的运行参数，尚未绑定或已释放时为 null。</summary>
        [JsonIgnoreAttribute]
        public MissionParameter Param => _parameter;

        /// <summary>最近一次计算或手动设置的满足标记。</summary>
        /// <remarks>直接设为 true 仅在标记变化时调用 Met，不触发进度通知，也不重新比较参数。</remarks>
        [JsonIgnoreAttribute]
        public bool IsMet
        {
            get
            {
                return _isMet;
            }
            set
            {
                if (_isMet == value)
                {
                    return;
                }

                _isMet = value;
                if (_isMet)
                {
                    Met?.Invoke();
                }
            }
        }

        /// <summary>条件进度。未绑定为 0，已绑定且满足时为 1。</summary>
        /// <remarks>
        /// 数值条件未满足时，只有 Greater 和 GreaterEqual 按当前值与非零目标的比值计算，并限制在 0 到 1。
        /// 其余未满足的数值条件返回 0。布尔条件未满足时，按两值截断为整数后是否相等返回 1 或 0。
        /// </remarks>
        [JsonIgnoreAttribute]
        public float Progress
        {
            get
            {
                if (Param == null)
                {
                    return 0;
                }

                if (IsMet)
                {
                    return 1;
                }

                switch (Param.type)
                {
                    case MissionParamType.Float:
                    case MissionParamType.Int:

                        // 其余数值比较没有连续进度，未满足时统一为 0。
                        if (compareType != CompareType.Greater && compareType != CompareType.GreaterEqual)
                        {
                            return 0;
                        }

                        if (target == 0)
                        {
                            return 0;
                        }

                        return Mathf.Clamp01(Param.Value / target);
                    case MissionParamType.Bool:
                        int currentValue = (int)Param.Value;
                        int targetValue = (int)target;
                        return currentValue == targetValue ? 1 : 0;
                }

                return 0;
            }
        }

        /// <summary>初始化时按参数名称计算的查询键。未初始化时不用于查询。</summary>
        [JsonIgnoreAttribute]
        public int ParamNameHash => _paramNameHash;

        #endregion



        #region 事件

        /// <summary>条件由未满足变为满足时同步通知。</summary>
        /// <remarks>由参数更新触发时，先通知进度，再确认条件和参数版本仍有效。直接将 IsMet 从 false 改为 true 则立即通知。</remarks>
        [field: NonSerialized]
        public event Action Met;

        /// <summary>参数变化并重算后，传入当前条件同步通知。此时已可读取新满足状态，进度数值可能未变。</summary>
        [field: NonSerialized]
        public event Action<MissionCondition> ProgressValueChanged;

        #endregion


        #region 方法

        /// <summary>解析参数名称哈希，并绑定指定配表的运行参数。</summary>
        internal void Init(IReadOnlyDictionary<int, MissionParameter> parameters)
        {
            _paramNameHash = MissionManager.StringToHash(paramName);
            parameters.TryGetValue(_paramNameHash, out var parameter);
            Bind(parameter);
        }

        /// <summary>释放旧绑定与回调，订阅新参数，并立即计算条件状态。</summary>
        internal void Bind(MissionParameter parameter)
        {
            Dispose();
            _parameter = parameter ?? throw new InvalidOperationException($"任务条件参数未登记: {paramName}");
            _subscription = parameter.RegisterChanged(UpdateState);
            UpdateState(parameter);
        }

        /// <summary>使当前版本失效，归还参数订阅并清空绑定、满足标记和条件回调。</summary>
        internal void Dispose()
        {
            _version++;
            _subscription?.Unregister();
            _subscription = null;
            _parameter = null;
            _isMet = false;
            Met = null;
            ProgressValueChanged = null;
        }


        /// <summary>按参数类型重算满足状态。先通知进度，仅在条件由未满足变为满足且本次更新仍有效时通知 Met。</summary>
        internal void UpdateState(MissionParameter parameter)
        {
            var version = _version;
            var parameterVersion = parameter.Version;
            var wasMet = _isMet;
            switch (parameter.type)
            {
                case MissionParamType.Float:

                    switch (compareType)
                    {
                        case CompareType.Greater:
                            _isMet = parameter.Value > target;
                            break;
                        case CompareType.Less:
                            _isMet = parameter.Value < target;
                            break;
                        case CompareType.GreaterEqual:
                            _isMet = parameter.Value >= target;
                            break;
                        case CompareType.LessEqual:
                            _isMet = parameter.Value <= target;
                            break;
                        case CompareType.Equals:
                            _isMet = parameter.Value == target;
                            break;
                        case CompareType.NotEquals:
                            _isMet = parameter.Value != target;
                            break;
                    }

                    break;
                case MissionParamType.Int:

                    float roundedValue = Mathf.RoundToInt(parameter.Value);
                    float roundedTarget = Mathf.RoundToInt(target);

                    switch (compareType)
                    {
                        case CompareType.Greater:
                            _isMet = roundedValue > roundedTarget;
                            break;
                        case CompareType.Less:
                            _isMet = roundedValue < roundedTarget;
                            break;
                        case CompareType.Equals:
                            _isMet = roundedValue == roundedTarget;
                            break;
                        case CompareType.NotEquals:
                            _isMet = roundedValue != roundedTarget;
                            break;

                        case CompareType.GreaterEqual:
                            _isMet = roundedValue >= roundedTarget;
                            break;

                        case CompareType.LessEqual:
                            _isMet = roundedValue <= roundedTarget;
                            break;
                    }

                    break;
                case MissionParamType.Bool:
                    _isMet = Mathf.RoundToInt(parameter.Value) == Mathf.RoundToInt(target);
                    break;
            }
            // 先写满足状态供进度回调读取；回调重绑条件或改写参数后不再发送旧值的满足通知。
            ProgressValueChanged?.Invoke(this);
            if (version == _version && parameterVersion == parameter.Version && _isMet && !wasMet)
            {
                Met?.Invoke();
            }
        }

        /// <summary>仅清除满足标记，不解绑参数，也不重新计算或发送进度通知。</summary>
        internal void Reset()
        {
            IsMet = false;
        }

        #endregion

    }

}

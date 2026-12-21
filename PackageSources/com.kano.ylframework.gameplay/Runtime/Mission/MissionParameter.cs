using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using YLFramework.Events;
using YLFramework.Foundation;

namespace YLFramework.Mission
{
    /// <summary>选择管理器读写入口和任务条件的比较规则。</summary>
    public enum MissionParamType
    {
        /// <summary>以浮点数参与比较的参数。</summary>
        [InspectorName(nameof(Float))]
        Float,
        /// <summary>底层以浮点数保存，条件比较前用 Mathf.RoundToInt 取整，中点取偶数。</summary>
        [InspectorName(nameof(Int))]
        Int,
        /// <summary>由管理器以 0 和 1 表达假、真的参数。</summary>
        [InspectorName(nameof(Bool))]
        Bool
    }

    /// <summary>
    /// 任务共享参数，保存配置约束、运行值及条件和业务通知。
    /// </summary>
    /// <remarks>管理器复制配置后持有运行参数；写入限制由管理器执行，直接设置 Value 不检查这些限制。</remarks>
    [Serializable]
    public class MissionParameter
    {

        #region 字段

        /// <summary>当前任务配表内唯一的参数名。条件按名称引用，登记期间保持不变。</summary>
        [Tooltip("参数名称")]
        [Header("参数名称")]
        [YLFramework.Excel.ExcelScriptableObjectId]
        public string name;

        /// <summary>决定读写入口和比较规则。改变定义后须重新登记才能更新运行副本。</summary>
        [Tooltip("参数类型")]
        [Header("参数类型")]
        public MissionParamType type;

        [Tooltip("当前参数的值")]
        private float _value = 0;

        /// <summary>通过管理器写入时，要求同配表中至少有一个引用此参数的任务正在执行。</summary>
        [Tooltip("开启后，通过 MissionManager 写入时，同配表中须有至少一个引用此参数的任务正在执行。")]
        [Header("仅在任务执行中设置")]
        [JsonProperty("only_can_set_in_progress"), global::YLFramework.Excel.ExcelColumnName("only_can_set_in_progress")] public bool onlySetInProgress = true;

        /// <summary>通过管理器写入时，要求目标值严格大于当前值。</summary>
        [Tooltip("开启后，MissionManager 只写入严格大于当前值的目标值。")]
        [Header("仅允许增大值")]
        [JsonProperty("only_can_set_larger"), global::YLFramework.Excel.ExcelColumnName("only_can_set_larger")] public bool onlySetLarger = false;

        /// <summary>在参数列表和条件选择器中展示或搜索的说明。</summary>
        [Tooltip("参数描述")]
        [Header("参数描述")]
        [TextArea]
        [JsonProperty("des"), global::YLFramework.Excel.ExcelColumnName("des")] public string description;

        // 字符串条目随配置复制，任务运行值和订阅则另行初始化。
        [SerializeField]
        [Tooltip("自定义数据")]
        [Header("自定义数据")]
        [JsonProperty("custom_data"), global::YLFramework.Excel.ExcelColumnName("custom_data")]
        private List<string> customData = new List<string>();
        #endregion

        #region 事件

        [NonSerialized] private EventChannel<MissionParameter> _changes;
        private int _version;
        /// <summary>用于识别参数更新或重置后旧通知的版本。</summary>
        internal int Version => _version;
        /// <summary>登记条件使用的内部通知，返回需由条件释放的订阅凭据。</summary>
        internal IUnregister RegisterChanged(Action<MissionParameter> callback) => (_changes ??= new EventChannel<MissionParameter>()).Register(callback);

        /// <summary>内部条件通知返回后，以当前参数为实参同步通知业务监听者。</summary>
        /// <remarks>若其间发生另一次会推进版本的写入或重置，则跳过旧通知。订阅方退出时应退订，重置时会清空委托。</remarks>
        [Tooltip("值改变的事件")]
        [JsonIgnore]
        public Action<MissionParameter> ValueChanged;
        #endregion


        #region 属性

        /// <summary>当前运行值。直接赋值绕过管理器的类型、任务状态和增量限制。</summary>
        /// <remarks>值不变时不通知。值变化后先同步通知条件，再尝试通知业务监听者。</remarks>
        public float Value
        {
            get
            {
                return _value;
            }
            set
            {
                if (this._value.Equals(value))
                {
                    return;
                }

                var version = ++_version;
                this._value = value;
                _changes?.TriggerAll(this);
                if (version == _version)
                {
                    ValueChanged?.Invoke(this);
                }
            }
        }


        #endregion


        #region 方法

        /// <summary>使旧通知失效并清空全部订阅，将运行值静默归零，保留配置。</summary>
        internal void Reset()
        {
            _version++;
            ValueChanged = null;
            _changes?.Dispose();
            _changes = null;
            _value = 0;
        }

        /// <summary>独立复制配置与自定义数据，不复制运行值、监听或通知状态。</summary>
        /// <returns>保留名称、类型和写入约束的新参数。自定义字符串列表独立，运行值为零且无订阅。</returns>
        public MissionParameter CloneConfiguration()
        {
            var clone = (MissionParameter)MemberwiseClone();
            clone._value = 0;
            clone.ValueChanged = null;
            clone._changes = null;
            clone._version = 0;
            clone.customData = customData == null ? new List<string>() : new List<string>(customData);
            return clone;
        }

        /// <summary>在自定义字符串列表中检查完全匹配的条目。</summary>
        /// <param name="customData">要查找的字符串，区分大小写。</param>
        /// <returns>存在匹配时为 true。输入为 null、空字符串或列表缺失时为 false。</returns>
        public bool ContainsCustomData(string customData)
        {
            if (string.IsNullOrEmpty(customData))
            {
                return false;
            }

            if (this.customData == null || this.customData.Count == 0)
            {
                return false;
            }

            return this.customData.Contains(customData);
        }



        /// <summary>直接保存运行值，不推进版本、不通知订阅，也不重算条件状态。</summary>
        /// <param name="v">直接写入的浮点值，忽略参数类型和管理器的写入限制。</param>
        public void SetValueWithoutNotify(float v)
        {
            this._value = v;
        }

        #endregion

    }

}

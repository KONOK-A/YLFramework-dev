using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Foundation;

namespace YLFramework.Skill
{
    /// <summary>保存技能图标的资源地址，不触发加载。</summary>
    [Serializable]
    public class IconInfo
    {
        /// <summary>资源地址中首个斜杠之前的项目标识。</summary>
        public string projectName;
        /// <summary>图标在该项目内的资源路径。</summary>
        public string iconName;
    }

    /// <summary>定义技能初始状态、并行规则和运行脚本，作为技能配表中的条目。</summary>
    /// <remarks>资产保存定义；管理器装备时复制本对象，SkillBase 再将计时和取消等设置复制为可变运行状态。</remarks>
    public class SkillConfigData : ScriptableObject
    {

        /// <summary>定义所属配表；运行副本也保留该归属，供移除配表时定位技能。</summary>
        [Tooltip("当前数据所在的配表")]
        [Header("当前数据所在的配表")]

        [YLFramework.Excel.ExcelIgnore]
        public SkillsConfig parent;

        /// <summary>技能 ID，管理器要求在所有已登记配表间唯一。</summary>
        [Tooltip("技能ID(唯一标识,不可重复)")]
        [Header("技能ID(唯一标识,不可重复)")]

        public int id;
        /// <summary>技能显示名称，不作为运行实例的字典键。</summary>
        [Tooltip("技能名称")]
        [Header("技能名称")]
        [global::YLFramework.Excel.ExcelColumnName("skill_name")] public string skillName;

        /// <summary>技能图标的资源定位信息。</summary>
        [Tooltip("技能图标")]
        [Header("技能图标")]

        public IconInfo icon = new IconInfo();
        /// <summary>初始化运行冷却时长，单位为秒；释放结束后才开始推进冷却。</summary>
        [Tooltip("冷却时间")]
        [Header("冷却时间")]
        [global::YLFramework.Excel.ExcelColumnName("cooling_time")] public float cooldownSeconds;
        /// <summary>初始化运行持续时长，单位为秒；达到后仍需技能完成检查通过。</summary>
        [Tooltip("持续时间")]
        [Header("持续时间")]
        public float duration;
        /// <summary>允许并行释放的技能 ID；运行判定允许双方任一列表声明对方。</summary>
        [Tooltip("同一宿主的两个技能，任一方配置对方的 ID 即可通过同时释放检查。同 ID 的技能不能同时释放。")]
        [Header("可同时释放的技能")]

        [global::YLFramework.Excel.ExcelColumnName("canbe_released_at_the_same_time")] public List<int> simultaneousSkillIds = new List<int>();
        /// <summary>初始化主动取消开关，仅约束 Cancel，不阻止强制 Interrupt。</summary>
        [Tooltip("开启后，Cancel() 可取消正在释放的技能。Interrupt() 强制中断，独立于此开关。")]
        [Header("允许主动取消")]
        [global::YLFramework.Excel.ExcelColumnName("active_cancellation")] public bool allowCancellation;

        /// <summary>供业务和作者工具显示的技能说明。</summary>
        [Tooltip("技能描述")]
        [Header("技能描述")]
        [TextArea(3, 8)]
        public string description;

        /// <summary>运行技能类型全名，须能解析为带公共无参构造器的非抽象 SkillBase 派生类。</summary>
        [Tooltip("技能类名称(含命名空间)")]

        [global::YLFramework.Excel.ExcelColumnName("skill_class_full_name")] public string skillClassFullName;

        /// <summary>供编辑器定位技能脚本的 GUID，运行时类型解析使用类型全名。</summary>
        [Tooltip("技能类脚本guid")]
        [HideInInspector]
        [YLFramework.Excel.ExcelIgnore]
        public string skillClassGuid;

    }
}

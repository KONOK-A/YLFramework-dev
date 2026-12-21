using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Foundation;

namespace YLFramework.Mission
{
    /// <summary>保存任务图标的项目地址，不主动加载资源。</summary>
    [Serializable]
    public class IconInfo
    {
        /// <summary>图标资源所属的项目标识。</summary>
        [Tooltip("资源模块名称")]
        public string projectName;
        /// <summary>图标在资源项目内的路径。</summary>
        [Tooltip("图标名称")]
        public string iconName;
    }

    /// <summary>描述一项任务奖励，业务自行决定发放时机和领取记录。</summary>
    [Serializable]
    public class RewardInfo
    {
        /// <summary>业务识别奖励物品的 ID。</summary>
        [Tooltip("奖励物品ID")]
        public int id;

        /// <summary>该物品的配置数量，框架不校验可发放范围。</summary>
        [Tooltip("奖励物品数量")]
        public int count;
    }

    /// <summary>任务配表中的单项定义，用于创建运行任务。</summary>
    /// <remarks>资产保存任务定义；管理器为每个运行任务复制本对象和条件，奖励列表本身不执行发奖。</remarks>
    [Serializable]
    public class MissionConfigData : ScriptableObject
    {


        /// <summary>所属配表。运行副本仍指向登记时的源根。</summary>
        [Tooltip("当前数据所在的配表")]
        [Header("当前数据所在的配表")]
        [YLFramework.Excel.ExcelIgnore]

        public MissionsConfig parent;

        /// <summary>任务 ID，在所属配表内唯一。</summary>
        [Tooltip("任务ID(唯一标识,不可重复)")]

        public int id;

        /// <summary>任务显示名称，不参与运行实例的查找。</summary>
        [Tooltip("任务名称")]
        [Header("任务名称")]
        [global::YLFramework.Excel.ExcelColumnName("mission_name")] public string missionName;

        /// <summary>任务图标的资源地址。</summary>
        [Tooltip("任务图标")]

        public IconInfo icon = new IconInfo();

        /// <summary>供界面展示和编辑器搜索的任务说明。</summary>
        [Tooltip("任务描述")]
        [Header("任务描述")]
        [TextArea(3, 8)]
        public string description;


        /// <summary>任务执行中且列表非空时，所有条件满足才会自动完成。</summary>
        [Tooltip("完成任务的条件")]

        public List<MissionCondition> conditions = new List<MissionCondition>();

        /// <summary>任务的奖励定义列表，完成时不会自动发放。</summary>
        [Tooltip("任务完成的奖励")]
        [Header("任务完成的奖励")]
        public List<RewardInfo> rewards = new List<RewardInfo>();


        /// <summary>编辑器定位运行任务脚本的 GUID。</summary>
        [Tooltip("任务类型文件对应的guid")]
        [HideInInspector]
        [YLFramework.Excel.ExcelIgnore]
        public string missionTypeGuid;

        /// <summary>运行任务类型全名，可用 MissionBase 或有公开无参构造函数的具体派生类。</summary>
        [Tooltip("任务类全名称")]

        [global::YLFramework.Excel.ExcelColumnName("mission_type_class_fullname")] public string missionTypeClassFullName;

        /// <summary>是否在条件触发完成后重置未被同表其他执行中任务使用的参数。默认开启。</summary>
        /// <remarks>由条件满足驱动完成时，在状态通知后尝试归零；直接将任务状态设为 Completed 不执行这段重置。</remarks>
        [Tooltip("任务完成后是否重置参数(该参数在没有其他正在执行中的任务引用的情况下,默认:true)")]
        [Header("任务完成后是否重置参数(该参数在没有其他正在执行中的任务引用的情况下,默认:true)")]
        [global::YLFramework.Excel.ExcelColumnName("reset_param_on_completed")] public bool resetParamOnCompleted = true;

    }
}

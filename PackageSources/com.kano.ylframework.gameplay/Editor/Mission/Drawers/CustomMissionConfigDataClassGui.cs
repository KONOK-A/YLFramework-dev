using System.Collections.Generic;
using UnityEditor;
using YLFramework.Attributes;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>为任务配置选择运行脚本，同步类型全名与 GUID。</summary>
    public class CustomMissionConfigDataClassGui : CustomPropertyGui
    {
        private readonly DomainScriptField _field = new();

        /// <summary>为任务定义选择运行脚本并同步更新 GUID。</summary>
        /// <param name="classFullNameProperty">保存运行类型全名的字段。</param>
        public override void OnPropertyGui(SerializedProperty classFullNameProperty) =>
            _field.Draw(classFullNameProperty, nameof(MissionConfigData.missionTypeGuid),
                typeof(MissionBase), "任务", "清除绑定");

        /// <summary>列出派生脚本，保留抽象类型。</summary>
        /// <returns>派生脚本新列表。可直接绑定的基类 MissionBase 本身不在其中。</returns>
        public static List<MonoScript> GetAllMissionTypes() => DomainScriptIndex.DerivedScripts(typeof(MissionBase));

        /// <summary>打开 GUID 对应的资产。</summary>
        /// <param name="guid">目标资产的 GUID。没有对应路径时不执行打开操作。</param>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>定位 GUID 对应的资产。</summary>
        /// <param name="guid">要在 Project 中选中的资产 GUID。无法解析路径时保留当前选择。</param>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}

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

        /// <inheritdoc />
        public override void OnPropertyGui(SerializedProperty classFullNameProperty) =>
            _field.Draw(classFullNameProperty, nameof(MissionConfigData.missionTypeGuid),
                typeof(MissionBase), "任务", "清除绑定");

        /// <summary>列出派生脚本，保留抽象类型。</summary>
        public static List<MonoScript> GetAllMissionTypes() => DomainScriptIndex.DerivedScripts(typeof(MissionBase));

        /// <summary>打开 GUID 对应的资产。</summary>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>定位 GUID 对应的资产。</summary>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}

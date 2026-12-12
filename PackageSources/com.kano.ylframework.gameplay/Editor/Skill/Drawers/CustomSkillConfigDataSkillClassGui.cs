using System.Collections.Generic;
using UnityEditor;
using YLFramework.Attributes;
using YLFramework.Editor.Domain;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{
    /// <summary>为技能配置选择运行脚本，同步类型全名与 GUID。</summary>
    public class CustomSkillConfigDataSkillClassGui : CustomPropertyGui
    {
        private readonly DomainScriptField _field = new();

        /// <inheritdoc />
        public override void OnPropertyGui(SerializedProperty skillClassFullNameProperty) =>
            _field.Draw(skillClassFullNameProperty, nameof(SkillConfigData.skillClassGuid),
                typeof(SkillBase), "技能", null);

        /// <summary>列出派生脚本，保留抽象类型。</summary>
        public static List<MonoScript> GetAllStatesType() => DomainScriptIndex.DerivedScripts(typeof(SkillBase));

        /// <summary>打开 GUID 对应的资产。</summary>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>定位 GUID 对应的资产。</summary>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}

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

        /// <summary>绘制技能运行脚本的选择和定位控件，选择后同时更新类型全名和 GUID。</summary>
        /// <param name="skillClassFullNameProperty">技能定义中的运行类型全名字段。</param>
        public override void OnPropertyGui(SerializedProperty skillClassFullNameProperty) =>
            _field.Draw(skillClassFullNameProperty, nameof(SkillConfigData.skillClassGuid),
                typeof(SkillBase), "技能", null);

        /// <summary>列出派生脚本，保留抽象类型。</summary>
        /// <returns>对应 SkillBase 派生类的脚本新列表，未按公开构造函数过滤。</returns>
        public static List<MonoScript> GetAllStatesType() => DomainScriptIndex.DerivedScripts(typeof(SkillBase));

        /// <summary>打开 GUID 对应的资产。</summary>
        /// <param name="guid">目标资产的 GUID。没有对应路径时不执行打开操作。</param>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>定位 GUID 对应的资产。</summary>
        /// <param name="guid">要在 Project 中选中的资产 GUID。无法解析路径时保留当前选择。</param>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}

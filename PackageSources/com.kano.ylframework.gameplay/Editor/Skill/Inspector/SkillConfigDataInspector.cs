using UnityEditor;
using YLFramework.Editor.Domain;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{
    /// <summary>技能条目及派生数据的原生只读 Inspector。配置窗口负责编辑源定义。</summary>
    [CustomEditor(typeof(SkillConfigData), true)]
    public class SkillConfigDataInspector : UnityEditor.Editor
    {
        private static SkillConfigDataInspector _instance;

        /// <summary>按需创建并返回共享的 Inspector 实例，调用方无需销毁该实例。</summary>
        public static SkillConfigDataInspector Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = CreateInstance<SkillConfigDataInspector>();
                }

                return _instance;
            }
        }

        /// <summary>在普通资产 Inspector 中以禁用状态绘制默认数据。</summary>
        public override void OnInspectorGUI() => DomainInspectorFields.DrawReadOnly(serializedObject);
    }
}

using UnityEditor;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>任务条目及派生数据的只读 Inspector。编辑和选择条件参数由任务配置窗口负责。</summary>
    [CustomEditor(typeof(MissionConfigData), true)]
    public class MissionConfigDataInspector : UnityEditor.Editor
    {
        private static MissionConfigDataInspector _instance;

        /// <summary>按需创建共享的 Inspector 实例。调用方不负责销毁。</summary>
        public static MissionConfigDataInspector Instance
        {
            get
            {
                if (!_instance)
                {
                    _instance = CreateInstance<MissionConfigDataInspector>();
                }

                return _instance;
            }
        }

        /// <summary>在普通资产 Inspector 中只读显示任务定义。请在任务配置窗口编辑。</summary>
        public override void OnInspectorGUI() => DomainInspectorFields.DrawReadOnly(serializedObject);
    }
}

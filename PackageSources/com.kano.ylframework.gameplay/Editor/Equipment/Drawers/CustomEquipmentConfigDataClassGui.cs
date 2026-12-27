using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Foundation;
using YLFramework.Attributes;
using YLFramework.Equipment;
using YLFramework.Editor.Domain;
namespace YLFramework.Editor.Equipment
{
    /// <summary>为 Script 模式选择普通装备类，维护类型全名、脚本 GUID 并展示绑定诊断。</summary>
    internal sealed class CustomEquipmentConfigDataClassGui : CustomPropertyGui
    {
        /// <summary>仅在 Script 模式列出可构造装备类，按类型全名排序并提供脚本打开入口。</summary>
        public override void OnPropertyGui(SerializedProperty property)
        {
            using var mode = property.serializedObject.FindProperty(nameof(EquipmentConfigData.equipmentType));
            if (mode.intValue != (int)EquipmentType.Script)
            {
                return;
            }

            string fullName = property.stringValue;
            var type = AssemblyTool.GetType(fullName);
            var content = new GUIContent(type?.Name ?? (string.IsNullOrEmpty(fullName) ? "选择装备类" : "装备类未找到"),
                string.IsNullOrEmpty(fullName) ? "选择可实例化的 IEquipment 类型。" : fullName);
            var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("运行脚本"));
            if (EditorGUI.DropdownButton(rect, content, FocusType.Keyboard, EditorStyles.popup))
            {
                ShowMenu(rect, (EquipmentConfigData)property.serializedObject.targetObject, type);
            }
            if (!ScriptBindController.IsEquipmentType(type))
            {
                string message = string.IsNullOrEmpty(fullName) ? "尚未选择装备类。" : $"无效装备类：{fullName}。";
                EditorGUILayout.HelpBox(message + "请选择有 public 无参构造函数的 IEquipment 类。", MessageType.Error);
            }

            using var guidProperty = property.serializedObject.FindProperty(nameof(EquipmentConfigData.equipmentClassGuid));
            string guid = guidProperty.stringValue;
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid));
            if (!string.IsNullOrEmpty(guid) && !script)
            {
                EditorGUILayout.HelpBox("装备脚本 GUID 失效: " + guid, MessageType.Error);
            }

            using (new EditorGUI.DisabledScope(!script))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("打开脚本"))
                {
                    AssetDatabase.OpenAsset(script);
                }
                if (GUILayout.Button("定位脚本"))
                {
                    EditorGUIUtility.PingObject(script);
                }
            }
        }

        private static void ShowMenu(Rect rect, EquipmentConfigData data, Type currentType)
        {
            var menu = new GenericMenu();
            var types = Candidates();
            foreach (var type in types)
            {
                var selected = type;
                menu.AddItem(new GUIContent(selected.FullName), currentType == selected, () => BindType(data, selected));
            }
            if (types.Length == 0)
            {
                menu.AddDisabledItem(new GUIContent("没有可用的 IEquipment 实现类"));
            }
            menu.DropDown(rect);
        }

        internal static Type[] Candidates() =>
            TypeCache.GetTypesDerivedFrom<IEquipment>().Where(ScriptBindController.IsEquipmentType)
                .OrderBy(type => type.FullName, StringComparer.Ordinal).ToArray();

        internal static bool BindType(EquipmentConfigData data, Type type)
        {
            // 菜单回调可能在绘制结束后执行，按原对象重建序列化上下文。
            if (!DomainRootInspectorGUI.CanEdit(data) || data.equipmentType != EquipmentType.Script ||
                EditorApplication.isPlayingOrWillChangePlaymode ||
                !ScriptBindController.IsEquipmentType(type))
            {
                return false;
            }

            using var serialized = new SerializedObject(data);
            using var name = serialized.FindProperty(nameof(EquipmentConfigData.equipmentClassFullName));
            using var guid = serialized.FindProperty(nameof(EquipmentConfigData.equipmentClassGuid));
            name.stringValue = type.FullName;
            guid.stringValue = ScriptBindController.GetScriptGuid(type);
            if (!serialized.ApplyModifiedProperties())
            {
                return false;
            }
            EquipmentConfigDataInspector.SaveEditedEntry(data);
            return true;
        }
    }
}

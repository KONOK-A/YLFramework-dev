using UnityEditor;
using UnityEngine;
using YLFramework.DataAssets;

namespace YLFramework.Editor.DataAssets
{
    /// <summary>配置条目检查器，只允许编辑由条目声明父根实际拥有的资产。</summary>
    [CustomEditor(typeof(ScriptableObjectData), true)]
    public sealed class ScriptableObjectDataInspector : UnityEditor.Editor
    {
        private bool _showBasic = true;
        private bool _showCustom = true;

        /// <summary>显示只读父根，校验所有权后编辑身份与序列化字段，并使相关根索引失效。</summary>
        public override void OnInspectorGUI()
        {
            var data = (ScriptableObjectData)target;
            bool canEdit = ScriptableObjectConfigsController.CanEditEntry(data.parent, data);
            if (!canEdit)
            {
                string reason = ScriptableObjectConfigsController.IsOwned(data.parent, data)
                    ? "当前配表或条目只读。"
                    : "无法确认此资产由其所属配表管理。当前 Inspector 只读。";
                EditorGUILayout.HelpBox(reason, MessageType.Warning);
            }
            DrawFields(serializedObject, canEdit, ref _showBasic, ref _showCustom);
        }

        internal static void DrawFields(SerializedObject fields, bool canEdit, ref bool showBasic, ref bool showCustom)
        {
            fields.Update();
            var data = (ScriptableObjectData)fields.targetObject;
            showBasic = EditorGUILayout.BeginFoldoutHeaderGroup(showBasic, "基础信息");
            EditorGUILayout.EndFoldoutHeaderGroup();
            if (showBasic)
            {
                using (new EditorGUI.DisabledScope(!canEdit))
                {
                    DrawIdentity(fields, data, canEdit);
                }
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.ObjectField("所属配表", data.parent, typeof(ScriptableObjectConfigs), false);
                }
                using var icon = fields.FindProperty(nameof(ScriptableObjectData.icon));
                using var description = fields.FindProperty(nameof(ScriptableObjectData.description));
                if (canEdit)
                {
                    EditorGUILayout.PropertyField(icon, new GUIContent("图标", icon.tooltip), true);
                    EditorGUILayout.PropertyField(description, new GUIContent("说明", description.tooltip), true);
                }
                else
                {
                    DrawReadOnlyProperty(icon, "图标");
                    EditorGUILayout.LabelField("说明");
                    using var readOnly = new EditorGUI.DisabledScope(true);
                    EditorGUILayout.TextArea(description.stringValue ?? string.Empty, GUILayout.MinHeight(45));
                }
            }

            DrawCustomFields(fields, canEdit, ref showCustom);
            if (canEdit && fields.ApplyModifiedProperties() && data.parent)
            {
                data.parent.ClearCache();
            }
        }

        private static void DrawIdentity(SerializedObject fields, ScriptableObjectData data, bool canEdit)
        {
            EditorGUI.BeginChangeCheck();
            string name = EditorGUILayout.DelayedTextField("名称", data.configName);
            int id = EditorGUILayout.DelayedIntField("ID", data.id);
            if (!EditorGUI.EndChangeCheck() || !canEdit)
            {
                return;
            }
            try
            {
                ScriptableObjectConfigsController.RenameData(data.parent, data, id, name);
                // 标识由控制器直接写入资产，继续绘制其他字段前先让序列化视图读取新值。
                fields.Update();
            }
            catch (System.InvalidOperationException error)
            {
                EditorUtility.DisplayDialog("修改条目名称或 ID 失败", error.Message, "关闭");
            }
        }

        private static void DrawCustomFields(SerializedObject fields, bool canEdit, ref bool showCustom)
        {
            using var property = fields.GetIterator();
            bool enterChildren = true;
            bool drawHeader = true;
            while (property.NextVisible(enterChildren))
            {
                enterChildren = false;
                if (!IsCustomField(property))
                {
                    continue;
                }

                if (drawHeader)
                {
                    EditorGUILayout.Space(8);
                    showCustom = EditorGUILayout.BeginFoldoutHeaderGroup(showCustom, "自定义属性");
                    EditorGUILayout.EndFoldoutHeaderGroup();
                    if (!showCustom)
                    {
                        return;
                    }
                    drawHeader = false;
                }
                if (canEdit)
                {
                    EditorGUILayout.PropertyField(property, true);
                }
                else
                {
                    DrawReadOnlyProperty(property);
                }
            }
        }

        internal static bool IsCustomField(SerializedProperty property) =>
            property.propertyPath is not ("m_Script" or nameof(ScriptableObjectData.parent) or nameof(ScriptableObjectData.id)
                or nameof(ScriptableObjectData.configName) or nameof(ScriptableObjectData.icon) or nameof(ScriptableObjectData.description));

        // 外部资产仅展示序列化值，避免调用用户定义的 PropertyDrawer。
        internal static void DrawReadOnlyProperty(SerializedProperty property, string name = null)
        {
            name ??= property.propertyPath switch
            {
                "icon.projectName" => "Project ID",
                "icon.iconName" => "项目内路径",
                _ => property.displayName
            };
            var label = new GUIContent(name, property.tooltip);
            bool hasChildren = property.hasVisibleChildren && (property.isArray ||
                property.propertyType == SerializedPropertyType.Generic ||
                property.propertyType == SerializedPropertyType.ManagedReference);
            if (hasChildren)
            {
                property.isExpanded = EditorGUILayout.Foldout(property.isExpanded, label, true);
                if (property.isExpanded)
                {
                    using var indent = new EditorGUI.IndentLevelScope();
                    using var child = property.Copy();
                    using var end = property.GetEndProperty();
                    bool enterChildren = true;
                    while (child.NextVisible(enterChildren) && !SerializedProperty.EqualContents(child, end))
                    {
                        enterChildren = false;
                        DrawReadOnlyProperty(child);
                    }
                }
                return;
            }

            using var readOnly = new EditorGUI.DisabledScope(true);
            switch (property.propertyType)
            {
                case SerializedPropertyType.ObjectReference:
                    EditorGUILayout.ObjectField(label, property.objectReferenceValue, typeof(Object), true);
                    return;
                case SerializedPropertyType.Boolean:
                    EditorGUILayout.Toggle(label, property.boolValue);
                    return;
                case SerializedPropertyType.Color:
                    EditorGUILayout.ColorField(label, property.colorValue);
                    return;
                case SerializedPropertyType.AnimationCurve:
                    EditorGUILayout.CurveField(label, property.animationCurveValue);
                    return;
                case SerializedPropertyType.Gradient:
                    EditorGUILayout.GradientField(label, property.gradientValue);
                    return;
            }

            EditorGUILayout.TextField(label, ReadOnlyText(property));
        }

        internal static string ReadOnlyText(SerializedProperty property) =>
            property.propertyType switch
            {
                SerializedPropertyType.Integer or SerializedPropertyType.Float => property.boxedValue?.ToString(),
                SerializedPropertyType.String => property.stringValue,
                SerializedPropertyType.Boolean => property.boolValue.ToString(),
                SerializedPropertyType.Color => property.colorValue.ToString(),
                SerializedPropertyType.Character => ((char)property.intValue).ToString(),
                SerializedPropertyType.Enum => GetEnumLabel(property),
                SerializedPropertyType.Vector2 => property.vector2Value.ToString(),
                SerializedPropertyType.Vector3 => property.vector3Value.ToString(),
                SerializedPropertyType.Vector4 => property.vector4Value.ToString(),
                SerializedPropertyType.Vector2Int => property.vector2IntValue.ToString(),
                SerializedPropertyType.Vector3Int => property.vector3IntValue.ToString(),
                SerializedPropertyType.ArraySize => property.intValue.ToString(),
                SerializedPropertyType.LayerMask => property.intValue.ToString(),
                SerializedPropertyType.Rect => property.rectValue.ToString(),
                SerializedPropertyType.RectInt => property.rectIntValue.ToString(),
                SerializedPropertyType.Bounds => property.boundsValue.ToString(),
                SerializedPropertyType.BoundsInt => property.boundsIntValue.ToString(),
                SerializedPropertyType.Quaternion => property.quaternionValue.ToString(),
                SerializedPropertyType.Hash128 => property.hash128Value.ToString(),
                _ => property.type
            } ?? string.Empty;

        private static string GetEnumLabel(SerializedProperty property)
        {
            var names = property.enumDisplayNames;
            int index = property.enumValueIndex;
            return index >= 0 && index < names.Length ? names[index] : property.intValue.ToString();
        }
    }
}

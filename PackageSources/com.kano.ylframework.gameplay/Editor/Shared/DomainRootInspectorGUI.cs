using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Equipment;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Domain
{
    /// <summary>绘制配表根资产，条目的编辑交给各领域配置窗口。</summary>
    internal sealed class DomainRootInspectorGUI
    {
        private const float SectionGap = 8;
        private const float ButtonHeight = 20;
        private const float CompactWidth = 340;
        private const string TypeGuidPath = "typeScriptGuid";

        private bool _showAssetInfo;
        private bool _showEntries;
        private string _refreshMessage;
        private MessageType _refreshMessageType;

        internal void Draw<T>(SerializedObject serialized, Type baseType, string entriesPath, Action<T> open,
            bool showReferences = false, string parametersPath = null, Action<T> refresh = null) where T : Object
        {
            var root = (T)serialized.targetObject;
            serialized.UpdateIfRequiredOrScript();
            var binding = serialized.FindProperty(TypeGuidPath);
            string originalGuid = binding.stringValue;
            bool isPlayLocked = root is EquipmentsConfig && EditorApplication.isPlayingOrWillChangePlaymode;
            bool canEdit = !isPlayLocked && CanEdit(root);
            bool compact = EditorGUIUtility.currentViewWidth < CompactWidth;
            bool openRequested;
            using (new EditorGUI.DisabledScope(isPlayLocked))
            {
                openRequested = ActionButton("打开配表窗口", "在配置窗口中打开当前配表。");
            }

            DrawSection("基本信息");
            using (new EditorGUI.DisabledScope(!canEdit))
            {
                DrawDisplayName(serialized.FindProperty("displayName"), compact);
            }

            DrawSection("条目类型限制");
            DrawBinding(root, binding, baseType, canEdit, compact);

            DrawSection("配表内容");
            var entries = serialized.FindProperty(entriesPath);
            DrawEntries(entries, showReferences);
            if (parametersPath != null)
            {
                var count = serialized.FindProperty(parametersPath).arraySize;
                EditorGUILayout.LabelField("任务参数", $"{count} 项");
            }

            bool refreshRequested = false;
            if (refresh != null)
            {
                using (new EditorGUI.DisabledScope(!canEdit))
                {
                    refreshRequested = ActionButton("刷新装备条目", "从本配表的目录补入归属于它的装备条目。");
                }
            }

            if (_refreshMessage != null)
            {
                EditorGUILayout.HelpBox(_refreshMessage, _refreshMessageType);
            }
            if (root.GetType() != typeof(T))
            {
                using var disabled = new EditorGUI.DisabledScope(!canEdit);
                DrawCustomFields(serialized, entriesPath, parametersPath);
            }
            DrawAssetInfo(serialized, root, refresh != null);

            bool bindingChanged = binding.stringValue != originalGuid;
            bool hasChanges = serialized.ApplyModifiedProperties();
            if (hasChanges && bindingChanged)
            {
                AssetDatabase.SaveAssetIfDirty(root);
            }
            if (openRequested)
            {
                open(root);
            }
            if (refreshRequested)
            {
                int before = entries.arraySize;
                try
                {
                    refresh(root);
                    serialized.UpdateIfRequiredOrScript();
                    int added = entries.arraySize - before;
                    _refreshMessage = added > 0 ? $"已补入 {added} 项装备。" : "未发现可补入的装备条目。";
                    _refreshMessageType = MessageType.Info;
                }
                catch (InvalidOperationException error)
                {
                    _refreshMessage = error.Message;
                    _refreshMessageType = MessageType.Error;
                }
            }
        }

        private static void DrawCustomFields(SerializedObject serialized, string entriesPath, string parametersPath)
        {
            using var field = serialized.GetIterator();
            bool showHeading = true;
            // 只遍历顶层可见字段。列表、嵌套对象和业务绘制器的子字段交给 Unity 处理。
            for (bool enter = true; field.NextVisible(enter); enter = false)
            {
                string path = field.propertyPath;
                if (path is "m_Script" or "displayName" or TypeGuidPath || path == entriesPath || path == parametersPath)
                {
                    continue;
                }
                if (showHeading)
                {
                    DrawSection("自定义属性");
                    showHeading = false;
                }
                DomainInspectorFields.Draw(field, includeChildren: true);
            }
        }

        private static void DrawDisplayName(SerializedProperty property, bool compact)
        {
            // 根资产已有分组标题，此处只绘制实际字段，避免再显示序列化字段的 Header。
            var label = new GUIContent("显示名称", property.tooltip);
            if (compact)
            {
                EditorGUILayout.LabelField(label);
                label = GUIContent.none;
            }

            var rect = EditorGUILayout.GetControlRect(false);
            using var scope = new EditorGUI.PropertyScope(rect, label, property);
            EditorGUI.BeginChangeCheck();
            string value = EditorGUI.TextField(rect, scope.content, property.stringValue);
            if (EditorGUI.EndChangeCheck())
            {
                property.stringValue = value;
            }
        }

        private static void DrawBinding(Object root, SerializedProperty binding, Type baseType, bool canEdit, bool compact)
        {
            string path = PathForGuid(binding.stringValue);
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
            bool hasBinding = !string.IsNullOrEmpty(binding.stringValue);
            var type = baseType;
            if (hasBinding)
            {
                type = script ? script.GetClass() : null;
            }

            bool isValid = DomainTypeRules.IsConcrete(baseType, type);
            string name;
            if (!isValid)
            {
                name = "绑定失效";
            }
            else if (hasBinding)
            {
                name = type.Name;
            }
            else
            {
                name = $"默认 · {baseType.Name}";
            }

            string hint = $"默认允许 {baseType.Name} 及其可用派生类型。"
                + "选择脚本后，新建条目限于所绑定的类型及其可用派生类型。已有条目保留原类型。";
            if (isValid)
            {
                hint += "\n" + (type.FullName ?? type.Name);
            }
            if (!string.IsNullOrEmpty(path))
            {
                hint += "\n" + path;
            }
            var content = new GUIContent(name, hint);

            using (new EditorGUI.DisabledScope(!canEdit))
            {
                if (root is EquipmentsConfig)
                {
                    EditorGUILayout.LabelField(content, EditorStyles.wordWrappedLabel);
                    var label = new GUIContent("数据脚本", hint);
                    if (compact)
                    {
                        EditorGUILayout.LabelField(label);
                        label = GUIContent.none;
                    }

                    EditorGUI.BeginChangeCheck();
                    var selected = (MonoScript)EditorGUILayout.ObjectField(label, script, typeof(MonoScript), false);
                    if (EditorGUI.EndChangeCheck())
                    {
                        if (!selected || DomainTypeRules.IsConcrete(baseType, selected.GetClass()))
                        {
                            binding.stringValue = selected
                                ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(selected))
                                : "";
                        }
                        else
                        {
                            EditorUtility.DisplayDialog("数据脚本无效",
                                $"请选择 {baseType.Name} 或其可实例化的派生类型。", "确定");
                        }
                    }
                }
                else
                {
                    var button = EditorGUILayout.GetControlRect(false, ButtonHeight);
                    if (EditorGUI.DropdownButton(button, content, FocusType.Keyboard))
                    {
                        ShowBindings(button, root, baseType, binding.stringValue);
                    }
                }
            }

            if (!isValid)
            {
                string reason = type == null
                    ? "无法从绑定的脚本解析类型。请检查脚本是否存在及是否编译成功。"
                    : $"{type.FullName} 无法作为此配表的条目类型。";
                EditorGUILayout.HelpBox(reason, MessageType.Warning);
                EditorGUILayout.LabelField("GUID");
                EditorGUILayout.SelectableLabel(binding.stringValue, EditorStyles.textField,
                    GUILayout.Height(EditorGUIUtility.singleLineHeight));
                using (new EditorGUI.DisabledScope(!canEdit))
                {
                    if (ActionButton("恢复默认", "清除类型绑定，使用领域基础类型作为限制。"))
                    {
                        binding.stringValue = "";
                    }
                }
            }

            if (script)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (ActionButton("打开脚本", "用 Unity 配置的脚本编辑器打开当前脚本。"))
                    {
                        AssetDatabase.OpenAsset(script);
                    }
                    if (ActionButton("定位脚本", "在 Project 中高亮当前脚本。"))
                    {
                        EditorGUIUtility.PingObject(script);
                    }
                }
            }
        }

        private static void ShowBindings(Rect button, Object root, Type baseType, string currentGuid)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent($"默认 · {baseType.Name}"), string.IsNullOrEmpty(currentGuid),
                () => SetBinding(root, baseType, ""));
            var scripts = DomainScriptIndex.Scripts
                .Where(entry => entry.Type != baseType && DomainTypeRules.IsConcrete(baseType, entry.Type))
                .OrderBy(entry => entry.Type.FullName, StringComparer.Ordinal);
            foreach (var (guid, type) in scripts)
            {
                menu.AddItem(new GUIContent(type.FullName ?? type.Name), string.Equals(currentGuid, guid, StringComparison.Ordinal),
                    () => SetBinding(root, baseType, guid));
            }
            menu.DropDown(button);
        }

        private static void SetBinding(Object root, Type baseType, string guid)
        {
            if (!CanEdit(root))
            {
                return;
            }

            if (!string.IsNullOrEmpty(guid))
            {
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(PathForGuid(guid));
                if (!script || !DomainTypeRules.IsConcrete(baseType, script.GetClass()))
                {
                    EditorUtility.DisplayDialog("数据脚本无效", "脚本类型已变化，请重新选择。", "确定");
                    return;
                }
            }

            using var serialized = new SerializedObject(root);
            serialized.FindProperty(TypeGuidPath).stringValue = guid;
            if (serialized.ApplyModifiedProperties())
            {
                AssetDatabase.SaveAssetIfDirty(root);
            }
        }

        private void DrawEntries(SerializedProperty entries, bool showReferences)
        {
            var label = new GUIContent($"条目 · {entries.arraySize} 项", "条目由配表窗口编辑。");
            if (!showReferences || entries.arraySize == 0)
            {
                EditorGUILayout.LabelField(label);
                return;
            }

            _showEntries = EditorGUILayout.Foldout(_showEntries, label, true);
            if (!_showEntries)
            {
                return;
            }

            using (new EditorGUI.DisabledScope(true))
            {
                for (int index = 0; index < entries.arraySize; index++)
                {
                    EditorGUILayout.PropertyField(entries.GetArrayElementAtIndex(index), GUIContent.none);
                }
            }
        }

        private void DrawAssetInfo(SerializedObject serialized, Object root, bool showExcel)
        {
            _showAssetInfo = EditorGUILayout.Foldout(_showAssetInfo, "资产信息", true);
            if (!_showAssetInfo)
            {
                return;
            }

            using (new EditorGUI.DisabledScope(true))
            {
                DomainInspectorFields.Draw(serialized.FindProperty("m_Script"));
            }
            var path = AssetDatabase.GetAssetPath(root);
            if (!string.IsNullOrEmpty(path))
            {
                EditorGUILayout.SelectableLabel(path, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            }
            if (showExcel)
            {
                EditorGUILayout.LabelField("安装 Excel 包后，可从 Project 右键菜单的 YLFramework/玩法数据操作工作簿。",
                    EditorStyles.wordWrappedLabel);
            }
        }

        private static void DrawSection(string title)
        {
            EditorGUILayout.Space(SectionGap);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }

        private static bool ActionButton(string title, string tooltip) =>
            GUILayout.Button(new GUIContent(title, tooltip), GUILayout.Height(ButtonHeight));

        internal static bool CanEdit(Object root) => root && (root.hideFlags & HideFlags.NotEditable) == 0 &&
            (!EditorUtility.IsPersistent(root) || AssetDatabase.IsOpenForEdit(root));

        private static string PathForGuid(string guid) => string.IsNullOrEmpty(guid) ? "" : AssetDatabase.GUIDToAssetPath(guid);

        internal static void OpenAsset(string guid)
        {
            var path = PathForGuid(guid);
            if (!string.IsNullOrEmpty(path))
            {
                AssetDatabase.OpenAsset(AssetDatabase.LoadAssetAtPath<Object>(path));
            }
        }

        internal static void SelectAsset(string guid)
        {
            var path = PathForGuid(guid);
            if (!string.IsNullOrEmpty(path))
            {
                var asset = AssetDatabase.LoadAssetAtPath<Object>(path);
                Selection.activeObject = asset;
                EditorGUIUtility.PingObject(asset);
            }
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>编辑宿主的源配置层，逐对象报告配置问题。</summary>
    [CustomEditor(typeof(FsmController), true, isFallback = true), CanEditMultipleObjects]
    internal sealed class FsmControllerInspector : UnityEditor.Editor
    {
        internal const string LayersPath = "runtimeFsmControllerLayers";
        private const string LayerPathPrefix = LayersPath + ".Array.data[";
        private const string LayerListControl = "FsmController.LayerList";
        private const string ResetPath = "resetOnDisable";
        private const float RowInset = 2f;

        // Unity 的属性菜单只开放追加项。替换这里的写入回调，以保留原生菜单和剪贴板格式。
        private static readonly FieldInfo _menuItems = typeof(GenericMenu).GetField("m_MenuItems",
            BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly Type _menuItem = typeof(GenericMenu).GetNestedType("MenuItem", BindingFlags.NonPublic);
        private static readonly FieldInfo _menuContent = _menuItem?.GetField("content");
        private static readonly FieldInfo _menuAction = _menuItem?.GetField("func2");
        private static readonly Action<SerializedProperty> _readPropertyClipboard = GetPropertyClipboardReader();

        private static readonly GUIContent _layerHeading = new GUIContent("配置层",
            "编辑源配置。宽栏左侧填写层名，右侧绑定配置资产。多选时分别添加，选中一行后可移除。单选可排序。");
        private static readonly GUIContent _resetLabel = new GUIContent("停用时重置",
            "OnDisable 时关闭运行层、恢复默认参数并清空 Trigger。重新启用后在逻辑更新阶段启动。");

        private ReorderableList _layers;
        private bool _isLayerListOpen = true;
        private bool _isLifecycleOpen = true;
        private bool _areExtraFieldsOpen = true;

        private static bool CanGuardLayerMenu =>
            _menuItems != null && _menuContent != null && _menuAction?.FieldType == typeof(GenericMenu.MenuFunction2) &&
            _readPropertyClipboard != null;

        private void OnEnable()
        {
            _layers = new ReorderableList(serializedObject, serializedObject.FindProperty(LayersPath),
                draggable: targets.Length == 1, displayHeader: false,
                displayAddButton: true, displayRemoveButton: true);
            _layers.drawNoneElementCallback = DrawEmptyLayerList;
            _layers.elementHeightCallback = _ => CustomRuntimeFsmControllerLayer.RowHeight + RowInset * 2f;
            _layers.drawElementCallback = (rect, index, isActive, isFocused) =>
            {
                var evt = Event.current;
                if (GUI.enabled && evt.type == EventType.ContextClick && rect.Contains(evt.mousePosition))
                {
                    // 原生属性菜单会优先操作列表当前选中行。
                    _layers.Select(index);
                    BlockUnsupportedLayerMenu(evt);
                }

                rect.y += RowInset;
                rect.height = CustomRuntimeFsmControllerLayer.RowHeight;
                EditorGUI.PropertyField(rect, _layers.serializedProperty.GetArrayElementAtIndex(index), GUIContent.none);
            };
            _layers.onAddCallback = AddLayer;
            _layers.onCanRemoveCallback = list => list.IsSelected(list.index);
            _layers.onRemoveCallback = RemoveLayer;
            EditorApplication.contextualPropertyMenu += GuardLayerMenu;
        }

        private void OnDisable()
        {
            EditorApplication.contextualPropertyMenu -= GuardLayerMenu;
        }

        public override void OnInspectorGUI()
        {
            if (!target)
            {
                return;
            }

            serializedObject.UpdateIfRequiredOrScript();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"), new GUIContent("脚本"));
            }

            EditorGUILayout.Space(4f);
            var header = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight,
                EditorStyles.foldoutHeader);
            var layers = serializedObject.FindProperty(LayersPath);
            bool pasteLayers = false;
            using (var group = new EditorGUI.PropertyScope(header, _layerHeading, layers))
            {
                // 折叠状态属于当前面板，混合值由具体字段绘制。
                EditorGUI.showMixedValue = false;
                GUI.SetNextControlName(LayerListControl);
                _isLayerListOpen = EditorGUI.BeginFoldoutHeaderGroup(header, _isLayerListOpen, group.content);
                EditorGUI.EndFoldoutHeaderGroup();
                var evt = Event.current;
                if (GUI.enabled && evt.type == EventType.ContextClick && header.Contains(evt.mousePosition))
                {
                    BlockUnsupportedLayerMenu(evt);
                }
                else if (GUI.enabled && evt.commandName == "Paste" &&
                         (evt.type is EventType.ValidateCommand or EventType.ExecuteCommand) &&
                         GUI.GetNameOfFocusedControl() == LayerListControl)
                {
                    pasteLayers = evt.type == EventType.ExecuteCommand;
                    evt.Use();
                }
            }

            if (pasteLayers)
            {
                PasteLayerProperty(LayersPath);
            }

            if (_isLayerListOpen)
            {
                _layers.DoLayoutList();
            }

            if (DrawSection("生命周期", ref _isLifecycleOpen))
            {
                DrawResetToggle(serializedObject.FindProperty(ResetPath));
            }

            DrawExtraFields();
            serializedObject.ApplyModifiedProperties();
            DrawDiagnostics();
        }

        private static Action<SerializedProperty> GetPropertyClipboardReader()
        {
            var clipboard = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.Clipboard");
            var reader = clipboard?.GetMethod("GetSerializedProperty", new[] { typeof(SerializedProperty) });
            return reader?.ReturnType == typeof(void)
                ? (Action<SerializedProperty>)reader.CreateDelegate(typeof(Action<SerializedProperty>))
                : null;
        }

        private static void BlockUnsupportedLayerMenu(Event evt)
        {
            if (!CanGuardLayerMenu)
            {
                evt.Use();
                CustomRuntimeFsmControllerLayer.ShowLayerMessage("当前 Unity 版本无法安全处理配置层属性菜单。");
            }
        }

        private void GuardLayerMenu(GenericMenu menu, SerializedProperty property) =>
            GuardLayerMenu(menu, property, ReadLayerClipboard);

        private void GuardLayerMenu(GenericMenu menu, SerializedProperty property, Action<SerializedProperty> readClipboard)
        {
            if (!CanGuardLayerMenu || !this || !target || !ReferenceEquals(property.serializedObject, serializedObject))
            {
                return;
            }

            string path = property.propertyPath;
            bool isLayerPath = path.StartsWith(LayerPathPrefix, StringComparison.Ordinal);
            bool isLayer = isLayerPath && path.EndsWith("]", StringComparison.Ordinal);
            if (path != LayersPath && !isLayer && !(isLayerPath && path.EndsWith("].name", StringComparison.Ordinal)))
            {
                return;
            }

            string paste = L10n.Tr("Paste");
            string duplicate = L10n.Tr("Duplicate Array Element");
            foreach (var item in (IList)_menuItems.GetValue(menu))
            {
                if (_menuContent.GetValue(item) is not GUIContent content ||
                    _menuAction.GetValue(item) is not GenericMenu.MenuFunction2)
                {
                    continue;
                }

                if (content.text == paste)
                {
                    _menuAction.SetValue(item, (GenericMenu.MenuFunction2)(_ => PasteLayerProperty(path, readClipboard)));
                }
                else if (isLayer && content.text == duplicate &&
                         int.TryParse(path.Substring(LayerPathPrefix.Length, path.Length - LayerPathPrefix.Length - 1),
                             out int index))
                {
                    _menuAction.SetValue(item, (GenericMenu.MenuFunction2)(_ => DuplicateLayer(path, index)));
                }
            }
        }

        private static void ReadLayerClipboard(SerializedProperty property)
        {
            if (property.propertyType == SerializedPropertyType.String)
            {
                property.stringValue = EditorGUIUtility.systemCopyBuffer;
            }
            else
            {
                _readPropertyClipboard(property);
            }
        }

        private void PasteLayerProperty(string path) => PasteLayerProperty(path, ReadLayerClipboard);

        private void PasteLayerProperty(string path, Action<SerializedProperty> readClipboard)
        {
            if (!CanGuardLayerMenu)
            {
                CustomRuntimeFsmControllerLayer.ShowLayerMessage("当前 Unity 版本无法安全粘贴配置层。");
                return;
            }

            bool changed = EditLayerProperty(path, "粘贴状态机配置层", property =>
            {
                readClipboard(property);

                if (property.propertyType == SerializedPropertyType.String)
                {
                    return CustomRuntimeFsmControllerLayer.ValidateLayerName(property, property.stringValue);
                }

                if (!property.serializedObject.hasModifiedProperties)
                {
                    return null;
                }

                if (property.isArray)
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < property.arraySize; i++)
                    {
                        string name = property.GetArrayElementAtIndex(i).FindPropertyRelative("name").stringValue;
                        if (string.IsNullOrWhiteSpace(name))
                        {
                            return $"第 {i + 1} 层缺少层名。";
                        }

                        if (!names.Add(name))
                        {
                            return $"粘贴的配置中存在重名层「{name}」。";
                        }
                    }

                    return null;
                }

                var layerName = property.FindPropertyRelative("name");
                return CustomRuntimeFsmControllerLayer.ValidateLayerName(layerName, layerName.stringValue);
            });

            if (changed && path == LayersPath)
            {
                _layers.ClearSelection();
            }
        }

        private void DuplicateLayer(string path, int index)
        {
            if (EditLayerProperty(path, "复制状态机配置层", layer =>
                {
                    var layers = layer.serializedObject.FindProperty(LayersPath);
                    string name = NextLayerName(layers);
                    if (!layer.DuplicateCommand())
                    {
                        return "无法复制当前配置层。";
                    }

                    layers.GetArrayElementAtIndex(index + 1).FindPropertyRelative("name").stringValue = name;
                    return null;
                }))
            {
                _layers.Select(index + 1);
            }
        }

        private bool EditLayerProperty(string path, string undoName, Func<SerializedProperty, string> stageEdit)
        {
            if (!this || !target)
            {
                return false;
            }

            var pending = new List<SerializedObject>(targets.Length);
            try
            {
                // 先在各宿主的序列化缓冲中验证，任一宿主不通过时放弃整次操作。
                foreach (var selected in targets)
                {
                    if (!selected)
                    {
                        return false;
                    }

                    var source = new SerializedObject(selected);
                    pending.Add(source);
                    using var property = source.FindProperty(path);
                    if (property == null || !property.editable)
                    {
                        return false;
                    }

                    string error = stageEdit(property);
                    if (error != null)
                    {
                        CustomRuntimeFsmControllerLayer.ShowLayerMessage(error);
                        return false;
                    }
                }

                if (!pending.Exists(source => source.hasModifiedProperties))
                {
                    return false;
                }

                Undo.IncrementCurrentGroup();
                int undoGroup = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName(undoName);
                foreach (var source in pending)
                {
                    source.ApplyModifiedProperties();
                }

                Undo.CollapseUndoOperations(undoGroup);
                serializedObject.Update();
                Repaint();
                return true;
            }
            finally
            {
                foreach (var source in pending)
                {
                    source.Dispose();
                }
            }
        }

        private void DrawEmptyLayerList(Rect rect)
        {
            int limit = serializedObject.maxArraySizeForMultiEditing;
            var message = serializedObject.isEditingMultipleObjects && _layers.serializedProperty.minArraySize > limit
                ? new GUIContent($"层数超过多选编辑上限（{limit}）", "选择单个对象后可编辑配置层。")
                : new GUIContent("暂无配置层");
            EditorGUI.LabelField(rect, message, EditorStyles.miniLabel);
        }

        private static bool DrawSection(string title, ref bool isExpanded)
        {
            EditorGUILayout.Space(4f);
            isExpanded = EditorGUILayout.BeginFoldoutHeaderGroup(isExpanded, title);
            EditorGUILayout.EndFoldoutHeaderGroup();
            return isExpanded;
        }

        private static void DrawResetToggle(SerializedProperty property)
        {
            var rect = EditorGUILayout.GetControlRect();
            using var scope = new EditorGUI.PropertyScope(rect, _resetLabel, property);
            using var change = new EditorGUI.ChangeCheckScope();
            var value = EditorGUI.Toggle(rect, scope.content, property.boolValue);
            if (change.changed)
            {
                property.boolValue = value;
            }
        }

        private void DrawExtraFields()
        {
            using var property = serializedObject.GetIterator();
            if (!property.NextVisible(true))
            {
                return;
            }

            bool hasExtras = false;
            do
            {
                if (property.name is "m_Script" or LayersPath or ResetPath)
                {
                    continue;
                }

                if (!hasExtras)
                {
                    hasExtras = true;
                    if (!DrawSection("扩展字段", ref _areExtraFieldsOpen))
                    {
                        return;
                    }
                }

                EditorGUILayout.PropertyField(property, true);
            } while (property.NextVisible(false));
        }

        private void AddLayer(ReorderableList list)
        {
            serializedObject.ApplyModifiedProperties();
            Undo.SetCurrentGroupName("添加状态机配置层");
            foreach (var selected in targets)
            {
                if (!selected)
                {
                    continue;
                }

                using var instance = new SerializedObject(selected);
                var layers = instance.FindProperty(LayersPath);
                var name = NextLayerName(layers);
                int index = layers.arraySize;
                layers.InsertArrayElementAtIndex(index);
                var layer = layers.GetArrayElementAtIndex(index);
                layer.FindPropertyRelative("name").stringValue = name;
                layer.FindPropertyRelative("controller").objectReferenceValue = null;
                instance.ApplyModifiedProperties();
            }

            serializedObject.Update();
            if (serializedObject.isEditingMultipleObjects)
            {
                list.ClearSelection();
            }
            else
            {
                list.index = list.count - 1;
            }
        }

        private static string NextLayerName(SerializedProperty layers)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < layers.arraySize; i++)
            {
                names.Add(layers.GetArrayElementAtIndex(i).FindPropertyRelative("name").stringValue);
            }

            int index = layers.arraySize;
            string name;
            do
            {
                name = $"Layer {index}";
                index++;
            } while (names.Contains(name));

            return name;
        }

        private void RemoveLayer(ReorderableList list)
        {
            int index = list.index;
            if (index < 0 || index >= list.count || !list.IsSelected(index))
            {
                return;
            }

            serializedObject.ApplyModifiedProperties();
            Undo.SetCurrentGroupName("移除状态机配置层");
            foreach (var selected in targets)
            {
                if (!selected)
                {
                    continue;
                }

                using var instance = new SerializedObject(selected);
                var layers = instance.FindProperty(LayersPath);
                if (index < layers.arraySize)
                {
                    layers.DeleteArrayElementAtIndex(index);
                    instance.ApplyModifiedProperties();
                }
            }

            serializedObject.Update();
            if (list.count == 0)
            {
                list.ClearSelection();
            }
            else
            {
                list.index = Mathf.Min(index, list.count - 1);
            }
        }

        private void DrawDiagnostics()
        {
            bool hasHeading = false;
            var names = new HashSet<string>(StringComparer.Ordinal);
            var issues = new List<string>();
            foreach (var selected in targets)
            {
                if (!selected)
                {
                    continue;
                }

                using var source = new SerializedObject(selected);
                var layers = source.FindProperty(LayersPath);
                names.Clear();
                issues.Clear();
                for (int i = 0; i < layers.arraySize; i++)
                {
                    var layer = layers.GetArrayElementAtIndex(i);
                    string name = layer.FindPropertyRelative("name").stringValue;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        issues.Add($"第 {i + 1} 层缺少层名。");
                    }
                    else if (!names.Add(name))
                    {
                        issues.Add($"第 {i + 1} 层的名称「{name}」重复。");
                    }

                    if (!layer.FindPropertyRelative("controller").objectReferenceValue)
                    {
                        issues.Add($"第 {i + 1} 层缺少配置资产。");
                    }
                }

                if (issues.Count == 0)
                {
                    continue;
                }

                if (!hasHeading)
                {
                    EditorGUILayout.Space(6f);
                    EditorGUILayout.LabelField("配置诊断", EditorStyles.boldLabel);
                    hasHeading = true;
                }

                string message = targets.Length > 1 ? selected.name + "\n" : string.Empty;
                EditorGUILayout.HelpBox(message + string.Join("\n", issues), MessageType.Warning);
            }
        }
    }
}

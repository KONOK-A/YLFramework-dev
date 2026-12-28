using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Audio;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;
using YLFramework.Resource;

namespace YLFramework.Editor.Audio
{
    /// <summary>通过序列化属性编辑音频素材组库，支持多对象与 Undo，不抽选或加载素材。</summary>
    [CustomEditor(typeof(AudioClipLibrary)), CanEditMultipleObjects]
    public sealed class AudioClipLibraryEditor : UnityEditor.Editor
    {
        private const float RowControlSpacing = 4f;
        private const string KeyHint = "ExternalProvider 填完整 Key，Resource 填项目内逻辑地址。";
        private const string ProjectHint = "填写 ResourceSystem 中已初始化的资源项目 ID。Key 填该项目内的逻辑地址。";

        private bool _isLibraryOpen = true;
        private GUIStyle _groupFoldout;
        private GUIStyle _groupCount;

        /// <summary>编辑素材组和候选条目，支持逐库增删及 Undo。单选素材库时可为 Resource 条目选择资源项目和音频路径。</summary>
        /// <remarks>配置检查只报告问题，不加载资源或更改选择策略。</remarks>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            if (AudioInspectorUtility.Section("素材组", ref _isLibraryOpen) && DrawGroups())
            {
                // 增删操作已逐库提交并刷新序列化视图。本轮的行索引和属性游标不再可靠，等下一轮再绘制和诊断。
                return;
            }

            serializedObject.ApplyModifiedProperties();
            var diagnostics = new AudioInspectorUtility.Diagnostics();
            foreach (var selected in targets)
            {
                foreach (var warning in GetWarnings((AudioClipLibrary)selected))
                {
                    diagnostics.Add(selected, warning, MessageType.Warning);
                }
            }
        }

        private bool DrawGroups()
        {
            _groupFoldout ??= new GUIStyle(EditorStyles.foldout) { clipping = TextClipping.Clip };
            _groupCount ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
            var groups = serializedObject.FindProperty("groups");
            for (var i = 0; i < groups.arraySize; i++)
            {
                var group = groups.GetArrayElementAtIndex(i);
                var name = group.FindPropertyRelative("name");
                var entries = group.FindPropertyRelative("entries");
                string title = name.hasMultipleDifferentValues || string.IsNullOrWhiteSpace(name.stringValue)
                    ? $"素材组 {i}" : name.stringValue;
                int count = entries.minArraySize;
                string countText = targets.Length == 1 ? $"{count} 项" : $"共同 {count} 项";
                string countHint = count > 0 && entries.arraySize == 0
                    ? "超出 Unity 的多选编辑上限，请单选素材库后编辑条目。" : null;
                if (DrawRow(group, new GUIContent(title, title), "移除组", 58f, new GUIContent(countText, countHint)))
                {
                    RemoveGroup(serializedObject, i);
                    return true;
                }

                if (!group.isExpanded)
                {
                    continue;
                }

                using (new EditorGUI.IndentLevelScope())
                {
                    AudioInspectorUtility.Field(name, "组名称", tooltip: "组名区分大小写，须在同一音频库内唯一。");
                    var selection = group.FindPropertyRelative("selection");
                    AudioInspectorUtility.Field(selection, "抽选方式", tooltip: "均匀抽选忽略权重；加权抽选跳过零权重。");
                    for (var j = 0; j < entries.arraySize; j++)
                    {
                        var entry = entries.GetArrayElementAtIndex(j);
                        if (DrawRow(entry, new GUIContent("条目 " + j), "移除条目", 70f))
                        {
                            RemoveEntry(serializedObject, i, j);
                            return true;
                        }

                        if (!entry.isExpanded)
                        {
                            continue;
                        }

                        using (new EditorGUI.IndentLevelScope())
                        {
                            var source = entry.FindPropertyRelative("source");
                            AudioInspectorUtility.TechnicalEnum<AudioClipSource>(source, "来源",
                                "Clip 直接引用资源，Resource 使用 ResourceSystem。ExternalProvider 可由组件的 SetProvider 或代码的 TrySelect 提供。");
                            if (AudioInspectorUtility.ShowWhen(source, (int)AudioClipSource.Clip))
                            {
                                AudioInspectorUtility.Field(entry.FindPropertyRelative("clip"), "AudioClip");
                            }

                            if (!source.hasMultipleDifferentValues && source.intValue == (int)AudioClipSource.Resource)
                            {
                                DrawResource(entry, i, j);
                            }
                            else if (source.hasMultipleDifferentValues || source.intValue != (int)AudioClipSource.Clip)
                            {
                                AudioInspectorUtility.Field(entry.FindPropertyRelative("key"), "Key", KeyHint);
                                if (source.hasMultipleDifferentValues)
                                {
                                    AudioInspectorUtility.Field(entry.FindPropertyRelative("projectId"), "ProjectId",
                                        ProjectHint);
                                }
                            }

                            if (AudioInspectorUtility.ShowWhen(selection, (int)AudioClipSelectionMode.Weighted))
                            {
                                AudioInspectorUtility.Field(entry.FindPropertyRelative("weight"), "权重",
                                    "加权抽选时使用的相对权重。须为有限非负数，数值越大越容易被抽中，0 跳过该条目。");
                            }
                        }
                    }
                    if (GUILayout.Button(new GUIContent("添加条目", "多选时在各素材库的对应组独立追加。")))
                    {
                        AddEntry(serializedObject, i);
                        return true;
                    }
                }
            }
            if (GUILayout.Button(new GUIContent("添加素材组", "多选时在各素材库中分别追加空组。")))
            {
                AddGroup(serializedObject);
                return true;
            }

            return false;
        }

        private void DrawResource(SerializedProperty entry, int groupIndex, int entryIndex)
        {
            using var key = entry.FindPropertyRelative(nameof(AudioClipEntry.key));
            using var project = entry.FindPropertyRelative(nameof(AudioClipEntry.projectId));
            ResourceAddressField.Draw(EditorGUILayout.GetControlRect(), project, new GUIContent("Project ID", ProjectHint),
                Capture);
            ResourceAddressField.Draw(EditorGUILayout.GetControlRect(), key, new GUIContent("Key", KeyHint),
                Capture, project, typeof(AudioClip));

            Action<string> Capture(SerializedProperty field, SerializedProperty projectId) =>
                CaptureAddress(field, projectId, groupIndex, entryIndex);
        }

        internal Action<string> CaptureAddress(SerializedProperty property, SerializedProperty project,
            int groupIndex, int entryIndex)
        {
            var library = (AudioClipLibrary)property.serializedObject.targetObject;
            var entry = CurrentEntry();
            return ResourceAddressField.Capture(property, project,
                () => this && target == library && entry?.source == AudioClipSource.Resource && CurrentEntry() == entry);

            // 数组路径在增删或排序后可能仍然有效，需确认同一槽位仍是打开菜单时的条目。
            AudioClipEntry CurrentEntry()
            {
                var groups = library.groups;
                var entries = groups != null && groupIndex < groups.Count ? groups[groupIndex]?.entries : null;
                return entries != null && entryIndex < entries.Count ? entries[entryIndex] : null;
            }
        }

        private bool DrawRow(SerializedProperty property, GUIContent title, string removeLabel, float removeWidth,
            GUIContent count = null)
        {
            var foldoutStyle = count == null ? EditorStyles.foldout : _groupFoldout;
            var buttonStyle = GUI.skin.button;
            var remove = new GUIContent(removeLabel);
            float foldoutHeight = foldoutStyle.CalcSize(title).y;
            float buttonHeight = buttonStyle.CalcSize(remove).y;
            var row = EditorGUILayout.GetControlRect(false, Mathf.Max(foldoutHeight, buttonHeight), buttonStyle);
            var removeRect = new Rect(row.xMax - removeWidth, row.center.y - buttonHeight * 0.5f,
                removeWidth, buttonHeight);
            var titleRect = row;
            titleRect.xMax = removeRect.xMin - RowControlSpacing;
            if (count != null)
            {
                float countWidth = _groupCount.CalcSize(count).x;
                var countRect = new Rect(titleRect.xMax - countWidth, row.y, countWidth, row.height);
                titleRect.xMax = countRect.xMin - RowControlSpacing;
                GUI.Label(countRect, count, _groupCount);
                if (Event.current.type == EventType.Repaint)
                {
                    ImGuiText.FitLabel(title, EditorStyles.label,
                        Mathf.Max(0f, titleRect.width - foldoutStyle.padding.horizontal));
                }
            }

            titleRect.y = row.center.y - foldoutHeight * 0.5f;
            titleRect.height = foldoutHeight;
            titleRect.width = Mathf.Max(0f, titleRect.width);
            property.isExpanded = DrawFoldout(titleRect, property.isExpanded, title, foldoutStyle);
            return GUI.Button(removeRect, remove, buttonStyle);
        }

        private static bool DrawFoldout(Rect rect, bool isExpanded, GUIContent content, GUIStyle style)
        {
            // 使用这一行实际分配的宽度，避免 Inspector 标签宽度把标题提前截断。
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = rect.width;
            try
            {
                // EditorGUI.Foldout 自行扣除样式外边距，先补回以保持行内居中。
                return EditorGUI.Foldout(style.margin.Add(rect), isExpanded, content, true, style);
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
            }
        }

        /// <summary>在各库自己的列表末尾追加空的均匀选择组，提交后刷新多对象视图。</summary>
        /// <param name="selection">待编辑的一个或多个素材库。</param>
        internal static void AddGroup(SerializedObject selection)
        {
            selection.ApplyModifiedProperties();
            Undo.SetCurrentGroupName("添加音频素材组");
            foreach (var target in selection.targetObjects)
            {
                using (var serialized = new SerializedObject(target))
                {
                    var groups = serialized.FindProperty("groups");
                    var index = groups.arraySize;
                    groups.InsertArrayElementAtIndex(index);
                    var group = groups.GetArrayElementAtIndex(index);
                    group.FindPropertyRelative("name").stringValue = "";
                    group.FindPropertyRelative("selection").intValue = (int)AudioClipSelectionMode.Uniform;
                    group.FindPropertyRelative("entries").ClearArray();
                    group.isExpanded = true;
                    serialized.ApplyModifiedProperties();
                }
            }

            selection.Update();
        }

        /// <summary>为指定组逐库追加独立初始化的条目，不继承末项的地址、引用或权重。</summary>
        /// <param name="selection">待编辑的一个或多个素材库。</param>
        /// <param name="groupIndex">目标组索引；不存在该组的库不处理。</param>
        internal static void AddEntry(SerializedObject selection, int groupIndex)
        {
            selection.ApplyModifiedProperties();
            Undo.SetCurrentGroupName("添加音频条目");
            foreach (var target in selection.targetObjects)
            {
                using (var serialized = new SerializedObject(target))
                {
                    var groups = serialized.FindProperty("groups");
                    if (groupIndex < 0 || groupIndex >= groups.arraySize)
                    {
                        continue;
                    }

                    var entries = groups.GetArrayElementAtIndex(groupIndex).FindPropertyRelative("entries");
                    var index = entries.arraySize;
                    entries.InsertArrayElementAtIndex(index);
                    var entry = entries.GetArrayElementAtIndex(index);
                    entry.FindPropertyRelative("source").intValue = (int)AudioClipSource.Clip;
                    entry.FindPropertyRelative("clip").objectReferenceValue = null;
                    entry.FindPropertyRelative("key").stringValue = "";
                    entry.FindPropertyRelative("projectId").stringValue = "";
                    entry.FindPropertyRelative("weight").floatValue = 1f;
                    entry.isExpanded = true;
                    serialized.ApplyModifiedProperties();
                }
            }

            selection.Update();
        }

        /// <summary>通过共用删除入口移除各库存在的指定组。</summary>
        /// <param name="selection">待编辑的一个或多个素材库。</param>
        /// <param name="index">待删除的组索引。</param>
        internal static void RemoveGroup(SerializedObject selection, int index) => RemoveEntry(selection, -1, index);

        /// <summary>按各库的实际长度删除组或条目，以序列化提交记录 Undo 并刷新共享视图。</summary>
        /// <param name="selection">待编辑的一个或多个素材库。</param>
        /// <param name="groupIndex">条目所属组；负数表示直接删除组。</param>
        /// <param name="index">目标列表中的待删除索引；越界对象不处理。</param>
        internal static void RemoveEntry(SerializedObject selection, int groupIndex, int index)
        {
            selection.ApplyModifiedProperties();
            Undo.SetCurrentGroupName(groupIndex < 0 ? "移除音频素材组" : "移除音频条目");
            foreach (var target in selection.targetObjects)
            {
                using (var serialized = new SerializedObject(target))
                {
                    var list = serialized.FindProperty("groups");
                    if (groupIndex >= 0)
                    {
                        if (groupIndex >= list.arraySize)
                        {
                            continue;
                        }

                        list = list.GetArrayElementAtIndex(groupIndex).FindPropertyRelative("entries");
                    }
                    if (index < 0 || index >= list.arraySize)
                    {
                        continue;
                    }

                    list.DeleteArrayElementAtIndex(index);
                    serialized.ApplyModifiedProperties();
                }
            }

            selection.Update();
        }

        /// <summary>只读检查组名、候选条目、权重和资源定位信息，标出不受支持的来源和缺少有效候选的组。</summary>
        /// <param name="library">待检查的素材库。</param>
        /// <param name="groupName">可选的精确组名；null 时检查整个库。</param>
        /// <remarks>不随机抽选、不加载素材，也不确认 Provider 或 ResourceSystem 的运行时就绪状态。</remarks>
        internal static List<string> GetWarnings(AudioClipLibrary library, string groupName = null)
        {
            var warnings = new List<string>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (library.groups == null)
            {
                warnings.Add("没有可选的素材组。");
                return warnings;
            }
            var matched = false;
            foreach (var group in library.groups)
            {
                if (groupName != null && (group == null || group.name != groupName))
                {
                    continue;
                }

                matched = true;
                if (group == null)
                {
                    warnings.Add("空素材组无法参与抽选。");
                    continue;
                }
                var label = $"素材组「{group.name}」";
                if (string.IsNullOrWhiteSpace(group.name))
                {
                    warnings.Add(label + "名称不能为空或全为空白。");
                }
                else if (!names.Add(group.name))
                {
                    warnings.Add(label + "名称重复，无法选用。");
                }

                if ((uint)group.selection > (uint)AudioClipSelectionMode.Weighted)
                {
                    warnings.Add(label + "抽选方式未知，无法选用。");
                }

                bool hasCandidate = false;
                if (group.entries != null)
                {
                    foreach (var entry in group.entries)
                    {
                        if (entry == null)
                        {
                            continue;
                        }

                        // 找到可选条目后仍需检查后续条目，按原顺序报告每项问题。
                        bool isWeighted = group.selection == AudioClipSelectionMode.Weighted;
                        if (CheckEntry(entry, isWeighted, label, warnings))
                        {
                            hasCandidate = true;
                        }
                    }
                }

                if (!hasCandidate)
                {
                    string problem = group.selection == AudioClipSelectionMode.Weighted
                        ? "没有权重大于 0 的可选条目。" : "没有可选条目。";
                    warnings.Add(label + problem + "调用 Play 会保留现有播放。");
                }
            }
            if (groupName != null && !matched)
            {
                warnings.Add($"找不到素材组「{groupName}」。组名须精确匹配并区分大小写。");
            }
            else if (library.groups.Count == 0)
            {
                warnings.Add("没有可选的素材组。");
            }

            return warnings;
        }

        private static bool CheckEntry(AudioClipEntry entry, bool isWeighted, string label, List<string> warnings)
        {
            if (isWeighted && (!AudioSoundOptions.IsFinite(entry.weight) || entry.weight < 0f))
            {
                warnings.Add(label + "所有权重均须为有限的非负数，包括被排除的条目。");
            }

            bool isSelectable;
            switch (entry.source)
            {
                case AudioClipSource.Clip:
                    isSelectable = entry.clip;
                    break;
                case AudioClipSource.ExternalProvider:
                    isSelectable = !string.IsNullOrWhiteSpace(entry.key);
                    break;
                case AudioClipSource.Resource:
                    isSelectable = !string.IsNullOrWhiteSpace(entry.key);
                    if (isSelectable)
                    {
                        try
                        {
                            _ = new ResourceAddress(entry.projectId, entry.key);
                        }
                        catch (ArgumentException)
                        {
                            warnings.Add(label + "需填写有效的 ProjectId 和逻辑地址。");
                            isSelectable = false;
                        }
                    }
                    break;
                default:
                    warnings.Add(label + "含有不支持的来源，整个素材组无法选用。已弃用或未知的来源需要手动修正。");
                    return false;
            }

            if (!isSelectable)
            {
                warnings.Add(label + "条目缺少有效的音频片段或地址，将被跳过。");
                return false;
            }

            return !isWeighted || AudioSoundOptions.IsFinite(entry.weight) && entry.weight > 0f;
        }
    }
}

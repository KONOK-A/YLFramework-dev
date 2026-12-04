using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Audio;
using YLFramework.Resource;

namespace YLFramework.Editor.Audio
{
    /// <summary>通过序列化属性编辑音频素材组库，支持多对象与 Undo，不抽选或加载素材。</summary>
    [CustomEditor(typeof(AudioClipLibrary)), CanEditMultipleObjects]
    public sealed class AudioClipLibraryEditor : UnityEditor.Editor
    {
        /// <summary>绘制素材组和迁移入口，提交字段修改后显示只读配置诊断。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            AudioInspectorUtility.Script(serializedObject);
            EditorGUILayout.HelpBox("素材组用于抽选素材，按区分大小写的名称精确匹配。均匀抽选忽略权重。加权抽选排除权重为 0 的条目。使用外部 Provider 时，请在代码中调用 AudioGroupPlayer.SetProvider。", MessageType.Info);
            if (targets.Length > 1)
            {
                EditorGUILayout.HelpBox("多选时只显示共同存在的行。添加会在各素材库中分别追加条目，移除会删除各列表中存在的对应行。长度不同时请单独编辑。", MessageType.Info);
            }

            var groups = serializedObject.FindProperty("groups");
            for (var i = 0; i < groups.arraySize; i++)
            {
                var group = groups.GetArrayElementAtIndex(i);
                EditorGUILayout.BeginHorizontal();
                group.isExpanded = EditorGUILayout.Foldout(group.isExpanded, "素材组 " + i, true);
                if (GUILayout.Button("移除素材组", GUILayout.Width(110f)))
                {
                    RemoveGroup(serializedObject, i);
                    EditorGUILayout.EndHorizontal();
                    return;
                }
                EditorGUILayout.EndHorizontal();
                if (!group.isExpanded)
                {
                    continue;
                }

                using (new EditorGUI.IndentLevelScope())
                {
                    AudioInspectorUtility.Field(group.FindPropertyRelative("name"), "组名称");
                    var selection = group.FindPropertyRelative("selection");
                    AudioInspectorUtility.Field(selection, "抽选方式");
                    var entries = group.FindPropertyRelative("entries");
                    for (var j = 0; j < entries.arraySize; j++)
                    {
                        var entry = entries.GetArrayElementAtIndex(j);
                        EditorGUILayout.BeginHorizontal();
                        entry.isExpanded = EditorGUILayout.Foldout(entry.isExpanded, "条目 " + j, true);
                        if (GUILayout.Button("移除条目", GUILayout.Width(110f)))
                        {
                            RemoveEntry(serializedObject, i, j);
                            EditorGUILayout.EndHorizontal();
                            return;
                        }
                        EditorGUILayout.EndHorizontal();
                        if (!entry.isExpanded)
                        {
                            continue;
                        }

                        using (new EditorGUI.IndentLevelScope())
                        {
                            var source = entry.FindPropertyRelative("source");
                            AudioInspectorUtility.Field(source, "来源");
                            if (AudioInspectorUtility.ShowWhen(source, (int)AudioClipSource.Clip))
                            {
                                AudioInspectorUtility.Field(entry.FindPropertyRelative("clip"), "音频片段");
                            }

                            if (source.hasMultipleDifferentValues || source.intValue != (int)AudioClipSource.Clip)
                            {
                                AudioInspectorUtility.Field(entry.FindPropertyRelative("key"), "资源键");
                            }

                            if (AudioInspectorUtility.ShowWhen(source, (int)AudioClipSource.Resource))
                            {
                                AudioInspectorUtility.Field(entry.FindPropertyRelative("projectId"), "项目 ID");
                            }

                            if (AudioInspectorUtility.ShowWhen(selection, (int)AudioClipSelectionMode.Weighted))
                            {
                                AudioInspectorUtility.Field(entry.FindPropertyRelative("weight"), "权重");
                            }
                        }
                    }
                    if (GUILayout.Button("添加条目"))
                    {
                        AddEntry(serializedObject, i);
                        return;
                    }
                }
            }
            if (GUILayout.Button("添加素材组"))
            {
                AddGroup(serializedObject);
            }

            serializedObject.ApplyModifiedProperties();
            foreach (var selected in targets)
            {
                foreach (var warning in GetWarnings((AudioClipLibrary)selected))
                {
                    EditorGUILayout.HelpBox(selected.name + ": " + warning, MessageType.Warning);
                }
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

        /// <summary>只读检查组名、候选、权重与地址形状，并提示旧定位迁移和外部 Provider 接入要求。</summary>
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

                var candidate = false;
                if (group.entries != null)
                {
                    foreach (var entry in group.entries)
                    {
                        if (entry == null)
                        {
                            continue;
                        }

                        var weighted = group.selection == AudioClipSelectionMode.Weighted;
                        if (weighted && (!AudioSoundOptions.IsFinite(entry.weight) || entry.weight < 0f))
                        {
                            warnings.Add(label + "所有权重均须为有限的非负数，包括被排除的条目。");
                        }
                        if (entry.source != AudioClipSource.Clip && entry.source != AudioClipSource.ExternalProvider && entry.source != AudioClipSource.Resource)
                        {
                            warnings.Add(label + "含有不支持的来源，整个素材组无法选用。已弃用或未知的来源需要手动修正。");
                            continue;
                        }

                        var selectable = false;
                        if (entry.source == AudioClipSource.Clip)
                        {
                            selectable = entry.clip;
                        }
                        else if (!string.IsNullOrWhiteSpace(entry.key))
                        {
                            if (entry.source == AudioClipSource.Resource)
                            {
                                try
                                {
                                    _ = new ResourceAddress(entry.projectId, entry.key);
                                    selectable = true;
                                }
                                catch (ArgumentException) { }
                                if (!selectable)
                                {
                                    warnings.Add(label + "使用资源系统时需要有效的 ProjectId 和逻辑地址。播放前请初始化 ResourceSystem。");
                                }
                            }
                            else
                            {
                                selectable = true;
                                warnings.Add(label + "在代码中调用 SetProvider 后才能选用外部 Provider。全局 Provider 由应用显式注册。");
                            }
                        }
                        if (!selectable)
                        {
                            warnings.Add(label + "条目缺少有效的音频片段或地址，将被跳过。");
                        }

                        candidate |= selectable && (!weighted || AudioSoundOptions.IsFinite(entry.weight) && entry.weight > 0f);
                    }
                }

                if (!candidate)
                {
                    warnings.Add(label + "没有权重大于 0 的可选条目。调用 Play 会保留现有播放。");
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
    }
}

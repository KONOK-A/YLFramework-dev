using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>在 Project Settings 中编辑效果分类并查看现有类型分组。</summary>
    public class BuffSettingsProvider : SettingsProvider
    {
        private const string SettingsPath = "Project/YLFramework/Buff";
        private const float IdColumnWidth = 64;
        private const float ColumnGap = 8;

        private static BuffSettingsProvider _instance;
        private SerializedObject _serializedObject;
        private ReorderableList _reorderableListType;
        private BuffSystemSettings _pendingSave;
        private byte[] _savedContents;
        private string _loadError;
        private string _saveError;
        private string _operationError;
        private Vector2 _scroll;
        private bool _hasSaveConflict;
        private bool _showGroups;
        private bool _showFailureDetails;

        /// <summary>按需创建项目设置页。</summary>
        public static BuffSettingsProvider Instance =>
            _instance ??= new BuffSettingsProvider(SettingsPath, SettingsScope.Project);

        internal static void Open() => SettingsService.OpenProjectSettings(SettingsPath);

        /// <summary>建立效果分类的设置页，首次绘制时读取 Buff 项目设置。</summary>
        /// <param name="path">Unity 设置树中的页面路径。</param>
        /// <param name="scopes">页面显示范围，内置入口使用项目范围。</param>
        /// <param name="keywords">设置搜索所用的关键词。默认不额外指定。</param>
        public BuffSettingsProvider(string path, SettingsScope scopes, IEnumerable<string> keywords = null)
            : base(path, scopes, keywords)
        {
        }

        /// <summary>绘制分类列表与效果分组，提交修改时尝试保存。保存失败后可重试或重新读取。</summary>
        /// <param name="searchContext">Unity 传入的搜索词。本页不据此过滤效果分类。</param>
        public override void OnGUI(string searchContext)
        {
            if (_loadError != null)
            {
                DrawLoadFailure();
                return;
            }

            BuffSystemSettings settings;
            try
            {
                settings = BuffSystemSettings.Instance;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Reload();
                _loadError = error.Message;
                DrawLoadFailure();
                return;
            }

            if (_serializedObject != null && _serializedObject.targetObject != settings)
            {
                Reload();
            }

            if (_saveError != null && _pendingSave != settings)
            {
                _pendingSave = null;
                _saveError = null;
            }

            if (_serializedObject == null)
            {
                _serializedObject = new SerializedObject(settings);
                RememberSavedContents();
            }
            _serializedObject.Update();

            bool retry = false;
            bool reload = false;
            using (var scroll = new EditorGUILayout.ScrollViewScope(_scroll))
            {
                _scroll = scroll.scrollPosition;
                EditorGUILayout.LabelField("效果分类", EditorStyles.boldLabel);
                var categories = _serializedObject.FindProperty("allEffectTypes");
                DrawCategories(categories);
                if (_operationError != null)
                {
                    EditorGUILayout.HelpBox(_operationError, MessageType.Error);
                }
                if (_saveError != null)
                {
                    EditorGUILayout.HelpBox("分类更改尚未保存。", MessageType.Error);
                    DrawFailureDetails(_saveError);
                    retry = GUILayout.Button("重试保存");
                    if (_hasSaveConflict)
                    {
                        reload = GUILayout.Button("放弃更改并读取磁盘设置");
                    }
                }
                else
                {
                    var hint = new GUIContent("分类更改自动保存", "增删分类和改名后保存项目设置。");
                    EditorGUILayout.LabelField(hint, EditorStyles.miniLabel);
                }

                EditorGUILayout.Space(8);
                DrawGroups();
            }

            if (reload)
            {
                ReadSettingsFromDisk();
            }
            else if (_serializedObject.ApplyModifiedProperties() || retry)
            {
                Save(settings);
            }
        }

        private void Save(BuffSystemSettings settings)
        {
            _pendingSave = settings;
            try
            {
                // 首次写入失败后，磁盘文件可能被其他窗口更新。只在重试时对照上次读取的内容，避免覆盖新版本。
                if (_saveError != null)
                {
                    var current = BuffSystemSettings.ReadPersistedSettings();
                    _hasSaveConflict = current != null && (_savedContents == null || !current.SequenceEqual(_savedContents));
                    if (_hasSaveConflict)
                    {
                        _saveError = "磁盘上的 Buff 设置已变化。可放弃未保存的更改并读取磁盘设置。";
                        Repaint();
                        return;
                    }
                }

                BuffSystemSettings.Save();
                _pendingSave = null;
                _saveError = null;
                RememberSavedContents();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _saveError = error.Message;
            }
            Repaint();
        }

        private void RememberSavedContents()
        {
            try
            {
                _savedContents = BuffSystemSettings.ReadPersistedSettings();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 无法取得基线时，重试只允许创建缺失的文件。
                _savedContents = null;
            }
        }

        private void DrawLoadFailure()
        {
            EditorGUILayout.HelpBox("无法读取或创建 Buff 设置。", MessageType.Error);
            DrawFailureDetails(_loadError);
            if (GUILayout.Button("重试读取"))
            {
                ReadSettingsFromDisk();
            }
        }

        private void ReadSettingsFromDisk()
        {
            try
            {
                BuffSystemSettings.LoadOrCreate();
                Reload();
                _pendingSave = null;
                _loadError = null;
                _saveError = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _loadError = error.Message;
            }
            Repaint();
        }

        private void DrawFailureDetails(string message)
        {
            _showFailureDetails = EditorGUILayout.Foldout(_showFailureDetails, "错误详情", true);
            if (_showFailureDetails)
            {
                EditorGUILayout.HelpBox(message, MessageType.Error);
            }
        }

        /// <summary>释放旧设置的序列化包装和列表，下一次绘制重新绑定。</summary>
        internal void Reload()
        {
            _reorderableListType = null;
            _serializedObject?.Dispose();
            _serializedObject = null;
            _savedContents = null;
            _hasSaveConflict = false;
            _operationError = null;
        }

        private void DrawCategories(SerializedProperty property)
        {
            if (_reorderableListType == null)
            {
                _reorderableListType = new ReorderableList(property.serializedObject, property,
                    draggable: false, displayHeader: true, displayAddButton: true, displayRemoveButton: true)
                {
                    elementHeight = EditorGUIUtility.singleLineHeight + 4,
                    drawHeaderCallback = DrawCategoryHeader,
                    drawElementCallback = DrawCategory,
                    onAddCallback = AddCategory,
                    onRemoveCallback = RemoveCategory
                };
            }

            if (property.arraySize == 0)
            {
                EditorGUILayout.LabelField("暂无效果分类，可用 + 添加。", EditorStyles.wordWrappedMiniLabel);
            }

            _reorderableListType.DoLayoutList();
            var duplicateIds = ReadCategoryIds(property).GroupBy(id => id)
                .Where(group => group.Count() > 1).Select(group => group.Key).OrderBy(id => id).ToArray();
            if (duplicateIds.Length != 0)
            {
                EditorGUILayout.HelpBox("重复的分类 ID · " + string.Join("、", duplicateIds), MessageType.Warning);
            }
        }

        private static void DrawCategoryHeader(Rect rect)
        {
            SplitColumns(rect, out var id, out var name);
            GUI.Label(id, new GUIContent("分类 ID", "分类编号由编辑器分配。0 表示未分类。"));
            GUI.Label(name, new GUIContent("名称", "效果窗口按分类 ID 查找名称。移除登记后，已有资产保留原编号。"));
        }

        private void DrawCategory(Rect rect, int index, bool isActive, bool isFocused)
        {
            var categories = _reorderableListType.serializedProperty;
            if (index < 0 || index >= categories.arraySize)
            {
                return;
            }

            rect.y += (rect.height - EditorGUIUtility.singleLineHeight) * 0.5f;
            rect.height = EditorGUIUtility.singleLineHeight;
            SplitColumns(rect, out var id, out var name);
            var category = categories.GetArrayElementAtIndex(index);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUI.PropertyField(id, category.FindPropertyRelative("type"), GUIContent.none);
            }
            EditorGUI.PropertyField(name, category.FindPropertyRelative("name"), GUIContent.none);
        }

        private static void SplitColumns(Rect row, out Rect id, out Rect name)
        {
            id = row;
            id.width = Mathf.Min(IdColumnWidth, row.width * 0.4f);
            name = row;
            name.xMin = id.xMax + ColumnGap;
        }

        private void AddCategory(ReorderableList list)
        {
            var categories = list.serializedProperty;
            try
            {
                int nextId = NextCategoryId(ReadCategoryIds(categories), ReadUsedCategoryIds());
                int index = categories.arraySize;
                categories.InsertArrayElementAtIndex(index);
                var category = categories.GetArrayElementAtIndex(index);
                category.FindPropertyRelative("type").intValue = nextId;
                category.FindPropertyRelative("name").stringValue = "";
                list.index = index;
                _operationError = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _operationError = error.Message;
            }
        }

        private void RemoveCategory(ReorderableList list)
        {
            var categories = list.serializedProperty;
            int index = list.index;
            if (index >= 0 && index < categories.arraySize)
            {
                categories.DeleteArrayElementAtIndex(index);
                list.index = Mathf.Min(index, categories.arraySize - 1);
                _operationError = null;
            }
        }

        /// <summary>保留所有已登记或仍被效果引用的分类编号，0 由未分类使用。</summary>
        internal static int NextCategoryId(IEnumerable<int> registered, IEnumerable<int> used)
        {
            int maximum = 0;
            foreach (var id in registered.Concat(used))
            {
                maximum = Math.Max(maximum, id);
            }

            if (maximum == int.MaxValue)
            {
                throw new InvalidOperationException("分类 ID 已达到上限，无法新增分类。");
            }
            return maximum + 1;
        }

        private static IEnumerable<int> ReadCategoryIds(SerializedProperty categories)
        {
            for (int index = 0; index < categories.arraySize; index++)
            {
                yield return categories.GetArrayElementAtIndex(index).FindPropertyRelative("type").intValue;
            }
        }

        private IEnumerable<int> ReadUsedCategoryIds()
        {
            foreach (var effect in ReadEffectReferences(_serializedObject.FindProperty("allEffectDatas")))
            {
                yield return effect.type;
            }

            var groups = _serializedObject.FindProperty("allEffectDataWithType");
            for (int index = 0; index < groups.arraySize; index++)
            {
                foreach (var effect in ReadEffectReferences(groups.GetArrayElementAtIndex(index).FindPropertyRelative("effectDatas")))
                {
                    yield return effect.type;
                }
            }

            foreach (var guid in AssetDatabase.FindAssets("t:" + typeof(EffectData).FullName))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path))
                {
                    throw new IOException($"无法解析效果资产的 GUID {guid}，请检查资产后重试。");
                }
                var effects = AssetDatabase.LoadAllAssetsAtPath(path).OfType<EffectData>().ToArray();
                if (effects.Length == 0)
                {
                    throw new IOException($"无法读取效果资产 {path}，请检查资产后重试。");
                }
                foreach (var effect in effects)
                {
                    yield return effect.type;
                }
            }
        }

        private static IEnumerable<EffectData> ReadEffectReferences(SerializedProperty references)
        {
            for (int index = 0; index < references.arraySize; index++)
            {
                if (references.GetArrayElementAtIndex(index).objectReferenceValue is EffectData effect && effect)
                {
                    yield return effect;
                }
            }
        }

        private void DrawGroups()
        {
            var title = new GUIContent("按 C# 类型分组", "根据效果资产的 C# 类型整理的只读登记。效果分类使用上方的业务编号。");
            _showGroups = EditorGUILayout.Foldout(_showGroups, title, true);
            if (!_showGroups)
            {
                return;
            }

            var registered = _serializedObject.FindProperty("allEffectDatas").arraySize;
            EditorGUILayout.LabelField("已登记效果", $"{registered} 项");
            var groups = _serializedObject.FindProperty("allEffectDataWithType");
            if (groups.arraySize == 0)
            {
                EditorGUILayout.LabelField("暂无类型分组。", EditorStyles.miniLabel);
            }

            using (new EditorGUI.DisabledScope(true))
            {
                for (int index = 0; index < groups.arraySize; index++)
                {
                    var references = groups.GetArrayElementAtIndex(index).FindPropertyRelative("effectDatas");
                    var type = ReadEffectReferences(references).FirstOrDefault()?.GetType();
                    EditorGUILayout.LabelField(type?.FullName ?? "类型不可用", EditorStyles.wordWrappedLabel);
                    for (int child = 0; child < references.arraySize; child++)
                    {
                        EditorGUILayout.PropertyField(references.GetArrayElementAtIndex(child), GUIContent.none);
                    }
                }
            }
        }
    }

    /// <summary>向 Unity 注册 Buff 项目设置。</summary>
    public static class BuffSystemProjectSettings
    {
        /// <summary>为 Unity 提供 Buff 项目设置入口。</summary>
        /// <returns>供设置窗口复用的分类编辑页。</returns>
        [SettingsProvider]
        public static SettingsProvider Settings() => BuffSettingsProvider.Instance;
    }
}

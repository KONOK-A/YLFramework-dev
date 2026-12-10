using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Buff;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Buff
{
    /// <summary>资产 Inspector 展示效果定义，效果窗口按基础属性与派生字段分组编辑。</summary>
    [CustomEditor(typeof(EffectData))]
    public class EffectDataInspector : UnityEditor.Editor
    {
        private static EffectDataInspector _instance;
        private EffectData _currentEffect;
        private SerializedObject _serializedEffect;
        private bool _showBasics = true;
        private bool _showCustom;
        private string _nameError;
        private string _idError;

        /// <summary>供效果窗口复用的内嵌检查器实例。</summary>
        public static EffectDataInspector Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = CreateInstance<EffectDataInspector>();
                }
                return _instance;
            }
        }

        /// <summary>只读展示效果资产，并提供定位到配置窗口的入口。</summary>
        public override void OnInspectorGUI()
        {
            DomainInspectorFields.DrawReadOnly(serializedObject);
            if (GUILayout.Button("编辑效果"))
            {
                EffectConfigsWindow.OpenEffect((EffectData)target);
            }
        }

        internal void OnInspectorGUI(EffectConfigsWindow window, EffectData effect)
        {
            if (_currentEffect != effect || _serializedEffect == null)
            {
                ReleaseSelection();
                _currentEffect = effect;
                _serializedEffect = new SerializedObject(effect);
                _showCustom = effect.GetType() != typeof(EffectData);
            }

            _serializedEffect.Update();
            bool editable = EffectListTree.CanEditAsset(effect);
            if (!editable)
            {
                EditorGUILayout.HelpBox("当前效果资产为只读。可在列表中创建副本后编辑。", MessageType.Info);
            }

            using (new EditorGUI.DisabledScope(!editable))
            {
                _showBasics = EditorGUILayout.BeginFoldoutHeaderGroup(_showBasics, "基础信息");
                EditorGUILayout.EndFoldoutHeaderGroup();
                if (_showBasics)
                {
                    DrawName(window, effect);
                    DrawId(window, effect);
                    DrawCategory(window, effect);
                    using var description = _serializedEffect.FindProperty(nameof(EffectData.description));
                    DomainInspectorFields.DrawDescription(description);
                    using var script = _serializedEffect.FindProperty("m_Script");
                    using (new EditorGUI.DisabledScope(true))
                    {
                        EditorGUILayout.PropertyField(script, new GUIContent("配置脚本"));
                    }
                }

                DrawCustomProperties();
                _serializedEffect.ApplyModifiedProperties();
            }
        }

        private void DrawName(EffectConfigsWindow window, EffectData effect)
        {
            using var property = _serializedEffect.FindProperty(nameof(EffectData.effectName));
            string name = EditorGUILayout.DelayedTextField("效果名称", property.stringValue);
            if (!string.Equals(name, property.stringValue, StringComparison.Ordinal))
            {
                _nameError = ValidateName(effect, name);
                if (_nameError == null)
                {
                    if (AssetDatabase.IsMainAsset(effect))
                    {
                        string path = AssetDatabase.GetAssetPath(effect);
                        string error = AssetDatabase.RenameAsset(path, name);
                        if (!string.IsNullOrEmpty(error))
                        {
                            _nameError = $"无法重命名效果资产。{error}";
                        }
                    }
                    if (_nameError == null)
                    {
                        property.stringValue = name;
                        _serializedEffect.ApplyModifiedProperties();
                        AssetDatabase.SaveAssetIfDirty(effect);
                        window.RefreshEditedEffect(effect);
                    }
                }
            }

            if (_nameError != null)
            {
                EditorGUILayout.HelpBox(_nameError, MessageType.Error);
            }
        }

        private static string ValidateName(EffectData effect, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "请填写效果名称。";
            }
            return BuffSystemSettings.Instance.AllEffectDatas.Any(data => data && data != effect && data.effectName == name)
                ? "已有同名效果，请使用不同的名称。"
                : null;
        }

        private void DrawId(EffectConfigsWindow window, EffectData effect)
        {
            using var property = _serializedEffect.FindProperty(nameof(EffectData.id));
            int id = EditorGUILayout.DelayedIntField("效果 ID", property.intValue);
            if (id != property.intValue)
            {
                _idError = ValidateId(effect, id);
                if (_idError == null)
                {
                    property.intValue = id;
                    _serializedEffect.ApplyModifiedProperties();
                    BuffSystemSettings.Instance.ClearCache();
                    AssetDatabase.SaveAssetIfDirty(effect);
                    window.RefreshEditedEffect(effect);
                }
            }

            if (_idError != null)
            {
                EditorGUILayout.HelpBox(_idError, MessageType.Error);
            }
        }

        private static string ValidateId(EffectData effect, int id)
        {
            if (id == 0)
            {
                return "效果 ID 不能为 0。";
            }
            return BuffSystemSettings.Instance.AllEffectDatas.Any(data => data && data != effect && data.id == id)
                ? $"效果 ID {id} 已被占用。"
                : null;
        }

        private static void DrawCategory(EffectConfigsWindow window, EffectData effect)
        {
            var rect = EditorGUILayout.GetControlRect();
            var control = EditorGUI.PrefixLabel(rect, new GUIContent("效果分类", "业务分类独立于效果的 C# 脚本类型。"));
            string category = EffectListTree.CategoryName(effect.type);
            if (EditorGUI.DropdownButton(control, new GUIContent(category, category), FocusType.Keyboard))
            {
                EffectListTree.ShowCategoryMenu(control, effect, () => window.RefreshEditedEffect(effect));
            }
        }


        private void DrawCustomProperties()
        {
            using var property = _serializedEffect.GetIterator();
            bool enter = true;
            bool drawHeader = true;
            while (property.NextVisible(enter))
            {
                enter = false;
                switch (property.propertyPath)
                {
                    case "m_Script":
                    case nameof(EffectData.id):
                    case nameof(EffectData.effectName):
                    case nameof(EffectData.type):
                    case nameof(EffectData.description):
                        continue;
                }

                if (drawHeader)
                {
                    EditorGUILayout.Space(6);
                    _showCustom = EditorGUILayout.BeginFoldoutHeaderGroup(_showCustom, "自定义属性");
                    EditorGUILayout.EndFoldoutHeaderGroup();
                    if (!_showCustom)
                    {
                        return;
                    }
                    drawHeader = false;
                }
                DomainInspectorFields.Draw(property, true);
            }
        }

        internal void ReleaseSelection()
        {
            _serializedEffect?.Dispose();
            _serializedEffect = null;
            _currentEffect = null;
            _nameError = null;
            _idError = null;
        }
    }
}

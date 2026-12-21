using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>编辑 Buff 的共享效果引用。添加、替换和移除均以当前 Buff 为目标。</summary>
    public class CustomBuffConfigDataEffectsGui : CustomPropertyGui
    {
        private bool _showEffects = true;
        private ReorderableList _list;
        private SerializedProperty _effects;
        private int _removeIndex = -1;

        /// <summary>绘制可重排的效果引用列表，允许同一效果多次出现。移除关联不会删除效果资产。</summary>
        /// <param name="effectsProperty">当前 Buff 定义保存的效果引用数组。</param>
        public override void OnPropertyGui(SerializedProperty effectsProperty)
        {
            if (_effects != effectsProperty)
            {
                _effects = effectsProperty;
                _list = new ReorderableList(_effects.serializedObject, _effects,
                    draggable: true, displayHeader: false, displayAddButton: false, displayRemoveButton: false)
                {
                    headerHeight = 1,
                    footerHeight = 0,
                    elementHeight = EditorGUIUtility.singleLineHeight + 4f,
                    drawElementCallback = DrawRow
                };
            }

            bool changed = GUI.changed;
            _showEffects = EditorGUILayout.BeginFoldoutHeaderGroup(_showEffects, $"关联效果（{_effects.arraySize}）");
            EditorGUILayout.EndFoldoutHeaderGroup();
            GUI.changed = changed;
            if (!_showEffects)
            {
                return;
            }

            if (_effects.arraySize != 0)
            {
                _list.DoLayoutList();
            }
            else
            {
                EditorGUILayout.LabelField("尚未添加关联效果。", EditorStyles.wordWrappedMiniLabel);
            }

            if (_removeIndex >= 0 && _removeIndex < _effects.arraySize)
            {
                using var row = _effects.GetArrayElementAtIndex(_removeIndex);
                row.objectReferenceValue = null;
                _effects.DeleteArrayElementAtIndex(_removeIndex);
                _list.index = Mathf.Min(_removeIndex, _effects.arraySize - 1);
            }
            _removeIndex = -1;

            var rect = EditorGUILayout.GetControlRect(false);
            var open = new Rect(rect.xMax - 104, rect.y, 104, rect.height);
            rect.xMax = open.x - 4;
            if (EditorGUI.DropdownButton(rect, new GUIContent("＋ 添加效果"), FocusType.Keyboard))
            {
                ShowPicker(rect, -1);
            }
            if (GUI.Button(open, "打开效果配置"))
            {
                EffectConfigsWindow.OpenEffect(null);
            }
        }

        private void DrawRow(Rect rect, int index, bool isActive, bool isFocused)
        {
            if (index >= _effects.arraySize)
            {
                return;
            }

            using var row = _effects.GetArrayElementAtIndex(index);
            var effect = row.objectReferenceValue as EffectData;
            string title = effect ? $"{effect.effectName} · ID {effect.id}" : "未设置或引用失效";
            var content = new GUIContent(title, effect ? $"{title}\n{effect.description}" : "可重新选择效果或移除此引用。");
            using var scope = new EditorGUI.PropertyScope(rect, content, row);
            rect.y += 2f;
            rect.height = EditorGUIUtility.singleLineHeight;
            var remove = new Rect(rect.xMax - 48, rect.y, 48, rect.height);
            var edit = new Rect(remove.x - 48, rect.y, 44, rect.height);
            rect.xMax = edit.x - 4;
            if (EditorGUI.DropdownButton(rect, content, FocusType.Keyboard))
            {
                ShowPicker(rect, index);
            }
            using (new EditorGUI.DisabledScope(!effect))
            {
                if (GUI.Button(edit, new GUIContent("编辑", "打开效果配置并选中此效果。")))
                {
                    EffectConfigsWindow.OpenEffect(effect);
                }
            }
            if (GUI.Button(remove, new GUIContent("移除", "从 Buff 移除引用，保留效果资产。")))
            {
                _removeIndex = index;
                GUI.changed = true;
            }
        }

        private void ShowPicker(Rect rect, int index)
        {
            var owner = _effects.serializedObject.targetObject as BuffConfigData;
            var original = index < 0 ? null : owner.effects.ToArray();
            var window = EditorWindow.focusedWindow;
            PopupWindow.Show(rect, new SelectEffectPopWindow(effect =>
            {
                if (ApplyEffect(owner, index, original, effect) && window)
                {
                    window.Repaint();
                }
            }));
        }

        internal static bool ApplyEffect(BuffConfigData owner, int index, EffectData[] original, EffectData effect)
        {
            if (!owner || !effect || !AssetDatabase.Contains(owner) || !AssetDatabase.Contains(effect))
            {
                return false;
            }

            // 弹窗比当前绘制事件存活更久。重新读取目标行，避免写入已释放的序列化属性。
            using var serialized = new SerializedObject(owner);
            using var effects = serialized.FindProperty(nameof(BuffConfigData.effects));
            bool replacing = index >= 0;
            if (!replacing)
            {
                index = effects.arraySize;
                effects.InsertArrayElementAtIndex(index);
            }
            else if (original == null || index >= effects.arraySize || original.Length != effects.arraySize)
            {
                return false;
            }
            else
            {
                // 同一个效果可出现多次。弹窗打开后若列表发生了重排，原索引可能已指向另一个相同引用。
                for (int i = 0; i < original.Length; i++)
                {
                    if (!ReferenceEquals(owner.effects[i], original[i]))
                    {
                        return false;
                    }
                }
            }

            using var row = effects.GetArrayElementAtIndex(index);
            row.objectReferenceValue = effect;
            if (!serialized.ApplyModifiedProperties())
            {
                return false;
            }

            AssetDatabase.SaveAssetIfDirty(owner);
            return true;
        }
    }
}

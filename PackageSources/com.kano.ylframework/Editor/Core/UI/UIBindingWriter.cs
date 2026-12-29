using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace YLFramework.Editor.Core
{
    internal static class UIBindingWriter
    {
        internal static bool CanEdit(GameObject root, out string reason)
        {
            reason = null;
            if (!root || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
            {
                reason = "请在编辑模式下选取有效对象，等待编译结束。";
                return false;
            }

            if ((root.hideFlags & HideFlags.NotEditable) != 0 || PrefabUtility.IsPartOfImmutablePrefab(root))
            {
                reason = "目标不可编辑，请选用可写的业务 Prefab 或场景实例。";
                return false;
            }

            bool persistent = EditorUtility.IsPersistent(root);
            var stage = persistent ? null : PrefabStageUtility.GetPrefabStage(root);
            if (!persistent && stage == null)
            {
                if (!root.scene.IsValid() || EditorSceneManager.IsPreviewScene(root.scene))
                {
                    reason = "请在场景或 Prefab 模式中选择目标。";
                    return false;
                }
                return true;
            }

            string path = persistent ? AssetDatabase.GetAssetPath(root) : stage.assetPath;
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) ||
                !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(path) || new FileInfo(path).IsReadOnly || !AssetDatabase.IsOpenForEdit(path))
            {
                reason = "仅支持 Assets 下可写的 Prefab。";
                return false;
            }

            if (persistent && PrefabStageUtility.GetCurrentPrefabStage()?.assetPath == path)
            {
                reason = "该 Prefab 正在编辑，请从 Prefab 模式中重新打开工具。";
                return false;
            }
            return true;
        }

        internal static bool HasUnsavedChanges(GameObject root) =>
            root.GetComponentsInChildren<Component>(true).Any(component =>
                component && (EditorUtility.IsDirty(component) || EditorUtility.IsDirty(component.gameObject)));

        // 新挂载的组件由创建流程负责保存和撤销边界。所有赋值先在序列化缓冲中通过检查。
        internal static void AssignNew(MonoBehaviour target, IReadOnlyDictionary<string, Component> values)
        {
            var preview = new UIBindingPreview(target);
            using var data = new SerializedObject(target);
            foreach (var pair in values)
            {
                var field = preview.Fields.Find(item => item.Name == pair.Key);
                if (field == null || field.IsCollection || field.IsLocked || field.Current[0] ||
                    !pair.Value || !field.Candidates.Contains(pair.Value))
                {
                    throw new InvalidOperationException($"无法把本地组件写入新字段 {pair.Key}，请在 Inspector 中核对。");
                }
                data.FindProperty(field.Name).objectReferenceValue = pair.Value;
            }
            if (values.Count > 0 && !data.ApplyModifiedProperties())
            {
                throw new InvalidOperationException("Unity 未写入新字段，请在 Inspector 中核对。");
            }
        }

        internal static int Apply(UIBindingPreview preview)
        {
            var target = preview.Target;
            if (!target || (target.hideFlags & HideFlags.NotEditable) != 0)
            {
                throw new InvalidOperationException("原组件已移除或不可编辑。");
            }
            if (!CanEdit(target.gameObject, out string reason))
            {
                throw new InvalidOperationException(reason);
            }

            var current = new UIBindingPreview(target, preview.ItemRoot, preview.Excluded);
            if (current.Location != preview.Location)
            {
                throw new InvalidOperationException("目标位置已变化，请重新核对。");
            }

            using var data = new SerializedObject(target);
            int count = 0;
            foreach (var field in preview.Fields.Where(item => item.IsSelected))
            {
                var actual = current.Fields.Find(item => item.Name == field.Name);
                if (actual == null || actual.IsLocked || field.IsLocked || actual.Type != field.Type ||
                    actual.IsCollection != field.IsCollection || !actual.Candidates.SequenceEqual(field.Candidates) ||
                    !actual.Paths.SequenceEqual(field.Paths) || !actual.Current.SequenceEqual(field.Current) ||
                    field.Proposed.Length == 0 || field.Proposed.Any(value => !value || !actual.Candidates.Contains(value)))
                {
                    throw new InvalidOperationException($"字段 {field.Name} 或候选已变化，请重新核对。");
                }

                if (!field.HasChange)
                {
                    continue;
                }
                var property = data.FindProperty(field.Name);
                if (field.IsCollection)
                {
                    property.arraySize = field.Proposed.Length;
                    for (int i = 0; i < field.Proposed.Length; i++)
                    {
                        property.GetArrayElementAtIndex(i).objectReferenceValue = field.Proposed[i];
                    }
                }
                else
                {
                    property.objectReferenceValue = field.Proposed[0];
                }
                count++;
            }

            if (count == 0)
            {
                return 0;
            }

            // SerializedObject 负责 Undo 与实例覆盖。只为明确选中的项目资产落盘，Stage 和场景由用户保存。
            bool persistent = EditorUtility.IsPersistent(target);
            var root = target.transform.root.gameObject;
            if (persistent && HasUnsavedChanges(root))
            {
                throw new InvalidOperationException("Prefab 有尚未保存的修改，请先在 Prefab 模式中核对。");
            }

            if (!data.ApplyModifiedProperties())
            {
                throw new InvalidOperationException("Unity 未写入这些引用，请核对目标和字段。");
            }
            if (persistent)
            {
                PrefabUtility.SavePrefabAsset(root, out bool saved);
                if (!saved)
                {
                    throw new InvalidOperationException("引用已修改，但 Prefab 保存失败。请检查写入权限或撤销本次修改。");
                }
            }
            return count;
        }
    }
}

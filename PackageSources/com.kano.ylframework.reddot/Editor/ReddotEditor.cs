using System.Globalization;
using UnityEditor;
using UnityEngine;

namespace YLFramework.RedDots.Editor
{
    /// <summary>编辑红点绑定，核对实际匹配路径和运行状态。</summary>
    [CustomEditor(typeof(Reddot)), CanEditMultipleObjects]
    internal sealed class ReddotEditor : UnityEditor.Editor
    {
        private bool _showRuntime;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"), new GUIContent("脚本"));
            }
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("绑定", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("path"),
                new GUIContent("红点路径", "使用 / 分段，例如 Mail/Gift。路径区分大小写，空路径不显示红点。"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("indicator"),
                new GUIContent("显示对象", "组件切换此 GameObject 的激活状态。它不能是监听组件所在物体或其祖先。"));
            // Inspector 直接写入序列化字段，不会经过 Path 和 Indicator 的 setter。逐个刷新播放中的实例。
            if (serializedObject.ApplyModifiedProperties())
            {
                foreach (var edited in targets)
                {
                    if (edited is Reddot display && IsPlayingTarget(display))
                    {
                        display.Refresh();
                    }
                }
            }

            if (serializedObject.isEditingMultipleObjects || !(target is Reddot reddot) || !reddot)
            {
                return;
            }

            string normalizedPath = ReddotManager.NormalizePath(reddot.Path);
            EditorGUILayout.Space(4f);
            if (normalizedPath.Length == 0)
            {
                EditorGUILayout.HelpBox("填写红点路径后，组件才会按路径更新显示对象。", MessageType.Info);
            }
            else
            {
                EditorGUILayout.LabelField("规范路径", EditorStyles.miniLabel);
                EditorGUILayout.LabelField(new GUIContent(normalizedPath, normalizedPath), EditorStyles.wordWrappedLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(new GUIContent("复制路径", "复制运行时用于匹配的路径。"), GUILayout.Width(88f)))
                    {
                        GUIUtility.systemCopyBuffer = normalizedPath;
                        var owner = EditorWindow.focusedWindow;
                        if (owner)
                        {
                            owner.ShowNotification(new GUIContent("已复制路径"), 1);
                        }
                    }
                }
            }

            var indicator = reddot.Indicator;
            if (!indicator)
            {
                EditorGUILayout.HelpBox("请选择要显示红点的对象。", MessageType.Info);
            }
            else if (indicator == reddot.gameObject || reddot.transform.IsChildOf(indicator.transform))
            {
                EditorGUILayout.HelpBox("显示对象不能是当前物体或其祖先，否则组件不会切换它的激活状态。", MessageType.Warning);
            }

            if (IsPlayingTarget(reddot))
            {
                EditorGUILayout.Space(6f);
                _showRuntime = EditorGUILayout.Foldout(_showRuntime, "运行状态", true);
                if (_showRuntime)
                {
                    var snapshot = ReddotManager.GetSnapshot(normalizedPath);
                    EditorGUILayout.LabelField(new GUIContent("路径聚合值", "当前配置路径的聚合值。没有节点数据时为 0。"),
                        new GUIContent(snapshot.Value.ToString(CultureInfo.InvariantCulture)));
                    EditorGUILayout.LabelField("显示对象状态", GetIndicatorState(indicator));
                }
            }
        }

        public override bool RequiresConstantRepaint() =>
            _showRuntime && !serializedObject.isEditingMultipleObjects && IsPlayingTarget(target as Reddot);

        private static bool IsPlayingTarget(Reddot reddot) =>
            reddot && !EditorUtility.IsPersistent(reddot) && reddot.gameObject.scene.IsValid()
            && Application.IsPlaying(reddot.gameObject);

        private static string GetIndicatorState(GameObject indicator)
        {
            if (!indicator)
            {
                return "未指定";
            }

            if (!indicator.activeSelf)
            {
                return "未激活";
            }

            return indicator.activeInHierarchy ? "已激活" : "父级未激活";
        }
    }
}

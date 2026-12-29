using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using YLFramework.Core;
using YLFramework.UI;

namespace YLFramework.Editor.Core
{
    internal enum UIWindowPreset
    {
        Default,
        FullScreen,
        Modal,
        Hud
    }

    // 布局只提供起点。显示设置属于实际挂载的业务 Panel，不在 Prefab 上放占位脚本。
    internal static class UIWindowTemplates
    {
        private const string Menu = "Assets/Create/YLFramework/UI 布局/";
        private const string Presets = "CONTEXT/PanelBase/YLFramework/显示预设/";
        internal const string LayoutRoot = "Packages/com.kano.ylframework/Editor/Core/UI/Templates/";
        internal const string ControlsRoot = "Packages/com.kano.ylframework/Prefabs/";

        [MenuItem(Menu + "普通窗口…", false, 201)]
        private static void CreateWindow() => Save(LayoutRoot + "Window.prefab", "Window");

        [MenuItem(Menu + "全屏窗口…", false, 202)]
        private static void CreateFullScreen() => Save(LayoutRoot + "FullScreen.prefab", "FullScreen");

        [MenuItem(Menu + "模态窗口…", false, 203)]
        private static void CreateModal() => Save(LayoutRoot + "Modal.prefab", "Modal");

        [MenuItem(Menu + "HUD…", false, 204)]
        private static void CreateHud() => Save(LayoutRoot + "Hud.prefab", "Hud");

        [MenuItem(Menu + "滚动列表…", false, 220)]
        private static void CreateList() => Save(ControlsRoot + "UIList.prefab", "ItemList");

        [MenuItem(Menu + "列表条目…", false, 221)]
        private static void CreateItem() => Save(ControlsRoot + "UIListItem.prefab", "ListItem");

        [MenuItem(Menu + "对话框…", false, 222)]
        private static void CreateDialog() => Save(ControlsRoot + "Dialog.prefab", "Dialog");

        [MenuItem(Presets + "普通窗口")]
        private static void SetWindow(MenuCommand menu) => ApplyFromMenu(menu, UIWindowPreset.Default);

        [MenuItem(Presets + "全屏窗口")]
        private static void SetFullScreen(MenuCommand menu) =>
            ApplyFromMenu(menu, UIWindowPreset.FullScreen);

        [MenuItem(Presets + "模态窗口")]
        private static void SetModal(MenuCommand menu) => ApplyFromMenu(menu, UIWindowPreset.Modal);

        [MenuItem(Presets + "HUD")]
        private static void SetHud(MenuCommand menu) => ApplyFromMenu(menu, UIWindowPreset.Hud);

        private static void Save(string source, string name)
        {
            var folder = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (!AssetDatabase.IsValidFolder(folder))
            {
                folder = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            }

            if (folder == null || !folder.StartsWith("Assets/", StringComparison.Ordinal))
            {
                folder = "Assets";
            }

            string path = EditorUtility.SaveFilePanelInProject("新建 UI 布局", name, "prefab",
                "请在 Assets 的业务目录中选择新文件。", folder);
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            try
            {
                Selection.activeObject = Copy(source, path);
                EditorGUIUtility.PingObject(Selection.activeObject);
            }
            catch (Exception error) when (error is IOException || error is InvalidOperationException ||
                                          error is UnauthorizedAccessException)
            {
                Debug.LogError($"无法创建 UI 布局 {path}。{error.Message}");
            }
        }

        internal static GameObject Copy(string source, string path)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileNameWithoutExtension(path).Length == 0)
            {
                throw new IOException("请选择新的 .prefab 文件。");
            }
            CreateModuleCommand.ValidateDirectory(Path.GetDirectoryName(path)?.Replace('\\', '/'));
            if (File.Exists(path) || Directory.Exists(path) || File.Exists(path + ".meta") ||
                Directory.Exists(path + ".meta") || !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path)))
            {
                throw new IOException("目标路径或其 .meta 已存在，请换一个名称。");
            }

            if (!AssetDatabase.LoadAssetAtPath<GameObject>(source) || !AssetDatabase.CopyAsset(source, path))
            {
                throw new IOException($"无法复制模板 {source}，请检查包内容和目录写入权限。");
            }

            var copy = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!copy)
            {
                throw new IOException("新资产尚未成功导入。请先检查 Project 和 Console，再决定如何处理。");
            }
            return copy;
        }

        private static void ApplyFromMenu(MenuCommand menu, UIWindowPreset preset)
        {
            var panel = (PanelBase)menu.context;
            if (!UIBindingWriter.CanEdit(panel.gameObject, out string reason))
            {
                Debug.LogWarning(reason, panel);
                return;
            }
            ApplyPreset(panel, preset);
        }

        internal static void ApplyPreset(PanelBase target, UIWindowPreset preset)
        {
            if (!target || (target.hideFlags & HideFlags.NotEditable) != 0 ||
                (EditorUtility.IsPersistent(target) && !UIBindingWriter.CanEdit(target.gameObject, out _)))
            {
                throw new InvalidOperationException("请在可写的业务 Panel 上应用显示预设。");
            }

            // 保留层号、优先级、实例模式和缓存约定。射线由布局中各 Graphic 自己决定。
            using var data = new SerializedObject(target);
            var settings = data.FindProperty("settings");
            settings.FindPropertyRelative("modal").boolValue = target is DialogPanel || preset == UIWindowPreset.Modal;
            settings.FindPropertyRelative("coversRoot").boolValue = preset == UIWindowPreset.FullScreen;
            settings.FindPropertyRelative("participatesInTop").boolValue = preset != UIWindowPreset.Hud;
            data.ApplyModifiedProperties();
        }
    }
}

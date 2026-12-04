using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Resource
{
    /// <summary>将官方 Play Mode Script 选择器接入资源工作台。</summary>
    internal static class ResourcePlayModeScripts
    {
        private const string UnknownMode = "运行模式 · 读取当前模式…";
        private const string ExistingBuildHint = "播放时加载当前平台已构建的内容，远端分组需要能访问加载路径。切换运行模式会保存本机偏好。";
        private const string LocalPreferenceHint = "选择编辑器播放时如何读取资源。快速直读直接使用项目资产，无需先构建内容。切换会保存本机偏好。";

        internal static string CachePath => Path.Combine(Application.dataPath, "..", "Library", "AddressablesConfig.dat");

        internal static Button CreateButton(Func<AddressableAssetSettings> settings) => new ModeControl(settings).Button;

        internal static void Refresh(Button button) => (button?.userData as ModeControl)?.Refresh();

        internal static bool IsProjectDefault(AddressableAssetSettings settings)
        {
            if (!settings)
            {
                return false;
            }

            var guid = ReadProjectDefaultGuid();
            return !string.IsNullOrEmpty(guid) &&
                string.Equals(guid, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings)), StringComparison.Ordinal);
        }

        internal static string ReadProjectDefaultGuid()
        {
            if (!EditorBuildSettings.TryGetConfigObject(AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName,
                    out AddressableAssetSettingsDefaultObject registration) || !registration)
            {
                return null;
            }

            // 官方默认设置 getter 会注册导入回调，在 1.29 中还会同步处理积压的导入并迁移 Profile。
            using var serialized = new SerializedObject(registration);
            return serialized.FindProperty("m_AddressableAssetSettingsGuid")?.stringValue;
        }

        private static bool EditorIsReady => !EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode &&
            !EditorApplication.isCompiling && !EditorApplication.isUpdating && !BuildPipeline.isBuildingPlayer;

        internal static bool CanSwitch(AddressableAssetSettings settings) => EditorIsReady && IsProjectDefault(settings);

        internal enum SwitchResult
        {
            Saved,
            Rejected,
            SaveUnconfirmed
        }

        internal static SwitchResult Switch(AddressableAssetSettings settings, ScriptableObject target, out string error, int preferredIndex = -1)
        {
            error = null;
            if (!CanSwitch(settings))
            {
                error = "请在编辑器空闲时使用项目默认资源设置切换运行模式。";
                return SwitchResult.Rejected;
            }

            int index;
            try
            {
                // 选择器打开后，构建脚本列表可能发生变化。
                index = FindBuilderIndex(settings.DataBuilders, target, preferredIndex);
                if (index < 0 || !(settings.GetDataBuilder(index) is IDataBuilder builder) ||
                    !builder.CanBuildData<AddressablesPlayModeBuildResult>())
                {
                    error = "所选运行脚本已失效。请重新打开列表选择。";
                    return SwitchResult.Rejected;
                }

                if (index >= settings.DataBuilders.Count || settings.DataBuilders[index] != target || !CanSwitch(settings))
                {
                    error = "运行脚本列表在检查期间发生变化。请重新选择。";
                    return SwitchResult.Rejected;
                }
            }
            catch (Exception exception)
            {
                error = "无法检查所选运行脚本。\n" + exception.Message;
                return SwitchResult.Rejected;
            }

            try
            {
                if (settings.ActivePlayModeDataBuilderIndex == index &&
                    ResourcePlayModeCache.TryReadInstalledFormat(CachePath, out int savedIndex) && savedIndex == index)
                {
                    return SwitchResult.Saved;
                }

                // 官方先更新内存索引再写入文件。重试时可能需要重新保存同一索引。
                settings.ActivePlayModeDataBuilderIndex = index;
                if (ResourcePlayModeCache.TryReadInstalledFormat(CachePath, out int writtenIndex) && writtenIndex == index &&
                    settings.ActivePlayModeDataBuilderIndex == index)
                {
                    return SwitchResult.Saved;
                }

                error = "已请求切换运行模式，但未能从本机缓存核实保存结果。可重新选择同一模式。";
            }
            catch (Exception exception)
            {
                error = "无法确认运行模式已保存。可在本机缓存允许写入后重新选择同一模式。\n" + exception.Message;
            }

            return SwitchResult.SaveUnconfirmed;
        }

        private static int FindBuilderIndex(List<ScriptableObject> builders, ScriptableObject target, int preferredIndex)
        {
            if (!target)
            {
                return -1;
            }

            if (preferredIndex >= 0 && preferredIndex < builders.Count && builders[preferredIndex] == target)
            {
                return preferredIndex;
            }

            int index = builders.IndexOf(target);
            return index == builders.LastIndexOf(target) ? index : -1;
        }

        private static string BuilderName(ScriptableObject asset, bool useBuilderName = false)
        {
            var type = asset.GetType();
            if (type == typeof(BuildScriptFastMode))
            {
                return "快速直读资产数据库";
            }

            if (type == typeof(BuildScriptPackedPlayMode))
            {
                return "使用已构建内容";
            }

            if (type.FullName == "UnityEditor.AddressableAssets.Build.DataBuilders.BuildScriptVirtualMode")
            {
                return "模拟分组";
            }

            // 被动刷新读取资产名，避免调用自定义脚本的 Name。
            return useBuilderName && asset is IDataBuilder builder ? builder.Name : asset.name;
        }

        private static bool IsOfficialPlayerOnlyBuilder(Type type)
        {
            // 派生脚本可以支持 Play Mode。只在显式打开菜单或切换时查询脚本能力。
#if YL_ADDRESSABLES_5
            return type == typeof(BuildScriptPackedMode) || type == typeof(BuildScriptSchemaDriven);
#else
            return type == typeof(BuildScriptPackedMode);
#endif
        }

        private sealed class ModeControl
        {
            private readonly Func<AddressableAssetSettings> _settings;
            private readonly IVisualElementScheduledItem _availability;
            private AddressableAssetSettings _displaySettings;
            private int? _liveIndex;
            private int? _displayIndex;
            private bool _defaultSettings;
            private bool _saveUnconfirmed;

            internal ModeControl(Func<AddressableAssetSettings> settings)
            {
                _settings = settings ?? throw new ArgumentNullException(nameof(settings));
                Button = new Button(OpenMenu) { name = "resource-play-mode", userData = this };
                Button.AddToClassList("resource-state-chip");
                ResourceWorkbenchMenu.BindTrigger(Button);
                Button.RegisterCallback<AttachToPanelEvent>(OnAttach);
                Button.RegisterCallback<DetachFromPanelEvent>(OnDetach);
                _availability = Button.schedule.Execute(RefreshAvailability).Every(300);
                _availability.Pause();
                Refresh();
            }

            internal Button Button
            {
                get;
            }

            private void OnAttach(AttachToPanelEvent evt)
            {
                AddressableAssetSettings.OnModificationGlobal += OnAddressablesChanged;
                EditorApplication.projectChanged += Refresh;
                _availability.Resume();
                Refresh();
            }

            private void OnDetach(DetachFromPanelEvent evt)
            {
                AddressableAssetSettings.OnModificationGlobal -= OnAddressablesChanged;
                EditorApplication.projectChanged -= Refresh;
                _availability.Pause();
            }

            private void OnAddressablesChanged(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object value)
            {
                if (settings != _settings())
                {
                    return;
                }

                if (change == AddressableAssetSettings.ModificationEvent.ActivePlayModeScriptChanged)
                {
                    // 官方在偏好保存后才发送此事件。
                    _liveIndex = null;
                    _saveUnconfirmed = false;
                    Refresh();
                }
                else if (change == AddressableAssetSettings.ModificationEvent.DataBuilderAdded ||
                    change == AddressableAssetSettings.ModificationEvent.DataBuilderRemoved)
                {
                    Refresh();
                }
            }

            private void RefreshAvailability() => Button.SetEnabled(_defaultSettings && EditorIsReady);

            internal void Refresh()
            {
                var settings = _settings();
                if (_displaySettings != settings)
                {
                    _displaySettings = settings;
                    _liveIndex = null;
                    _saveUnconfirmed = false;
                }

                _defaultSettings = IsProjectDefault(settings);
                _displayIndex = null;
                RefreshAvailability();
                if (!_defaultSettings)
                {
                    Button.text = "运行模式 · 项目默认设置";
                    Button.tooltip = "在项目默认资源设置中查看和切换编辑器运行模式。";
                    return;
                }

                if (_saveUnconfirmed)
                {
                    Button.text = "运行模式 · 保存待确认 ▾";
                    Button.tooltip = "尚未确认运行模式已保存。可重新选择要保存的模式。";
                    return;
                }

                _displayIndex = ResourcePlayModeCache.TryReadInstalledFormat(CachePath, out int index) ? index : _liveIndex;

                if (!_displayIndex.HasValue)
                {
                    Button.text = UnknownMode;
                    Button.tooltip = "当前没有可读取的本机缓存。点击查看可用模式或请求 Unity 读取。";
                    return;
                }

                int current = _displayIndex.Value;
                var builders = settings.DataBuilders;
                var asset = current >= 0 && current < builders.Count ? builders[current] : null;
                if (!asset || asset is not IDataBuilder || IsOfficialPlayerOnlyBuilder(asset.GetType()))
                {
                    Button.text = "运行模式 · 当前选项不可用 ▾";
                    Button.tooltip = "当前索引没有对应的运行脚本。请显式选择可用模式。";
                    return;
                }

                Button.text = "运行模式 · " + BuilderName(asset) + " ▾";
                Button.tooltip = asset.GetType() == typeof(BuildScriptPackedPlayMode) ? ExistingBuildHint : LocalPreferenceHint;
            }

            private void OpenMenu()
            {
                var settings = _settings();
                if (!CanSwitch(settings))
                {
                    Refresh();
                    return;
                }

                Refresh();
                var menu = new ResourceWorkbenchMenu();
                if (!_displayIndex.HasValue && !_saveUnconfirmed)
                {
                    menu.Add("读取当前模式…", () => ReadOfficial(settings));
                    menu.AddSeparator();
                }

                var usedLabels = new HashSet<string>(StringComparer.Ordinal);
                var assets = settings.DataBuilders.ToArray();
                for (int i = 0; i < assets.Length; i++)
                {
                    var asset = assets[i];
                    if (!asset || !(asset is IDataBuilder builder))
                    {
                        continue;
                    }

                    try
                    {
                        if (!builder.CanBuildData<AddressablesPlayModeBuildResult>())
                        {
                            continue;
                        }

                        string label = BuilderName(asset, useBuilderName: true);
                        label = string.IsNullOrWhiteSpace(label) ? asset.name : label;
                        label = string.IsNullOrWhiteSpace(label) ? "自定义运行脚本" : label.Replace('/', '／');
                        if (!usedLabels.Add(label))
                        {
                            label += "（" + (i + 1) + "）";
                            while (!usedLabels.Add(label))
                            {
                                label += "·";
                            }
                        }

                        int slot = i;
                        menu.Add(label, () => Select(settings, asset, slot), isChecked: _displayIndex == slot);
                    }
                    catch (Exception)
                    {
                        menu.Add("不可用 · " + asset.name.Replace('/', '／'), null, disabledReason: "当前脚本无法提供运行模式。");
                    }
                }

                if (usedLabels.Count == 0)
                {
                    menu.Add("未登记可用的编辑器运行脚本", null, disabledReason: "请在官方设置中核对 Data Builders。");
                }

                menu.Open(Button);
            }

            private void ReadOfficial(AddressableAssetSettings settings)
            {
                if (_settings() != settings || !CanSwitch(settings) || !ConfirmOfficialRead())
                {
                    return;
                }

                try
                {
                    _liveIndex = settings.ActivePlayModeDataBuilderIndex;
                }
                catch (Exception exception)
                {
                    EditorUtility.DisplayDialog("读取运行模式失败", exception.Message, "关闭");
                }

                Refresh();
            }

            private void Select(AddressableAssetSettings settings, ScriptableObject asset, int slot)
            {
                if (_settings() != settings || (!_displayIndex.HasValue &&
                    !ResourcePlayModeCache.TryReadInstalledFormat(CachePath, out _) && !ConfirmOfficialRead()))
                {
                    return;
                }

                var result = Switch(settings, asset, out string error, slot);
                if (result != SwitchResult.Rejected)
                {
                    _liveIndex = null;
                    _saveUnconfirmed = result == SwitchResult.SaveUnconfirmed;
                }

                Refresh();
                if (result != SwitchResult.Saved)
                {
                    EditorUtility.DisplayDialog("切换运行模式", error, "关闭");
                }
            }

            private static bool ConfirmOfficialRead() => !File.Exists(CachePath) ||
                EditorUtility.DisplayDialog("读取本机运行偏好",
                    "Unity 可能转换或重置无法读取的本机 Addressables 缓存。", "继续", "取消");
        }
    }
}

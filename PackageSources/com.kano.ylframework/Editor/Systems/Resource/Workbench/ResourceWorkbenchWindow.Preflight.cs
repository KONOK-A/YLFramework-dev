using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using BuildCheck = YLFramework.Editor.Resource.ResourceEditorOperations.BuildCheck;
using BuildCheckKind = YLFramework.Editor.Resource.ResourceEditorOperations.BuildCheckKind;
using BuildCheckState = YLFramework.Editor.Resource.ResourceEditorOperations.BuildCheckState;
using ExtensionNotice = YLFramework.Editor.Resource.ResourceWorkbenchExtensionHost.Notice;
using static YLFramework.Editor.Resource.ResourceDeliveryChecks;

namespace YLFramework.Editor.Resource
{
    public sealed partial class ResourceWorkbenchWindow
    {
        private sealed partial class DeliveryView
        {
            private void CheckBuild(bool validateConfiguration)
            {
                ShowPreflight(ResourceEditorOperations.InspectBuild(_settings, validateConfiguration));
            }

            internal void RefreshFromValidation(BuildCheck configuration)
            {
                ShowPreflight(ResourceEditorOperations.InspectBuild(_settings, validateConfiguration: false), configuration);
            }

            private void ShowPreflight(ResourceEditorOperations.BuildPreflight state, BuildCheck configuration = null)
            {
                bool contextChanged = _preflight != null && (!SameBuildContext(_preflight, state) ||
                    !SavedAuthoringChecks(_preflight).SequenceEqual(SavedAuthoringChecks(state)));
                if (contextChanged)
                {
                    _window._buildRevision++;
                }

                _preflight = state;
                configuration ??= state.CompletedConfiguration;
                if (configuration != null)
                {
                    _window.SetConfigurationResult(configuration);
                }
                else if (contextChanged && _window._configurationCheck != null)
                {
                    _window._isValidationStale = true;
                    _window.ShowProblems();
                }

                // 顶栏和交付页只共享配置检查的展示结果，正式构建仍使用本次预检的原始检查项。
                var current = _window._isValidationStale ? null : _window._configurationCheck;
                var checks = state.Checks.Select(check =>
                    check.Kind == BuildCheckKind.Configuration ? current ?? check : check).ToArray();
                if (configuration != null || _renderedChecks == null ||
                    _isRenderedConfigurationStale != _window._isValidationStale ||
                    !_renderedChecks.Select(CheckIdentity).SequenceEqual(checks.Select(CheckIdentity)))
                {
                    _renderedChecks = checks;
                    _isRenderedConfigurationStale = _window._isValidationStale;
                    ShowChecks(checks);
                }

                _context.text = $"{BuildTargetName(state.Target)} · {state.ProfileName ?? "未选 Profile"} · {state.BuilderName ?? "未配置 Player Builder"}";
                _context.tooltip = string.IsNullOrEmpty(state.ProfileId) ? null : $"Profile ID：{state.ProfileId}";
                var deliveryStatus = _settings
                    ? $"{(_settings.DisableCatalogUpdateOnStartup ? "仅手动检查" : "启动时自动检查")} · " +
                        $"远端 Catalog {(state.IsRemoteCatalogEnabled ? "开启" : "关闭")}"
                    : "等待选择资源设置";
                if (_controlledDelivery.text != deliveryStatus)
                {
                    _controlledDelivery.text = deliveryStatus;
                }
                UpdateBuildActions();
            }

            private void UpdateBuildActions()
            {
                if (_preflight == null)
                {
                    return;
                }

                var hasBlocker = _renderedChecks.Any(check => check.State == BuildCheckState.Blocked);
                string commonBlocker = null;
                if (!_settings)
                {
                    commonBlocker = "请选择资源设置。";
                }
                else if (hasBlocker)
                {
                    commonBlocker = "请先处理上方受阻项。";
                }

                var isRemoteCatalogDisabled = _settings && !_preflight.IsRemoteCatalogEnabled;
                var updateBlocker = isRemoteCatalogDisabled
                    ? "内容更新不可用。请开启并保存远端 Catalog。"
                    : commonBlocker;
                var isBusy = _window._pendingDeliveryBuild != null;
                var fullBlocker = commonBlocker;
                if (!isBusy && fullBlocker == null && IsPreviousArchive(_session.LastFullArchivePath, _fullPath.value))
                {
                    fullBlocker = "上次全量构建已使用此归档，请选择新路径。";
                }
                if (string.IsNullOrWhiteSpace(_fullPath.value))
                {
                    fullBlocker ??= "请选择新归档路径。";
                }
                if (string.IsNullOrWhiteSpace(_updatePath.value))
                {
                    updateBlocker ??= "请选择目标 Player 对应的可信历史归档。";
                }
                _fullBuild.SetEnabled(!isBusy && fullBlocker == null);
                _updateBuild.SetEnabled(!isBusy && updateBlocker == null);
                _updateSettings.style.display = isRemoteCatalogDisabled ? DisplayStyle.Flex : DisplayStyle.None;
                ShowMessage(_fullAvailability, fullBlocker, isNeutral: true);
                ShowMessage(_updateAvailability, updateBlocker, isNeutral: true);
            }

            private void ShowChecks(IReadOnlyList<BuildCheck> checks)
            {
                _checks.Clear();
                _passedChecks.Clear();
                int passed = 0;
                foreach (var check in checks.OrderBy(item => item.State switch
                {
                    BuildCheckState.Blocked => 0,
                    BuildCheckState.Warning => 1,
                    BuildCheckState.Pending => 2,
                    _ => 3
                }))
                {
                    bool isReady = check.State == BuildCheckState.Ready;
                    AddCheck(isReady ? _passedChecks : _checks, check);
                    if (isReady)
                    {
                        passed++;
                    }
                }
                _checks.style.display = _checks.childCount == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                _passedChecks.text = $"已通过（{passed}）";
                _passedChecks.style.display = passed == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            }

            private void AddCheck(VisualElement parent, BuildCheck check)
            {
                var id = check.Kind.ToString();
                var result = check.State switch
                {
                    BuildCheckState.Ready => "通过",
                    BuildCheckState.Warning => "提示",
                    BuildCheckState.Blocked => "受阻",
                    _ when check.Kind == BuildCheckKind.Configuration && _window._isValidationStale => "已过期",
                    _ => "待检查"
                };
                var status = check.State == BuildCheckState.Pending && check.Kind == BuildCheckKind.Configuration && _settings
                    ? result : result + " · " + check.Detail;
                var row = StatusRow("workbench-build-check-" + id, check.Title, status,
                    check.State.ToString().ToLowerInvariant());
                row.tooltip = check.Kind switch
                {
                    BuildCheckKind.Configuration => "检查资源登记、地址、分组和启动时使用的资源配置。",
                    BuildCheckKind.Profile => "当前 Profile 的变量用于解析构建和加载路径。",
                    _ => null
                };
                var detail = row.Q<Label>(className: "yl-delivery-check-detail");
                var actions = Styled(new VisualElement(), "yl-delivery-check-actions");
                if (check.State == BuildCheckState.Blocked &&
                    check.Kind is BuildCheckKind.SettingsSaved or BuildCheckKind.GroupsAndSchemasSaved)
                {
                    var scope = check.Kind == BuildCheckKind.SettingsSaved
                        ? ResourceConfigurationSave.Scope.Settings
                        : ResourceConfigurationSave.Scope.GroupsAndSchemas;
                    var assets = ResourceConfigurationSave.Inspect(_settings, scope);
                    if (assets.Blocked.Count > 0)
                    {
                        detail.text += "\n" + string.Join("\n", assets.Blocked);
                    }

                    if (assets.Pending.Count > 0)
                    {
                        var save = AddAction(actions, "workbench-build-save-" + id, "保存资源配置",
                            () => SaveConfiguration(assets));
                        save.tooltip = "保存以下资源配置资产。\n" + string.Join("\n", assets.Pending);
                    }
                }

                if (check.Kind == BuildCheckKind.DefaultGroup && check.State == BuildCheckState.Blocked)
                {
                    AddAction(actions, "workbench-build-locate-" + id, "前往资源编排", _window.GuideDefaultGroup);
                }
                else if (check.Kind == BuildCheckKind.Configuration &&
                    (check.State == BuildCheckState.Blocked || check.State == BuildCheckState.Warning))
                {
                    AddAction(actions, "workbench-build-locate-" + id, "查看问题", _window.OpenProblems);
                }
                else if (check.State == BuildCheckState.Blocked && check.Target)
                {
                    AddAction(actions, "workbench-build-locate-" + id, "定位", () => EditorGUIUtility.PingObject(check.Target));
                }
                if (actions.childCount > 0)
                {
                    row.Add(actions);
                }
                parent.Add(row);
            }

            private void SaveConfiguration(ResourceConfigurationSave.Result preview)
            {
                TryShow(_preflightMessage, () =>
                {
                    var focused = _checks.focusController?.focusedElement as VisualElement;
                    bool hadCheckFocus = focused != null && _checks.Contains(focused);
                    var result = ResourceConfigurationSave.Save(preview);
                    CheckBuild(validateConfiguration: true);
                    RefreshExtensions();

                    var messages = new List<string>();
                    if (result.Saved.Count > 0)
                    {
                        messages.Add("已保存资源配置：" + string.Join("、", result.Saved));
                    }
                    messages.AddRange(result.Blocked);
                    ShowMessage(_preflightMessage, messages.Count == 0 ? "没有待保存的资源配置。" :
                        string.Join("\n", messages), isError: result.Blocked.Count > 0);
                    if (hadCheckFocus && focused.panel == null && _recheck.focusController?.focusedElement == null)
                    {
                        _recheck.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(_recheck);
                        _recheck.Focus();
                    }
                });
            }

            private static VisualElement StatusRow(string name, string title, string message, string state)
            {
                var row = Styled(new VisualElement { name = name }, "yl-delivery-check");
                var summary = Styled(new VisualElement(), "yl-delivery-check-summary");
                summary.Add(Styled(new VisualElement { pickingMode = PickingMode.Ignore },
                    "yl-delivery-dot", "yl-delivery-dot-" + state));
                summary.Add(Styled(LiteralLabel(title), "yl-delivery-check-title"));
                summary.Add(Styled(LiteralLabel(message), "yl-delivery-check-detail"));
                row.Add(summary);
                return row;
            }

            private void RefreshExtensions()
            {
                var section = new VisualElement { name = "workbench-delivery-extensions" };
                _buildNotices.Clear();
                if (_settings)
                {
                    var (defaultGroup, isFallback) = ResourceGroupLifecycleEdits.GetDefault(_settings);
                    var context = new ResourceWorkbenchDeliveryContext(AssetDatabase.GetAssetPath(_settings),
                        defaultGroup && !isFallback ? AssetDatabase.GetAssetPath(defaultGroup) : null);
                    _extensions.Inspect(context, (title, rows, notices) =>
                    {
                        if (rows.Count > 0)
                        {
                            // 先在脱离面板的容器中构建，任意一行失败时整张卡片不进入交付页。
                            var buffer = new VisualElement();
                            var card = ExtensionCard(buffer, title);
                            var list = Styled(new VisualElement(), "yl-delivery-list");
                            foreach (var item in rows)
                            {
                                var row = StatusRow("workbench-delivery-extension-row", item.Label, item.Value ?? "—",
                                    ExtensionState(item.Severity));
                                var guid = ExtensionAssetGuid(item.AssetPath);
                                if (!string.IsNullOrEmpty(guid))
                                {
                                    AddAction(row, "workbench-delivery-extension-locate", "定位", () => LocateExtensionAsset(guid));
                                }
                                list.Add(row);
                            }
                            card.Add(list);
                            section.Add(card);
                        }
                        foreach (var notice in notices)
                        {
                            if (!_buildNotices.Any(item => item.Source == title &&
                                item.Notice.Text == notice.Text && item.Notice.Severity == notice.Severity))
                            {
                                _buildNotices.Add((title, notice));
                            }
                        }
                    }, typeName =>
                    {
                        var card = ExtensionCard(section, "扩展报告暂不可用");
                        var detail = $"{typeName} 无法显示交付状态，可使用上方“重新检查”重试。";
                        card.Add(Styled(LiteralLabel(detail), "yl-card-copy"));
                    });
                }

                _extensionSlot.Clear();
                var hasCards = section.childCount > 0;
                _extensionSlot.style.display = hasCards ? DisplayStyle.Flex : DisplayStyle.None;
                if (hasCards)
                {
                    _extensionSlot.Add(section);
                }
                ShowBuildNotices(_fullNoticeSlot);
                ShowBuildNotices(_updateNoticeSlot);
                if (_confirmationNoticeSlot != null)
                {
                    ShowBuildNotices(_confirmationNoticeSlot, _pinnedNoticeSlot);
                }
            }

            private static VisualElement ExtensionCard(VisualElement parent, string title)
            {
                var card = Card(parent, "workbench-delivery-extension", title);
                card.Q<Label>(className: "yl-card-title").enableRichText = false;
                return card;
            }

            private static string ExtensionState(HelpBoxMessageType severity) => severity switch
            {
                HelpBoxMessageType.Error => "blocked",
                HelpBoxMessageType.Warning => "warning",
                HelpBoxMessageType.None => "ready",
                _ => "pending"
            };

            private (string Source, ExtensionNotice Notice)[] PinnedBuildNotices()
            {
                const int MaxPinnedCharacters = 64;
                // 固定区只容纳两条短警告。框架包的交付提醒优先，同一来源不挤占另一来源的位置。
                var candidates = _buildNotices.Where(item =>
                {
                    if (item.Notice.Severity is not (HelpBoxMessageType.Warning or HelpBoxMessageType.Error))
                    {
                        return false;
                    }
                    string text = item.Source + " · " + item.Notice.Text;
                    return text.Length <= MaxPinnedCharacters && !text.Contains('\n') && !text.Contains('\r');
                }).OrderByDescending(item => item.Notice.FromFrameworkPackage).ToArray();
                var firstPerSource = candidates.GroupBy(item => item.Source).Select(group => group.First());
                return firstPerSource.Concat(candidates).Distinct().Take(2).ToArray();
            }

            private void ShowBuildNotices(VisualElement slot, VisualElement pinned = null)
            {
                slot.Clear();
                if (pinned != null)
                {
                    pinned.Clear();
                    pinned.style.display = DisplayStyle.None;
                }
                if (_buildNotices.Count == 0)
                {
                    return;
                }

                var fixedNotices = pinned == null ? null : PinnedBuildNotices();
                var list = new VisualElement { name = "workbench-delivery-build-notices" };
                foreach (var (source, notice) in _buildNotices)
                {
                    var style = notice.Severity switch
                    {
                        HelpBoxMessageType.Error => "error",
                        HelpBoxMessageType.Warning => "warning",
                        _ => "info"
                    };
                    var row = Styled(new VisualElement { name = "workbench-delivery-build-notice" },
                        "yl-delivery-check", "yl-delivery-build-notice", "yl-delivery-notice-" + style);
                    row.Add(Styled(new VisualElement { pickingMode = PickingMode.Ignore },
                        "yl-delivery-dot", "yl-delivery-dot-" + ExtensionState(notice.Severity)));
                    string text = source + " · " + notice.Text;
                    row.Add(Styled(LiteralLabel(text), "yl-delivery-check-detail"));
                    if (fixedNotices != null && fixedNotices.Contains((source, notice)))
                    {
                        pinned.Add(row);
                        pinned.style.display = DisplayStyle.Flex;
                    }
                    else
                    {
                        list.Add(row);
                    }
                }
                if (list.childCount > 0)
                {
                    slot.Add(list);
                }
            }

            private static string ExtensionAssetGuid(string path)
            {
                if (string.IsNullOrEmpty(path) ||
                    (!path.StartsWith("Assets/", StringComparison.Ordinal) &&
                     !path.StartsWith("Packages/", StringComparison.Ordinal)) ||
                    path.IndexOfAny(new[] { '\\', ':' }) >= 0 ||
                    path.Split('/').Any(segment => segment.Length == 0 || segment == "." || segment == ".."))
                {
                    return null;
                }

                var guid = AssetDatabase.AssetPathToGUID(path);
                return !string.IsNullOrEmpty(guid) && AssetDatabase.GUIDToAssetPath(guid) == path ? guid : null;
            }

            private void LocateExtensionAsset(string guid)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadMainAssetAtPath(path);
                if (!asset)
                {
                    RefreshExtensions();
                    _window.ShowError("定位的资产已移动或移除，请重新检查配置。");
                    return;
                }

                Selection.activeObject = asset;
                EditorGUIUtility.PingObject(asset);
            }

            private Label BuildMessage(bool isUpdate) => isUpdate ? _updateMessage : _fullMessage;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Resource;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using ExtensionNotice = YLFramework.Editor.Resource.ResourceWorkbenchExtensionHost.Notice;
using BuildCheck = YLFramework.Editor.Resource.ResourceEditorOperations.BuildCheck;
using BuildCheckKind = YLFramework.Editor.Resource.ResourceEditorOperations.BuildCheckKind;
using BuildCheckState = YLFramework.Editor.Resource.ResourceEditorOperations.BuildCheckState;
using BuildPreflight = YLFramework.Editor.Resource.ResourceEditorOperations.BuildPreflight;

namespace YLFramework.Editor.Resource
{
    public sealed partial class ResourceWorkbenchWindow
    {
        private DeliveryView _delivery;

        private void ClearDelivery()
        {
            _delivery?.Dispose();
            _delivery = null;
        }

        private sealed class DeliveryView : IDisposable
        {
            private static readonly CustomStyleProperty<Color> _selectionColor = new("--unity-selection-color");
            private readonly ResourceWorkbenchWindow _window;
            private readonly AddressableAssetSettings _settings;
            private readonly VisualElement _checks;
            private readonly VisualElement _report;
            private readonly VisualElement _preview;
            private readonly VisualElement _extensionSlot;
            private readonly VisualElement _ordinaryNoticeSlot;
            private readonly Label _context;
            private readonly Label _controlledDelivery;
            private readonly Label _buildMessage;
            private readonly Label _generationMessage;
            private readonly Button _fullBuild;
            private readonly Button _updateBuild;
            private readonly Button _writeCode;
            private readonly Button _locateDirectory;
            private readonly TextField _fullPath;
            private readonly TextField _updatePath;
            private readonly IVisualElementScheduledItem _refresh;
            private readonly ResourceWorkbenchExtensionHost _extensions = new();
            private readonly List<ExtensionNotice> _buildNotices = new();
            private readonly HashSet<int> _observedAssetIds = new();
            private ResourceCodeGenerator.ReferencePreview _code;
            private BuildPreflight _preflight;
            private BuildCheck _configuredCheck;
            private IReadOnlyList<BuildCheck> _renderedChecks;
            private bool _isRenderedConfigurationStale;
            private int _revision;
            private int _builderIndex = -1;
            private bool _isConfigurationStale;
            private bool _isBusy;
            private VisualElement _confirmation;
            private VisualElement _confirmationNoticeSlot;
            private Button _confirmationOwner;

            internal DeliveryView(ResourceWorkbenchWindow window)
            {
                _window = window;
                _settings = window.settings;
                var page = window.NewPage();

                var constants = Card(page, "workbench-delivery-constants", "常量代码生成");
                AddCopy(constants, "根据发布到 Catalog 的条目地址和标签生成 C# 常量。");
                var path = PathField("输出目录", "workbench-reference-directory", window.referenceDirectory);
                path.RegisterValueChangedCallback(evt =>
                {
                    window.referenceDirectory = evt.newValue;
                    RenderCode(null);
                    UpdateDirectoryLocation();
                });
                constants.Add(path);
                var codeActions = ActionRow(constants);
                AddAction(codeActions, "workbench-reference-browse", "浏览目录…", () => BrowseReferenceDirectory(path));
                _locateDirectory = AddAction(codeActions, "workbench-reference-locate", "定位目录", LocateReferenceDirectory);
                AddAction(codeActions, "workbench-reference-preview", "预览代码", PreviewCode);
                _writeCode = AddAction(codeActions, "workbench-reference-write", "生成并写入代码", WriteCode, "yl-primary");
                _preview = new VisualElement { name = "workbench-reference-result" };
                _generationMessage = Message(constants, "workbench-reference-message");
                constants.Add(_preview);
                RenderCode(null);
                UpdateDirectoryLocation();

                var preflight = Card(page, "workbench-delivery-preflight", "构建前预检");
                _context = Styled(LiteralLabel(""), "yl-card-copy");
                _context.name = "workbench-delivery-context";
                preflight.Add(_context);
                var deliveryStatus = StatusRow("workbench-delivery-controlled", "受控交付配置", "", "pending");
                _controlledDelivery = deliveryStatus.Q<Label>(className: "yl-delivery-check-detail");
                _controlledDelivery.tooltip = "按当前 Settings 显示。签名与信任由应用及发布流程配置。";
                preflight.Add(deliveryStatus);
                _checks = Styled(new VisualElement(), "yl-delivery-list");
                preflight.Add(_checks);
                AddAction(ActionRow(preflight), "workbench-delivery-recheck", "重新检查",
                    () => TryShow(_buildMessage, () =>
                    {
                        CheckBuild(validateConfiguration: true);
                        RefreshExtensions();
                    }));

                _extensionSlot = new VisualElement();
                page.Add(_extensionSlot);

                var content = new VisualElement { name = "workbench-delivery-content" };
                page.Add(content);
                _ordinaryNoticeSlot = new VisualElement();
                content.Add(_ordinaryNoticeSlot);

                var full = Card(content, "workbench-delivery-full", "全量构建并归档状态");
                AddCopy(full, "使用当前平台及构建环境。请选择新的 .bin 归档路径，保留已有归档供对应 Player 更新使用。");
                _fullPath = ArchiveField(full, isUpdate: false);
                var fullActions = ActionRow(full);
                AddAction(fullActions, "workbench-full-browse", "选择归档位置…", () => BrowseArchive(_fullPath, isUpdate: false));
                _fullBuild = AddAction(fullActions, "workbench-full-build", "全量构建并归档状态", () => ConfirmBuild(isUpdate: false), "yl-primary");

                var update = Card(content, "workbench-delivery-update", "从历史归档构建内容更新");
                AddCopy(update, "选择对应目标 Player 的可信归档。请核对构建所用的 Unity、Addressables、平台、环境与远端 Catalog 一致。");
                _updatePath = ArchiveField(update, isUpdate: true);
                var updateActions = ActionRow(update);
                AddAction(updateActions, "workbench-update-browse", "选择历史归档…", () => BrowseArchive(_updatePath, isUpdate: true));
                _updateBuild = AddAction(updateActions, "workbench-update-build", "从历史归档构建内容更新", () => ConfirmBuild(isUpdate: true), "yl-primary");

                _buildMessage = Message(content, "workbench-build-message");
                _report = new VisualElement { name = "workbench-delivery-receipt" };
                page.Add(_report);
                CheckBuild(validateConfiguration: false);
                RefreshExtensions();
                _refresh = page.schedule.Execute(() => CheckBuild(validateConfiguration: false)).Every(1000);
                ObjectChangeEvents.changesPublished += OnObjectChanges;
            }

            internal void MarkChanged()
            {
                _revision++;
                InvalidateConfiguration();
                UpdateDirectoryLocation();
                CheckBuild(validateConfiguration: false);
                RefreshExtensions();
            }

            private void InvalidateConfiguration()
            {
                _isConfigurationStale |= _configuredCheck != null;
                _configuredCheck = null;
            }

            public void Dispose()
            {
                ObjectChangeEvents.changesPublished -= OnObjectChanges;
                _refresh.Pause();
                CloseConfirmation();
                _extensions.Dispose();
            }

            private void OnObjectChanges(ref ObjectChangeEventStream stream)
            {
                for (var index = 0; index < stream.length; index++)
                {
                    if (stream.GetEventType(index) != ObjectChangeKind.ChangeAssetObjectProperties)
                    {
                        continue;
                    }

                    stream.GetChangeAssetObjectPropertiesEvent(index, out var change);
                    if (_observedAssetIds.Contains(change.instanceId))
                    {
                        // Inspector 可通过序列化直接改 Schema，合并到工作台的延迟刷新。
                        _window.QueueRefresh();
                        return;
                    }
                }
            }

            private static Button AddAction(VisualElement parent, string name, string text, Action clicked, string style = "yl-secondary")
            {
                var button = AddButton(parent, text, clicked, style);
                button.name = name;
                return button;
            }

            private static TextField PathField(string caption, string name, string value = "") =>
                Styled(new TextField(caption) { name = name, value = value }, "yl-page-field");

            private TextField ArchiveField(VisualElement parent, bool isUpdate)
            {
                var field = PathField(isUpdate ? "输入归档" : "新归档路径", isUpdate ? "workbench-update-path" : "workbench-full-path");
                field.RegisterValueChangedCallback(_ => ShowMessage(_buildMessage, null));
                parent.Add(field);
                return field;
            }

            private static Label Message(VisualElement parent, string name)
            {
                var message = Styled(LiteralLabel(""), "yl-delivery-message");
                message.name = name;
                message.style.display = DisplayStyle.None;
                parent.Add(message);
                return message;
            }

            private static void ShowMessage(Label element, string message, bool isError = false)
            {
                element.text = message ?? "";
                element.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
                element.EnableInClassList("yl-delivery-message-error", isError);
                element.EnableInClassList("yl-delivery-message-success", !isError);
            }

            private void BrowseReferenceDirectory(TextField field)
            {
                TryShow(_generationMessage, () =>
                {
                    var initial = Directory.Exists(field.value) ? Path.GetFullPath(field.value) : Application.dataPath;
                    var folder = EditorUtility.OpenFolderPanel("选择输出目录或上级目录", initial, "");
                    if (string.IsNullOrEmpty(folder))
                    {
                        return;
                    }

                    field.value = ReferenceDirectoryAssetPath(folder);
                });
            }

            private void LocateReferenceDirectory()
            {
                var asset = FindReferenceDirectory();
                if (asset)
                {
                    EditorGUIUtility.PingObject(asset);
                }
                else
                {
                    UpdateDirectoryLocation();
                }
            }

            private UnityEngine.Object FindReferenceDirectory()
            {
                var path = _window.referenceDirectory;
                if (string.IsNullOrWhiteSpace(path))
                {
                    return null;
                }

                try
                {
                    var relative = ReferenceDirectoryAssetPath(path);
                    return AssetDatabase.IsValidFolder(relative) ? AssetDatabase.LoadMainAssetAtPath(relative) : null;
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException or InvalidOperationException)
                {
                    // 保留正在编辑的路径，由预览报告具体问题。
                    return null;
                }
            }

            private void UpdateDirectoryLocation()
            {
                _locateDirectory.SetEnabled(FindReferenceDirectory());
                _locateDirectory.tooltip = _locateDirectory.enabledSelf ? "在项目窗口中定位输出目录" : "目录尚未导入";
            }

            private void PreviewCode() => TryShow(_generationMessage, () =>
            {
                ShowMessage(_generationMessage, null);
                RenderCode(ResourceCodeGenerator.PreviewReferences(_settings, _window.referenceDirectory));
            });

            private void WriteCode() => TryShow(_generationMessage, () =>
            {
                var latest = ResourceCodeGenerator.PreviewReferences(_settings, _window.referenceDirectory);
                if (!SamePreview(_code, latest))
                {
                    RenderCode(latest);
                    if (latest.State != ResourceCodeGenerator.ReferenceState.Blocked)
                    {
                        ShowMessage(_generationMessage, "已更新预览。核对后再次选择生成并写入代码。");
                    }
                    return;
                }

                var changed = ResourceCodeGenerator.GenerateReferences(_settings, _window.referenceDirectory);
                // 在 Refresh 触发编译和重建窗口之前显示写入结果。
                RenderCode(ResourceCodeGenerator.PreviewReferences(_settings, _window.referenceDirectory));
                ShowMessage(_generationMessage, changed ? "已写入常量代码，等待 Unity 编译。" : "常量与现有文件一致。");
                if (changed)
                {
                    AssetDatabase.Refresh();
                }
                UpdateDirectoryLocation();
            });

            private static bool SamePreview(ResourceCodeGenerator.ReferencePreview previous, ResourceCodeGenerator.ReferencePreview latest) =>
                previous != null && previous.State != ResourceCodeGenerator.ReferenceState.Blocked &&
                previous.State == latest.State && previous.Source == latest.Source &&
                previous.OutputFingerprint == latest.OutputFingerprint;

            private void RenderCode(ResourceCodeGenerator.ReferencePreview preview)
            {
                _code = preview;
                _preview.Clear();
                ShowMessage(_generationMessage, preview?.Message, isError: preview?.State == ResourceCodeGenerator.ReferenceState.Blocked);
                _writeCode.SetEnabled(_settings && preview?.State != ResourceCodeGenerator.ReferenceState.Blocked);
                if (preview == null)
                {
                    return;
                }

                var status = preview.State switch
                {
                    ResourceCodeGenerator.ReferenceState.New => "将新建文件",
                    ResourceCodeGenerator.ReferenceState.Changed => "将更新文件",
                    ResourceCodeGenerator.ReferenceState.Unchanged => "与现有文件一致",
                    _ => "生成受阻"
                };
                var summary = Styled(LiteralLabel($"地址 {preview.AddressCount} 个 · 标签 {preview.LabelCount} 个 · {status}"), "yl-card-copy");
                summary.name = "workbench-reference-summary";
                _preview.Add(summary);
                if (string.IsNullOrEmpty(preview.Source))
                {
                    return;
                }

                var foldout = Styled(new Foldout { name = "workbench-reference-foldout", text = "查看代码", value = false }, "yl-delivery-code-foldout");
                _preview.Add(foldout);
                var code = new ScrollView { name = "workbench-reference-code" };
                code.AddToClassList("yl-delivery-code");
                var source = Styled(LiteralLabel(preview.Source), "yl-delivery-code-text");
                source.selection.isSelectable = true;
                source.RegisterCallback<CustomStyleResolvedEvent>(evt =>
                {
                    // 只读 Label 绘制选区时读取 selectionColor，需在主题变化时同步 USS 颜色。
                    if (evt.customStyle.TryGetValue(_selectionColor, out var color))
                    {
#pragma warning disable CS0618
                        source.selection.selectionColor = color;
#pragma warning restore CS0618
                    }
                });
                code.Add(source);
                foldout.Add(code);
                AddCopyAction(ActionRow(foldout), "workbench-reference-copy", "复制代码", "已复制代码到剪贴板",
                    () => EditorGUIUtility.systemCopyBuffer = preview.Source);
            }

            private void CheckBuild(bool validateConfiguration)
            {
                var state = ResourceEditorOperations.InspectBuild(_settings, validateConfiguration);
                var builderIndex = _settings ? _settings.ActivePlayerDataBuilderIndex : -1;
                if (_preflight != null && (!SameBuildContext(_preflight, state) || builderIndex != _builderIndex ||
                    !SavedAuthoringChecks(_preflight).SequenceEqual(SavedAuthoringChecks(state))))
                {
                    _revision++;
                    InvalidateConfiguration();
                }

                _preflight = state;
                _builderIndex = builderIndex;
                if (validateConfiguration)
                {
                    _configuredCheck = state.Checks.FirstOrDefault(check => check.Kind == BuildCheckKind.Configuration);
                    _isConfigurationStale = false;
                }

                var checks = state.Checks.Select(check =>
                    check.Kind == BuildCheckKind.Configuration ? _configuredCheck ?? check : check).ToArray();
                if (_renderedChecks == null || _isRenderedConfigurationStale != _isConfigurationStale ||
                    !_renderedChecks.Select(CheckIdentity).SequenceEqual(checks.Select(CheckIdentity)))
                {
                    _renderedChecks = checks;
                    _isRenderedConfigurationStale = _isConfigurationStale;
                    _checks.Clear();
                    foreach (var check in checks)
                    {
                        AddCheck(check);
                    }
                }

                _context.text = $"{BuildTargetName(state.Target)} · {state.ProfileName ?? "环境未配置"} · {state.BuilderName ?? "构建器未配置"}";
                _context.tooltip = state.ProfileId;
                var deliveryStatus = _settings
                    ? $"启动 Catalog 检查 {(_settings.DisableCatalogUpdateOnStartup ? "手动" : "自动")} · " +
                        $"远端 Catalog {(_settings.BuildRemoteCatalog ? "开启" : "关闭")}"
                    : "等待选择资源设置";
                if (_controlledDelivery.text != deliveryStatus)
                {
                    _controlledDelivery.text = deliveryStatus;
                }
                var canBuild = !_isBusy && checks.All(check => check.State != BuildCheckState.Blocked);
                _fullBuild.SetEnabled(canBuild);
                _updateBuild.SetEnabled(canBuild);
            }

            private static bool SameBuildContext(BuildPreflight previous, BuildPreflight current) =>
                previous.Target == current.Target && previous.ProfileId == current.ProfileId &&
                previous.ProfileName == current.ProfileName && previous.BuilderName == current.BuilderName;

            private static (BuildCheckKind Kind, BuildCheckState State, string Title, string Detail, UnityEngine.Object Asset)
                CheckIdentity(BuildCheck check) => (check.Kind, check.State, check.Title, check.Detail, check.Target);

            private static IEnumerable<(BuildCheckKind Kind, BuildCheckState State, string Title, string Detail, UnityEngine.Object Asset)>
                SavedAuthoringChecks(BuildPreflight state) => state.Checks
                    .Where(check => check.Kind is BuildCheckKind.SettingsSaved or BuildCheckKind.GroupsAndSchemasSaved)
                    .Select(CheckIdentity);

            private void AddCheck(BuildCheck check)
            {
                var id = check.Kind.ToString();
                var result = check.State switch
                {
                    BuildCheckState.Ready => "通过",
                    BuildCheckState.Warning => "提示",
                    BuildCheckState.Blocked => "受阻",
                    _ when check.Kind == BuildCheckKind.Configuration && _isConfigurationStale => "已过期",
                    _ => "待检查"
                };
                var row = StatusRow("workbench-build-check-" + id, check.Title, result + " · " + check.Detail,
                    check.State.ToString().ToLowerInvariant());
                row.Q<Label>(className: "yl-delivery-check-detail").tooltip = check.Detail;
                if (check.Kind == BuildCheckKind.DefaultGroup && check.State == BuildCheckState.Blocked)
                {
                    AddAction(row, "workbench-build-locate-" + id, "前往资源编排", _window.GuideDefaultGroup);
                }
                else if (check.Kind == BuildCheckKind.Configuration &&
                    (check.State == BuildCheckState.Blocked || check.State == BuildCheckState.Warning))
                {
                    AddAction(row, "workbench-build-locate-" + id, "查看问题", _window.ValidateSettings);
                }
                else if (check.State == BuildCheckState.Blocked && check.Target)
                {
                    AddAction(row, "workbench-build-locate-" + id, "定位", () => EditorGUIUtility.PingObject(check.Target));
                }
                _checks.Add(row);
            }

            private static VisualElement StatusRow(string name, string title, string message, string state)
            {
                var row = Styled(new VisualElement { name = name }, "yl-delivery-check");
                var dot = Styled(new VisualElement { pickingMode = PickingMode.Ignore },
                    "yl-delivery-dot", "yl-delivery-dot-" + state);
                row.Add(dot);
                row.Add(Styled(LiteralLabel(title), "yl-delivery-check-title"));
                var detail = Styled(LiteralLabel(message), "yl-delivery-check-detail");
                detail.tooltip = message;
                row.Add(detail);
                return row;
            }

            private void RefreshExtensions()
            {
                var section = new VisualElement { name = "workbench-delivery-extensions" };
                _buildNotices.Clear();
                ObserveSelectedSettings();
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
                        _buildNotices.AddRange(notices);
                    }, typeName =>
                    {
                        var card = ExtensionCard(section, "扩展报告暂不可用");
                        var detail = $"{typeName} 无法显示交付状态，可使用上方“重新检查”重试。";
                        card.Add(Styled(LiteralLabel(detail), "yl-card-copy"));
                    });
                }

                _extensionSlot.Clear();
                if (section.childCount > 0)
                {
                    _extensionSlot.Add(section);
                }
                ShowBuildNotices(_ordinaryNoticeSlot);
                if (_confirmationNoticeSlot != null)
                {
                    ShowBuildNotices(_confirmationNoticeSlot);
                }
            }

            private void ObserveSelectedSettings()
            {
                _observedAssetIds.Clear();
                if (!_settings)
                {
                    return;
                }

                _observedAssetIds.Add(_settings.GetInstanceID());
                foreach (var group in _settings.groups)
                {
                    if (!group)
                    {
                        continue;
                    }

                    _observedAssetIds.Add(group.GetInstanceID());
                    foreach (var schema in group.Schemas)
                    {
                        if (schema)
                        {
                            _observedAssetIds.Add(schema.GetInstanceID());
                        }
                    }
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

            private void ShowBuildNotices(VisualElement slot)
            {
                slot.Clear();
                if (_buildNotices.Count == 0)
                {
                    return;
                }

                var list = new VisualElement { name = "workbench-delivery-build-notices" };
                foreach (var notice in _buildNotices)
                {
                    var (caption, style) = notice.Severity switch
                    {
                        HelpBoxMessageType.Error => ("注意", "error"),
                        HelpBoxMessageType.Warning => ("提醒", "warning"),
                        _ => ("提示", "info")
                    };
                    var row = Styled(new VisualElement { name = "workbench-delivery-build-notice" },
                        "yl-delivery-check", "yl-delivery-build-notice", "yl-delivery-notice-" + style);
                    row.Add(Styled(new VisualElement { pickingMode = PickingMode.Ignore },
                        "yl-delivery-dot", "yl-delivery-dot-" + ExtensionState(notice.Severity)));
                    row.Add(Styled(LiteralLabel(caption + " · " + notice.Text), "yl-delivery-check-detail"));
                    list.Add(row);
                }
                slot.Add(list);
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

            private void BrowseArchive(TextField field, bool isUpdate)
            {
                var path = isUpdate
                    ? EditorUtility.OpenFilePanel("选择目标 Player 的可信状态归档", "", "bin")
                    : EditorUtility.SaveFilePanel("选择新的状态归档", "", "addressables_content_state.bin", "bin");
                if (string.IsNullOrEmpty(path))
                {
                    return;
                }
                TryShow(_buildMessage, () => field.value = ResourceEditorOperations.ValidateArchiveSelection(_settings, path, isUpdate));
            }

            private void ConfirmBuild(bool isUpdate)
            {
                _report.Clear();
                ShowMessage(_buildMessage, null);
                TryShow(_buildMessage, () =>
                {
                    CheckBuild(validateConfiguration: true);
                    RefreshExtensions();
                    if (!_preflight.CanBuild)
                    {
                        ShowMessage(_buildMessage, "预检未通过。请处理上方受阻项后重新检查。", isError: true);
                        return;
                    }

                    var path = ResourceEditorOperations.ValidateArchiveSelection(_settings, SelectedArchive(isUpdate), isUpdate);
                    var expectedArchiveHash = isUpdate ? ReadArchiveHash(path) : null;
                    var context = _preflight;
                    var revision = _revision;
                    var builder = _settings.ActivePlayerDataBuilderIndex;
                    var dialog = Styled(new VisualElement { name = "workbench-build-confirmation" }, "yl-card", "yl-entry-edit-dialog");
                    var title = isUpdate ? "确认构建内容更新" : "确认全量构建";
                    dialog.Add(Styled(LiteralLabel(title), "yl-card-title", "yl-entry-edit-title"));
                    var scroll = Styled(new ScrollView(), "yl-entry-edit-scroll");
                    var body = Styled(new VisualElement(), "yl-entry-edit-content");
                    scroll.Add(body);
                    dialog.Add(scroll);
                    AddFacts(body, new[]
                    {
                        ("构建目标", BuildTargetName(context.Target)),
                        ("当前环境", ProfileLabel(context.ProfileName, context.ProfileId)),
                        ("Player 构建器", context.BuilderName),
                        (isUpdate ? "使用的输入归档" : "本次新建归档", path)
                    });
                    AddCopy(body, isUpdate
                        ? "请确认归档来自本机或受信构建流水线，并与目标 Player 配套。本次会更新当前 Addressables 内容输出。"
                        : "这次全量构建将写入当前 Addressables 输出，并新建上述状态归档。");
                    _confirmationNoticeSlot = new VisualElement();
                    body.Add(_confirmationNoticeSlot);
                    ShowBuildNotices(_confirmationNoticeSlot);

                    var buttons = Styled(new VisualElement(), "yl-toolbar", "yl-entry-edit-actions");
                    dialog.Add(buttons);
                    var cancel = AddAction(buttons, "workbench-build-cancel", "取消", CloseConfirmation);
                    AddAction(buttons, "workbench-build-confirm", isUpdate ? "构建更新" : "开始构建",
                        () => RunBuild(isUpdate, path, expectedArchiveHash, context, revision, builder), "yl-primary");

                    _confirmationOwner = isUpdate ? _updateBuild : _fullBuild;
                    _confirmation = CreateModal(dialog, CloseConfirmation);
                    var page = _window._content;
                    foreach (var child in page.Children())
                    {
                        child.SetEnabled(false);
                    }
                    page.Add(_confirmation);
                    cancel.Focus();
                });
            }

            private static string ReadArchiveHash(string path)
            {
                using var input = File.OpenRead(path);
                return ResourceContentFileIO.Hash(input);
            }

            private string SelectedArchive(bool isUpdate) => (isUpdate ? _updatePath : _fullPath).value;

            private void CloseConfirmation()
            {
                if (_confirmation == null)
                {
                    return;
                }
                _confirmation.RemoveFromHierarchy();
                _confirmation = null;
                _confirmationNoticeSlot = null;
                foreach (var child in _window._content.Children())
                {
                    child.SetEnabled(true);
                }
                if (_confirmationOwner.enabledInHierarchy)
                {
                    _confirmationOwner.Focus();
                }
                _confirmationOwner = null;
            }

            private void RunBuild(bool isUpdate, string path, string expectedArchiveHash, BuildPreflight context, int revision, int builder)
            {
                CloseConfirmation();
                TryShow(_buildMessage, () =>
                {
                    CheckBuild(validateConfiguration: true);
                    if (!_preflight.CanBuild)
                    {
                        ShowMessage(_buildMessage, "构建条件已变化。请处理上方受阻项后重新检查。", isError: true);
                        return;
                    }

                    var currentPath = ResourceEditorOperations.ValidateArchiveSelection(_settings, SelectedArchive(isUpdate), isUpdate);
                    if (revision != _revision || !SameBuildContext(context, _preflight) ||
                        builder != _settings.ActivePlayerDataBuilderIndex || currentPath != path)
                    {
                        ShowMessage(_buildMessage, "构建环境或归档已变化。请重新确认后构建。", isError: true);
                        return;
                    }

                    _isBusy = true;
                    try
                    {
                        var report = isUpdate
                            ? ResourceEditorOperations.BuildContentUpdate(_settings, path, expectedArchiveHash, default)
                            : ResourceEditorOperations.BuildContent(_settings, path);
                        AddBuildReceipt(_report, report, _window.ShowError,
                            folder => Application.OpenURL(new Uri(folder).AbsoluteUri), text => EditorGUIUtility.systemCopyBuffer = text);
                    }
                    catch (Exception error) when (error is not ExitGUIException)
                    {
                        ShowMessage(_buildMessage, "构建失败。若官方构建已开始，请核对当前输出目录。\n" + error.Message, isError: true);
                    }
                    finally
                    {
                        _isBusy = false;
                        InvalidateConfiguration();
                        CheckBuild(validateConfiguration: false);
                    }
                });
            }

            private static void TryShow(Label message, Action action)
            {
                try
                {
                    action();
                }
                catch (Exception error) when (error is not ExitGUIException)
                {
                    ShowMessage(message, error.Message, isError: true);
                }
            }
        }

        internal static string ReferenceDirectoryAssetPath(string path)
        {
            const string AssetsPrefix = "Assets/";
            var project = Path.GetDirectoryName(Application.dataPath);
            var absolute = Path.GetFullPath(Path.Combine(project, path));
            var relative = Path.GetRelativePath(project, absolute).Replace('\\', '/').TrimEnd('/');
            if (!relative.StartsWith(AssetsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("请选择本工程 Assets 下的子目录作为常量输出目录。");
            }

            return AssetsPrefix + relative.Substring(AssetsPrefix.Length);
        }

        internal static void AddBuildReceipt(VisualElement parent, ResourceEditorBuildReport report, Action<string> onError,
            Action<string> revealDirectory, Action<string> copySummary)
        {
            var card = Card(parent, "workbench-delivery-report", "本次内容构建回执");
            var output = report.Result.OutputPath;
            var fields = new[]
            {
                ("构建类型", report.IsContentUpdate ? "普通内容更新" : "普通全量构建"),
                ("构建目标", BuildTargetName(report.Target)),
                ("构建环境", ProfileLabel(report.ProfileName, report.ProfileId)),
                ("Settings GUID", report.SettingsGuid),
                ("输出文件", output),
                (report.IsContentUpdate ? "使用的输入归档" : "本次新建归档", report.ContentStatePath)
            };
            AddFacts(card, fields);
            const string Scope = "仅完成本地内容构建，未执行上传、部署或 Player 验证。";
            AddCopy(card, Scope);
            var actions = ActionRow(card);
            var open = AddButton(actions, "打开输出目录", () =>
            {
                if (!File.Exists(output))
                {
                    onError("构建输出已移动或删除，请核对回执中的路径。");
                    return;
                }
                revealDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            }, "yl-secondary");
            open.name = "workbench-delivery-open-output";
            AddCopyAction(actions, "workbench-delivery-copy-report", "复制摘要", "已复制构建回执摘要",
                () => copySummary(string.Join("\n", fields.Select(field => $"{field.Item1}  {field.Item2}")) + "\n" + Scope));
        }

        internal static Button AddCopyAction(VisualElement actions, string name, string caption, string confirmation, Action copy)
        {
            var feedback = Styled(LiteralLabel(""), "yl-muted");
            feedback.name = name + "-feedback";
            feedback.pickingMode = PickingMode.Ignore;
            feedback.style.display = DisplayStyle.None;
            var clearFeedback = feedback.schedule.Execute(() => feedback.style.display = DisplayStyle.None);
            clearFeedback.Pause();
            feedback.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                clearFeedback.Pause();
                feedback.style.display = DisplayStyle.None;
            });

            var button = AddButton(actions, caption, () =>
            {
                copy();
                feedback.text = confirmation;
                feedback.style.display = DisplayStyle.Flex;
                clearFeedback.ExecuteLater(2000);
            }, "yl-secondary");
            button.name = name;
            actions.Add(feedback);
            return button;
        }

        private static string ProfileLabel(string name, string id) =>
            string.IsNullOrEmpty(name) ? id : $"{name}  ·  {id}";

        private static void AddFacts(VisualElement parent, IEnumerable<(string Key, string Value)> fields)
        {
            var list = Styled(new VisualElement(), "yl-delivery-facts");
            foreach (var (key, value) in fields)
            {
                var row = Styled(new VisualElement(), "yl-delivery-fact");
                row.Add(Styled(LiteralLabel(key), "yl-delivery-fact-key"));
                var text = Styled(LiteralLabel(value ?? "—"), "yl-delivery-fact-value");
                text.tooltip = value;
                row.Add(text);
                list.Add(row);
            }
            parent.Add(list);
        }
    }
}

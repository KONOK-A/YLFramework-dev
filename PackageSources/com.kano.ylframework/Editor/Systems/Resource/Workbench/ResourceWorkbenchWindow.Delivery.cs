using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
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
        private static readonly StringComparer _directoryComparer =
            Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        private readonly Dictionary<(string Guid, long LocalId, AddressableAssetSettings Transient), DeliverySession>
            _deliverySessions = new();
        private DeliveryView _delivery;
        private PendingDeliveryBuild _pendingDeliveryBuild;

        private sealed class DeliverySession
        {
            internal readonly Dictionary<string, ResourceCodeGenerator.ReferencePreview> ReviewedCodeByDirectory =
                new(_directoryComparer);
            internal string FullArchivePath = "";
            internal string UpdateArchivePath = "";
            internal bool IsConstantsSectionOpen;
            internal (string Text, bool IsError) FullBuildResult;
            internal (string Text, bool IsError) UpdateBuildResult;
            internal (ResourceEditorBuildReport Report, DateTimeOffset CompletedAt) LastReceipt;
        }

        private DeliverySession GetDeliverySession(AddressableAssetSettings selected)
        {
            if (!selected)
            {
                return new DeliverySession();
            }

            var key = SettingsIdentity(selected);
            if (!_deliverySessions.TryGetValue(key, out var session))
            {
                session = new DeliverySession();
                _deliverySessions.Add(key, session);
            }
            return session;
        }

        internal void RecordBuildReceipt(AddressableAssetSettings selected, ResourceEditorBuildReport report, DateTimeOffset completedAt)
        {
            var session = GetDeliverySession(selected);
            session.LastReceipt = (report, completedAt);
            _delivery?.RefreshReceipt(session);
        }

        private void ClearDelivery()
        {
            _delivery?.Dispose();
            _delivery = null;
        }

        private void CancelPendingDeliveryBuild()
        {
            _pendingDeliveryBuild?.Cancel();
        }

        private sealed class PendingDeliveryBuild
        {
            private readonly ResourceWorkbenchWindow _window;
            private readonly DeliveryView _owner;
            private readonly VisualElement _focusAnchor;
            private readonly Action<bool> _build;
            private bool _hasDetachedViewChanged;
            private bool _isRunning;

            internal bool IsUpdate
            {
                get;
            }
            internal DeliverySession Session => _owner.Session;

            internal PendingDeliveryBuild(ResourceWorkbenchWindow window, DeliveryView owner, bool isUpdate,
                VisualElement focusAnchor, Action<bool> build)
            {
                _window = window;
                _owner = owner;
                IsUpdate = isUpdate;
                _focusAnchor = focusAnchor;
                _build = build;
            }

            internal void Schedule()
            {
                _window.Repaint();
                EditorApplication.delayCall += WaitForRepaint;
            }

            private void WaitForRepaint()
            {
                if (_window._pendingDeliveryBuild == this)
                {
                    // 两次 Editor 回调之间给忙态一次绘制机会，构建仍在主线程运行。
                    EditorApplication.delayCall += Run;
                }
            }

            internal void MarkDetachedViewChanged(DeliveryView current)
            {
                if (_owner != current)
                {
                    _hasDetachedViewChanged = true;
                }
            }

            private void Run()
            {
                if (_window._pendingDeliveryBuild != this)
                {
                    return;
                }

                _isRunning = true;
                try
                {
                    _build(_hasDetachedViewChanged);
                }
                finally
                {
                    Release();
                }
            }

            internal void Cancel()
            {
                if (!_isRunning)
                {
                    Release();
                }
            }

            private void Release()
            {
                EditorApplication.delayCall -= WaitForRepaint;
                EditorApplication.delayCall -= Run;
                if (_window._pendingDeliveryBuild == this)
                {
                    _window._pendingDeliveryBuild = null;
                    var current = _window._delivery;
                    current?.FinishBuild(this, current == _owner ? _focusAnchor : null);
                }
            }
        }

        private sealed class DeliveryView : IDisposable
        {
            private const string UpdateRequiresRemoteCatalog = "内容更新需要在当前 Settings 中开启并保存远端 Catalog。";
            private const string ShowCode = "查看代码 ▾";
            private static readonly CustomStyleProperty<Color> _selectionColor = new("--unity-selection-color");
            private readonly ResourceWorkbenchWindow _window;
            private readonly AddressableAssetSettings _settings;
            private readonly DeliverySession _session;
            private readonly VisualElement _checks;
            private readonly Foldout _passedChecks;
            private readonly VisualElement _report;
            private readonly VisualElement _preview;
            private readonly VisualElement _extensionSlot;
            private readonly VisualElement _fullNoticeSlot;
            private readonly VisualElement _updateNoticeSlot;
            private readonly Label _context;
            private readonly Label _controlledDelivery;
            private readonly Label _preflightMessage;
            private readonly Label _fullHeading;
            private readonly Label _updateHeading;
            private readonly Label _fullMessage;
            private readonly Label _updateMessage;
            private readonly Label _fullAvailability;
            private readonly Label _updateAvailability;
            private readonly Label _generationMessage;
            private readonly Label _codeSummary;
            private readonly Button _recheck;
            private readonly Button _toggleCode;
            private readonly Button _copyCode;
            private readonly Button _fullBuild;
            private readonly Button _updateBuild;
            private readonly Button _locateDirectory;
            private readonly TextField _fullPath;
            private readonly TextField _updatePath;
            private readonly IVisualElementScheduledItem _refresh;
            private readonly ResourceWorkbenchExtensionHost _extensions = new();
            private readonly List<ExtensionNotice> _buildNotices = new();
            private string _previewDirectory;
            private ScrollView _code;
            private Label _codeSource;
            private Label _codeHighlight;
            private string _codeText;
            private bool _isCodeHighlightDark;
            private bool _isCodeExpanded;
            private BuildPreflight _preflight;
            private BuildCheck _configuredCheck;
            private IReadOnlyList<BuildCheck> _renderedChecks;
            private bool _isRenderedConfigurationStale;
            private int _revision;
            private int _builderIndex = -1;
            private bool _isConfigurationStale;
            private VisualElement _confirmation;
            private VisualElement _confirmationNoticeSlot;
            private Button _confirmationOwner;

            internal DeliverySession Session => _session;

            internal DeliveryView(ResourceWorkbenchWindow window)
            {
                _window = window;
                _settings = window.settings;
                _session = window.GetDeliverySession(_settings);
                var page = window.NewPage();

                var preflight = Card(page, "workbench-delivery-preflight", "构建前预检");
                _context = Styled(LiteralLabel(""), "yl-card-copy");
                _context.name = "workbench-delivery-context";
                preflight.Add(_context);
                var deliveryStatus = StatusRow("workbench-delivery-controlled", "Catalog 更新配置", "", "pending");
                _controlledDelivery = deliveryStatus.Q<Label>(className: "yl-delivery-check-detail");
                deliveryStatus.tooltip = "Catalog 的签名与信任由应用及发布流程配置。";
                preflight.Add(deliveryStatus);
                _recheck = AddAction(ActionRow(preflight), "workbench-delivery-recheck", "重新检查",
                    () => TryShow(_preflightMessage, () =>
                    {
                        ShowMessage(_preflightMessage, null);
                        CheckBuild(validateConfiguration: true);
                        RefreshExtensions();
                    }), tooltip: "重新检查当前构建环境、保存状态和资源配置，并刷新可选扩展的交付提示。");
                _preflightMessage = Message(preflight, "workbench-delivery-preflight-message");
                _checks = Styled(new VisualElement(), "yl-delivery-list");
                preflight.Add(_checks);
                _passedChecks = Styled(new Foldout { name = "workbench-delivery-passed-checks", value = false },
                    "yl-delivery-passed-checks");
                preflight.Add(_passedChecks);

                _extensionSlot = new VisualElement { name = "workbench-delivery-extension-slot" };
                page.Add(_extensionSlot);

                var content = new VisualElement { name = "workbench-delivery-content" };
                page.Add(content);

                var full = Card(content, "workbench-delivery-full", "全量构建并归档状态");
                _fullHeading = BuildHeading(full, "workbench-full-build-heading");
                AddSectionHelp(full, _fullHeading, "workbench-help-build",
                    "每次全量构建都要使用新的 .bin 路径。覆盖旧归档会丢失为已发 Player 制作更新的基线。" +
                    "内容更新读取目标 Player 对应的可信历史归档，" +
                    "需要开启并保存远端 Catalog。请核对归档与目标 Player 的 Unity、Addressables、平台、Profile 和远端 Catalog。");
                _fullPath = ArchiveField(full, isUpdate: false);
                _fullBuild = AddAction(ActionRow(full), "workbench-full-build", "全量构建并归档状态",
                    () => ConfirmBuild(isUpdate: false), "yl-primary",
                    "复核预检并确认构建环境，执行 Addressables 全量构建并写入新的 .bin 状态归档。");
                _fullAvailability = Message(full, "workbench-full-availability");
                _fullMessage = Message(full, "workbench-full-message");
                _fullNoticeSlot = new VisualElement();
                full.Add(_fullNoticeSlot);

                var update = Card(content, "workbench-delivery-update", "从历史归档构建内容更新");
                _updateHeading = BuildHeading(update, "workbench-update-build-heading");
                _updatePath = ArchiveField(update, isUpdate: true);
                _updateBuild = AddAction(ActionRow(update), "workbench-update-build", "从历史归档构建内容更新",
                    () => ConfirmBuild(isUpdate: true), "yl-primary",
                    "复核预检并确认所选归档，使用该归档执行 Addressables 内容更新。");
                _updateAvailability = Message(update, "workbench-update-availability");
                _updateMessage = Message(update, "workbench-update-message");
                _updateNoticeSlot = new VisualElement();
                update.Add(_updateNoticeSlot);

                _report = new VisualElement { name = "workbench-delivery-receipt" };
                page.Add(_report);
                RefreshReceipt(_session);

                var constantsCard = Styled(new VisualElement { name = "workbench-delivery-constants" }, "yl-card", "yl-settings-card");
                var constants = new VisualElement { name = "workbench-reference-settings" };
                var constantsToggle = AddAction(constantsCard, "workbench-reference-section-toggle", "", null, "yl-delivery-disclosure");
                AddSectionHelp(constantsCard, constantsToggle, "workbench-help-code",
                    "从 Catalog 的条目地址和标签生成 ResourceNames 类，归入同目录的独立程序集 YLFramework.Generated.ResourceNames（.asmdef）。" +
                    "请在 Assets 下使用独立输出目录。未知或手写文件可能属于项目，工作台会保留这些文件及其程序集归属。" +
                    "预览只读取数据。审阅后的代码或输出若有变化，请核对更新后的预览再写入。");
                constantsCard.Add(constants);
                page.Add(constantsCard);
                constantsToggle.clicked += () => SetConstantsOpen(!_session.IsConstantsSectionOpen);
                SetConstantsOpen(_session.IsConstantsSectionOpen);

                void SetConstantsOpen(bool isOpen)
                {
                    _session.IsConstantsSectionOpen = isOpen;
                    constantsToggle.text = isOpen ? "▾ C# 常量生成" : "▸ C# 常量生成";
                    constants.style.display = isOpen ? DisplayStyle.Flex : DisplayStyle.None;
                }

                var directoryRow = PathRow(constants);
                var path = PathField(directoryRow, "输出目录", "workbench-reference-directory", window.referenceDirectory,
                    "生成文件所在的目录。请填写本工程 Assets 下的子目录。");
                path.RegisterValueChangedCallback(evt =>
                {
                    window.referenceDirectory = evt.newValue;
                    var key = ReviewDirectory(evt.newValue);
                    if (key == null || !_directoryComparer.Equals(_previewDirectory, key))
                    {
                        RenderCode(key, ReviewedCode(key));
                    }
                    UpdateDirectoryLocation();
                });
                AddAction(directoryRow, "workbench-reference-browse", "浏览…", () => BrowseReferenceDirectory(path));
                _locateDirectory = AddAction(directoryRow, "workbench-reference-locate", "定位", LocateReferenceDirectory);
                var codeBar = Styled(new VisualElement { name = "workbench-reference-bar" }, "yl-delivery-code-bar");
                constants.Add(codeBar);
                var codeReview = Styled(new VisualElement(), "yl-delivery-code-review");
                codeBar.Add(codeReview);
                _codeSummary = Styled(LiteralLabel(""), "yl-delivery-code-summary");
                _codeSummary.name = "workbench-reference-summary";
                codeReview.Add(_codeSummary);
                _toggleCode = AddAction(codeReview, "workbench-reference-toggle-code", ShowCode,
                    () => SetCodeExpanded(!_isCodeExpanded), "yl-delivery-code-toggle");
                _copyCode = AddCopyAction(codeReview, "workbench-reference-copy", "复制代码", "已复制代码到剪贴板",
                    () => EditorGUIUtility.systemCopyBuffer = _codeText);
                var codeActions = Styled(new VisualElement(), "yl-delivery-code-actions");
                codeBar.Add(codeActions);
                AddAction(codeActions, "workbench-reference-preview", "预览代码", PreviewCode,
                    tooltip: "重新读取当前 Settings 和输出目录，预览待生成的代码与文件状态。");
                AddAction(codeActions, "workbench-reference-write", "生成并写入代码", WriteCode, "yl-primary",
                    "在输出目录创建或更新受管常量文件。若审阅过的代码或输出有变化，会先更新预览供确认。")
                    .SetEnabled(_settings);
                _preview = new VisualElement { name = "workbench-reference-result" };
                constants.Add(_preview);
                _generationMessage = Message(constants, "workbench-reference-message");
                var reviewKey = ReviewDirectory(window.referenceDirectory);
                RenderCode(reviewKey, ReviewedCode(reviewKey));
                UpdateDirectoryLocation();

                CheckBuild(validateConfiguration: false);
                ShowBuildResult(isUpdate: false);
                ShowBuildResult(isUpdate: true);
                var pending = window._pendingDeliveryBuild;
                if (pending?.Session == _session)
                {
                    ShowBuildPending(pending.IsUpdate);
                }
                RefreshExtensions();
                _refresh = page.schedule.Execute(() => CheckBuild(validateConfiguration: false)).Every(1000);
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
                _refresh.Pause();
                CloseConfirmation();
                _extensions.Dispose();
            }

            private static Button AddAction(VisualElement parent, string name, string text, Action clicked,
                string style = "yl-secondary", string tooltip = null)
            {
                var button = AddButton(parent, text, clicked, style);
                button.name = name;
                button.tooltip = tooltip;
                return button;
            }

            private static Label BuildHeading(VisualElement card, string name)
            {
                var heading = card.Q<Label>(className: "yl-card-title");
                heading.name = name;
                heading.focusable = true;
                heading.tabIndex = -1;
                heading.AddToClassList("yl-delivery-build-heading");
                return heading;
            }

            private static VisualElement PathRow(VisualElement parent)
            {
                var row = Styled(new VisualElement(), "yl-form-row");
                parent.Add(row);
                return row;
            }

            private static TextField PathField(VisualElement row, string caption, string name, string value, string tooltip)
            {
                var field = Styled(new TextField(caption) { name = name, value = value, tooltip = tooltip },
                    "yl-form-field");
                row.Add(field);
                return field;
            }

            private TextField ArchiveField(VisualElement parent, bool isUpdate)
            {
                var row = PathRow(parent);
                var field = PathField(row, isUpdate ? "输入归档" : "新归档路径",
                    isUpdate ? "workbench-update-path" : "workbench-full-path",
                    isUpdate ? _session.UpdateArchivePath : _session.FullArchivePath,
                    isUpdate ? "填写目标 Player 对应的可信历史 .bin 状态归档。" : "填写即将新建的 .bin 状态归档路径。");
                field.SetEnabled(_settings);
                field.RegisterValueChangedCallback(evt =>
                {
                    if (isUpdate)
                    {
                        _session.UpdateArchivePath = evt.newValue;
                    }
                    else
                    {
                        _session.FullArchivePath = evt.newValue;
                    }
                    var pending = _window._pendingDeliveryBuild;
                    if (pending?.Session != _session || pending.IsUpdate != isUpdate)
                    {
                        ReportBuildStatus(isUpdate, null);
                    }
                    UpdateBuildActions();
                });
                AddAction(row, isUpdate ? "workbench-update-browse" : "workbench-full-browse", "选择…",
                    () => BrowseArchive(field, isUpdate))
                    .SetEnabled(_settings);
                return field;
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
                _locateDirectory.tooltip = _locateDirectory.enabledSelf ? null : "请选择 Assets 下已导入的输出目录。";
            }

            private static string ReviewDirectory(string directory)
            {
                if (string.IsNullOrWhiteSpace(directory))
                {
                    return null;
                }

                try
                {
                    return ResourceReferenceOutput.NormalizeDirectory(directory);
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
                {
                    // 尚未形成有效路径的输入由预览报告问题，不会改动已审阅目录的记录。
                    return null;
                }
            }

            private ResourceCodeGenerator.ReferencePreview ReviewedCode(string key) =>
                key != null && _session.ReviewedCodeByDirectory.TryGetValue(key, out var code) ? code : null;

            private void PreviewCode() => TryShow(_generationMessage, () =>
            {
                var directory = _window.referenceDirectory;
                ShowCodeReview(ReviewDirectory(directory), ResourceCodeGenerator.PreviewReferences(_settings, directory));
            });

            private void WriteCode() => TryShow(_generationMessage, () =>
            {
                var directory = _window.referenceDirectory;
                var latest = ResourceCodeGenerator.PreviewReferences(_settings, directory);
                if (latest.State == ResourceCodeGenerator.ReferenceState.Blocked)
                {
                    RenderCode(ReviewDirectory(directory), latest);
                    return;
                }

                var key = ResourceReferenceOutput.NormalizeDirectory(directory);
                var reviewed = ReviewedCode(key);
                if (reviewed != null && !SamePreview(reviewed, latest))
                {
                    ShowChangedCodeReview(key, reviewed, latest);
                    return;
                }

                bool changed;
                try
                {
                    changed = ResourceCodeGenerator.GenerateReviewedReferences(directory, latest);
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    var current = ResourceCodeGenerator.PreviewReferences(_settings, directory);
                    if (error is ResourceReferenceOutput.OutputChangedException || !SamePreview(latest, current))
                    {
                        ShowChangedCodeReview(key, latest, current);
                        return;
                    }
                    throw;
                }

                // 在 Refresh 触发编译和重建窗口之前显示写入结果。
                _session.ReviewedCodeByDirectory.Remove(key);
                RenderCode(key, ResourceCodeGenerator.PreviewReferences(_settings, directory));
                ShowMessage(_generationMessage, changed ? "已写入常量代码，等待 Unity 编译。" : "常量与现有文件一致。");
                if (changed)
                {
                    EditorApplication.delayCall += () => AssetDatabase.Refresh();
                }
                UpdateDirectoryLocation();
            });

            private static bool SamePreview(ResourceCodeGenerator.ReferencePreview previous, ResourceCodeGenerator.ReferencePreview latest) =>
                previous.State != ResourceCodeGenerator.ReferenceState.Blocked &&
                previous.State == latest.State && previous.Source == latest.Source &&
                previous.OutputFingerprint == latest.OutputFingerprint;

            private void ShowCodeReview(string key, ResourceCodeGenerator.ReferencePreview preview)
            {
                if (key != null && preview.State != ResourceCodeGenerator.ReferenceState.Blocked)
                {
                    _session.ReviewedCodeByDirectory[key] = preview;
                }
                RenderCode(key, preview);
            }

            private void ShowChangedCodeReview(string key, ResourceCodeGenerator.ReferencePreview previous,
                ResourceCodeGenerator.ReferencePreview preview)
            {
                ShowCodeReview(key, preview);
                if (preview.State != ResourceCodeGenerator.ReferenceState.Blocked)
                {
                    var reason = previous.OutputFingerprint != preview.OutputFingerprint || previous.Source == preview.Source
                        ? "受管输出已变化。"
                        : "待生成的常量代码已变化。";
                    ShowMessage(_generationMessage, reason + "已更新预览。核对后再次选择生成并写入代码。", isNeutral: true);
                }
            }

            private void RenderCode(string key, ResourceCodeGenerator.ReferencePreview preview)
            {
                if (!_directoryComparer.Equals(_previewDirectory, key))
                {
                    _code?.RemoveFromHierarchy();
                    _code = null;
                    _codeSource = null;
                    _codeHighlight = null;
                    _codeText = null;
                    _isCodeExpanded = false;
                    _previewDirectory = key;
                }

                var state = preview?.State;
                var isBlocked = state == ResourceCodeGenerator.ReferenceState.Blocked;
                ShowMessage(_generationMessage, preview?.Message, isError: isBlocked);
                var status = state switch
                {
                    null => "尚未预览",
                    ResourceCodeGenerator.ReferenceState.New => "将新建文件",
                    ResourceCodeGenerator.ReferenceState.Changed => "将更新文件",
                    ResourceCodeGenerator.ReferenceState.Unchanged => "与现有文件一致",
                    _ => "生成受阻"
                };
                _codeSummary.text = preview != null
                    ? $"地址 {preview.AddressCount} 个 · 标签 {preview.LabelCount} 个 · {status}" : status;

                var sourceText = preview?.Source;
                var hasSource = !string.IsNullOrEmpty(sourceText);
                var unavailable = isBlocked ? "处理受阻项后再预览代码。" : "请先预览代码。";
                _toggleCode.tooltip = hasSource ? null : unavailable;
                _toggleCode.SetEnabled(hasSource);
                _copyCode.tooltip = hasSource ? null : unavailable;
                _copyCode.SetEnabled(hasSource);
                if (!hasSource)
                {
                    _code?.RemoveFromHierarchy();
                    _toggleCode.text = ShowCode;
                    return;
                }

                if (_code == null)
                {
                    CreateCodePreview();
                }
                if (_codeText != sourceText)
                {
                    _codeText = sourceText;
                    // Unity 2022 即使关闭转义解析也会解码 Unicode 序列。成对的反斜杠会按字面显示并保留原生选区。
                    _codeSource.text = sourceText.Replace(@"\", @"\\");
                    RefreshCodeHighlight();
                }
                if (_code.parent == null)
                {
                    _preview.Add(_code);
                }
                SetCodeExpanded(_isCodeExpanded);
            }

            private void SetCodeExpanded(bool isExpanded)
            {
                _isCodeExpanded = isExpanded;
                _code.style.display = isExpanded ? DisplayStyle.Flex : DisplayStyle.None;
                _toggleCode.text = isExpanded ? "收起代码 ▴" : ShowCode;
            }

            private void CreateCodePreview()
            {
                _code = new ScrollView { name = "workbench-reference-code" };
                _code.AddToClassList("yl-delivery-code");
                var source = Styled(LiteralLabel(""), "yl-delivery-code-text");
                source.parseEscapeSequences = true;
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

                    if (_codeSource == source && _isCodeHighlightDark != _window.rootVisualElement.ClassListContains("yl-dark"))
                    {
                        RefreshCodeHighlight();
                    }
                });
                _codeSource = source;
                _codeHighlight = Styled(new Label
                {
                    name = "workbench-reference-code-highlight",
                    enableRichText = true,
                    parseEscapeSequences = true,
                    pickingMode = PickingMode.Ignore
                }, "yl-delivery-code-highlight");
#if UNITY_6000_2_OR_NEWER
                // Advanced Text 的默认换行会折叠缩进，减少原生选择和复制中的字符。
                source.style.whiteSpace = WhiteSpace.PreWrap;
                _codeHighlight.style.whiteSpace = WhiteSpace.PreWrap;
#endif
                var codeText = new VisualElement();
                codeText.Add(source);
                codeText.Add(_codeHighlight);
                _code.Add(codeText);
            }

            private void RefreshCodeHighlight()
            {
                _isCodeHighlightDark = _window.rootVisualElement.ClassListContains("yl-dark");
                var source = _codeText;
                var markup = new StringBuilder(source.Length);
                var position = 0;
                foreach (var token in CSharpSyntax.Tokenize(source))
                {
                    AppendCodeLiteral(markup, source, position, token.Start);
                    var color = CSharpCodePalette.ColorFor(token.Kind, _isCodeHighlightDark);
                    markup.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(color)).Append('>');
                    position = token.Start + token.Length;
                    AppendCodeLiteral(markup, source, token.Start, position);
                    markup.Append("</color>");
                }
                AppendCodeLiteral(markup, source, position, source.Length);
                _codeHighlight.text = markup.ToString();
            }

            private static void AppendCodeLiteral(StringBuilder markup, string source, int start, int end)
            {
                if (start == end)
                {
                    return;
                }

                markup.Append("<noparse>");
                for (var index = start; index < end; index++)
                {
                    if (source[index] == '\\')
                    {
                        markup.Append(source, start, index - start).Append(@"\\");
                    }
                    else if (source[index] == '<')
                    {
                        // 将左尖括号和后续原文字面片段隔开，避免 C# 字符串被当成富文本标签。
                        markup.Append(source, start, index + 1 - start).Append("</noparse><noparse>");
                    }
                    else
                    {
                        continue;
                    }
                    start = index + 1;
                }
                markup.Append(source, start, end - start).Append("</noparse>");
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
                if (validateConfiguration || _renderedChecks == null || _isRenderedConfigurationStale != _isConfigurationStale ||
                    !_renderedChecks.Select(CheckIdentity).SequenceEqual(checks.Select(CheckIdentity)))
                {
                    _renderedChecks = checks;
                    _isRenderedConfigurationStale = _isConfigurationStale;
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
                var common = !_settings ? "请选择资源设置。" : hasBlocker ? "请处理受阻的构建前预检项。" : null;
                var full = common ?? (string.IsNullOrWhiteSpace(_fullPath.value) ? "请选择新的状态归档路径。" : null);
                var isUpdateBlocked = _settings && !_preflight.IsRemoteCatalogEnabled;
                var update = isUpdateBlocked ? UpdateRequiresRemoteCatalog :
                    common ?? (string.IsNullOrWhiteSpace(_updatePath.value) ? "请选择目标 Player 的历史归档。" : null);

                var isBusy = _window._pendingDeliveryBuild != null;
                _fullBuild.SetEnabled(!isBusy && full == null);
                _updateBuild.SetEnabled(!isBusy && update == null);
                ShowMessage(_fullAvailability, full, isNeutral: true);
                ShowMessage(_updateAvailability, update, isError: isUpdateBlocked, isNeutral: true);
            }

            private static bool SameBuildContext(BuildPreflight previous, BuildPreflight current) =>
                previous.Target == current.Target && previous.ProfileId == current.ProfileId &&
                previous.ProfileName == current.ProfileName && previous.BuilderName == current.BuilderName &&
                previous.IsRemoteCatalogEnabled == current.IsRemoteCatalogEnabled;

            private static (BuildCheckKind Kind, BuildCheckState State, string Title, string Detail, UnityEngine.Object Asset)
                CheckIdentity(BuildCheck check) => (check.Kind, check.State, check.Title, check.Detail, check.Target);

            private static IEnumerable<(BuildCheckKind Kind, BuildCheckState State, string Title, string Detail, UnityEngine.Object Asset)>
                SavedAuthoringChecks(BuildPreflight state) => state.Checks
                    .Where(check => check.Kind is BuildCheckKind.SettingsSaved or BuildCheckKind.GroupsAndSchemasSaved)
                    .Select(CheckIdentity);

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
                    _ when check.Kind == BuildCheckKind.Configuration && _isConfigurationStale => "已过期",
                    _ => "待检查"
                };
                var row = StatusRow("workbench-build-check-" + id, check.Title, result + " · " + check.Detail,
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
                    AddAction(actions, "workbench-build-locate-" + id, "查看问题", _window.ValidateSettings);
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
                        _buildNotices.AddRange(notices);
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
                    ShowBuildNotices(_confirmationNoticeSlot);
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

            private Label BuildMessage(bool isUpdate) => isUpdate ? _updateMessage : _fullMessage;

            internal void FinishBuild(PendingDeliveryBuild build, VisualElement focusAnchor)
            {
                UpdateBuildActions();
                if (build.Session != _session)
                {
                    return;
                }
                ShowBuildResult(build.IsUpdate);
                var trigger = build.IsUpdate ? _updateBuild : _fullBuild;
                if (focusAnchor != null && focusAnchor.focusController?.focusedElement == focusAnchor &&
                    ResourceWorkbenchInteraction.IsKeyboard(focusAnchor) && trigger.enabledInHierarchy)
                {
                    trigger.Focus();
                }
            }

            private void BrowseArchive(TextField field, bool isUpdate)
            {
                TryShow(BuildMessage(isUpdate), () =>
                {
                    var directory = ReadArchiveBrowseDirectory();
                    var selected = isUpdate
                        ? EditorUtility.OpenFilePanel("选择目标 Player 的可信状态归档", directory, "bin")
                        : EditorUtility.SaveFilePanel("选择新的状态归档", directory, "addressables_content_state.bin", "bin");
                    var archive = AcceptArchiveBrowseSelection(_settings, selected, isUpdate);
                    if (archive != null)
                    {
                        field.value = archive;
                    }
                });
            }

            private void ConfirmBuild(bool isUpdate)
            {
                if (_window._pendingDeliveryBuild != null || _confirmation != null)
                {
                    return;
                }
                var message = BuildMessage(isUpdate);
                ReportBuildStatus(isUpdate, null);
                TryShow(message, () =>
                {
                    CheckBuild(validateConfiguration: true);
                    RefreshExtensions();
                    var blocker = BuildBlocker(isUpdate, _preflight, "预检未通过。请处理受阻项后重新检查。");
                    if (blocker != null)
                    {
                        ShowMessage(message, blocker, isError: true);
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
                        ("当前 Profile", ProfileLabel(context.ProfileName, context.ProfileId)),
                        ("Player Builder", context.BuilderName),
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
                    void Cancel()
                    {
                        CloseConfirmation();
                        ShowMessage(message, "构建已取消。", isNeutral: true);
                    }

                    var cancel = AddAction(buttons, "workbench-build-cancel", "取消", Cancel);
                    AddAction(buttons, "workbench-build-confirm", isUpdate ? "构建更新" : "开始构建",
                        () => QueueBuild(dialog, isUpdate, path, expectedArchiveHash, context, revision, builder), "yl-primary",
                        isUpdate ? "使用确认的历史归档构建内容更新。" : "执行全量构建并写入确认的新归档路径。");

                    _confirmationOwner = isUpdate ? _updateBuild : _fullBuild;
                    _confirmation = CreateModal(dialog, Cancel);
                    var page = _window._content;
                    foreach (var child in page.Children())
                    {
                        child.SetEnabled(false);
                    }
                    page.Add(_confirmation);
                    _window.SetModalActive(true);
                    cancel.Focus();
                });
            }

            private string BuildBlocker(bool isUpdate, BuildPreflight preflight, string blockedMessage)
            {
                if (isUpdate && _settings && !preflight.IsRemoteCatalogEnabled)
                {
                    return UpdateRequiresRemoteCatalog;
                }
                return preflight.CanBuild ? null : blockedMessage;
            }

            private static string ReadArchiveHash(string path)
            {
                using var input = File.OpenRead(path);
                return ResourceContentFileIO.Hash(input);
            }

            private string SelectedArchive(bool isUpdate) => isUpdate ? _session.UpdateArchivePath : _session.FullArchivePath;

            private void CloseConfirmation(VisualElement focusOnClose = null)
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
                _window.SetModalActive(false);
                var target = focusOnClose ?? _confirmationOwner;
                _confirmationOwner = null;
                if (target.enabledInHierarchy)
                {
                    target.Focus();
                }
            }

            private void QueueBuild(VisualElement dialog, bool isUpdate, string path, string expectedArchiveHash,
                BuildPreflight context, int revision, int builder)
            {
                if (_window._pendingDeliveryBuild != null || _confirmation?.Contains(dialog) != true)
                {
                    return;
                }

                var focused = _confirmation.focusController?.focusedElement as VisualElement;
                var shouldTransferFocus = ResourceWorkbenchInteraction.IsKeyboard(_confirmation) &&
                    focused != null && (focused == _confirmation || _confirmation.Contains(focused));
                var heading = isUpdate ? _updateHeading : _fullHeading;
                var focusAnchor = shouldTransferFocus ? heading : null;
                var build = new PendingDeliveryBuild(_window, this, isUpdate, focusAnchor,
                    changed => RunBuild(isUpdate, path, expectedArchiveHash, context, revision, builder, changed));
                _window._pendingDeliveryBuild = build;
                try
                {
                    UpdateBuildActions();
                    CloseConfirmation(focusAnchor);
                    ShowBuildPending(isUpdate);
                    build.Schedule();
                }
                catch (Exception error)
                {
                    build.Cancel();
                    if (error is ExitGUIException)
                    {
                        throw;
                    }
                    ReportBuildStatus(isUpdate, error.Message, isError: true);
                }
            }

            private void ShowBuildPending(bool isUpdate) =>
                ShowMessage(BuildMessage(isUpdate), "正在构建…", isNeutral: true);

            private void ReportBuildStatus(bool isUpdate, string text, bool isError = false)
            {
                if (isUpdate)
                {
                    _session.UpdateBuildResult = (text, isError);
                }
                else
                {
                    _session.FullBuildResult = (text, isError);
                }
                var current = _window._delivery;
                if (current?._session == _session)
                {
                    current.ShowBuildResult(isUpdate);
                }
            }

            private void ShowBuildResult(bool isUpdate)
            {
                var (text, isError) = isUpdate ? _session.UpdateBuildResult : _session.FullBuildResult;
                ShowMessage(BuildMessage(isUpdate), text, isError);
            }

            private void RunBuild(bool isUpdate, string path, string expectedArchiveHash,
                BuildPreflight context, int revision, int builder, bool hasDetachedViewChanged)
            {
                const string ContextChanged = "构建环境或归档已变化。请重新确认后构建。";
                var hasStarted = false;
                try
                {
                    if (!_settings || _window.settings != _settings)
                    {
                        ReportBuildStatus(isUpdate, ContextChanged, isError: true);
                        return;
                    }

                    var current = _window._delivery;
                    BuildPreflight preflight;
                    if (current != null)
                    {
                        current.CheckBuild(validateConfiguration: true);
                        preflight = current._preflight;
                    }
                    else
                    {
                        preflight = ResourceEditorOperations.InspectBuild(_settings);
                    }
                    var blocker = BuildBlocker(isUpdate, preflight, "构建条件已变化。请处理受阻项后重新检查。");
                    if (blocker != null)
                    {
                        ReportBuildStatus(isUpdate, blocker, isError: true);
                        return;
                    }

                    var currentPath = ResourceEditorOperations.ValidateArchiveSelection(
                        _settings, SelectedArchive(isUpdate), isUpdate);
                    if (hasDetachedViewChanged || revision != _revision || !SameBuildContext(context, preflight) ||
                        builder != _settings.ActivePlayerDataBuilderIndex || currentPath != path)
                    {
                        ReportBuildStatus(isUpdate, ContextChanged, isError: true);
                        return;
                    }

                    hasStarted = true;
                    var report = isUpdate
                        ? ResourceEditorOperations.BuildContentUpdate(_settings, path, expectedArchiveHash, default)
                        : ResourceEditorOperations.BuildContent(_settings, path);
                    _window.RecordBuildReceipt(_settings, report, DateTimeOffset.Now);
                    ReportBuildStatus(isUpdate, isUpdate ? "已完成内容更新。" : "已完成全量构建并归档状态。");
                }
                catch (Exception error) when (error is not ExitGUIException)
                {
                    var text = hasStarted ? "构建失败。若官方构建已开始，请核对当前输出目录。\n" + error.Message : error.Message;
                    ReportBuildStatus(isUpdate, text, isError: true);
                }
                finally
                {
                    var current = _window._delivery;
                    if (hasStarted && current != null && current._settings == _settings)
                    {
                        current.InvalidateConfiguration();
                        current.CheckBuild(validateConfiguration: false);
                    }
                }
            }

            internal void RefreshReceipt(DeliverySession session)
            {
                if (_session != session)
                {
                    return;
                }

                _report.Clear();
                var (report, completedAt) = session.LastReceipt;
                if (report != null)
                {
                    AddBuildReceipt(_report, report, completedAt, null, folder => Application.OpenURL(new Uri(folder).AbsoluteUri),
                        text => EditorGUIUtility.systemCopyBuffer = text);
                }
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

        private static Label Message(VisualElement parent, string name)
        {
            var message = Styled(LiteralLabel(""), "yl-delivery-message");
            message.name = name;
            message.style.display = DisplayStyle.None;
            parent.Add(message);
            return message;
        }

        private static void ShowMessage(Label element, string message, bool isError = false, bool isNeutral = false)
        {
            element.text = message ?? "";
            element.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
            element.EnableInClassList("yl-delivery-message-error", isError);
            element.EnableInClassList("yl-delivery-message-success", !isError && !isNeutral);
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

        internal static string ArchiveDirectoryPreferenceKey(string projectPath)
        {
            var root = Path.GetFullPath(projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Path.DirectorySeparatorChar == '\\')
            {
                root = root.ToUpperInvariant();
            }

            using var sha256 = SHA256.Create();
            return "YLFramework.Resource.Workbench.ArchiveDirectory." +
                ResourceContentFileIO.Hex(sha256.ComputeHash(Encoding.UTF8.GetBytes(root)));
        }

        private static string ArchiveDirectoryPreferenceKey() => ArchiveDirectoryPreferenceKey(Path.GetDirectoryName(Application.dataPath));

        internal static string ReadArchiveBrowseDirectory()
        {
            var directory = EditorPrefs.GetString(ArchiveDirectoryPreferenceKey(), "");
            return Directory.Exists(directory) ? directory : "";
        }

        internal static string AcceptArchiveBrowseSelection(AddressableAssetSettings selected, string path, bool isUpdate)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            var archive = ResourceEditorOperations.ValidateArchiveSelection(selected, path, isUpdate);
            EditorPrefs.SetString(ArchiveDirectoryPreferenceKey(), Path.GetDirectoryName(archive));
            return archive;
        }

        internal static void AddBuildReceipt(VisualElement parent, ResourceEditorBuildReport report, DateTimeOffset completedAt,
            Action<string> onError, Action<string> revealDirectory, Action<string> copySummary)
        {
            var card = Card(parent, "workbench-delivery-report", "最近一次成功构建 · 历史回执");
            var output = report.Result.OutputPath;
            var fields = new[]
            {
                ("完成时间", completedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)),
                ("构建类型", report.IsContentUpdate ? "普通内容更新" : "普通全量构建"),
                ("构建目标", BuildTargetName(report.Target)),
                ("构建 Profile", ProfileLabel(report.ProfileName, report.ProfileId)),
                ("设置资产 GUID", report.SettingsGuid),
                ("输出文件", output),
                (report.IsContentUpdate ? "使用的输入归档" : "本次新建归档", report.ContentStatePath)
            };
            AddFacts(card, fields);
            const string Scope = "仅完成本地内容构建，未执行上传、部署或 Player 验证。";
            AddCopy(card, Scope);
            var feedback = Message(card, "workbench-delivery-receipt-message");
            var actions = ActionRow(card);
            var open = AddButton(actions, "打开输出目录", () =>
            {
                if (!File.Exists(output))
                {
                    const string MissingOutput = "构建输出已移动或删除，请核对回执中的路径。";
                    ShowMessage(feedback, MissingOutput, isError: true);
                    onError?.Invoke(MissingOutput);
                    return;
                }

                ShowMessage(feedback, null);
                revealDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            }, "yl-secondary");
            open.name = "workbench-delivery-open-output";
            AddCopyAction(actions, "workbench-delivery-copy-report", "复制摘要", "已复制构建回执摘要",
                () => copySummary(string.Join("\n", fields.Select(field => $"{field.Item1}  {field.Item2}")) + "\n" + Scope));
        }

        internal static Button AddCopyAction(VisualElement actions, string name, string caption, string confirmation, Action copy)
        {
            var button = AddButton(actions, caption, () =>
            {
                copy();
                ResourceWorkbenchInteraction.ShowToast(actions, confirmation);
            }, "yl-secondary");
            button.name = name;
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
                text.selection.isSelectable = true;
                row.Add(text);
                list.Add(row);
            }
            parent.Add(list);
        }
    }
}

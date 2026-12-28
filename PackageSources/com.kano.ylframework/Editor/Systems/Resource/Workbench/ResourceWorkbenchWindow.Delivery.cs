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
using static YLFramework.Editor.Resource.ResourceDeliveryChecks;
using ExtensionNotice = YLFramework.Editor.Resource.ResourceWorkbenchExtensionHost.Notice;
using BuildCheck = YLFramework.Editor.Resource.ResourceEditorOperations.BuildCheck;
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
        private int _buildRevision;

        private enum BuildOutcome
        {
            Canceled, Succeeded, Failed
        }

        private sealed class DeliverySession
        {
            internal readonly Dictionary<string, ResourceCodeGenerator.ReferencePreview> ReviewedCodeByDirectory =
                new(_directoryComparer);
            internal string FullArchivePath = "";
            internal string LastFullArchivePath;
            internal string UpdateArchivePath = "";
            internal bool IsConstantsSectionOpen;
            internal (string Text, BuildOutcome Outcome) FullBuildResult;
            internal (string Text, BuildOutcome Outcome) UpdateBuildResult;
            internal (ResourceEditorBuildReport Report, DateTimeOffset CompletedAt) LastReceipt;
            internal ResourceBuildAnalysis Analysis;
            internal string ReportNotice;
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

        internal void RecordBuildReceipt(AddressableAssetSettings selected, ResourceEditorBuildReport report,
            DateTimeOffset completedAt, string[] before = null)
        {
            var session = GetDeliverySession(selected);
            session.LastReceipt = (report, completedAt);
            if (!report.IsContentUpdate)
            {
                session.LastFullArchivePath = report.ContentStatePath;
            }
            session.Analysis = ResourceBuildLayoutReader.Associate(selected, report, before, out session.ReportNotice);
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

        // 已确认的构建由窗口持有，切页销毁交付视图时仍可执行。关闭窗口、重建界面或更换设置会取消尚未执行的任务。
        private sealed class PendingDeliveryBuild
        {
            private readonly ResourceWorkbenchWindow _window;
            private readonly DeliveryView _owner;
            private readonly VisualElement _focusAnchor;
            private readonly Action _build;
            private bool _isRunning;

            internal bool IsUpdate
            {
                get;
            }
            internal DeliverySession Session => _owner.Session;

            internal PendingDeliveryBuild(ResourceWorkbenchWindow window, DeliveryView owner, bool isUpdate,
                VisualElement focusAnchor, Action build)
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

            private void Run()
            {
                if (_window._pendingDeliveryBuild != this)
                {
                    return;
                }

                _isRunning = true;
                try
                {
                    _build();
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
                // 原页面可能已被销毁。结果按设置归档，只有原页面仍在显示时才允许恢复原控件的焦点。
                if (_window._pendingDeliveryBuild == this)
                {
                    _window._pendingDeliveryBuild = null;
                    var current = _window._delivery;
                    current?.FinishBuild(this, current == _owner ? _focusAnchor : null);
                }
            }
        }

        private sealed partial class DeliveryView : IDisposable
        {

            private const string ShowCode = "查看代码";
            private static readonly CustomStyleProperty<Color> _selectionColor = new("--unity-selection-color");
            private readonly ResourceWorkbenchWindow _window;
            private readonly AddressableAssetSettings _settings;
            private readonly DeliverySession _session;
            private readonly VisualElement _checks;
            private readonly Foldout _passedChecks;
            private readonly VisualElement _report;
            private readonly ScrollView _page;
            private ResourceWorkbenchAnalysisView _analysis;
            private Button _analysisTrigger;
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
            private readonly Button _updateSettings;
            private readonly Button _locateDirectory;
            private readonly TextField _fullPath;
            private readonly TextField _updatePath;
            private readonly IVisualElementScheduledItem _refresh;
            private readonly ResourceWorkbenchExtensionHost _extensions = new();
            private readonly List<(string Source, ExtensionNotice Notice)> _buildNotices = new();
            private string _previewDirectory;
            private ScrollView _code;
            private Label _codeSource;
            private Label _codeHighlight;
            private string _codeText;
            private bool _isCodeHighlightDark;
            private bool _isCodeExpanded;
            private BuildPreflight _preflight;
            private IReadOnlyList<BuildCheck> _renderedChecks;
            private bool _isRenderedConfigurationStale;
            private VisualElement _confirmation;
            private VisualElement _confirmationNoticeSlot;
            private VisualElement _pinnedNoticeSlot;
            private Button _confirmationOwner;

            internal DeliverySession Session => _session;

            internal DeliveryView(ResourceWorkbenchWindow window)
            {
                _window = window;
                _settings = window.settings;
                _session = window.GetDeliverySession(_settings);
                var page = window.NewPage();
                _page = page.GetFirstAncestorOfType<ScrollView>();

                var preflight = Card(page, "workbench-delivery-preflight", "构建前检查");
                var heading = Styled(new VisualElement(), "yl-form-row", "yl-form-heading");
                heading.Add(preflight.Q<Label>(className: "yl-card-title"));
                preflight.Add(heading);
                _context = Styled(LiteralLabel(""), "yl-card-copy");
                _context.name = "workbench-delivery-context";
                preflight.Add(_context);
                var deliveryStatus = StatusRow("workbench-delivery-controlled", "Catalog 更新配置", "", "pending");
                _controlledDelivery = deliveryStatus.Q<Label>(className: "yl-delivery-check-detail");
                deliveryStatus.tooltip = "Catalog 的签名与信任由应用及发布流程配置。";
                preflight.Add(deliveryStatus);
                _recheck = AddAction(heading, "workbench-delivery-recheck", "重新检查", Recheck,
                    tooltip: "重新检查当前构建环境、保存状态和资源配置，并刷新可选扩展的交付提示。");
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

                var full = Card(content, "workbench-delivery-full", "全量构建");
                _fullHeading = BuildHeading(full, "workbench-full-build-heading");
                YLEditorFeedback.AddSectionHelp(full, _fullHeading, "workbench-help-build",
                    "每次使用新的 .bin 路径。覆盖旧归档会丢失为已发 Player 制作更新的基线。");
                var fullRow = Styled(new VisualElement(), "yl-form-row", "yl-archive-row");
                full.Add(fullRow);
                _fullPath = ArchiveField(fullRow, isUpdate: false);
                _fullBuild = AddAction(fullRow, "workbench-full-build", "构建并归档",
                    () => ConfirmBuild(isUpdate: false), "yl-primary",
                    "复核预检并确认构建环境，执行 Addressables 全量构建并写入新的 .bin 状态归档。");
                _fullAvailability = Message(full, "workbench-full-availability");
                _fullMessage = Message(full, "workbench-full-message");
                RevealWhenShown(_fullMessage, () => _fullBuild.focusController?.focusedElement == _fullBuild);
                _fullNoticeSlot = new VisualElement();
                full.Add(_fullNoticeSlot);

                var update = Card(content, "workbench-delivery-update", "内容更新");
                _updateHeading = BuildHeading(update, "workbench-update-build-heading");
                YLEditorFeedback.AddSectionHelp(update, _updateHeading, "workbench-help-update",
                    "开启并保存远端 Catalog，选择目标 Player 的可信历史归档。" +
                    "请核对 Unity、Addressables、平台、Profile 和 Catalog 地址。");
                var updateRow = Styled(new VisualElement(), "yl-form-row", "yl-archive-row");
                update.Add(updateRow);
                _updatePath = ArchiveField(updateRow, isUpdate: true);
                _updateBuild = AddAction(updateRow, "workbench-update-build", "构建更新",
                    () => ConfirmBuild(isUpdate: true), "yl-primary",
                    "复核预检并确认所选归档，使用该归档执行 Addressables 内容更新。");
                var guidance = Styled(new VisualElement(), "yl-form-row", "yl-archive-guidance");
                update.Add(guidance);
                _updateAvailability = Message(guidance, "workbench-update-availability");
                _updateSettings = AddAction(guidance, "workbench-update-settings", "定位设置", () =>
                {
                    if (_settings)
                    {
                        Selection.activeObject = _settings;
                        EditorGUIUtility.PingObject(_settings);
                    }
                }, tooltip: "在项目中选中当前 Addressables 设置。");
                _updateSettings.AddToClassList("yl-tool-action");
                _updateMessage = Message(update, "workbench-update-message");
                RevealWhenShown(_updateMessage, () => _updateBuild.focusController?.focusedElement == _updateBuild);
                _updateNoticeSlot = new VisualElement();
                update.Add(_updateNoticeSlot);

                _report = new VisualElement { name = "workbench-delivery-receipt" };
                _report.AddToClassList(YLEditorFeedback.Scope);
                page.Add(_report);
                RefreshReceipt(_session);

                var constantsCard = Styled(new VisualElement { name = "workbench-delivery-constants" }, "yl-card", "yl-settings-card");
                var constants = new VisualElement { name = "workbench-reference-settings" };
                var constantsToggle = AddAction(constantsCard, "workbench-reference-section-toggle",
                    "C# 常量生成", null, "yl-delivery-disclosure");
                var arrow = YLEditorIcon.Leading(constantsToggle, "chevron-right");
                YLEditorFeedback.AddSectionHelp(constantsCard, constantsToggle, "workbench-help-code",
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
                    arrow.EnableInClassList("yl-icon-down", isOpen);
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
                YLEditorIcon.Dropdown(_toggleCode);
                _copyCode = AddCopyAction(codeReview, "workbench-reference-copy", "复制代码", "已复制代码到剪贴板",
                    () => EditorGUIUtility.systemCopyBuffer = _codeText);
                var codeActions = Styled(new VisualElement(), "yl-delivery-code-actions");
                codeBar.Add(codeActions);
                AddAction(codeActions, "workbench-reference-preview", "预览代码", PreviewCode,
                    tooltip: "重新读取当前 Settings 和输出目录，预览待生成的代码与文件状态。");
                AddAction(codeActions, "workbench-reference-write", "生成并写入代码", WriteCode, "yl-primary",
                    "在输出目录创建或更新受管常量文件。若审阅过的代码或输出有变化，会先更新预览供确认。")
                    .SetEnabled(_settings);
                _generationMessage = Message(constants, "workbench-reference-message");
                _preview = new VisualElement { name = "workbench-reference-result" };
                constants.Add(_preview);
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

            private void RevealWhenShown(VisualElement target, Func<bool> isCurrent)
            {
                // Unity 6 可能在排版前执行下一次调度。等新内容真正占用空间，再按最新的焦点和页面决定是否滚动。
                target.RegisterCallback<GeometryChangedEvent>(evt =>
                {
                    if (evt.oldRect.height > 0 || evt.newRect.height <= 0)
                    {
                        return;
                    }
                    target.schedule.Execute(() =>
                    {
                        if (_window._delivery == this && _page.Contains(target) && isCurrent())
                        {
                            _page.ScrollTo(target);
                        }
                    });
                });
            }

            internal void MarkChanged()
            {
                _analysis?.CheckReport();
                UpdateDirectoryLocation();
                CheckBuild(validateConfiguration: false);
                RefreshExtensions();
            }

            public void Dispose()
            {
                _refresh.Pause();
                _analysis?.Dispose();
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

            internal void RefreshReceipt(DeliverySession session)
            {
                if (_session != session)
                {
                    return;
                }

                UpdateBuildActions();
                _report.Clear();
                var (report, completedAt) = session.LastReceipt;
                if (report != null)
                {
                    AddBuildReceipt(_report, report, completedAt, null, folder => Application.OpenURL(new Uri(folder).AbsoluteUri),
                        text => EditorGUIUtility.systemCopyBuffer = text);
                }
                var card = _report.Q("workbench-delivery-report") ??
                    Card(_report, "workbench-report-options", "构建分析");
                var actions = card.Q<Button>("workbench-delivery-open-output")?.parent ?? ActionRow(card);
                if (session.Analysis != null)
                {
                    AddAction(actions, "workbench-open-analysis", "查看构建分析",
                        () => ShowAnalysis(session.Analysis), "yl-primary");
                }
                else
                {
                    var notice = Styled(Wrapped(session.ReportNotice ?? "暂无构建报告"), "yl-muted");
                    notice.name = "workbench-analysis-notice";
                    card.Insert(card.IndexOf(actions), notice);
                    YLEditorFeedback.AddSectionHelp(card, card.Q<Label>(className: "yl-card-title"), "workbench-help-analysis",
                        "在 Preferences → Addressables 勾选 Debug Build Layout，构建后从回执点「查看构建分析」。" +
                        "从文件打开的报告仅供查看。");
                }
                AddAction(actions, "workbench-import-analysis", "打开已有报告…", BrowseReport);
            }

            private void BrowseReport()
            {
                var path = EditorUtility.OpenFilePanel("打开 Addressables 构建报告",
                    "Library/com.unity.addressables/BuildReports", "json");
                if (string.IsNullOrEmpty(path))
                {
                    return;
                }
                ShowAnalysis(null, path);
            }

            private void ShowAnalysis(ResourceBuildAnalysis analysis, string path = null)
            {
                if (_analysis == null)
                {
                    _analysisTrigger = _report.Q<Button>(analysis == null ? "workbench-import-analysis" : "workbench-open-analysis");
                    _page.style.display = DisplayStyle.None;
                    _refresh.Pause();
                    _analysis = new ResourceWorkbenchAnalysisView(_settings, BackToDelivery, BrowseReport,
                        _window.SetModalActive);
                    _window._content.Add(_analysis.Root);
                }
                if (analysis != null)
                {
                    _analysis.Show(analysis);
                }
                else
                {
                    _analysis.Read(path);
                }
            }

            private void BackToDelivery()
            {
                bool checkChanges = _analysis.HasExtracted;
                _analysis.Dispose();
                _analysis.Root.RemoveFromHierarchy();
                _analysis = null;
                _page.style.display = DisplayStyle.Flex;
                _refresh.Resume();
                if (!checkChanges)
                {
                    _analysisTrigger?.Focus();
                    return;
                }

                Recheck();
                _page.scrollOffset = Vector2.zero;
                var save = _checks.Q<Button>("workbench-build-save-GroupsAndSchemasSaved") ??
                    _checks.Q<Button>("workbench-build-save-SettingsSaved");
                (save ?? _recheck).Focus();
            }

            private void Recheck() => TryShow(_preflightMessage, () =>
            {
                ShowMessage(_preflightMessage, null);
                CheckBuild(validateConfiguration: true);
                RefreshExtensions();
            });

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
            var card = Card(parent, "workbench-delivery-report", "历史回执 · 最近一次成功构建");
            var output = report.Result.OutputPath;
            var time = completedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
            var type = report.IsContentUpdate ? "普通内容更新" : "普通全量构建";
            var target = BuildTargetName(report.Target);
            var summary = new[]
            {
                ("完成时间", time),
                ("构建类型", type),
                ("构建目标", target),
                ("构建 Profile", report.ProfileName)
            };
            var files = new[]
            {
                ("Profile ID", report.ProfileId),
                ("设置资产 GUID", report.SettingsGuid),
                ("输出文件", output),
                (report.IsContentUpdate ? "使用的输入归档" : "本次新建归档", report.ContentStatePath)
            };
            AddFacts(card, new[]
            {
                (type, time),
                ("构建环境", $"{target} · {report.ProfileName ?? "未记录 Profile"}"),
                report.IsContentUpdate
                    ? ("输入归档", "已读取历史归档，请保留原文件。")
                    : ("新建归档", "请与本次 Player 版本配套保存。")
            });
            const string Scope = "仅本地构建，未执行上传、部署或 Player 验证。";
            AddCopy(card, Scope);
            var details = new Foldout { name = "workbench-receipt-details", text = "构建详情", value = false };
            AddFacts(details, files);
            card.Add(details);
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
                () => copySummary(string.Join("\n", summary.Concat(files).Select(field => $"{field.Item1}  {field.Item2}")) +
                    "\n" + Scope));
        }

        internal static Button AddCopyAction(VisualElement actions, string name, string caption, string confirmation, Action copy)
        {
            var button = AddButton(actions, caption, () =>
            {
                copy();
                YLEditorFeedback.ShowToast(actions, confirmation);
            }, "yl-secondary");
            button.AddToClassList("yl-tool-action");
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

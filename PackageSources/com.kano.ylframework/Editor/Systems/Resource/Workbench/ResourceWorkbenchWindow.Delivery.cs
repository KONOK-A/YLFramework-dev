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

        private sealed partial class DeliveryView : IDisposable
        {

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

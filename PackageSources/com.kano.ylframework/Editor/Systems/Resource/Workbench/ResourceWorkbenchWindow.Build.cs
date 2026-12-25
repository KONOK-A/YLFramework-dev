using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using BuildPreflight = YLFramework.Editor.Resource.ResourceEditorOperations.BuildPreflight;
using static YLFramework.Editor.Resource.ResourceDeliveryChecks;

namespace YLFramework.Editor.Resource
{
    public sealed partial class ResourceWorkbenchWindow
    {
        private sealed partial class DeliveryView
        {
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
                    var blocker = BuildBlocker(isUpdate, _settings, _preflight, "预检未通过。请处理受阻项后重新检查。");
                    if (blocker != null)
                    {
                        ShowMessage(message, blocker, isError: true);
                        return;
                    }

                    var path = ResourceEditorOperations.ValidateArchiveSelection(_settings, SelectedArchive(isUpdate), isUpdate);
                    // 路径相同的归档也可能被替换。只有更新构建读取历史输入，需要把确认时的文件摘要一并交给执行入口。
                    var expectedArchiveHash = isUpdate ? ReadArchiveHash(path) : null;
                    var context = _preflight;
                    // 无事件的条目编辑也会改变 Addressables 内容，不能沿用旧确认。
                    var revision = (_window._buildRevision, _settings.currentHash);
                    var dialog = Styled(new VisualElement { name = "workbench-build-confirmation" }, "yl-card", "yl-entry-edit-dialog");
                    var title = isUpdate ? "确认构建内容更新" : "确认全量构建";
                    dialog.Add(Styled(LiteralLabel(title), "yl-card-title", "yl-entry-edit-title"));
                    var scroll = Styled(new ScrollView(), "yl-entry-edit-scroll");
                    var body = Styled(new VisualElement(), "yl-entry-edit-content");
                    scroll.Add(body);
                    dialog.Add(scroll);
                    if (ResourceBuildLayoutReader.IsReportEnabled() == false)
                    {
                        var notice = ActionRow(body);
                        notice.Add(Styled(Wrapped("未开启构建报告，本次无法分析重复资源。"), "yl-warning"));
                        AddAction(notice, "workbench-open-layout-preferences", "打开设置", () =>
                        {
                            CloseConfirmation();
                            SettingsService.OpenUserPreferences("Preferences/Addressables");
                        }, tooltip: "在 Addressables 中勾选 Debug Build Layout，再回来确认构建。");
                    }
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
                        () => QueueBuild(dialog, isUpdate, path, expectedArchiveHash, context, revision), "yl-primary",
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
                BuildPreflight context, (int Events, Hash128 Content) revision)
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
                    () => RunBuild(isUpdate, path, expectedArchiveHash, context, revision));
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
                BuildPreflight context, (int Events, Hash128 Content) revision)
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

                    // 执行入口负责重新完整检查；界面用同一份结果更新检查项和核对已确认的上下文。
                    void Verify(BuildPreflight preflight)
                    {
                        if (_window._delivery != null)
                        {
                            _window._delivery.ShowPreflight(preflight);
                        }
                        else if (preflight.CompletedConfiguration is { } configuration)
                        {
                            _window.SetConfigurationResult(configuration);
                        }
                        var blocker = BuildBlocker(isUpdate, _settings, preflight, "构建条件已变化。请处理受阻项后重新检查。");
                        if (blocker != null)
                        {
                            throw new InvalidOperationException(blocker);
                        }
                        var currentPath = ResourceEditorOperations.ValidateArchiveSelection(
                            _settings, SelectedArchive(isUpdate), isUpdate);
                        if (_window.settings != _settings || currentPath != path || !SameBuildContext(context, preflight) ||
                            revision.Events != _window._buildRevision || revision.Content != _settings.currentHash)
                        {
                            throw new InvalidOperationException(ContextChanged);
                        }
                        _session.Analysis?.Invalidate();
                        hasStarted = true;
                    }

                    var before = ResourceBuildLayoutReader.CaptureReports();
                    var report = isUpdate
                        ? ResourceEditorOperations.BuildContentUpdate(_settings, path, expectedArchiveHash, default, Verify)
                        : ResourceEditorOperations.BuildContent(_settings, path, default, Verify);
                    _window.RecordBuildReceipt(_settings, report, DateTimeOffset.Now, before);
                    ReportBuildStatus(isUpdate, isUpdate ? "已完成内容更新。" : "已构建并归档。");
                }
                catch (Exception error) when (error is not ExitGUIException)
                {
                    var text = hasStarted ? "构建失败。若官方构建已开始，请核对当前输出目录。\n" + error.Message : error.Message;
                    ReportBuildStatus(isUpdate, text, isError: true);
                }
                finally
                {
                    if (hasStarted && _window._shell != null && _window.settings == _settings)
                    {
                        if (!_settings || revision.Events != _window._buildRevision || revision.Content != _settings.currentHash)
                        {
                            _window._isValidationStale = true;
                            _window.ShowProblems();
                        }
                        _window._delivery?.CheckBuild(validateConfiguration: false);
                    }
                }
            }
        }
    }
}

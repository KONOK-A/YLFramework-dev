using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Resource
{
    public sealed partial class ResourceWorkbenchWindow
    {
        private const string ReturnedIssueClass = "yl-issue-returned";
        private (Foldout Row, Button Action, ResourceAuthoringTarget Target, Vector2 Offset) _issueReturn;
        private IVisualElementScheduledItem _problemFocus;

        private void ShowOverview()
        {
            var panel = NewPage();
            if (settings)
            {
                AddOverviewMetrics(panel);
            }

            var settingsCard = Card(panel, "workbench-overview-settings", "Addressables 设置");
            var projectDefault = settings ? null : ExistingSettings();
            bool needsSetup = !settings && !projectDefault;
            if (needsSetup)
            {
                AddCopy(settingsCard, "选择已有设置，或打开分组窗口创建。");
            }
            var picker = new ObjectField("当前设置")
            {
                name = "workbench-settings",
                objectType = typeof(AddressableAssetSettings),
                allowSceneObjects = false
            };
            picker.AddToClassList("yl-form-field");
            if (needsSetup)
            {
                picker.AddToClassList("yl-form-next");
            }
            picker.SetValueWithoutNotify(settings);
            picker.RegisterValueChangedCallback(evt => Configure(evt.newValue as AddressableAssetSettings));
            settingsCard.Add(picker);
            if (projectDefault)
            {
                var useDefault = AddButton(ActionRow(settingsCard), "使用工程默认设置",
                    () => OpenForSelection(ExistingSettings()), "yl-primary");
                useDefault.name = "workbench-use-default-settings";
                useDefault.tooltip = AssetDatabase.GetAssetPath(projectDefault);
            }

            var tools = Card(panel, "workbench-official-tools", "官方工具");
            var row = ActionRow(tools);
            AddTool("打开分组", "Groups", needsSetup);
            AddTool("打开 Profiles", "Profiles");
            AddTool("打开分析", "Analyze");
#if YL_ADDRESSABLES_5
            AddTool("打开构建报告", "Report");
#else
            AddTool("打开构建报告", "Addressables Report");
#endif

            void AddTool(string caption, string tool, bool primary = false)
            {
                var button = AddButton(row, caption, () => OpenOfficial(tool), primary ? "yl-primary" : "yl-secondary");
                button.EnableInClassList("yl-tool-action", !primary);
            }
        }

        private void AddOverviewMetrics(VisualElement panel)
        {
            var grid = new VisualElement { name = "workbench-kpi-grid" };
            grid.AddToClassList("yl-kpi-grid");
            grid.RegisterCallback<GeometryChangedEvent>(evt =>
                grid.EnableInClassList("yl-page-compact", evt.newRect.width < CompactDashboardWidth));
            panel.Add(grid);

            var profile = ReadProfileName();
            var target = EditorUserBuildSettings.activeBuildTarget;
            var groups = settings.groups.Where(group => group).ToArray();
            var entryCount = groups.Sum(group => group.entries.Count);
            AddMetric(grid, "当前 Profile", string.IsNullOrEmpty(profile) ? "未配置" : profile);
            var targetMetric = AddMetric(grid, "构建目标", BuildTargetName(target));
            targetMetric.AddToClassList("yl-kpi-compact-row-end");
            var authoringMetric = AddMetric(grid, "资源编排", $"{groups.Length} 分组 · {entryCount} 条目",
                () => Navigate(Page.Authoring));
            authoringMetric.name = "workbench-authoring-metric";

            var startupPolicy = AddMetric(grid, "启动更新检查",
                settings.DisableCatalogUpdateOnStartup ? "手动检查" : "自动检查",
                () => Navigate(Page.Delivery));
            startupPolicy.name = "workbench-startup-policy";
            startupPolicy.AddToClassList("yl-kpi-row-end");
            startupPolicy.tooltip = "查看构建与交付中的启动更新配置";
            var policyValue = startupPolicy.Q<Label>(className: "yl-kpi-value");
            policyValue.AddToClassList("yl-kpi-status");
            policyValue.AddToClassList(settings.DisableCatalogUpdateOnStartup
                ? "yl-kpi-status-success" : "yl-kpi-status-warning");
        }

        internal static VisualElement AddMetric(VisualElement parent, string caption, string value, Action activate = null,
            string style = "yl-kpi-card")
        {
            VisualElement card = activate == null ? new VisualElement() : new Button(activate);
            card.EnableInClassList("yl-kpi-action", activate != null);
            card.AddToClassList(style);
            var captionLabel = new Label(caption);
            captionLabel.AddToClassList("yl-kpi-caption");
            card.Add(captionLabel);
            var valueLabel = new Label(value) { enableRichText = false };
            valueLabel.AddToClassList("yl-kpi-value");
            card.Add(valueLabel);
            YLEditorInteraction.ShowClippedText(card, valueLabel);
            if (activate != null)
            {
                captionLabel.pickingMode = PickingMode.Ignore;
                valueLabel.pickingMode = PickingMode.Ignore;
                var chevron = new Label("›") { pickingMode = PickingMode.Ignore };
                chevron.AddToClassList("yl-kpi-chevron");
                card.Add(chevron);
            }

            parent.Add(card);
            return card;
        }

        private void ValidateSettings() => Run(() =>
        {
            var check = ResourceEditorOperations.InspectConfiguration(settings);
            if (_delivery == null)
            {
                SetConfigurationResult(check);
            }
            else
            {
                _delivery.RefreshFromValidation(check);
            }
            _feedback.style.display = DisplayStyle.None;
            OpenProblems();
        });

        private void SetConfigurationResult(ResourceEditorOperations.BuildCheck check)
        {
            ClearProblemFocus(forgetLocation: true);
            _configurationCheck = check;
            _isValidationStale = false;
            _issueList.Clear();
            _issueList.scrollOffset = Vector2.zero;
            ShowProblems();
        }

        private void OpenProblems()
        {
            _authoring?.ReturnToProblems();
            if (_issueReturn.Action != null && !HasIssueTarget(settings, _issueReturn.Target))
            {
                _isValidationStale = true;
            }
            _isResultOpen = true;
            ShowProblems();
            FocusProblems();
        }

        private void CloseProblems()
        {
            HideProblems();
            _validationStatus.Focus();
        }

        private void HideProblems()
        {
            if (!_isResultOpen)
            {
                return;
            }
            ClearProblemFocus(forgetLocation: false);
            _isResultOpen = false;
            ShowProblems();
        }

        private void ShowProblems()
        {
            var focused = _issueList.focusController?.focusedElement as VisualElement;
            bool wasInspectingIssue = focused != null && _issueList.Contains(focused);
            if (_isValidationStale && _issueReturn.Action != null)
            {
                ClearProblemFocus(forgetLocation: true);
            }
            UpdateValidationStatus();
            _problems.style.display = _isResultOpen && _configurationCheck != null ? DisplayStyle.Flex : DisplayStyle.None;
            _problems.Q<Button>("workbench-result-recheck").style.display = _isValidationStale ? DisplayStyle.Flex : DisplayStyle.None;
            // 配置变化后，原位置可能已对应其他条目。保留过期提示，重新检查前隐藏旧的定位入口。
            var showList = !_isValidationStale && _configurationCheck?.Issues.Count > 0;
            if (_isResultOpen && showList && _issueList.childCount == 0)
            {
                AppendIssues(0);
            }
            _issueList.style.display = showList ? DisplayStyle.Flex : DisplayStyle.None;
            if (_isResultOpen && _isValidationStale && wasInspectingIssue)
            {
                FocusProblems();
            }
        }

        private void FocusProblems(VisualElement target = null)
        {
            ClearProblemFocus(forgetLocation: false);
            var previous = _problems.focusController?.focusedElement;
            _problemFocus = _problems.schedule.Execute(() =>
            {
                _problemFocus = null;
                var focused = _problems.focusController?.focusedElement;
                if (!_isResultOpen || _isModalActive || (focused != previous && focused != null))
                {
                    return;
                }
                if (_isValidationStale)
                {
                    _problems.Q<Button>("workbench-result-recheck").Focus();
                    return;
                }

                // 切页保留列表；新检查会移除旧行。按原按钮恢复，避免相同标题或序号指向别的目标。
                bool restore = target == null && _issueReturn.Action != null && _issueList.Contains(_issueReturn.Action);
                if (restore)
                {
                    target = _issueReturn.Row.value ? _issueReturn.Action : _issueReturn.Row.Q<Toggle>();
                }
                target ??= (VisualElement)_issueList.Q<Foldout>()?.Q<Toggle>() ?? _problems.Q<Button>("workbench-result-close");
                if (!ResourceWorkbenchFocus.CanReturnFocus(target))
                {
                    return;
                }
                if (restore)
                {
                    _issueList.scrollOffset = _issueReturn.Offset;
                    _issueReturn.Row.AddToClassList(ReturnedIssueClass);
                    _problemFocus = _problems.schedule.Execute(() => ClearProblemFocus(forgetLocation: false)).StartingIn(700);
                }
                if (_issueList.Contains(target))
                {
                    _issueList.ScrollTo(target);
                }
                target.Focus();
            });
        }

        private void ClearProblemFocus(bool forgetLocation)
        {
            _problemFocus?.Pause();
            _problemFocus = null;
            _issueReturn.Row?.RemoveFromClassList(ReturnedIssueClass);
            if (forgetLocation)
            {
                _issueReturn = default;
            }
        }

        private void AppendIssues(int offset)
        {
            var issues = _configurationCheck.Issues;
            int end = Math.Min(offset + IssuePageSize, issues.Count);
            for (int i = offset; i < end; i++)
            {
                var issue = issues[i];
                var row = new Foldout
                {
                    name = "workbench-issue",
                    text = (issue.IsError ? "错误 · " : "提示 · ") + issue.Title,
                    value = false
                };
                row.AddToClassList("yl-issue-row");
                var title = row.Q<Toggle>().Q<Label>();
                if (title != null)
                {
                    title.enableRichText = false;
                    title.AddToClassList(issue.IsError ? "yl-error" : "yl-warning");
                }
                var detail = new Label(issue.DisplayDetail) { enableRichText = false };
                detail.AddToClassList("yl-issue-detail");
                detail.selection.isSelectable = true;
                row.Add(detail);
                var actions = ActionRow(row);
                actions.AddToClassList("yl-issue-actions");
                foreach (var target in issue.Targets)
                {
                    var action = AddButton(actions, target.Label, null, "yl-secondary");
                    action.clicked += () => LocateIssue(issue.Code, target, row, action);
                }
                AddCopyAction(actions, "workbench-issue-copy", "复制详情", "已复制问题详情",
                    () => EditorGUIUtility.systemCopyBuffer = issue.Title + "\n" + issue.DisplayDetail);
                _issueList.Add(row);
            }

            if (end < issues.Count)
            {
                var more = AddButton(_issueList, $"再显示问题（剩余 {issues.Count - end}）", null, "yl-secondary");
                more.clicked += () =>
                {
                    if (!_isResultOpen || _isValidationStale || !_issueList.Contains(more))
                    {
                        return;
                    }
                    int next = _issueList.childCount - 1;
                    more.RemoveFromHierarchy();
                    AppendIssues(end);
                    FocusProblems(_issueList[next].Q<Toggle>());
                };
            }
        }

        internal static bool HasIssueTarget(AddressableAssetSettings settings, ResourceAuthoringTarget target)
        {
            if (string.IsNullOrEmpty(target.GroupGuid))
            {
                return true;
            }
            var group = settings ? settings.groups.FirstOrDefault(item => item &&
                ResourceAddressablesAuthoring.ReadGroupIdentity(item).Guid == target.GroupGuid) : null;
            if (!group)
            {
                return false;
            }
            if (target.IsBuiltIn || string.IsNullOrEmpty(target.AssetGuid))
            {
                return true;
            }
            if (string.IsNullOrEmpty(target.SourceAssetGuid))
            {
                // 即使资产已丢失，仍可定位显式登记。
                return group.GetAssetEntry(target.AssetGuid) != null;
            }

            var source = group.GetAssetEntry(target.SourceAssetGuid);
            if (source == null || source.parentGroup != group ||
                ResourceGroupPolicyEdits.ReadGroupSettings(group) != settings)
            {
                return false;
            }

            // 无通知的独立登记也会改变继承关系。按原来源复核，避免重用展开缓存或递归枚举目录。
            var reader = new ResourceAddressablesAuthoring.EntryReader(settings);
            if (AssetDatabase.IsValidFolder(source.AssetPath))
            {
                var path = AssetDatabase.GUIDToAssetPath(target.AssetGuid);
                return !string.IsNullOrEmpty(path) && reader.FindFolderMember(target.AssetGuid, path, source) != null;
            }

            // 旧版条目集合可以保留已丢失的成员，定位目标是集合登记。
            var members = new List<AddressableAssetEntry>();
            reader.Append(source, members);
            return members.Any(member => member.guid == target.AssetGuid && member.ParentEntry == source);
        }

        private void LocateIssue(ResourceAuthoringIssueCode code, ResourceAuthoringTarget target, Foldout row, Button action)
        {
            if (!_isResultOpen || _isValidationStale || _isModalActive || !_issueList.Contains(action))
            {
                return;
            }
            if (!HasIssueTarget(settings, target))
            {
                _isValidationStale = true;
                ShowProblems();
                FocusProblems();
                return;
            }

            var offset = _issueList.scrollOffset;
            // 定位时焦点直接交给目标。只有主动关闭结果才回到状态按钮。
            HideProblems();
            _issueReturn = (row, action, target, offset);
            if (target.IsBuiltIn)
            {
                Locate(target.GroupGuid, null);
                _authoring?.FocusLocatedSelection();
                PingAsset(target.AssetGuid);
            }
            else if (!string.IsNullOrEmpty(target.GroupGuid))
            {
                LocateEntry(target.GroupGuid, target.AssetGuid, target.SourceAssetGuid);
                var control = target.Field switch
                {
                    "IncludeInBuild" => "group-policy-in-build",
                    nameof(BundledAssetGroupSchema.IncludeAddressInCatalog) => "group-policy-address-key",
                    nameof(BundledAssetGroupSchema.IncludeGUIDInCatalog) => "group-policy-guid-key",
                    nameof(BundledAssetGroupSchema.IncludeLabelsInCatalog) => "group-policy-label-key",
                    _ when code == ResourceAuthoringIssueCode.CatalogKeysDisabled => "group-policy-catalog-keys",
                    _ => null
                };
                _authoring?.FocusLocatedSelection(control);
            }
            else
            {
                Navigate(Page.Overview);
                _content.Q("workbench-settings")?.Focus();
                if (settings)
                {
                    if (target.Field == nameof(AddressableAssetSettings.DisableCatalogUpdateOnStartup))
                    {
                        Selection.activeObject = settings;
                    }
                    EditorGUIUtility.PingObject(settings);
                }
            }
        }

        private void UpdateValidationStatus()
        {
            var state = "yl-status-neutral";
            var summary = "尚未检查";
            var status = "未检查";
            string icon = null;
            if (_isValidationStale)
            {
                state = "yl-status-warning";
                summary = "配置已变更，原结果已过期";
                status = "已过期";
                icon = "console.warnicon.sml";
            }
            else if (_configurationCheck != null)
            {
                var errorCount = _configurationCheck.Issues.Count(issue => issue.IsError);
                var warningCount = _configurationCheck.Issues.Count - errorCount;
                if (errorCount > 0)
                {
                    state = "yl-status-error";
                    summary = $"配置检查发现 {errorCount} 个错误";
                    status = $"{errorCount} 错误";
                    if (warningCount > 0)
                    {
                        summary += $"，{warningCount} 条提示";
                        status += $" · {warningCount} 提示";
                    }
                    icon = "console.erroricon.sml";
                }
                else if (warningCount > 0)
                {
                    state = "yl-status-warning";
                    summary = $"配置检查有 {warningCount} 条提示";
                    status = $"{warningCount} 提示";
                    icon = "console.warnicon.sml";
                }
                else
                {
                    state = "yl-status-success";
                    summary = "配置检查通过";
                    status = "配置通过";
                    icon = "TestPassed";
                }
            }

            _validationDot.EnableInClassList("yl-status-neutral", state == "yl-status-neutral");
            _validationDot.EnableInClassList("yl-status-error", state == "yl-status-error");
            _validationDot.EnableInClassList("yl-status-warning", state == "yl-status-warning");
            _validationDot.EnableInClassList("yl-status-success", state == "yl-status-success");
            _validate.tooltip = "检查分组、地址与发布键，定位冲突。";
            _validationStatus.text = status;
            _validationStatus.tooltip = _configurationCheck == null ? null :
                _isResultOpen ? "收起检查结果" : "查看上次检查结果";
            _validationStatus.SetEnabled(_configurationCheck != null);
            _validationStatus.EnableInClassList("yl-validation-open", _isResultOpen);
            _problems.Q<Label>("workbench-result-message").text = summary;
            _problems.Q<Image>("workbench-result-icon").image = icon == null ? null : EditorGUIUtility.IconContent(icon).image;
        }
    }
}

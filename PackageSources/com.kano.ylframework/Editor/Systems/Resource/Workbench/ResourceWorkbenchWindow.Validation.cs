using System;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Resource
{
    public sealed partial class ResourceWorkbenchWindow
    {
        private void ShowOverview()
        {
            var panel = NewPage();
            var grid = new VisualElement { name = "workbench-kpi-grid" };
            grid.AddToClassList("yl-kpi-grid");
            grid.RegisterCallback<GeometryChangedEvent>(evt =>
                grid.EnableInClassList("yl-page-compact", evt.newRect.width < CompactDashboardWidth));
            panel.Add(grid);

            var profile = ReadProfileName();
            var target = EditorUserBuildSettings.activeBuildTarget;
            var groups = settings ? settings.groups.Where(group => group).ToArray() : Array.Empty<AddressableAssetGroup>();
            var entryCount = groups.Sum(group => group.entries.Count);
            AddMetric(grid, "当前 Profile", string.IsNullOrEmpty(profile) ? "未配置" : profile);
            var targetMetric = AddMetric(grid, "构建目标", BuildTargetName(target));
            targetMetric.AddToClassList("yl-kpi-compact-row-end");
            var authoringMetric = AddMetric(grid, "资源编排", settings ? $"{groups.Length} 分组 · {entryCount} 条目" : "未配置",
                () => Navigate(Page.Authoring));
            authoringMetric.name = "workbench-authoring-metric";

            var startupPolicy = AddMetric(grid, "启动更新检查",
                settings ? (settings.DisableCatalogUpdateOnStartup ? "手动检查" : "自动检查") : "未配置",
                () => Navigate(Page.Delivery));
            startupPolicy.name = "workbench-startup-policy";
            startupPolicy.AddToClassList("yl-kpi-row-end");
            startupPolicy.tooltip = "查看构建与交付中的启动更新配置";
            var policyValue = startupPolicy.Q<Label>(className: "yl-kpi-value");
            policyValue.AddToClassList("yl-kpi-status");
            policyValue.AddToClassList(!settings ? "yl-kpi-status-neutral" :
                settings.DisableCatalogUpdateOnStartup ? "yl-kpi-status-success" : "yl-kpi-status-warning");

            var settingsCard = Card(panel, "workbench-overview-settings", "Addressables Settings");
            AddCopy(settingsCard, settings
                ? "选择要浏览的配置，或检查当前配置的地址及标签是否有效。"
                : "请先在官方 Groups 窗口创建资源设置，再将资产加入分组。");
            var picker = new ObjectField("当前设置")
            {
                name = "workbench-settings",
                objectType = typeof(AddressableAssetSettings),
                allowSceneObjects = false
            };
            picker.AddToClassList("yl-form-field");
            picker.AddToClassList("yl-form-next");
            picker.SetValueWithoutNotify(settings);
            picker.RegisterValueChangedCallback(evt => Configure(evt.newValue as AddressableAssetSettings));
            settingsCard.Add(picker);
            var settingsActions = ActionRow(settingsCard);
            if (settings)
            {
                AddButton(settingsActions, "检查配置", ValidateSettings, "yl-primary");
            }
            else if (AddressableAssetSettingsDefaultObject.SettingsExists)
            {
                AddButton(settingsActions, "使用工程默认设置", () => OpenForSelection(ExistingSettings()), "yl-primary");
            }

            var tools = Card(panel, "workbench-official-tools", "官方工具快捷入口");
            var row = ActionRow(tools);
            AddButton(row, "打开分组", () => OpenOfficial("Groups"), settings ? "yl-secondary" : "yl-primary");
            AddButton(row, "打开 Profiles", () => OpenOfficial("Profiles"), "yl-secondary");
            AddButton(row, "打开分析", () => OpenOfficial("Analyze"), "yl-secondary");
#if YL_ADDRESSABLES_5
            AddButton(row, "打开构建报告", () => OpenOfficial("Report"), "yl-secondary");
#else
            AddButton(row, "打开构建报告", () => OpenOfficial("Addressables Report"), "yl-secondary");
#endif
        }

        private static VisualElement AddMetric(VisualElement parent, string caption, string value, Action activate = null)
        {
            VisualElement card = activate == null ? new VisualElement() : new Button(activate);
            card.EnableInClassList("yl-kpi-action", activate != null);
            card.AddToClassList("yl-kpi-card");
            var captionLabel = new Label(caption);
            captionLabel.AddToClassList("yl-kpi-caption");
            card.Add(captionLabel);
            var valueLabel = new Label(value) { enableRichText = false };
            valueLabel.AddToClassList("yl-kpi-value");
            card.Add(valueLabel);
            ResourceWorkbenchInteraction.ShowClippedText(card, valueLabel);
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
            _issues = ResourceAddressablesAuthoring.Inspect(settings, validateStartup: true).Issues;
            _authoring?.CloseDrawer();
            _isValidationStale = false;
            _isResultOpen = true;
            _feedback.style.display = DisplayStyle.None;
            _issueList.Clear();
            _issueList.scrollOffset = Vector2.zero;
            AppendIssues(0);
            ShowProblems();
            FocusProblems();
        });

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
            _isResultOpen = false;
            ShowProblems();
        }

        private void ShowProblems()
        {
            var focused = _issueList.focusController?.focusedElement as VisualElement;
            bool wasInspectingIssue = focused != null && _issueList.Contains(focused);
            UpdateValidationStatus();
            _problems.style.display = _isResultOpen && _issues != null ? DisplayStyle.Flex : DisplayStyle.None;
            _problems.Q<Button>("workbench-result-recheck").style.display = _isValidationStale ? DisplayStyle.Flex : DisplayStyle.None;
            // 配置变化后，原位置可能已对应其他条目。保留过期提示，重新检查前隐藏旧的定位入口。
            var showList = !_isValidationStale && _issues?.Count > 0;
            _issueList.style.display = showList ? DisplayStyle.Flex : DisplayStyle.None;
            if (_isResultOpen && _isValidationStale && wasInspectingIssue)
            {
                FocusProblems();
            }
        }

        private void FocusProblems(VisualElement target = null)
        {
            var previous = _problems.focusController?.focusedElement;
            target ??= _isValidationStale
                ? _problems.Q<Button>("workbench-result-recheck")
                : (VisualElement)_issueList.Q<Foldout>()?.Q<Toggle>() ?? _problems.Q<Button>("workbench-result-close");
            target.schedule.Execute(() =>
            {
                var focused = target.focusController?.focusedElement;
                bool isIssue = _issueList.Contains(target);
                if (_isResultOpen && target.enabledInHierarchy && target.resolvedStyle.display != DisplayStyle.None &&
                    (!isIssue || !_isValidationStale) &&
                    (focused == previous || focused == null))
                {
                    if (isIssue)
                    {
                        _issueList.ScrollTo(target);
                    }
                    target.Focus();
                }
            });
        }

        private void AppendIssues(int offset)
        {
            int end = Math.Min(offset + IssuePageSize, _issues.Count);
            for (int i = offset; i < end; i++)
            {
                var issue = _issues[i];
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
                    AddButton(actions, target.Label, () => LocateIssue(issue.Code, target), "yl-secondary");
                }
                AddCopyAction(actions, "workbench-issue-copy", "复制详情", "已复制问题详情",
                    () => EditorGUIUtility.systemCopyBuffer = issue.Title + "\n" + issue.DisplayDetail);
                _issueList.Add(row);
            }

            if (end < _issues.Count)
            {
                var more = AddButton(_issueList, $"再显示问题（剩余 {_issues.Count - end}）", null, "yl-secondary");
                more.clicked += () =>
                {
                    int next = _issueList.childCount - 1;
                    more.RemoveFromHierarchy();
                    AppendIssues(end);
                    FocusProblems(_issueList[next].Q<Toggle>());
                };
            }
        }

        private void LocateIssue(ResourceAuthoringIssueCode code, ResourceAuthoringTarget target)
        {
            if (!_isResultOpen || _isValidationStale || _isModalActive)
            {
                return;
            }

            CloseProblems();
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
                summary = "检查结果已过期，配置已变更，请重新检查";
                status = "已过期";
                icon = "console.warnicon.sml";
            }
            else if (_issues != null)
            {
                var errorCount = _issues.Count(issue => issue.IsError);
                var warningCount = _issues.Count - errorCount;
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
                    status = "通过";
                    icon = "TestPassed";
                }
            }

            _validationDot.EnableInClassList("yl-status-neutral", state == "yl-status-neutral");
            _validationDot.EnableInClassList("yl-status-error", state == "yl-status-error");
            _validationDot.EnableInClassList("yl-status-warning", state == "yl-status-warning");
            _validationDot.EnableInClassList("yl-status-success", state == "yl-status-success");
            _validate.tooltip = "检查分组、地址与发布键，查看冲突并定位到对应资源。";
            _validationStatus.text = status;
            var actionHint = _isResultOpen ? "收起检查结果" : "查看上次检查结果";
            _validationStatus.tooltip = _issues == null ? null :
                _isValidationStale ? actionHint + "\n配置已变更，请重新检查。" : actionHint;
            _validationStatus.SetEnabled(_issues != null);
            _validationStatus.EnableInClassList("yl-validation-open", _isResultOpen);
            _problems.Q<Label>("workbench-result-message").text = summary;
            _problems.Q<Image>("workbench-result-icon").image = icon == null ? null : EditorGUIUtility.IconContent(icon).image;
        }
    }
}

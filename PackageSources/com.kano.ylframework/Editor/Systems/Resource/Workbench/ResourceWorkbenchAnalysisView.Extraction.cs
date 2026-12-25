using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using Group = UnityEditor.AddressableAssets.Settings.AddressableAssetGroup;
using Selector = YLFramework.Editor.Resource.ResourceWorkbenchMenu.SelectField<string>;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAnalysisView
    {
        private VisualElement _modal;
        private ResourceBuildAnalysis.Extraction _extraction;
        private Label _notice;

        private void BeginExtraction()
        {
            if (_modal != null || _checked.Count == 0 || _checked.Any(item => _analysis.ExtractionIssue(item) != null))
            {
                return;
            }
            try
            {
                _extraction = _analysis.PrepareExtraction(_settings, _checked);
                ShowExtraction();
            }
            catch (Exception error) when (IsEditError(error))
            {
                _extraction = null;
                ShowNotice(error.Message);
                RefreshEligibility();
            }
        }

        private static bool IsEditError(Exception error) =>
            error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or
                UnityException or NotSupportedException or AggregateException;

        private void ShowExtraction()
        {
            var transaction = _extraction;
            var items = transaction.Items;
            var addresses = items.ToDictionary(item => item.Guid, item => item.Path, StringComparer.Ordinal);
            var dialog = Styled(new VisualElement { name = "workbench-extraction" }, "yl-card", "yl-entry-edit-dialog");
            var count = items.SelectMany(item => item.Bundles).Distinct().Count();
            var heading = Styled(new VisualElement(), "yl-entry-edit-title", "yl-form-row", "yl-form-heading");
            heading.Add(Styled(LiteralLabel("提取共享资源"), "yl-card-title"));
            heading.Add(Styled(LiteralLabel($"{items.Count} 个资源 · 涉及 {count} 个包"), "yl-muted"));
            dialog.Add(heading);
            var scroll = Styled(new ScrollView(), "yl-entry-edit-scroll");
            var body = Styled(new VisualElement(), "yl-entry-edit-content");
            scroll.Add(body);
            dialog.Add(scroll);

            var choices = _settings.groups.Where(group => ResourceGroupLifecycleEdits.CanManage(_settings, group))
                .OrderBy(group => ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name, StringComparer.Ordinal)
                .ToList();
            const string Placeholder = "请选择目标分组";
            var captions = ResourceWorkbenchMenu.GroupChoices(choices.Select(ResourceAddressablesAuthoring.ReadGroupIdentity),
                Placeholder);
            var preferred = PreferredTarget();
            var destination = new Selector("目标分组", captions, captions[choices.IndexOf(preferred) + 1], value => value)
            {
                name = "workbench-extraction-target"
            };
            var row = Styled(new VisualElement(), "yl-form-row");
            row.Add(Styled(destination, "yl-form-field", "yl-modal-initial-focus"));
            var create = Button("新建…", "yl-secondary", null);
            create.name = "workbench-extraction-create";
            row.Add(create);
            body.Add(row);
            var summary = Styled(Wrapped(""), "yl-muted", "yl-form-hint");
            body.Add(summary);
            var warning = Styled(Wrapped(""), "yl-lifecycle-warning");
            warning.name = "workbench-extraction-warning";
            body.Add(warning);
            var accept = new Toggle { name = "workbench-extraction-risk", text = "已确认可能新增的网络依赖" };
            body.Add(accept);
            int index = 0;
            ListView list = null;
            var address = new TextField("新地址") { name = "workbench-extraction-address", value = items[0].Path };
            if (items.Count == 1)
            {
                var source = Styled(new VisualElement(), "yl-form-row", "yl-form-next", "yl-extraction-source");
                source.Add(Styled(LiteralLabel("源资产"), "yl-form-caption"));
                Selectable(source, items[0].Path);
                body.Add(source);
            }
            else
            {
                list = BuildExtractionList(items, addresses);
                list.selectionChanged += _ =>
                {
                    if (list.selectedIndex >= 0)
                    {
                        index = list.selectedIndex;
                        address.SetValueWithoutNotify(addresses[items[index].Guid]);
                    }
                };
                body.Add(list);
            }
            body.Add(Styled(address, "yl-form-field", "yl-form-next"));
            var feedback = Styled(Wrapped(""), "yl-form-next");
            feedback.name = "workbench-extraction-feedback";
            body.Add(feedback);
            var actions = Styled(Toolbar(), "yl-entry-edit-actions");
            var reviewRisk = Button("查看联网风险", "yl-secondary", () =>
            {
                accept.Focus();
                scroll.ScrollTo(warning);
            });
            reviewRisk.name = "workbench-extraction-review-risk";
            actions.Add(reviewRisk);
            var cancel = Button("取消", "yl-secondary", EndExtraction);
            cancel.name = "workbench-extraction-cancel";
            actions.Add(cancel);
            var apply = Button("确认提取", "yl-primary", null);
            apply.name = "workbench-extraction-apply";
            actions.Add(apply);
            dialog.Add(actions);

            IVisualElementScheduledItem pending = null;
            bool ready = false;
            scroll.verticalScroller.valueChanged += _ => RefreshRiskLink();
            warning.RegisterCallback<GeometryChangedEvent>(_ => RefreshRiskLink());
            create.clicked += CreateGroup;
            apply.clicked += Apply;
            destination.RegisterValueChangedCallback(_ => Review());
            address.RegisterValueChangedCallback(change =>
            {
                addresses[items[index].Guid] = change.newValue;
                list?.RefreshItem(index);
                pending?.Pause();
                ready = false;
                accept.SetValueWithoutNotify(false);
                accept.SetEnabled(false);
                EnableApply();
                pending = dialog.schedule.Execute(Review).StartingIn(175);
            });
            accept.RegisterValueChangedCallback(_ => EnableApply());
            ShowStep(dialog, EndExtraction);
            Review();

            Group PreferredTarget()
            {
                Group fallback = null;
                foreach (var group in choices)
                {
                    try
                    {
                        var policy = transaction.ValidateTarget(group);
                        if (policy.Path == ResourceGroupPolicyEdits.PathTemplate.Local)
                        {
                            return group;
                        }
                        fallback ??= group;
                    }
                    catch (Exception error) when (IsEditError(error))
                    {
                        // 不预选只读或不支持的组。用户手选时会在下方看到具体原因。
                        continue;
                    }
                }
                return fallback;
            }

            void Review()
            {
                pending?.Pause();
                pending = null;
                ready = false;
                accept.SetValueWithoutNotify(false);
                accept.style.display = warning.style.display = DisplayStyle.None;
                var target = destination.Index > 0 ? choices[destination.Index - 1] : null;
                summary.text = ResourceGroupPolicyEdits.DescribeTarget(target, hasLabels: false);
                try
                {
                    var preview = transaction.Review(target, addresses);
                    if (preview.Errors.Count > 0)
                    {
                        Block(preview.Errors[0]);
                        return;
                    }

                    if (!preview.HasChanges || preview.Rows.Count != items.Count)
                    {
                        Block("没有可提交的新增条目。");
                        return;
                    }
                    ready = true;
                    if (transaction.RemoteWarning != null)
                    {
                        warning.text = transaction.RemoteWarning;
                        accept.SetEnabled(true);
                        accept.style.display = warning.style.display = DisplayStyle.Flex;
                    }
                    feedback.text = $"新增 {items.Count} 个条目，保留源文件和已有引用。";
                    feedback.RemoveFromClassList("yl-error");
                    EnableApply();
                }
                catch (Exception error) when (IsEditError(error))
                {
                    Block(error.Message);
                }
            }

            void Block(string reason)
            {
                accept.SetValueWithoutNotify(false);
                accept.style.display = warning.style.display = DisplayStyle.None;
                feedback.text = reason;
                feedback.AddToClassList("yl-error");
                create.SetEnabled(_analysis.ReadOnlyReason == null);
                ready = false;
                EnableApply();
            }

            void EnableApply()
            {
                apply.SetEnabled(ready && (transaction.RemoteWarning == null || accept.value));
                RefreshRiskLink();
            }

            void RefreshRiskLink()
            {
                // 检查地址会重置确认。批量列表滚到末尾时，提供回到上方风险提示的入口。
                bool outside = ready && transaction.RemoteWarning != null && !accept.value &&
                    scroll.verticalScroller.value > warning.ChangeCoordinatesTo(scroll.contentContainer, Vector2.zero).y + 1;
                reviewRisk.style.display = outside ? DisplayStyle.Flex : DisplayStyle.None;
            }

            void CreateGroup()
            {
                if (pending != null)
                {
                    Review();
                }
                var previous = scroll.scrollOffset;
                var form = ResourceGroupLifecycleView.Create(_settings, null, ResourceGroupLifecycleEdits.Operation.Create,
                    Created, () => Return(null), transaction.BeforeCreate);
                ShowStep(form, () => Return(null));

                void Created(Group group)
                {
                    // 官方通知可能同步关闭或重建窗口，旧回调不能再锁定下一次打开的工作台。
                    if (_extraction != transaction || Root.panel == null)
                    {
                        return;
                    }
                    try
                    {
                        transaction.AfterCreate(group);
                        choices.Add(group);
                        captions.Clear();
                        var identities = choices.Select(ResourceAddressablesAuthoring.ReadGroupIdentity);
                        captions.AddRange(ResourceWorkbenchMenu.GroupChoices(identities, Placeholder));
                        destination.SetValueWithoutNotify(captions[captions.Count - 1]);
                        Return(null);
                    }
                    catch (Exception error) when (IsEditError(error))
                    {
                        Return("已创建分组。" + error.Message);
                    }
                }

                void Return(string problem)
                {
                    ShowStep(dialog, EndExtraction);
                    if (problem == null)
                    {
                        Review();
                    }
                    else
                    {
                        Block(problem);
                    }
                    dialog.schedule.Execute(() =>
                    {
                        scroll.scrollOffset = previous;
                        (create.enabledInHierarchy ? create : cancel).Focus();
                    });
                }
            }

            void Apply()
            {
                if (!ready || !apply.enabledInHierarchy)
                {
                    return;
                }
                ready = false;
                apply.SetEnabled(false);
                try
                {
                    transaction.Apply(accept.value);
                }
                catch (Exception error) when (IsEditError(error))
                {
                    Block(error.Message);
                    return;
                }
                if (_extraction == transaction && Root.panel != null)
                {
                    HasExtracted = true;
                    _returnButton.text = "‹ 返回并检查配置";
                    _checked.Clear();
                    EndExtraction();
                }
            }
        }

        private static ListView BuildExtractionList(IReadOnlyList<ResourceBuildAnalysis.Duplicate> items,
            IReadOnlyDictionary<string, string> addresses)
        {
            var list = Styled(new ListView
            {
                name = "workbench-extraction-items",
                fixedItemHeight = 42,
                selectionType = SelectionType.Single,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                makeItem = () =>
                {
                    var element = Styled(new VisualElement(), "yl-change-preview");
                    element.Add(Styled(LiteralLabel(""), "yl-form-label"));
                    element.Add(Styled(LiteralLabel(""), "yl-form-label", "yl-muted"));
                    return element;
                },
                bindItem = (element, i) =>
                {
                    var item = items[i];
                    ((Label)element[0]).text = item.Path;
                    ((Label)element[1]).text = item.Path == addresses[item.Guid]
                        ? "使用资产路径" : "→ " + addresses[item.Guid];
                    element.tooltip = item.Path + "\n→ " + addresses[item.Guid];
                },
                itemsSource = items.ToArray()
            }, "yl-readonly-preview", "yl-form-next");
            list.AddToClassList("yl-modal-selection-list");
            ResourceWorkbenchInteraction.BindCollection(list);
            list.style.height = Math.Min(172, 42 * items.Count + 4);
            list.style.flexShrink = 0;
            list.SetSelectionWithoutNotify(new[] { 0 });
            return list;
        }

        private void ShowStep(VisualElement dialog, Action cancel)
        {
            _modal?.RemoveFromHierarchy();
            foreach (var child in Root.Children())
            {
                child.SetEnabled(false);
            }
            _modalChanged?.Invoke(true);
            _modal = CreateModal(dialog, cancel);
            Root.Add(_modal);
        }

        private void EndExtraction()
        {
            if (_modal == null)
            {
                return;
            }
            _modal.RemoveFromHierarchy();
            _modal = null;
            _extraction = null;
            foreach (var child in Root.Children())
            {
                child.SetEnabled(true);
            }
            _modalChanged?.Invoke(false);
            CheckReport();
            if (ResourceWorkbenchFocus.CanReturnFocus(_extract))
            {
                _extract.Focus();
            }
            else if (_duplicates.Count > 0 && ResourceWorkbenchFocus.CanReturnFocus(_duplicateTable))
            {
                _duplicateTable.Focus();
            }
            else
            {
                _search.Focus();
            }
        }

        internal void CheckReport()
        {
            if (_analysis == null || _modal != null || !_analysis.IsLinked)
            {
                return;
            }
            _analysis.CheckContext(_settings);
            if (_analysis.ReadOnlyReason != null && _notice.text != _analysis.ReadOnlyReason)
            {
                ShowNotice(_analysis.ReadOnlyReason);
                RefreshEligibility();
            }
        }

        private void ShowNotice(string text)
        {
            _notice.text = text;
            _notice.style.display = DisplayStyle.Flex;
        }

        private void RefreshEligibility()
        {
            if (_duplicateMode)
            {
                _duplicateTable.RefreshItems();
                RefreshChecked();
                // 只更新当前可见的资格说明。重选行会丢失来源包的导航、焦点和滚动位置。
                var hint = _detailBody.Q<Label>("workbench-analysis-eligibility");
                if (hint != null && _selectedDuplicate != null)
                {
                    ShowEligibility(hint, _selectedDuplicate);
                }
            }
        }
    }
}

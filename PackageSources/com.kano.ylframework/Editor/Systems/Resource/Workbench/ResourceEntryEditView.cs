using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using AddressRule = YLFramework.Editor.Resource.ResourceEntryCollector.AddressRule;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceEntryEditView
    {
        internal enum Operation
        {
            Add, Move, Address, SimplifyAddress, Labels, Remove, NewLabel
        }
        private enum AddressMode
        {
            PerEntry, Prefix, Replace, Filename
        }

        private const int PreviewDelayMs = 175;
        private const int MaxVisibleErrors = 8;
        private const int InputFocusRetryMs = 16;
        private const double InputFocusTimeoutSeconds = 1;
        private const EventModifiers ReturnModifiers =
            EventModifiers.Alt | EventModifiers.Control | EventModifiers.Command | EventModifiers.Shift;
        private readonly AddressableAssetSettings _settings;
        private readonly Operation _operation;
        private readonly string[] _guids;
        private readonly Action<IReadOnlyList<string>, AddressableAssetGroup> _applied;
        private readonly VisualElement _messages;
        private readonly Label _checkingPreview;
        private readonly Label _selectionCount;
        private readonly Button _problem;
        private Label _firstProblem;
        private readonly Label _rowDetail;
        private ResourceEntryEdits.Preview _visiblePreview;
        private readonly ScrollView _bodyScroll;
        private readonly ListView _previewList;
        private readonly VisualElement _previewTabs;
        private readonly Button _changesTab;
        private readonly Button _packingTab;
        private List<string> _changeRows;
        private List<string> _packingRows;
        private bool _showPacking;
        private bool _needsPackingPreview;
        private readonly Button _applyButton;
        private readonly List<Object> _sources = new();
        private readonly List<RegistrationSource> _sourceRows = new();
        private readonly List<string> _skipped = new();
        private readonly Dictionary<string, string> _addresses = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _labelChanges = new(StringComparer.Ordinal);
        private readonly HashSet<string> _discardedLabelChanges = new(StringComparer.Ordinal);
        private ResourceEntryEdits.Draft _draft;
        private AddressableAssetGroup _targetGroup;
        private Label _targetSummary;
        private ListView _sourceList;
        private ObjectField _sourcePicker;
        private Label _sourcePrompt;
        private ListView _addressList;
        private ListView _labelList;
        private TextField _newLabel;
        private ResourceWorkbenchMenu.SelectField<string> _addressMode;
        private TextField _pattern;
        private TextField _replacement;
        private TextField _focusedTextField;
        private VisualElement _focusedListInput;
        private Toggle _keepExtension;
        private IVisualElementScheduledItem _pendingPreview;
        private string _previewFailure;
        private IVisualElementScheduledItem _pendingInputFocus;
        private string _pendingInputKey;
        private (ResourceEntryEdits.Edit Edit, ResourceEntryEdits.Preview Result) _previewed;
        private readonly HashSet<KeyCode> _heldReturnKeys = new();
        private VisualElement _returnKeyScope;
        private HashSet<VisualElement> _otherReviewPanels;
        private bool _hasApplied;

        internal static VisualElement Create(AddressableAssetSettings settings, Operation operation, IEnumerable<string> guids,
            ResourceWorkbenchQuery.Group[] groups, string[] labels, AddressableAssetGroup target,
            IEnumerable<Object> sources, Action<IReadOnlyList<string>, AddressableAssetGroup> applied, Action cancel,
            IReadOnlyList<string> skipped = null) =>
            new ResourceEntryEditView(settings, operation, guids, groups, labels, target, sources, applied, cancel, skipped)
                .Root;

        private VisualElement Root
        {
            get;
        }

        private ResourceEntryEditView(AddressableAssetSettings settings, Operation operation, IEnumerable<string> guids,
            ResourceWorkbenchQuery.Group[] groups, string[] labels, AddressableAssetGroup target,
            IEnumerable<Object> sources, Action<IReadOnlyList<string>, AddressableAssetGroup> applied, Action cancel,
            IReadOnlyList<string> skipped)
        {
            _settings = settings;
            _operation = operation;
            _guids = guids?.Distinct(StringComparer.Ordinal).ToArray() ?? Array.Empty<string>();
            _applied = applied;
            if (sources != null)
            {
                foreach (var source in sources)
                {
                    AddSource(source);
                }
            }
            if (skipped != null)
            {
                _skipped.AddRange(skipped);
            }

            Root = Styled(new VisualElement { name = "workbench-edit-preview", focusable = true, userData = this },
                "yl-card", "yl-entry-edit-dialog");
            Root.Add(Styled(new Label(Title(operation)), "yl-card-title", "yl-entry-edit-title"));

            _bodyScroll = Styled(new ScrollView { name = "workbench-edit-scroll" }, "yl-entry-edit-scroll");
            Root.Add(_bodyScroll);
            var body = Styled(new VisualElement(), "yl-entry-edit-content");
            _bodyScroll.Add(body);
            switch (operation)
            {
                case Operation.Add:
                    BuildSourceSelector(body);
                    BuildCollectionFields(body);
                    BuildSettingsIdentity(body);
                    BuildTargetSelector(body, groups, target);
                    BuildAddAddressSelector(body);
                    BuildCollectionOptions(body, labels);
                    break;
                case Operation.Move:
                    BuildTargetSelector(body, groups, target);
                    break;
                case Operation.Address:
                    BuildAddressForm(body);
                    break;
                case Operation.SimplifyAddress:
                    _keepExtension = CreateKeepExtensionToggle();
                    body.Add(_keepExtension);
                    break;
                case Operation.Labels:
                    BuildLabelForm(body, labels);
                    break;
                case Operation.Remove:
                    body.Add(Wrapped("移除所选条目的 Addressables 登记，保留项目中的原始资源。"));
                    break;
                case Operation.NewLabel:
                    _newLabel = Watch(new TextField("标签名称"));
                    body.Add(_newLabel);
                    break;
            }

            _messages = new VisualElement { name = "workbench-edit-messages" };
            body.Add(_messages);
            _checkingPreview = Styled(Wrapped("正在核对…"), "yl-muted");
            _checkingPreview.name = "workbench-edit-checking";
            _checkingPreview.style.display = DisplayStyle.None;
            if (operation is Operation.Add or Operation.Move)
            {
                _previewTabs = Styled(new VisualElement(), "yl-segments", "yl-form-next");
                _previewTabs.style.display = DisplayStyle.None;
                _changesTab = Button("条目变化", "yl-segment", () => ShowRows(packing: false));
                _changesTab.name = "workbench-preview-entries";
                _packingTab = Button("预计分包", "yl-segment", () => ShowRows(packing: true));
                _packingTab.name = "workbench-preview-packing";
                _previewTabs.Add(_changesTab);
                _previewTabs.Add(_packingTab);
                body.Add(_previewTabs);
            }
            _previewList = Styled(new ListView
            {
                name = "workbench-edit-changes",
                fixedItemHeight = operation == Operation.Add ? 36 : 44,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.Single,
                makeItem = () => new PreviewRow(_previewList.fixedItemHeight),
                bindItem = BindPreviewRow,
                unbindItem = (element, _) => ((PreviewRow)element).Bind("")
            }, "yl-modal-selection-list");
            ResourceWorkbenchInteraction.BindCollection(_previewList);
            _previewList.style.minHeight = 0;
            _previewList.style.flexShrink = 0;
            _previewList.style.display = DisplayStyle.None;
            body.Add(_previewList);
            _rowDetail = Styled(Wrapped(""), "yl-preview-detail");
            _rowDetail.name = "workbench-preview-detail";
            _rowDetail.style.display = DisplayStyle.None;
            _rowDetail.selection.isSelectable = true;
            _rowDetail.focusable = true;
            _rowDetail.tabIndex = 0;
            body.Add(_rowDetail);
            _previewList.selectionChanged += _ => ShowRowDetail();

            var footer = Styled(Toolbar(), "yl-entry-edit-actions");
            footer.name = "workbench-edit-actions";
            var cancelButton = Button("取消", "yl-secondary", cancel);
            cancelButton.name = "workbench-cancel-edit";
            string count = _guids.Length > 0 ? $"{_guids.Length} 个资源条目" : "";
            if (operation == Operation.Remove)
            {
                count = $"取消 {_guids.Length} 项登记 · 保留源文件";
                cancelButton.AddToClassList("yl-modal-initial-focus");
            }
            _selectionCount = Styled(LiteralLabel(count), "yl-muted", "yl-edit-selection-count");
            footer.Add(_selectionCount);
            footer.Add(_checkingPreview);
            _problem = Button("", "yl-secondary", FocusFirstProblem);
            _problem.name = "workbench-edit-problem";
            _problem.style.display = DisplayStyle.None;
            footer.Add(Styled(_problem, "yl-tool-action"));
            footer.Add(cancelButton);
            _applyButton = Button(operation == Operation.Remove ? "确认移除" : "应用修改",
                operation == Operation.Remove ? "yl-danger" : "yl-primary", Apply);
            _applyButton.name = "workbench-apply-edit";
            _applyButton.SetEnabled(false);
            footer.Add(_applyButton);
            Root.Add(footer);

            Root.RegisterCallback<AttachToPanelEvent>(_ => InvalidatePreview());
            Root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                CancelScheduledPreview();
                CancelPendingInputFocus();
                _previewed = default;
                _focusedTextField = null;
                _focusedListInput = null;
                ReleaseReturn();
                _customOwner = default;
            });
            Root.RegisterCallback<PointerDownEvent>(_ => CancelPendingInputFocus(), TrickleDown.TrickleDown);
            Root.RegisterCallback<KeyDownEvent>(HandleKeyDown, TrickleDown.TrickleDown);
            Root.RegisterCallback<NavigationSubmitEvent>(HandleNavigationSubmit, TrickleDown.TrickleDown);
            Root.RegisterCallback<FocusOutEvent>(evt =>
            {
                if (evt.relatedTarget is not VisualElement target || (target != Root && !Root.Contains(target)))
                {
                    if (_returnKeyScope == Root)
                    {
                        ReleaseReturn();
                    }
                    CancelPendingInputFocus();
                }
            });
        }

        private static string Title(Operation operation) => operation switch
        {
            Operation.Add => "添加资源条目",
            Operation.Move => "移动到分组",
            Operation.Address => "编辑资源地址",
            Operation.SimplifyAddress => "简化资源地址",
            Operation.Labels => "编辑条目标签",
            Operation.Remove => "从分组移除",
            Operation.NewLabel => "新建标签",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        private void BuildSettingsIdentity(VisualElement body)
        {
            var path = AssetDatabase.GetAssetPath(_settings);
            var configuration = new Foldout
            {
                name = "workbench-add-settings",
                text = "资源设置 · " + _settings.name,
                value = !ResourcePlayModeScripts.IsProjectDefault(_settings),
                tooltip = path
            };
            DisableRichText(configuration);
            var identity = Styled(Wrapped(path), "yl-muted");
            identity.name = "workbench-add-settings-path";
            configuration.Add(identity);
            body.Add(configuration);
        }

        private void BuildSourceSelector(VisualElement root)
        {
            var projectSelection = Button("使用 Project 选区", "yl-secondary", () => AddSources(Selection.objects));
            projectSelection.name = "workbench-use-project-selection";
            var heading = Styled(new VisualElement(), "yl-form-row", "yl-form-heading");
            _sourcePicker = new ObjectField("资源来源")
            {
                name = "workbench-add-asset-picker",
                objectType = typeof(Object),
                allowSceneObjects = false
            };
            // 对象框只用作追加入口。选中对象后仍清空原生值，已选内容以列表为准。
            _sourcePrompt = Styled(LiteralLabel(""), "yl-form-label");
            _sourcePrompt.name = "workbench-source-prompt";
            _sourcePrompt.pickingMode = PickingMode.Ignore;
            _sourcePicker.Q(className: "unity-base-field__input").Add(_sourcePrompt);
            _sourcePicker.RegisterValueChangedCallback(change =>
            {
                if (change.newValue)
                {
                    AddSources(new[] { change.newValue });
                    _sourcePicker.SetValueWithoutNotify(null);
                }
            });
            heading.Add(Styled(_sourcePicker, "yl-form-field"));
            heading.Add(projectSelection);
            root.Add(heading);

            var drop = Styled(Wrapped("拖入资产或文件夹"), "yl-muted");
            drop.tooltip = "从 Project 拖入主资产或文件夹，可一次添加多个来源。";
            drop.name = "workbench-add-drop";
            BindSourceDrop(drop, () => ReadDroppedSources(DragAndDrop.objectReferences, DragAndDrop.paths).Length > 0,
                () =>
                {
                    var assets = ReadDroppedSources(DragAndDrop.objectReferences, DragAndDrop.paths, _skipped);
                    AddSources(assets);
                });
            root.Add(drop);

            _sourceList = new ListView
            {
                name = "workbench-add-sources",
                fixedItemHeight = 30,
                itemsSource = _sourceRows,
                selectionType = SelectionType.None,
                makeItem = MakeSourceRow,
                bindItem = (element, index) => ((SourceRow)element).Bind(_sourceRows[index]),
                unbindItem = (element, _) => ((SourceRow)element).Bind(null)
            };
            _sourceList.style.flexShrink = 0;
            _sourceList.style.display = DisplayStyle.None;
            root.Add(_sourceList);
            RefreshSourceList();
        }

        internal static Object[] ReadDroppedSources(IReadOnlyList<Object> objects, IReadOnlyList<string> paths,
            List<string> skipped = null)
        {
            var sources = new List<Object>();
            // Unity 拖动子资产时也会附带主资产路径。优先检查所拖对象，避免未确认就把登记范围扩大到主资产。
            if (objects?.Count > 0)
            {
                foreach (var asset in objects)
                {
                    AddDroppedSource(asset);
                }
            }
            else if (paths != null)
            {
                foreach (var path in paths)
                {
                    var asset = !string.IsNullOrEmpty(path) && path.StartsWith("Assets/", StringComparison.Ordinal)
                        ? AssetDatabase.LoadMainAssetAtPath(path) : null;
                    if (asset)
                    {
                        AddDroppedSource(asset);
                    }
                    else
                    {
                        skipped?.Add(string.IsNullOrEmpty(path) ? "跳过无效的资源路径。"
                            : $"跳过“{path}”。请选择 Assets 中可登记的主资产或文件夹。");
                    }
                }
            }
            return sources.ToArray();

            void AddDroppedSource(Object asset)
            {
                if (ResourceEntryEdits.TryGetRegistrationSource(asset, out _, out var rejection, out var mainAsset) ||
                    mainAsset)
                {
                    sources.Add(asset);
                }
                else
                {
                    skipped?.Add(rejection);
                }
            }
        }

        private SourceRow MakeSourceRow() => new(ChooseMainAsset, RemoveSource);
        private void AddSources(IEnumerable<Object> assets)
        {
            int previousCount = _sources.Count;
            foreach (var asset in assets)
            {
                AddSource(asset);
            }
            if (_sources.Count == previousCount)
            {
                InvalidatePreview();
                return;
            }
            SourcesChanged();
        }

        private void AddSource(Object asset)
        {
            if (asset && !_sources.Contains(asset))
            {
                _sources.Add(asset);
            }
        }

        private void ChooseMainAsset(RegistrationSource source)
        {
            _sources.Remove(source.Asset);
            AddSource(source.MainAsset);
            SourcesChanged();
        }

        private void RemoveSource(RegistrationSource source)
        {
            _sources.Remove(source.Asset);
            SourcesChanged();
        }

        private void SourcesChanged()
        {
            if (_customOwner.Guid == null)
            {
                _customAddress.SetValueWithoutNotify("");
            }
            RefreshSourceList();
            CollectionChanged();
        }

        private void BuildTargetSelector(VisualElement root, ResourceWorkbenchQuery.Group[] groups, AddressableAssetGroup target)
        {
            var names = ResourceWorkbenchMenu.GroupChoices(groups.Select(group => (group.Guid, group.Name)), "请选择目标分组");

            var index = Array.FindIndex(groups, item => item.Asset == target);
            _targetGroup = index >= 0 ? groups[index].Asset : null;
            var selector = new ResourceWorkbenchMenu.SelectField<string>("目标分组", names, names[index + 1],
                name => name, searchGroups: true)
            {
                name = "workbench-edit-target-group"
            };
            selector.RegisterValueChangedCallback(_ =>
            {
                _targetGroup = selector.Index > 0 ? groups[selector.Index - 1].Asset : null;
                InvalidatePreview();
                UpdateTargetSummary();
            });
            root.Add(Styled(selector, "yl-form-field"));
            _targetSummary = Styled(Wrapped(""), "yl-muted", "yl-form-hint");
            _targetSummary.name = "workbench-target-policy";
            root.Add(_targetSummary);
            UpdateTargetSummary();
        }

        internal void RefreshTargetSummary()
        {
            UpdateTargetSummary();
            if (_needsPackingPreview || _previewed.Result?.Packing is not { } packing || packing.PoliciesAreCurrent())
            {
                return;
            }

            // 外部修改策略后不能把旧包数和当前组策略同时展示。保留表单，下一次操作只刷新预览。
            _needsPackingPreview = true;
            ClearPreviewRows();
            _messages.Clear();
            _messages.Add(Styled(Wrapped("分组策略已变化，请重新预览后再确认。"), "yl-muted"));
            _applyButton.text = "重新预览";
        }

        private void UpdateTargetSummary()
        {
            if (_targetSummary == null)
            {
                return;
            }
            bool hasLabels = _previewed.Result?.Rows.Any(row => row.Changed && row.NewLabels.Count > 0) == true;
            _targetSummary.text = ResourceGroupPolicyEdits.DescribeTarget(_targetGroup, hasLabels);
            _targetSummary.style.display = _targetSummary.text.Length > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void BuildAddAddressSelector(VisualElement root)
        {
            _addAddressRule = new ResourceWorkbenchMenu.SelectField<AddressRule>("新条目地址",
                _addAddressModes, AddressRule.FullPath, rule => rule switch
                {
                    AddressRule.FullPath => "完整资产路径",
                    AddressRule.Filename => "文件名",
                    AddressRule.Relative => "相对目录路径",
                    AddressRule.Custom => "自定义",
                    _ => throw new ArgumentOutOfRangeException(nameof(rule))
                })
            {
                name = "workbench-add-address-mode"
            };
            _customAddress = Watch(new TextField("资源地址") { name = "workbench-add-custom-address" });
            _customAddress.AddToClassList("yl-form-next");
            _keepExtension = CreateKeepExtensionToggle();
            _addAddressRule.AddToClassList("yl-form-next");
            _keepExtension.style.display = DisplayStyle.None;
            _addAddressRule.RegisterValueChangedCallback(change =>
            {
                // 显式选择新规则优先；为了切换批量而自动回退的规则不会触发这个回调。
                if (change.newValue == AddressRule.Custom && _sourceRows.Count == 1)
                {
                    var source = _sourceRows[0];
                    _customOwner = (source.Asset, source.Guid);
                }
                else
                {
                    _customOwner = default;
                    if (UsesBatchPrefix)
                    {
                        _customAddress.SetValueWithoutNotify("");
                    }
                }
                UpdateAddressVisibility();
                InvalidatePreview();
            });
            root.Add(Styled(_addAddressRule, "yl-form-field"));
            root.Add(_customAddress);
            root.Add(_keepExtension);
        }

        private void BuildAddressForm(VisualElement root)
        {
            _addressList = Styled(new ListView
            {
                name = "workbench-edit-address-list",
                fixedItemHeight = 30,
                selectionType = SelectionType.None,
                makeItem = MakeAddressField,
                bindItem = (element, index) => BindAddressField((TextField)element, _draft.Selection[index]),
                unbindItem = (element, _) =>
                {
                    var field = (TextField)element;
                    ForgetListInput(field);
                    field.userData = null;
                    field.label = "";
                    field.tooltip = "";
                    field.SetValueWithoutNotify("");
                }
            }, "yl-entry-input-list");
            _addressList.AddToClassList("yl-form-next");
            _addressList.style.height = Mathf.Min(_guids.Length * 30 + 4, 154);
            _addressList.style.flexShrink = 0;

            _addressMode = new ResourceWorkbenchMenu.SelectField<string>("修改方式",
                new List<string> { "逐项编辑", "添加前缀", "替换文字", "简化为文件名" },
                "逐项编辑", name => name)
            {
                name = "workbench-edit-address-mode"
            };
            _pattern = Watch(new TextField("地址前缀"));
            _replacement = Watch(new TextField("替换为"));
            _pattern.AddToClassList("yl-form-next");
            _replacement.AddToClassList("yl-form-next");
            _keepExtension = CreateKeepExtensionToggle();
            _addressMode.RegisterValueChangedCallback(_ =>
            {
                RefreshAddressForm();
                InvalidatePreview();
            });
            RefreshAddressForm();
            root.Add(Styled(_addressMode, "yl-form-field"));
            root.Add(_pattern);
            root.Add(_replacement);
            root.Add(_keepExtension);
            root.Add(_addressList);
        }

        private Toggle CreateKeepExtensionToggle()
        {
            var toggle = new Toggle
            {
                name = "workbench-keep-extension",
                text = "保留扩展名",
                tooltip = "使用实际资产的文件名。取消勾选时去掉文件的最后一个扩展名，文件夹名称不受影响。"
            };
            toggle.EnableInClassList("yl-form-option", _operation != Operation.SimplifyAddress);
            toggle.RegisterValueChangedCallback(_ => InvalidatePreview());
            return toggle;
        }

        private void RefreshAddressForm()
        {
            var mode = (AddressMode)_addressMode.Index;
            _addressList.style.display = mode == AddressMode.PerEntry ? DisplayStyle.Flex : DisplayStyle.None;
            _pattern.style.display = mode == AddressMode.Prefix || mode == AddressMode.Replace
                ? DisplayStyle.Flex : DisplayStyle.None;
            _pattern.label = mode == AddressMode.Prefix ? "地址前缀" : "查找文字";
            _replacement.style.display = mode == AddressMode.Replace ? DisplayStyle.Flex : DisplayStyle.None;
            _keepExtension.style.display = mode == AddressMode.Filename ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private TextField MakeAddressField()
        {
            var field = Styled(new TextField(), "yl-form-field", "yl-address-list-field");
            TrackTextInput(field);
            TrackListInput(field);
            // 外部改名会更新行标题。Unity 2022 会把子标签的事件目标改为输入框，需在来源处拦下。
            field.labelElement.RegisterValueChangedCallback(evt => evt.StopPropagation());
            field.RegisterValueChangedCallback(change =>
            {
                if (field.userData is string guid)
                {
                    _addresses[guid] = change.newValue;
                    InvalidatePreview();
                }
            });
            return field;
        }

        private void BindAddressField(TextField field, ResourceEntryEdits.EntryState row)
        {
            field.userData = row.Guid;
            field.label = _guids.Length == 1 ? "" : string.IsNullOrEmpty(row.Path) ? row.Guid : Path.GetFileName(row.Path);
            field.tooltip = row.Path;
            var address = _addresses.TryGetValue(row.Guid, out var edited) ? edited : row.Address ?? "";
            if (field.value != address)
            {
                field.SetValueWithoutNotify(address);
            }
        }

        private void BuildLabelForm(VisualElement root, string[] labels)
        {
            _labelList = Styled(new ListView
            {
                name = "workbench-edit-label-list",
                fixedItemHeight = 26,
                itemsSource = labels,
                selectionType = SelectionType.None,
                makeItem = MakeLabelToggle,
                bindItem = (element, index) =>
                {
                    var toggle = (Toggle)element;
                    var label = (string)_labelList.itemsSource[index];
                    toggle.userData = label;
                    toggle.text = label;
                    DisableRichText(toggle);
                    var selection = _operation == Operation.Add ? null : _draft?.Selection;
                    var count = selection?.Count(entry => entry.Labels.Contains(label, StringComparer.Ordinal)) ?? 0;
                    var isChecked = _labelChanges.TryGetValue(label, out var value)
                        ? value : count != 0 && count == selection.Count;
                    toggle.showMixedValue = !_labelChanges.ContainsKey(label) && count != 0 && count < selection.Count;
                    toggle.tooltip = toggle.showMixedValue ? $"{label}\n已选条目中有 {count}/{selection.Count} 项使用此标签。" : null;
                    toggle.SetValueWithoutNotify(isChecked);
                },
                unbindItem = (element, _) =>
                {
                    var toggle = (Toggle)element;
                    ForgetListInput(toggle);
                    toggle.userData = null;
                    toggle.text = "";
                    toggle.showMixedValue = false;
                    toggle.tooltip = null;
                    toggle.SetValueWithoutNotify(false);
                }
            }, "yl-entry-input-list");
            _labelList.style.flexShrink = 0;
            root.Add(_labelList);
            SetLabelListSize(labels.Length);
            if (_operation == Operation.Add)
            {
                return;
            }
            _newLabel = Watch(new TextField("新建并添加"));
            _newLabel.AddToClassList("yl-form-next");
            root.Add(_newLabel);
        }

        private void SetLabelListSize(int count)
        {
            _labelList.style.height = Mathf.Min(count * 26 + 4, 134);
            var container = _operation == Operation.Add ? _labelList.parent : _labelList;
            container.style.display = count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private Toggle MakeLabelToggle()
        {
            var toggle = new Toggle { name = "workbench-edit-label" };
            TrackListInput(toggle);
            toggle.RegisterValueChangedCallback(change =>
            {
                if (toggle.userData is string label)
                {
                    toggle.showMixedValue = false;
                    toggle.tooltip = null;
                    toggle.SetValueWithoutNotify(change.newValue);
                    _labelChanges[label] = change.newValue;
                    _discardedLabelChanges.Remove(label);
                    InvalidatePreview();
                }
            });
            return toggle;
        }

        internal static bool TryNavigateInputList(VisualElement dialog, VisualElement focused, bool backwards)
        {
            if (dialog.userData is not ResourceEntryEditView view || focused == null)
            {
                return false;
            }

            var list = view._addressList ?? view._labelList;
            if (list?.itemsSource == null || list.itemsSource.Count == 0 ||
                (focused != list && !list.Contains(focused)))
            {
                return false;
            }

            var key = view._pendingInputKey;
            for (var element = focused; key == null && element != list; element = element.hierarchy.parent)
            {
                if (element is TextField or Toggle)
                {
                    key = element.userData as string;
                }
            }
            key ??= view._focusedListInput?.userData as string;
            var index = key == null ? -1 : list.itemsSource.IndexOf(key);
            var next = index < 0 ? (backwards ? list.itemsSource.Count - 1 : 0) : index + (backwards ? -1 : 1);
            if (next < 0 || next >= list.itemsSource.Count)
            {
                view.CancelPendingInputFocus();
                return false;
            }

            view.FocusListInput(list, next);
            return true;
        }

        internal static bool TryFocusInputListBoundary(VisualElement dialog, VisualElement target, bool backwards)
        {
            if (dialog.userData is not ResourceEntryEditView view || target is not ListView list ||
                (list != view._addressList && list != view._labelList) || list.itemsSource?.Count is not > 0)
            {
                return false;
            }

            view.FocusListInput(list, backwards ? list.itemsSource.Count - 1 : 0);
            return true;
        }

        private void FocusListInput(ListView list, int index)
        {
            CancelPendingInputFocus();
            var key = (string)list.itemsSource[index];
            var scroll = list.Q<ScrollView>();
            if (TryFocusBoundInput(list, scroll, index, key))
            {
                return;
            }

            // 滚动时列表会回收输入控件。先把焦点交给列表内容区，目标行绑定后再交还。
            scroll.contentContainer.Focus();
            _pendingInputKey = key;
            list.ScrollToItem(index);
            var deadline = EditorApplication.timeSinceStartup + InputFocusTimeoutSeconds;
            _pendingInputFocus = list.schedule.Execute(() =>
            {
                var focused = Root.focusController?.focusedElement as VisualElement;
                var next = list.itemsSource?.IndexOf(key) ?? -1;
                if (next < 0 || !list.enabledInHierarchy || list.style.display == DisplayStyle.None ||
                    (focused != list && !list.Contains(focused)))
                {
                    CancelPendingInputFocus();
                }
                else if (!TryFocusBoundInput(list, scroll, next, key))
                {
                    if (EditorApplication.timeSinceStartup >= deadline)
                    {
                        CancelPendingInputFocus();
                    }
                    else
                    {
                        list.ScrollToItem(next);
                    }
                }
            }).Every(InputFocusRetryMs);
        }

        private bool TryFocusBoundInput(ListView list, ScrollView scroll, int index, string key)
        {
            var row = list.GetRootElementForIndex(index);
            var input = row is TextField or Toggle ? row : row?.Q<TextField>() ?? (VisualElement)row?.Q<Toggle>();
            var viewport = scroll.contentViewport.worldBound;
            if (input?.userData is not string boundKey || boundKey != key || !input.enabledInHierarchy ||
                row.resolvedStyle.display == DisplayStyle.None || !(row.layout.height > 0) ||
                row.worldBound.yMin < viewport.yMin - 1 || row.worldBound.yMax > viewport.yMax + 1)
            {
                return false;
            }

            CancelPendingInputFocus();
            _bodyScroll.ScrollTo(input);
            input.Focus();
            return true;
        }

        private void CancelPendingInputFocus()
        {
            _pendingInputFocus?.Pause();
            _pendingInputFocus = null;
            _pendingInputKey = null;
        }

        private void TrackListInput(VisualElement input)
        {
            input.RegisterCallback<FocusInEvent>(_ =>
            {
                CancelPendingInputFocus();
                _focusedListInput = input;
            }, TrickleDown.TrickleDown);
            input.RegisterCallback<FocusOutEvent>(_ => ForgetListInput(input), TrickleDown.TrickleDown);
        }

        private void ForgetListInput(VisualElement input)
        {
            if (_focusedListInput == input)
            {
                _focusedListInput = null;
            }
            if (_focusedTextField == input)
            {
                _focusedTextField = null;
            }
        }

        private TextField Watch(TextField field)
        {
            field.AddToClassList("yl-form-field");
            TrackTextInput(field);
            field.RegisterValueChangedCallback(_ => InvalidatePreview());
            return field;
        }

        private void TrackTextInput(TextField field)
        {
            DisableRichText(field);
            // ListView 是复合控件，外层的 focusController 可能只返回列表本身。
            field.RegisterCallback<FocusInEvent>(_ => _focusedTextField = field, TrickleDown.TrickleDown);
            field.RegisterCallback<FocusOutEvent>(_ =>
            {
                if (_focusedTextField == field)
                {
                    _focusedTextField = null;
                }
            }, TrickleDown.TrickleDown);
        }

        private string[] RefreshSourceList()
        {
            _sources.RemoveAll(source => !source);
            _sourceRows.Clear();
            var candidates = new List<string>();
            foreach (var source in _sources)
            {
                if (ResourceEntryEdits.TryGetRegistrationSource(source, out var guid,
                    out var skipped, out var mainAsset))
                {
                    candidates.Add(guid);
                }
                _sourceRows.Add(new RegistrationSource(source, mainAsset, guid, skipped));
            }

            var names = ResourceWorkbenchQuery.QualifyAssetNames(_sourceRows.Select(row => row.AssetPath));
            foreach (var row in _sourceRows)
            {
                if (string.IsNullOrEmpty(row.AssetPath))
                {
                    continue;
                }
                bool duplicate = names.TryGetValue(row.AssetPath, out var qualified);
                if (row.MainAsset)
                {
                    // 同名子资产要看得出“选用主资产”对应的文件。
                    row.Location = duplicate ? qualified : Path.GetFileName(row.AssetPath);
                }
                else
                {
                    var path = duplicate ? qualified : row.AssetPath;
                    int file = path.LastIndexOf('/');
                    row.Location = file > 0 ? path.Substring(0, file) : "";
                }
            }
            _sourcePicker.label = _sourceRows.Count == 0 ? "资源来源" : $"已选 {_sourceRows.Count} 项";
            _sourcePrompt.text = _sourceRows.Count == 0 ? "选择资产…" : "继续添加…";
            _sourceList.style.height = Mathf.Min(_sourceRows.Count * 30 + 4, 154);
            _sourceList.style.display = _sourceRows.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _sourceList.RefreshItems();
            return candidates.ToArray();
        }

        private void CaptureDraft(string[] labels)
        {
            var guids = _guids;
            if (_operation == Operation.Add)
            {
                guids = CollectSources();
            }
            _draft = ResourceEntryEdits.Capture(_settings, guids);
            if (_operation == Operation.Add)
            {
                UpdateAddAddressModes();
            }
            if (_addressList != null)
            {
                if (_addressList.itemsSource == null)
                {
                    _addressList.itemsSource = _draft.Selection.Select(entry => entry.Guid).ToArray();
                }
                else
                {
                    // 同一选区重取基准地址时，保留已绑定的编辑器和当前光标。
                    _addressList.Query<TextField>().ForEach(field =>
                    {
                        var index = _addressList.itemsSource.IndexOf(field.userData);
                        if (index >= 0)
                        {
                            BindAddressField(field, _draft.Selection[index]);
                        }
                    });
                }
            }
            if (labels != null)
            {
                // 已从官方设置删除的标签不能再提交。记住被丢弃的选择，让用户在新预览中看到差异。
                foreach (var removed in _labelChanges.Keys.Except(labels, StringComparer.Ordinal).ToArray())
                {
                    _labelChanges.Remove(removed);
                    _discardedLabelChanges.Add(removed);
                }
                _labelList.itemsSource = labels;
                SetLabelListSize(labels.Length);
                _labelList.RefreshItems();
            }
        }

        private ResourceEntryEdits.Edit BuildEdit()
        {
            switch (_operation)
            {
                case Operation.Add:
                    if (_draft.Selection.Count == 0)
                    {
                        throw new InvalidOperationException("请选择可登记的主资产或文件夹。");
                    }
                    if (_collection != null)
                    {
                        return BuildCollectedEdit();
                    }
                    return new ResourceEntryEdits.Edit
                    {
                        TargetGroup = RequireTargetGroup(),
                        PreviewPacking = true,
                        Addresses = _addAddressRule.value == AddressRule.Custom
                            ? new Dictionary<string, string> { [_draft.Selection[0].Guid] = _customAddress.value ?? "" }
                            : null,
                        NewAddressPrefix = _sources.Count > 1
                            ? ResourceEntryCollector.NormalizePrefix(_addressPrefix.value) : null,
                        UseFilenameForNewEntries = _addAddressRule.value == AddressRule.Filename,
                        KeepExtension = _keepExtension.value
                    };
                case Operation.Move:
                    return new ResourceEntryEdits.Edit
                    {
                        TargetGroup = RequireTargetGroup(),
                        PreviewPacking = true,
                        RequiresExistingEntry = true
                    };
                case Operation.Address:
                case Operation.SimplifyAddress:
                    var mode = _operation == Operation.SimplifyAddress
                        ? AddressMode.Filename : (AddressMode)_addressMode.Index;
                    return new ResourceEntryEdits.Edit
                    {
                        Addresses = mode == AddressMode.Filename ? null : ReadAddresses(mode),
                        SimplifyAddresses = mode == AddressMode.Filename,
                        KeepExtension = _keepExtension?.value == true,
                        RequiresExistingEntry = true
                    };
                case Operation.Labels:
                    var newLabel = string.IsNullOrEmpty(_newLabel.value) ? null : _newLabel.value;
                    var adds = _labelChanges.Where(change => change.Value).Select(change => change.Key);
                    if (newLabel != null)
                    {
                        adds = adds.Append(newLabel).Distinct(StringComparer.Ordinal);
                    }
                    return new ResourceEntryEdits.Edit
                    {
                        AddLabels = adds.ToArray(),
                        RemoveLabels = _labelChanges.Where(change => !change.Value).Select(change => change.Key).ToArray(),
                        NewLabel = newLabel,
                        RequiresExistingEntry = true
                    };
                case Operation.Remove:
                    return new ResourceEntryEdits.Edit { Remove = true };
                case Operation.NewLabel:
                    return new ResourceEntryEdits.Edit { NewLabel = _newLabel.value ?? "" };
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        private AddressableAssetGroup RequireTargetGroup() => _targetGroup
            ? _targetGroup : throw new InvalidOperationException("请选择目标分组。");

        private IReadOnlyDictionary<string, string> ReadAddresses(AddressMode mode)
        {
            if (mode == AddressMode.PerEntry)
            {
                return new Dictionary<string, string>(_addresses, StringComparer.Ordinal);
            }

            var pattern = _pattern.value ?? "";
            if (pattern.Length == 0)
            {
                throw new InvalidOperationException(mode == AddressMode.Prefix ? "请输入地址前缀。" : "请输入要替换的文字。");
            }
            return _draft.Selection.ToDictionary(row => row.Guid, row => mode == AddressMode.Prefix
                ? pattern + row.Address : (row.Address ?? "").Replace(pattern, _replacement.value ?? ""), StringComparer.Ordinal);
        }

        private void ResetConfirmation()
        {
            if (_needsPackingPreview)
            {
                _needsPackingPreview = false;
                _applyButton.text = "应用修改";
            }
            _previewed = default;
            _applyButton.SetEnabled(false);
            CancelScheduledPreview();
        }

        private void InvalidatePreview(string failure = null)
        {
            ResetConfirmation();
            if (_hasApplied || Root.panel == null)
            {
                return;
            }
            _previewFailure = failure ?? _previewFailure;
            if (failure != null)
            {
                _messages.Add(Styled(Wrapped(failure), "yl-error"));
            }
            if (_operation == Operation.Add && _sources.Count == 0)
            {
                RefreshPreview();
                return;
            }

            _selectionCount.style.display = DisplayStyle.None;
            _problem.style.display = DisplayStyle.None;
            _checkingPreview.style.display = DisplayStyle.Flex;
            _checkingPreview.style.visibility = Visibility.Visible;
            _pendingPreview = Root.schedule.Execute(() => RefreshPreview()).StartingIn(PreviewDelayMs);
        }

        private void CancelScheduledPreview()
        {
            _pendingPreview?.Pause();
            _pendingPreview = null;
        }

        private bool RefreshPreview()
        {
            CancelScheduledPreview();
            var failure = _previewFailure;
            _previewFailure = null;
            _firstProblem = null;
            _problem.style.display = DisplayStyle.None;
            _messages.Clear();
            if (failure != null)
            {
                _messages.Add(Styled(Wrapped(failure), "yl-error"));
            }
            foreach (var skipped in _skipped.Distinct(StringComparer.Ordinal))
            {
                _messages.Add(Styled(Wrapped(skipped), "yl-muted"));
            }
            bool requiresReview = failure != null;
            try
            {
                if (!_settings)
                {
                    throw new InvalidOperationException("官方资源设置已失效，请重新选择设置。");
                }
                if (_operation == Operation.Add && _sources.Count == 0)
                {
                    UpdateCollectionFields();
                    ClearPreviewRows();
                    return false;
                }
                var labels = _labelList == null ? null : _settings.GetLabels().Where(label => label != null)
                    .OrderBy(label => label, StringComparer.Ordinal).ToArray();
                bool labelsChanged = labels != null && !labels.SequenceEqual(_labelList.itemsSource.Cast<string>(),
                    StringComparer.Ordinal);
                if (_draft == null || labelsChanged)
                {
                    CaptureDraft(labels);
                }
                if (TryShowEmptyCollection())
                {
                    return false;
                }
                var edit = BuildEdit();
                var preview = _draft.Preview(edit);
                if (preview.IsStale)
                {
                    requiresReview = true;
                    _messages.Add(Styled(Wrapped("所选条目已变化，请核对更新后的预览再确认。"), "yl-muted"));
                    CaptureDraft(labels);
                    if (TryShowEmptyCollection())
                    {
                        return false;
                    }
                    edit = BuildEdit();
                    preview = _draft.Preview(edit);
                }
                if (labelsChanged && _discardedLabelChanges.Count == 0)
                {
                    _messages.Add(Styled(Wrapped("官方标签已变化，请核对更新后的预览再确认。"), "yl-muted"));
                }
                // 刷新可重新启用确认按钮，但用户按下回车时尚未看到更新后的内容。需要复核时不能用同一次按键提交。
                RenderPreview(edit, preview);
                return !requiresReview && !labelsChanged && _discardedLabelChanges.Count == 0 &&
                    _applyButton.enabledInHierarchy;
            }
            catch (InvalidOperationException error)
            {
                ClearPreviewRows();
                _messages.Add(Styled(Wrapped(error.Message), "yl-error"));
                return false;
            }
            finally
            {
                UpdateTargetSummary();
                // 核对状态占用底栏左侧，更新时不移动预览或确认按钮。
                if (!_applyButton.enabledSelf && _firstProblem == null)
                {
                    var error = _messages.Q<Label>(className: "yl-error");
                    var empty = _collection?.Items.Length == 0 ? _messages.Q<Label>("workbench-collection-summary") : null;
                    if (error != null || empty != null)
                    {
                        SetFirstProblem(error ?? empty, error == null ? "无匹配 · 查看" : "需修正 · 查看");
                    }
                }
                _selectionCount.style.display = _firstProblem == null ? DisplayStyle.Flex : DisplayStyle.None;
                _checkingPreview.style.visibility = Visibility.Hidden;
                _checkingPreview.style.display = DisplayStyle.None;
            }
        }

        private void ClearPreviewRows()
        {
            _changeRows = null;
            _packingRows = null;
            _visiblePreview = null;
            _previewList.ClearSelection();
            _rowDetail.style.display = DisplayStyle.None;
            if (_previewTabs != null)
            {
                _previewTabs.style.display = DisplayStyle.None;
            }
            _previewList.itemsSource = null;
            _previewList.style.display = DisplayStyle.None;
        }

        private void ShowRows(bool packing)
        {
            _showPacking = packing && _packingRows != null;
            _changesTab?.EnableInClassList("yl-tab-active", !_showPacking);
            _packingTab?.EnableInClassList("yl-tab-active", _showPacking);
            var rows = _showPacking ? _packingRows : _changeRows;
            // 两页共享同一条目顺序。重算出了新清单时不沿用旧行号。
            var previous = _previewList.itemsSource;
            bool samePreview = previous != null && (previous == _changeRows || previous == _packingRows);
            var scroll = _previewList.Q<ScrollView>();
            var offset = scroll.scrollOffset;
            int selected = samePreview ? _previewList.selectedIndex : -1;
            _previewList.itemsSource = rows;
            _previewList.SetSelectionWithoutNotify(selected >= 0 ? new[] { selected } : Array.Empty<int>());
            if (samePreview)
            {
                scroll.scrollOffset = offset;
            }
            ShowRowDetail();
            _previewList.style.height = Mathf.Min(rows.Count * _previewList.fixedItemHeight + 4, 190);
            _previewList.style.display = rows.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void RenderPreview(ResourceEntryEdits.Edit edit, ResourceEntryEdits.Preview preview)
        {
            if (_discardedLabelChanges.Count > 0)
            {
                var labels = _discardedLabelChanges.OrderBy(label => label, StringComparer.Ordinal)
                    .Select(label => $"“{label}”");
                var names = string.Join("、", labels);
                _messages.Add(Styled(Wrapped($"标签{names}已从官方设置移除，对应草稿改动已取消。请核对更新后的预览再确认。"),
                    "yl-muted"));
            }
            // 错误区不参与列表虚拟化。只展示前几项，整批提交仍由全部校验结果决定。
            var errors = preview.Errors.Distinct().Take(MaxVisibleErrors + 1).ToArray();
            foreach (var error in errors.Take(MaxVisibleErrors))
            {
                var title = Styled(Wrapped(error), "yl-error");
                _messages.Add(title);
                bool hasConflict = preview.Conflicts.TryGetValue(error, out var conflict);
                if (hasConflict)
                {
                    title.text = conflict.Count == 2
                        ? $"资源目录键“{conflict.Key}”冲突" : $"资源目录键“{conflict.Key}”冲突 · {conflict.Count} 个发布条目";
                    title.tooltip = error;
                    AddConflictAsset("当前", conflict.First);
                    AddConflictAsset(conflict.Existing ? "已占用" : "同批", conflict.Second);
                }
                if (_firstProblem == null)
                {
                    var issue = hasConflict ? "目录键冲突" : "需修正";
                    SetFirstProblem(title, preview.Errors.Count > 1 ? $"{preview.Errors.Count} 项问题 · 查看首项" : issue + " · 查看");
                }
            }
            if (errors.Length > MaxVisibleErrors)
            {
                _messages.Add(Wrapped($"仅显示前 {MaxVisibleErrors} 项问题，请先修正后重新预览。"));
            }

            var rows = preview.Rows.Select(row => FormatRow(row, preview, edit.SimplifyAddresses)).ToList();
            var summaryHost = _messages;
            if (_collection != null)
            {
                summaryHost = Styled(new VisualElement(), "yl-preview-summary");
                summaryHost.Add(DescribeCollection(edit, preview, rows));
                _messages.Add(summaryHost);
            }
            _visiblePreview = preview;
            _changeRows = rows;
            _packingRows = null;
            if (_previewTabs != null)
            {
                _previewTabs.style.display = preview.Packing == null ? DisplayStyle.None : DisplayStyle.Flex;
                if (preview.Packing != null)
                {
                    _packingRows = preview.Packing.Lines.Concat(rows.Skip(preview.Rows.Count)).ToList();
                    var count = "";
                    if (_collection == null)
                    {
                        var action = preview.Rows.All(row => !row.OldGroup) ? "新增" : "变更";
                        count = $"{action} {preview.Rows.Count(row => row.Changed)} 项 · ";
                    }
                    var summary = Wrapped(count + preview.Packing.Summary);
                    summary.tooltip = "分包按当前组策略估算，实际结果以正式构建为准。";
                    summary.name = "workbench-packing-summary";
                    summaryHost.Add(summary);
                }
            }
            ShowRows(_showPacking);
            if (preview.NewLabel != null)
            {
                _messages.Add(Wrapped($"新建标签“{preview.NewLabel}”。"));
            }
            if (preview.Errors.Count > 0)
            {
                return;
            }
            if (!preview.HasChanges)
            {
                var reason = _operation == Operation.NewLabel ? "标签已存在。" : "没有需要应用的修改。";
                var message = Styled(Wrapped(reason), "yl-muted");
                _messages.Add(message);
                if (UsesBatchPrefix && _messages.Q<Label>(className: "yl-error") == null)
                {
                    message.name = "workbench-edit-unchanged";
                    SetFirstProblem(message, "无变化 · 查看");
                }
                return;
            }

            var changed = preview.Rows.Count(row => row.Changed);
            if (changed > 0 && _operation != Operation.Remove && _collection == null && preview.Packing == null)
            {
                _messages.Add(Wrapped($"将更新 {changed} 个条目。"));
            }
            _previewed = (edit, preview);
            _applyButton.SetEnabled(true);
        }

        private void SetFirstProblem(Label target, string text)
        {
            _firstProblem = target;
            target.focusable = true;
            target.tabIndex = -1;
            _problem.text = text;
            _problem.tooltip = target.text;
            _problem.EnableInClassList("yl-no-match", !target.ClassListContains("yl-error"));
            _problem.style.display = DisplayStyle.Flex;
        }

        private void FocusFirstProblem() => FocusReview(_firstProblem);

        private void FocusReview(VisualElement target)
        {
            if (target == null)
            {
                return;
            }
            target.Focus();
            // 回车会重建预览。排版结束再滚动，期间用户主动移焦则不打断。
            target.schedule.Execute(() =>
            {
                if (Root.focusController?.focusedElement != target)
                {
                    return;
                }
                var viewport = _bodyScroll.contentViewport.worldBound;
                var anchor = target;
                if (target == _applyButton)
                {
                    var list = _previewList.worldBound;
                    if (list.yMin >= viewport.yMin && list.yMax <= viewport.yMax)
                    {
                        return;
                    }
                    // 窄窗下应能直接核对条目。过长的跳过说明仍可向上滚动查看。
                    anchor = _messages.layout.height > viewport.height / 2 ? _previewTabs : _messages;
                }
                // 让标题下的冲突双方一并进入视口。ScrollTo 仅保证标题本身可见。
                var offset = _bodyScroll.scrollOffset;
                var top = anchor.worldBound.yMin - viewport.yMin;
                offset.y = Mathf.Clamp(offset.y + top - 6, 0, _bodyScroll.verticalScroller.highValue);
                _bodyScroll.scrollOffset = offset;
            });
        }

        private void AddConflictAsset(string role, ResourceEntryEdits.EntryState entry)
        {
            var row = Styled(new VisualElement(), "yl-form-row", "yl-conflict-owner");
            var group = ResourceAddressablesAuthoring.ReadGroupIdentity(entry.Group).Name;
            row.Add(Styled(LiteralLabel(role), "yl-muted", "yl-conflict-role"));
            row.Add(Styled(Wrapped(group + " · " + entry.DisplayPath), "yl-conflict-path"));
            if (!string.IsNullOrEmpty(entry.Path) && !string.IsNullOrEmpty(entry.Guid))
            {
                var ping = Button("定位", "yl-secondary", () =>
                {
                    var path = AssetDatabase.GUIDToAssetPath(entry.Guid);
                    var asset = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadMainAssetAtPath(path);
                    if (!asset)
                    {
                        _draft = null;
                        InvalidatePreview("资产已失效，请核对更新后的预览。");
                        return;
                    }
                    EditorGUIUtility.PingObject(asset);
                });
                ping.name = "workbench-conflict-asset";
                ping.tooltip = entry.Path;
                row.Add(Styled(ping, "yl-tool-action"));
            }
            _messages.Add(row);
        }

        private void ShowRowDetail()
        {
            var text = _previewList.selectedItem as string;
            _rowDetail.text = text ?? "";
            _rowDetail.style.display = text == null ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void BindPreviewRow(VisualElement element, int index)
        {
            var folder = _collection != null && _sourceRows.Count == 1 ? _sourceRows[0].AssetPath : null;
            var text = (string)_previewList.itemsSource[index];
            var row = index < _visiblePreview.Rows.Count ? _visiblePreview.Rows[index] : null;
            ((PreviewRow)element).Bind(text, folder, PreviewState(row));
        }

        private string PreviewState(ResourceEntryEdits.Row row)
        {
            if (row == null)
            {
                return "yl-preview-skipped";
            }
            if (_visiblePreview.IsInConflict(row.Guid))
            {
                return "yl-preview-conflict";
            }
            if (!row.Changed)
            {
                return "yl-preview-unchanged";
            }
            if (_showPacking)
            {
                return _visiblePreview.Packing.CreatesBundle(row.Guid) ? "yl-preview-added" : null;
            }
            if (!row.NewGroup)
            {
                return "yl-preview-removed";
            }
            return row.OldGroup ? "yl-preview-modified" : "yl-preview-added";
        }

        private void HandleKeyDown(KeyDownEvent evt)
        {
            if (!IsReturn(evt.keyCode) || (evt.modifiers & ReturnModifiers) != 0 ||
                ResourceWorkbenchFocus.IsComposingText())
            {
                return;
            }
            var focused = evt.target as VisualElement;
            if (focused == null || focused == Root)
            {
                focused = Root.focusController?.focusedElement as VisualElement ?? focused;
            }
            if (_focusedTextField != null && _focusedTextField.panel == Root.panel &&
                focused?.Contains(_focusedTextField) == true)
            {
                focused = _focusedTextField;
            }
            if (!CanApplyFrom(focused, out var isTextInput))
            {
                return;
            }

            ResourceWorkbenchFocus.ConsumeEditorInput(evt);
            _heldReturnKeys.Add(evt.keyCode);
            if (_returnKeyScope != null)
            {
                return;
            }

            bool reviewPrefix = UsesBatchPrefix && ResourceWorkbenchFocus.IsInside(_addressPrefix, focused);
            // 前缀核对会转移焦点，按键可能在弹窗外释放。只让这次手势跟随当前面板。
            _returnKeyScope = reviewPrefix ? Root.panel.visualTree : Root;
            WatchReturnKeys(_returnKeyScope);
            if (reviewPrefix)
            {
                // 遮罩在弹窗外。焦点先落到遮罩再切换窗口时，也要从当前面板跟踪松键。
                _returnKeyScope.RegisterCallback<FocusOutEvent>(OnReviewFocusOut, TrickleDown.TrickleDown);
                _returnKeyScope.RegisterCallback<FocusInEvent>(OnReviewFocusIn, TrickleDown.TrickleDown);
                _draft = null;
                ResetConfirmation();
                RefreshPreview();
                FocusReview(_applyButton.enabledInHierarchy ? _applyButton : _firstProblem);
                return;
            }

            if (isTextInput && _pendingPreview != null && (!RefreshPreview() || UsesBatchPrefix))
            {
                return;
            }
            if (!_applyButton.enabledInHierarchy)
            {
                return;
            }
            // 禁用确认按钮会转移焦点。保留弹窗内焦点，等待同一次按键释放。
            if (focused == _applyButton || _applyButton.Contains(focused))
            {
                Root.Focus();
            }
            Apply();
        }

        private bool CanApplyFrom(VisualElement focused, out bool isTextInput)
        {
            isTextInput = false;
            if (focused == Root)
            {
                return true;
            }

            var canApply = false;
            for (var element = focused; element != null; element = element.hierarchy.parent)
            {
                if (element == Root)
                {
                    return canApply;
                }
                if (element is TextField)
                {
                    isTextInput = true;
                    canApply = true;
                }
                else if (element == _applyButton)
                {
                    canApply = true;
                }
                else if (element is UnityEngine.UIElements.Button or ObjectField or BaseBoolField ||
                    element.ClassListContains("yl-select") || element.ClassListContains(BasePopupField<string, string>.ussClassName))
                {
                    return false;
                }
            }
            return false;
        }

        private void HandleNavigationSubmit(NavigationSubmitEvent evt)
        {
            if (evt.target is VisualElement target && (target == _applyButton || _applyButton.Contains(target)) &&
                (_returnKeyScope != null || (evt.modifiers & ReturnModifiers) != 0 || ResourceWorkbenchFocus.IsComposingText()))
            {
                evt.StopImmediatePropagation();
            }
        }

        private static bool IsReturn(KeyCode key) => key == KeyCode.Return || key == KeyCode.KeypadEnter;

        private void WatchReturnKeys(VisualElement scope)
        {
            if (scope != Root)
            {
                scope.RegisterCallback<KeyDownEvent>(OnReviewReturnPressed, TrickleDown.TrickleDown);
            }
            scope.RegisterCallback<KeyUpEvent>(OnReturnReleased, TrickleDown.TrickleDown);
        }

        private void StopWatchingReturnKeys(VisualElement scope)
        {
            if (scope != Root)
            {
                scope.UnregisterCallback<KeyDownEvent>(OnReviewReturnPressed, TrickleDown.TrickleDown);
            }
            scope.UnregisterCallback<KeyUpEvent>(OnReturnReleased, TrickleDown.TrickleDown);
        }

        private void OnReviewReturnPressed(KeyDownEvent evt)
        {
            // 另一枚回车可能带修饰键或发往遮罩。只记录按下状态，仍由原控件处理输入。
            if (IsReturn(evt.keyCode))
            {
                _heldReturnKeys.Add(evt.keyCode);
            }
        }

        private void OnReviewFocusIn(FocusInEvent evt) => StopWatchingOtherPanels();

        private void OnReviewFocusOut(FocusOutEvent evt)
        {
            if (evt.relatedTarget != null)
            {
                return;
            }
            // 失焦时 focusedWindow 仍是工作台，松键可能在下一次 Editor 更新前发给别的窗口。
            // 仅在带着回车离开时临时观察现有面板的回车事件。返焦、全部松开和关闭均解除。
            _otherReviewPanels ??= new HashSet<VisualElement>();
            foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                var panel = window.rootVisualElement.panel?.visualTree;
                if (panel != null && panel != _returnKeyScope && _otherReviewPanels.Add(panel))
                {
                    WatchReturnKeys(panel);
                }
            }
        }

        private void StopWatchingOtherPanels()
        {
            if (_otherReviewPanels == null)
            {
                return;
            }
            foreach (var panel in _otherReviewPanels)
            {
                StopWatchingReturnKeys(panel);
            }
            _otherReviewPanels = null;
        }

        private void OnReturnReleased(KeyUpEvent evt)
        {
            // 主键盘和小键盘可以同时按下，先抬起其中一个不能把另一个的重复事件当作确认。
            if (_heldReturnKeys.Remove(evt.keyCode) && _heldReturnKeys.Count == 0)
            {
                ReleaseReturn();
            }
        }

        private void ReleaseReturn()
        {
            StopWatchingOtherPanels();
            _heldReturnKeys.Clear();
            if (_returnKeyScope == null)
            {
                return;
            }
            StopWatchingReturnKeys(_returnKeyScope);
            if (_returnKeyScope != Root)
            {
                _returnKeyScope.UnregisterCallback<FocusOutEvent>(OnReviewFocusOut, TrickleDown.TrickleDown);
                _returnKeyScope.UnregisterCallback<FocusInEvent>(OnReviewFocusIn, TrickleDown.TrickleDown);
            }
            _returnKeyScope = null;
        }

        private void Apply()
        {
            if (_returnKeyScope != null && _returnKeyScope != Root)
            {
                return;
            }
            if (_needsPackingPreview)
            {
                _draft = null;
                InvalidatePreview();
                return;
            }
            var (edit, preview) = _previewed;
            if (preview == null || _hasApplied)
            {
                return;
            }
            if (_labelChanges.Count > 0 && _settings &&
                _labelChanges.Keys.Except(_settings.GetLabels(), StringComparer.Ordinal).Any())
            {
                InvalidatePreview();
                return;
            }

            _previewed = default;
            _applyButton.SetEnabled(false);
            try
            {
                CheckCollection();
                _draft.Apply(edit, preview);
            }
            catch (InvalidOperationException error)
            {
                _draft = null;
                InvalidatePreview(error.Message);
                return;
            }

            _hasApplied = true;
            _applied(preview.Rows.Where(row => row.Changed).Select(row => row.Guid).ToArray(), edit.TargetGroup);
        }

        private static string FormatRow(ResourceEntryEdits.Row row, ResourceEntryEdits.Preview preview, bool showAddress)
        {
            var path = string.IsNullOrEmpty(row.Path) ? row.Guid : row.Path;
            if (row.OldGroup && !row.NewGroup)
            {
                return $"{path}\n{preview.GroupName(row.OldGroup)} · {row.OldAddress ?? "无地址"}";
            }
            if (!row.Changed && !showAddress)
            {
                return $"{path}\n无变化";
            }
            var parts = new List<string>();
            if (!row.OldGroup && row.NewGroup)
            {
                parts.Add(row.NewAddress == path ? "新增 · 使用资产路径" : $"新增 → {row.NewAddress}");
            }
            else
            {
                if (row.OldGroup != row.NewGroup)
                {
                    parts.Add($"{preview.GroupName(row.OldGroup)} → {preview.GroupName(row.NewGroup)}");
                }
                if (showAddress || row.OldAddress != row.NewAddress)
                {
                    parts.Add($"{row.OldAddress ?? "无地址"} → {row.NewAddress ?? "无地址"}");
                }
            }
            var added = row.NewLabels.Except(row.OldLabels, StringComparer.Ordinal).ToArray();
            var removed = row.OldLabels.Except(row.NewLabels, StringComparer.Ordinal).ToArray();
            if (added.Length > 0)
            {
                parts.Add("添加 " + string.Join("、", added));
            }
            if (removed.Length > 0)
            {
                parts.Add("移除 " + string.Join("、", removed));
            }
            return path + "\n" + string.Join("   ·   ", parts);
        }

        private sealed class PreviewRow : VisualElement
        {
            private readonly Label _path = Styled(LiteralLabel(""), "yl-form-label", "yl-muted");
            private readonly Label _change = Styled(LiteralLabel(""), "yl-form-label");
            private string _state;

            internal PreviewRow(float height)
            {
                AddToClassList("yl-change-preview");
                style.height = height;
                ResourceWorkbenchInteraction.ShowClippedText(_path, _path, tooltipIncludesFullText: true);
                ResourceWorkbenchInteraction.ShowClippedText(_change, _change);
                Add(_path);
                Add(_change);
            }

            internal void Bind(string text, string folder = null, string state = null)
            {
                if (_state != null)
                {
                    RemoveFromClassList(_state);
                }
                _state = state;
                if (state != null)
                {
                    AddToClassList(state);
                }
                int split = text.IndexOf('\n');
                var path = split < 0 ? text : text.Substring(0, split);
                _path.text = folder != null && path.StartsWith(folder + "/", StringComparison.Ordinal)
                    ? path.Substring(folder.Length + 1) : path;
                var change = split < 0 ? "" : text.Substring(split + 1);
                _change.text = state switch
                {
                    "yl-preview-conflict" => "冲突 · " + change,
                    "yl-preview-modified" => "修改 · " + change,
                    "yl-preview-removed" => "移除登记 · " + change,
                    _ => change
                };
                _path.tooltip = path == _path.text ? null : path;
            }
        }

        private sealed class RegistrationSource
        {
            internal RegistrationSource(Object asset, Object mainAsset, string guid, string skipped)
            {
                Asset = asset;
                MainAsset = mainAsset;
                Guid = guid;
                if (guid != null || mainAsset)
                {
                    AssetPath = AssetDatabase.GetAssetPath(mainAsset ? mainAsset : asset);
                }
                Caption = skipped ?? Path.GetFileName(AssetPath);
            }

            internal string AssetPath
            {
                get;
            }

            internal string Guid
            {
                get;
            }
            internal string Location
            {
                get; set;
            }

            internal Object Asset
            {
                get;
            }
            internal Object MainAsset
            {
                get;
            }
            internal string Caption
            {
                get;
            }
        }

        private sealed class SourceRow : VisualElement
        {
            private readonly Image _icon = new() { pickingMode = PickingMode.Ignore };
            private readonly Label _caption = LiteralLabel("");
            private readonly Label _folder = LiteralLabel("");
            private readonly Button _chooseMain;
            private RegistrationSource _source;

            internal SourceRow(Action<RegistrationSource> chooseMain, Action<RegistrationSource> remove)
            {
                AddToClassList("yl-form-row");
                AddToClassList("yl-registration-source");
                Add(Styled(_icon, "yl-entry-icon"));
                _caption.name = "workbench-source-name";
                Add(Styled(_caption, "yl-form-label"));
                ResourceWorkbenchInteraction.ShowClippedText(_caption, _caption, tooltipIncludesFullText: true);
                _folder.name = "workbench-source-folder";
                Add(Styled(_folder, "yl-form-label", "yl-source-folder", "yl-muted"));
                ResourceWorkbenchInteraction.ShowClippedText(_folder, _folder, tooltipIncludesFullText: true);
                _chooseMain = Button("选用主资产", "yl-secondary", () =>
                {
                    if (_source?.MainAsset)
                    {
                        chooseMain(_source);
                    }
                });
                Add(_chooseMain);
                var removeButton = Button("移除", "yl-secondary", () =>
                {
                    if (_source != null)
                    {
                        remove(_source);
                    }
                });
                removeButton.name = "workbench-remove-source";
                Add(Styled(removeButton, "yl-tool-action"));
            }

            internal void Bind(RegistrationSource source)
            {
                _source = source;
                var path = source?.AssetPath;
                bool hasPath = !string.IsNullOrEmpty(path);
                _caption.text = source?.Caption ?? "";
                _caption.tooltip = path;
                _caption.EnableInClassList("yl-source-file", hasPath);
                _icon.image = hasPath ? AssetDatabase.GetCachedIcon(path) : null;
                _folder.text = source?.Location ?? "";
                _folder.tooltip = _caption.tooltip;
                _chooseMain.style.display = source?.MainAsset ? DisplayStyle.Flex : DisplayStyle.None;
                _chooseMain.tooltip = source?.MainAsset ? path : null;
            }
        }
    }
}

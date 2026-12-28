using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using AddressRule = YLFramework.Editor.Resource.ResourceEntryCollector.AddressRule;
using Filter = YLFramework.Editor.Resource.ResourceEntryCollector.Filter;
using Mode = YLFramework.Editor.Resource.ResourceEntryCollector.Mode;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceEntryEditView
    {
        private YLEditorMenu.SelectField<Mode> _collectionMode;
        private YLEditorMenu.SelectField<Filter> _collectionFilter;
        private YLEditorMenu.SelectField<AddressRule> _addAddressRule;
        private ResourceEntryCollector.Result _collection;

        private VisualElement _depthRow;
        private IntegerField _folderDepth;
        private VisualElement _collectionExtras;
        private VisualElement _collectionRefresh;
        private TextField _addressPrefix;
        private TextField _customAddress;
        private (UnityEngine.Object Asset, string Guid) _customOwner;

        private bool UsesBatchPrefix => _operation == Operation.Add &&
            (_sources.Count > 1 || _collectionMode.value != Mode.KeepFolders);
        private Toggle _skipRegistered;
        private readonly List<AddressRule> _addAddressModes = new() { AddressRule.FullPath, AddressRule.Filename };

        private void BuildCollectionFields(VisualElement root)
        {
            var modes = new List<Mode>
            {
                Mode.KeepFolders, Mode.DirectFolders, Mode.FoldersAtDepth, Mode.DirectAssets, Mode.RecursiveAssets
            };
            _collectionMode = new YLEditorMenu.SelectField<Mode>("收集方式", modes, Mode.KeepFolders,
                mode => mode switch
                {
                    Mode.KeepFolders => "保留文件夹",
                    Mode.DirectFolders => "直接子文件夹",
                    Mode.FoldersAtDepth => "指定层级文件夹",
                    Mode.DirectAssets => "当前目录资产",
                    Mode.RecursiveAssets => "递归收集资产",
                    _ => throw new ArgumentOutOfRangeException(nameof(mode))
                })
            {
                name = "workbench-add-collection"
            };
            var filters = Enum.GetValues(typeof(Filter)).Cast<Filter>().ToList();
            _collectionFilter = new YLEditorMenu.SelectField<Filter>("资源类型", filters, Filter.All, FilterName)
            {
                name = "workbench-add-type"
            };
            var sourceOptions = Styled(new VisualElement(), "yl-form-row", "yl-form-next");
            sourceOptions.Add(Styled(_collectionMode, "yl-form-field"));
            root.Add(sourceOptions);
            _depthRow = Styled(new VisualElement(), "yl-form-row", "yl-form-next");
            _depthRow.tooltip = "直接子文件夹为第 1 层";
            _depthRow.Add(Styled(LiteralLabel("目录层级"), "yl-form-caption"));
            _folderDepth = new IntegerField
            {
                name = "workbench-add-depth",
                value = 1,
                isDelayed = true,
                tooltip = _depthRow.tooltip
            };
            var decrease = Button("", "yl-secondary", () => _folderDepth.value--);
            decrease.AddToClassList("yl-depth-step");
            decrease.Add(new YLEditorIcon("minus"));
            decrease.tooltip = "减少一级";
            var increase = Button("", "yl-secondary", () => _folderDepth.value++);
            increase.AddToClassList("yl-depth-step");
            increase.Add(new YLEditorIcon("plus"));
            increase.tooltip = "增加一级";
            decrease.SetEnabled(false);
            _depthRow.Add(decrease);
            _depthRow.Add(_folderDepth);
            _depthRow.Add(increase);
            root.Add(_depthRow);
            _folderDepth.RegisterValueChangedCallback(evt =>
            {
                int depth = Math.Max(1, evt.newValue);
                _folderDepth.SetValueWithoutNotify(depth);
                decrease.SetEnabled(depth > 1);
                increase.SetEnabled(depth < int.MaxValue);
                if (depth != evt.previousValue && _collectionMode.value == Mode.FoldersAtDepth)
                {
                    CollectionChanged();
                }
            });
            root.Add(Styled(_collectionFilter, "yl-form-field", "yl-form-next"));
            _collectionMode.RegisterValueChangedCallback(_ => CollectionChanged());
            _collectionFilter.RegisterValueChangedCallback(_ => CollectionChanged());
            var refresh = Button("刷新收集结果", "yl-secondary", CollectionChanged);
            refresh.name = "workbench-add-rescan";
            _collectionRefresh = refresh;
            sourceOptions.Add(refresh);
        }

        private static string FilterName(Filter filter) => filter switch
        {
            Filter.All => "全部主资产",
            Filter.Sprite => "Sprite 来源贴图",
            _ => filter.ToString()
        };

        private void UpdateCollectionFields()
        {
            var hasFolder = _sources.Any(source => source && AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(source)));
            if (!hasFolder)
            {
                _collectionMode.SetValueWithoutNotify(Mode.KeepFolders);
            }
            _collectionMode.style.display = hasFolder ? DisplayStyle.Flex : DisplayStyle.None;
            _depthRow.style.display = _collectionMode.value == Mode.FoldersAtDepth ? DisplayStyle.Flex : DisplayStyle.None;
            _collectionFilter.style.display = _collectionMode.value is Mode.DirectAssets or Mode.RecursiveAssets
                ? DisplayStyle.Flex : DisplayStyle.None;
            bool expand = _collectionMode.value != Mode.KeepFolders;
            _collectionExtras.style.display = expand ? DisplayStyle.Flex : DisplayStyle.None;
            _collectionRefresh.style.display = _collectionExtras.style.display;
            UpdateAddAddressModes();
        }

        private void UpdateAddAddressModes()
        {
            bool expand = _collectionMode.value != Mode.KeepFolders;
            _addAddressModes.Remove(AddressRule.Relative);
            _addAddressModes.Remove(AddressRule.Custom);
            if (expand)
            {
                _addAddressModes.Add(AddressRule.Relative);
            }
            else if (_sources.Count == 1 && _draft?.Selection.Count == 1 &&
                !_draft.Selection[0].Group && _draft.Selection[0].ImplicitSource == null)
            {
                _addAddressModes.Add(AddressRule.Custom);
            }
            if (!_addAddressModes.Contains(_addAddressRule.value))
            {
                _addAddressRule.SetValueWithoutNotify(AddressRule.FullPath);
            }
            // 收集方式和来源发生变化时 _draft 会暂时为空，待新草稿确认后才能恢复原来的单项输入。
            if (_customOwner.Guid != null)
            {
                bool valid = _customOwner.Asset && _sources.Contains(_customOwner.Asset) &&
                    (_draft == null || _draft.Selection.Any(entry => entry.Guid == _customOwner.Guid &&
                        !entry.Group && entry.ImplicitSource == null));
                if (!valid)
                {
                    _customOwner = default;
                    _customAddress.SetValueWithoutNotify("");
                }
                else if (_addAddressModes.Contains(AddressRule.Custom))
                {
                    _addAddressRule.SetValueWithoutNotify(AddressRule.Custom);
                }
            }
            _addressPrefix.style.display = UsesBatchPrefix ? DisplayStyle.Flex : DisplayStyle.None;
            UpdateAddressVisibility();
        }

        private void UpdateAddressVisibility()
        {
            bool foldersOnly = _collectionMode.value is Mode.DirectFolders or Mode.FoldersAtDepth;
            var rule = _addAddressRule.value;
            _customAddress.style.display = rule == AddressRule.Custom ? DisplayStyle.Flex : DisplayStyle.None;
            _keepExtension.style.display = !foldersOnly && rule is AddressRule.Filename or AddressRule.Relative
                ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void CollectionChanged()
        {
            _draft = null;
            UpdateCollectionFields();
            InvalidatePreview();
        }

        private string[] CollectSources()
        {
            var sources = RefreshSourceList();
            _collection = ResourceEntryCollector.Collect(sources, _collectionMode.value, _collectionFilter.value,
                _folderDepth.value);
            return _collection == null ? sources : _collection.Items.Select(item => item.Guid).ToArray();
        }

        private void BuildCollectionOptions(VisualElement root, string[] labels)
        {
            _addressPrefix = Watch(new TextField("地址前缀")
            {
                name = "workbench-add-prefix",
                tooltip = "只用于新条目。前缀和路径之间自动添加斜杠，例如 ui/Login/LoginPanel。"
            });
            _addressPrefix.AddToClassList("yl-form-next");
            root.Add(_addressPrefix);
            _collectionExtras = new VisualElement();
            _skipRegistered = new Toggle
            {
                name = "workbench-add-skip-registered",
                text = "跳过已登记资源",
                value = true,
                tooltip = "取消勾选后，已有条目可以移组并附加标签，原地址保留。文件夹隐式成员受保护。"
            };
            _skipRegistered.RegisterValueChangedCallback(_ => InvalidatePreview());
            _collectionExtras.Add(_skipRegistered);
            var labelRow = Styled(new VisualElement(), "yl-form-row", "yl-form-next", "yl-collection-labels");
            labelRow.Add(Styled(LiteralLabel("附加标签"), "yl-form-caption"));
            BuildLabelForm(labelRow, labels);
            _collectionExtras.Add(labelRow);
            root.Add(_collectionExtras);
            UpdateCollectionFields();
        }

        private ResourceEntryEdits.Edit BuildCollectedEdit()
        {
            var addresses = _collection.NewAddresses(_draft.Selection,
                _addAddressRule.value, _keepExtension.value, _addressPrefix.value);
            return new ResourceEntryEdits.Edit
            {
                TargetGroup = RequireTargetGroup(),
                PreviewPacking = true,
                SkipRegistered = _skipRegistered.value,
                Addresses = addresses,
                AddLabels = _labelChanges.Where(pair => pair.Value).Select(pair => pair.Key).ToArray()
            };
        }

        private void CheckCollection()
        {
            if (_operation != Operation.Add)
            {
                return;
            }
            var sources = RefreshSourceList();
            if (_collection == null)
            {
                if (!sources.SequenceEqual(_draft.Selection.Select(entry => entry.Guid)))
                {
                    throw new InvalidOperationException("来源资产已变化，请核对刷新后的条目再应用。");
                }
                return;
            }
            var current = ResourceEntryCollector.Collect(sources, _collectionMode.value, _collectionFilter.value,
                _folderDepth.value);
            if (current == null || !_collection.Matches(current))
            {
                throw new InvalidOperationException("来源目录已变化，请核对刷新后的收集结果再应用。");
            }
        }

        private bool TryShowEmptyCollection()
        {
            if (_collection == null || _collection.Items.Length != 0)
            {
                return false;
            }

            ClearPreviewRows();
            _messages.Add(CollectionSummary(added: 0, changed: 0, skipped: _collection.BuiltInScenes.Length, errors: 0));
            if (_collection.BuiltInScenes.Length > 0)
            {
                _messages.Add(Wrapped($"已跳过 Build Settings 中启用的 {_collection.BuiltInScenes.Length} 个场景。"));
            }
            if (_collection.TypeMismatches > 0)
            {
                _messages.Add(Wrapped($"没有符合 {FilterName(_collectionFilter.value)} 的主资产。" +
                    $"类型不符 {_collection.TypeMismatches} 项。"));
            }
            if (_collection.Excluded > _collection.TypeMismatches)
            {
                _messages.Add(Wrapped(_collectionMode.value is Mode.DirectFolders or Mode.FoldersAtDepth
                    ? "仅收集可登记的文件夹，已忽略混选的普通文件。"
                    : "已过滤不可登记的内容，请检查来源路径和导入类型。"));
            }
            if (_collection.Excluded == 0 && _collection.BuiltInScenes.Length == 0)
            {
                _messages.Add(Wrapped(_collectionMode.value switch
                {
                    Mode.DirectFolders => "来源目录没有直接子文件夹。",
                    Mode.FoldersAtDepth => $"来源目录没有第 {_folderDepth.value} 层文件夹，请调整目录层级。",
                    _ => "当前收集范围内没有主资产。"
                }));
            }
            return true;
        }

        private Label DescribeCollection(ResourceEntryEdits.Edit edit, ResourceEntryEdits.Preview preview, List<string> rows)
        {
            foreach (var scene in _collection.BuiltInScenes)
            {
                rows.Add($"{scene}\n跳过 · 已在 Build Settings 启用");
            }
            var skipped = _collection.BuiltInScenes.Length;
            if (edit.SkipRegistered)
            {
                foreach (var entry in _draft.Selection)
                {
                    if (entry.ImplicitSource != null)
                    {
                        rows.Add($"{entry.Path}\n跳过 · 继承自 {entry.ImplicitSource}");
                        skipped++;
                    }
                    else if (entry.Group)
                    {
                        rows.Add($"{entry.Path}\n跳过 · 已登记为 {entry.Address}");
                        skipped++;
                    }
                }
            }
            if (_collectionMode.value is Mode.DirectFolders or Mode.FoldersAtDepth &&
                _sources.Any(source => source && !AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(source))))
            {
                _messages.Add(Styled(Wrapped("仅收集文件夹，已忽略混选的普通文件。"), "yl-muted"));
            }
            var added = preview.Rows.Count(row => !row.OldGroup);
            var changed = preview.Rows.Count(row => row.OldGroup && row.Changed);
            return CollectionSummary(added, changed, skipped, preview.Errors.Count);
        }

        private Label CollectionSummary(int added, int changed, int skipped, int errors)
        {
            var scanned = _collection.Items.Length + _collection.Excluded + _collection.BuiltInScenes.Length;
            var parts = new List<string>();
            if (scanned != added || scanned == 0)
            {
                parts.Add($"扫描 {scanned}");
            }
            if (added > 0)
            {
                parts.Add($"新增 {added} 项");
            }
            if (changed > 0)
            {
                parts.Add($"修改 {changed} 项");
            }
            if (skipped > 0)
            {
                parts.Add($"跳过 {skipped}");
            }
            if (_collection.Excluded > 0)
            {
                parts.Add($"已过滤 {_collection.Excluded}");
            }
            if (errors > 0)
            {
                parts.Add($"问题 {errors}");
            }
            var label = Wrapped(string.Join("  ·  ", parts));
            label.tooltip = $"扫描 {scanned} 项";
            label.name = "workbench-collection-summary";
            return label;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using AddressRule = YLFramework.Editor.Resource.ResourceEntryCollector.AddressRule;
using Filter = YLFramework.Editor.Resource.ResourceEntryCollector.Filter;
using Mode = YLFramework.Editor.Resource.ResourceEntryCollector.Mode;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceEntryEditView
    {
        private ResourceWorkbenchMenu.SelectField<Mode> _collectionMode;
        private ResourceWorkbenchMenu.SelectField<Filter> _collectionFilter;
        private ResourceWorkbenchMenu.SelectField<AddressRule> _addAddressRule;
        private ResourceEntryCollector.Result _collection;

        private VisualElement _collectionExtras;
        private VisualElement _collectionRefresh;
        private TextField _addressPrefix;
        private Toggle _skipRegistered;
        private readonly List<AddressRule> _addAddressModes = new() { AddressRule.FullPath, AddressRule.Filename };

        private void BuildCollectionFields(VisualElement root)
        {
            var modes = new List<Mode> { Mode.KeepFolders, Mode.DirectFolders, Mode.DirectAssets, Mode.RecursiveAssets };
            _collectionMode = new ResourceWorkbenchMenu.SelectField<Mode>("收集方式", modes, Mode.KeepFolders,
                mode => mode switch
                {
                    Mode.KeepFolders => "保留文件夹",
                    Mode.DirectFolders => "直接子文件夹",
                    Mode.DirectAssets => "当前目录资产",
                    Mode.RecursiveAssets => "递归收集资产",
                    _ => throw new ArgumentOutOfRangeException(nameof(mode))
                })
            {
                name = "workbench-add-collection"
            };
            var filters = Enum.GetValues(typeof(Filter)).Cast<Filter>().ToList();
            _collectionFilter = new ResourceWorkbenchMenu.SelectField<Filter>("资源类型", filters, Filter.All, FilterName)
            {
                name = "workbench-add-type"
            };
            root.Add(Styled(_collectionMode, "yl-form-field", "yl-form-next"));
            root.Add(Styled(_collectionFilter, "yl-form-field", "yl-form-next"));
            _collectionMode.RegisterValueChangedCallback(_ => CollectionChanged());
            _collectionFilter.RegisterValueChangedCallback(_ => CollectionChanged());
            var refresh = Button("刷新收集结果", "yl-secondary", CollectionChanged);
            refresh.name = "workbench-add-rescan";
            _collectionRefresh = Styled(refresh, "yl-form-next");
            root.Add(refresh);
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
            _collectionFilter.style.display = _collectionMode.value is Mode.DirectAssets or Mode.RecursiveAssets
                ? DisplayStyle.Flex : DisplayStyle.None;
            bool expand = _collectionMode.value != Mode.KeepFolders;
            _collectionExtras.style.display = expand ? DisplayStyle.Flex : DisplayStyle.None;
            _collectionRefresh.style.display = _collectionExtras.style.display;
            if (expand && !_addAddressModes.Contains(AddressRule.Relative))
            {
                _addAddressModes.Add(AddressRule.Relative);
            }
            else if (!expand)
            {
                if (_addAddressRule.value == AddressRule.Relative)
                {
                    _addAddressRule.value = AddressRule.FullPath;
                }
                _addAddressModes.Remove(AddressRule.Relative);
            }
        }

        private void CollectionChanged()
        {
            UpdateCollectionFields();
            _draft = null;
            InvalidatePreview();
        }

        private string[] CollectSources()
        {
            var sources = RefreshSourceList();
            _collection = ResourceEntryCollector.Collect(sources, _collectionMode.value, _collectionFilter.value);
            return _collection == null ? sources : _collection.Items.Select(item => item.Guid).ToArray();
        }

        private void BuildCollectionOptions(VisualElement root, string[] labels)
        {
            _collectionExtras = new VisualElement();
            _addressPrefix = Watch(new TextField("地址前缀")
            {
                name = "workbench-add-prefix",
                tooltip = "只用于新条目。前缀和路径之间自动添加斜杠，例如 ui/Login/LoginPanel。"
            });
            _addressPrefix.AddToClassList("yl-form-next");
            _collectionExtras.Add(_addressPrefix);
            _skipRegistered = new Toggle
            {
                name = "workbench-add-skip-registered",
                text = "跳过已登记资源",
                value = true,
                tooltip = "取消勾选后，已有条目可以移组并附加标签，原地址保留。文件夹隐式成员受保护。"
            };
            _skipRegistered.RegisterValueChangedCallback(_ => InvalidatePreview());
            _collectionExtras.Add(_skipRegistered);
            _collectionExtras.Add(Styled(LiteralLabel("附加已有标签"), "yl-card-title", "yl-form-section"));
            BuildLabelForm(_collectionExtras, labels);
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
                SkipRegistered = _skipRegistered.value,
                Addresses = addresses,
                AddLabels = _labelChanges.Where(pair => pair.Value).Select(pair => pair.Key).ToArray()
            };
        }

        private void CheckCollection()
        {
            if (_collection == null)
            {
                return;
            }
            var sources = RefreshSourceList();
            var current = ResourceEntryCollector.Collect(sources, _collectionMode.value, _collectionFilter.value);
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
            ShowCollectionSummary(added: 0, changed: 0, skipped: _collection.BuiltInScenes.Length, errors: 0);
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
                _messages.Add(Wrapped(_collectionMode.value == Mode.DirectFolders
                    ? "仅收集可登记的直接子文件夹，忽略混选的普通文件。"
                    : "已过滤不可登记的内容，请检查来源路径和导入类型。"));
            }
            if (_collection.Excluded == 0 && _collection.BuiltInScenes.Length == 0)
            {
                _messages.Add(Wrapped(_collectionMode.value == Mode.DirectFolders
                    ? "来源目录没有直接子文件夹。" : "当前收集范围内没有主资产。"));
            }
            return true;
        }

        private void DescribeCollection(ResourceEntryEdits.Edit edit, ResourceEntryEdits.Preview preview, List<string> rows)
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
            var added = preview.Rows.Count(row => !row.OldGroup);
            var changed = preview.Rows.Count(row => row.OldGroup && row.Changed);
            ShowCollectionSummary(added, changed, skipped, preview.Errors.Count);
        }

        private void ShowCollectionSummary(int added, int changed, int skipped, int errors)
        {
            var scanned = _collection.Items.Length + _collection.Excluded + _collection.BuiltInScenes.Length;
            var summary = $"扫描 {scanned}  ·  新增 {added}  ·  修改 {changed}  ·  跳过 {skipped}  ·  " +
                $"已过滤 {_collection.Excluded}  ·  问题 {errors}";
            var label = Wrapped(summary);
            label.name = "workbench-collection-summary";
            _messages.Add(label);
        }
    }
}

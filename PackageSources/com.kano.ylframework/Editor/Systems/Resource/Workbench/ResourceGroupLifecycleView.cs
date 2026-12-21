using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using Operation = YLFramework.Editor.Resource.ResourceGroupLifecycleEdits.Operation;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;
using PathTemplate = YLFramework.Editor.Resource.ResourceGroupPolicyEdits.PathTemplate;

namespace YLFramework.Editor.Resource
{
    internal sealed class ResourceGroupLifecycleView
    {
        private readonly AddressableAssetSettings _settings;
        private readonly AddressableAssetGroup _group;
        private readonly string _groupAssetGuid;
        private readonly Operation _operation;
        private readonly Action<AddressableAssetGroup> _applied;
        private readonly TextField _name;
        private readonly ResourceWorkbenchMenu.SelectField<PathTemplate> _path;
        private readonly ResourceWorkbenchMenu.SelectField<PackingMode> _packing;
        private readonly VisualElement _result;
        private readonly Button _recheck;
        private readonly Button _apply;
        private ResourceGroupLifecycleEdits.Preview _preview;

        internal static VisualElement Create(AddressableAssetSettings settings, AddressableAssetGroup group,
            Operation operation, Action<AddressableAssetGroup> applied, Action cancel) =>
            new ResourceGroupLifecycleView(settings, group, operation, applied, cancel).Root;

        private VisualElement Root
        {
            get;
        }

        private ResourceGroupLifecycleView(AddressableAssetSettings settings, AddressableAssetGroup group,
            Operation operation, Action<AddressableAssetGroup> applied, Action cancel)
        {
            _settings = settings;
            _group = group;
            _groupAssetGuid = group ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(group)) : null;
            _operation = operation;
            _applied = applied;
            var title = operation switch
            {
                Operation.Create => "新建标准分组",
                Operation.Delete => "删除分组",
                Operation.SetDefault => "设为默认分组",
                Operation.Rename => "重命名分组",
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            };
            Root = Styled(new VisualElement { name = "workbench-group-lifecycle" }, "yl-card", "yl-entry-edit-dialog");
            Root.Add(Styled(LiteralLabel(title), "yl-card-title", "yl-entry-edit-title"));

            var scroll = Styled(new ScrollView(), "yl-entry-edit-scroll");
            Root.Add(scroll);
            var body = Styled(new VisualElement(), "yl-entry-edit-content");
            scroll.Add(body);

            if (_operation is Operation.Create or Operation.Rename)
            {
                _name = Styled(new TextField("分组名称") { name = "workbench-group-name" }, "yl-form-field");
                if (_operation == Operation.Rename)
                {
                    _name.SetValueWithoutNotify(GroupName(group));
                }
                body.Add(_name);
                _name.RegisterValueChangedCallback(_ => Invalidate());
            }
            if (_operation == Operation.Create)
            {
                _path = Styled(new ResourceWorkbenchMenu.SelectField<PathTemplate>("路径模板",
                    new List<PathTemplate> { PathTemplate.Local, PathTemplate.Remote },
                    PathTemplate.Local, ResourceGroupPolicyEdits.PathLabel)
                {
                    name = "workbench-group-initial-path"
                }, "yl-form-field");
                _packing = Styled(new ResourceWorkbenchMenu.SelectField<PackingMode>("打包方式",
                    new List<PackingMode> { PackingMode.PackTogether, PackingMode.PackSeparately, PackingMode.PackTogetherByLabel },
                    PackingMode.PackTogether, ResourceGroupPolicyEdits.PackingLabel)
                {
                    name = "workbench-group-initial-packing"
                }, "yl-form-field");
                _path.AddToClassList("yl-form-next");
                _packing.AddToClassList("yl-form-next");
                body.Add(_path);
                body.Add(_packing);
                _path.RegisterValueChangedCallback(_ => Invalidate());
                _packing.RegisterValueChangedCallback(_ => Invalidate());
            }

            body.Add(Styled(Wrapped("确认后会立即写入磁盘，无法保证单步撤销。"), "yl-lifecycle-warning"));
            if (_operation == Operation.Rename)
            {
                body.Add(Wrapped("改名可能改变后续 Addressables 构建中的 Bundle 文件名。"));
            }
            if (_operation == Operation.Delete)
            {
                body.Add(Wrapped("删除分组会取消其 Addressables 登记，项目中的原始资源文件会保留。"));
            }
            if (_operation == Operation.SetDefault)
            {
                body.Add(Wrapped("之后新增的 Addressables 登记将使用新默认组，已有条目仍留在原组。"));
            }

            _result = new VisualElement { name = "workbench-group-lifecycle-result" };
            body.Add(_result);
            var footer = Styled(Toolbar(), "yl-entry-edit-actions");
            var cancelButton = Button("取消", "yl-secondary", cancel);
            cancelButton.name = "workbench-group-lifecycle-cancel";
            _recheck = Button("检查", "yl-secondary", Recheck);
            _recheck.name = "workbench-group-lifecycle-recheck";
            _apply = Button(operation switch
            {
                Operation.Create => "确认创建",
                Operation.Delete => "删除分组并取消登记",
                Operation.Rename => "确认重命名",
                _ => "确认切换"
            }, operation == Operation.Delete ? "yl-danger" : "yl-primary", Apply);
            _apply.name = "workbench-group-lifecycle-apply";
            footer.Add(cancelButton);
            footer.Add(_recheck);
            footer.Add(_apply);
            Root.Add(footer);

            if (_operation is Operation.Create or Operation.Rename)
            {
                Invalidate();
            }
            else
            {
                Recheck();
            }
            (_name as VisualElement ?? cancelButton).AddToClassList("yl-modal-initial-focus");
        }

        private void Invalidate()
        {
            _preview = null;
            _apply.SetEnabled(false);
            _result.Clear();
            _result.Add(Styled(Wrapped("检查后可核对磁盘写入范围。"), "yl-muted"));
        }

        private void Recheck()
        {
            _recheck.text = "重新检查";
            try
            {
                ShowPreview(_operation switch
                {
                    Operation.Create => ResourceGroupLifecycleEdits.PreviewCreate(_settings, _name.value, _path.value, _packing.value),
                    Operation.Delete => ResourceGroupLifecycleEdits.PreviewDelete(_settings, _group),
                    // 失败回滚可能重新导入分组并替换对象引用。重新检查改名时按原资产 GUID 找回对象。
                    Operation.Rename => ResourceGroupLifecycleEdits.PreviewRename(_settings,
                        AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(AssetDatabase.GUIDToAssetPath(_groupAssetGuid)), _name.value),
                    _ => ResourceGroupLifecycleEdits.PreviewSetDefault(_settings, _group)
                });
            }
            catch (Exception error) when (IsOperationError(error))
            {
                ShowError(error.Message);
            }
        }

        private void Apply()
        {
            if (_preview?.CanApply != true)
            {
                return;
            }

            AddressableAssetGroup result;
            try
            {
                result = ResourceGroupLifecycleEdits.Apply(_preview);
            }
            catch (ResourceGroupLifecycleEdits.BlockedException blocked)
            {
                ShowPreview(blocked.Preview);
                return;
            }
            catch (Exception error) when (IsOperationError(error))
            {
                ShowError(error.Message);
                return;
            }
            _applied(result);
        }

        private static bool IsOperationError(Exception error) =>
            error is ArgumentException || error is InvalidOperationException || error is IOException ||
            error is UnauthorizedAccessException || error is NotSupportedException || error is UnityEngine.UnityException ||
            error is AggregateException;

        private void ShowError(string message)
        {
            _preview = null;
            _apply.SetEnabled(false);
            _result.Clear();
            AddMessage(message, HelpBoxMessageType.Error);
        }

        private void ShowPreview(ResourceGroupLifecycleEdits.Preview preview)
        {
            _preview = preview;
            _result.Clear();
            _apply.SetEnabled(preview.CanApply);

            if (_operation == Operation.Delete && preview.Group)
            {
                _result.Add(Wrapped($"分组「{preview.Name}」 · {preview.EntryCount} 个显式登记条目"));
                if (preview.HasFolderEntries)
                {
                    _result.Add(Styled(Wrapped("已登记文件夹下的隐式子项也会受影响。"), "yl-muted"));
                }
            }
            if (_operation == Operation.SetDefault && preview.Group)
            {
                var original = preview.PreviousDefault ? GroupName(preview.PreviousDefault) : "未设置";
                if (preview.IsOriginalDefaultFallback)
                {
                    original += "（当前后备组）";
                }
                _result.Add(Wrapped($"默认分组 · {original} → {preview.Name}"));
            }

            if (preview.Problems.Count != 0)
            {
                AddMessage($"有 {preview.Problems.Count} 项需要处理。处理后可在这里重新检查。", HelpBoxMessageType.Warning);
                foreach (var problem in preview.Problems)
                {
                    var row = Styled(new VisualElement(), "yl-lifecycle-problem");
                    row.Add(Wrapped(problem.Message));
                    if (!string.IsNullOrEmpty(problem.Path))
                    {
                        row.Add(Styled(Wrapped(problem.Path), "yl-muted", "yl-lifecycle-problem-path"));
                    }
                    if (problem.Target)
                    {
                        bool isInAssets = problem.Path?.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) == true;
                        var locate = Button(isInAssets ? "在项目中定位" : "选中资产", "yl-secondary", () =>
                        {
                            if (problem.Target)
                            {
                                Selection.activeObject = problem.Target;
                                if (isInAssets)
                                {
                                    EditorGUIUtility.PingObject(problem.Target);
                                }
                            }
                        });
                        locate.name = "workbench-group-lifecycle-locate";
                        locate.tooltip = isInAssets ? null : "可通过 File → Save Project 保存修改。";
                        row.Add(locate);
                    }
                    _result.Add(row);
                }
            }

            if (preview.Paths.Count == 0)
            {
                return;
            }

            var paths = Styled(new VisualElement { name = "workbench-group-lifecycle-paths" }, "yl-policy-path-block");
            AddLocations("workbench-group-lifecycle-settings-asset", _operation == Operation.Rename ? "资源设置" : "更新资源设置",
                new[] { preview.Paths[0] });
            if (_operation == Operation.Rename)
            {
                AddLocations("workbench-group-lifecycle-group-assets", "移动分组与 Schema 文件",
                    preview.RenameMoves.Select(move => $"{move.Source}\n→ {move.Destination}"));
            }
            else if (preview.Paths.Count > 1)
            {
                AddLocations("workbench-group-lifecycle-group-assets",
                    _operation == Operation.Delete ? "删除分组和关联 Schema" : "创建分组和标准 Schema",
                    preview.Paths.Skip(1));
            }
            if (preview.NewFolders.Count > 0)
            {
                AddLocations("workbench-group-lifecycle-new-folders", "新建目录", preview.NewFolders);
            }
            _result.Add(paths);

            void AddLocations(string sectionName, string title, IEnumerable<string> locations)
            {
                var section = new VisualElement { name = sectionName };
                if (paths.childCount > 0)
                {
                    section.AddToClassList("yl-form-next");
                }
                section.Add(Styled(Wrapped(title), "yl-policy-path-title"));
                foreach (var path in locations)
                {
                    section.Add(Styled(Wrapped(path), "yl-policy-path-value"));
                }
                paths.Add(section);
            }
        }

        private void AddMessage(string text, HelpBoxMessageType type)
        {
            var box = new HelpBox(text, type);
            DisableRichText(box);
            _result.Add(box);
        }

        private static string GroupName(AddressableAssetGroup group)
        {
            var name = ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name;
            return string.IsNullOrEmpty(name) ? "未命名分组" : name;
        }
    }
}

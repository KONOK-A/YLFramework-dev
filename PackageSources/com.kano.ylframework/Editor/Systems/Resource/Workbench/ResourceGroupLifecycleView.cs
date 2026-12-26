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
        private readonly Action<ResourceGroupLifecycleEdits.Preview> _beforeCreate;
        private readonly TextField _name;
        private readonly ResourceWorkbenchMenu.SelectField<PathTemplate> _path;
        private readonly ResourceWorkbenchMenu.SelectField<PackingMode> _packing;
        private readonly VisualElement _result;
        private readonly Button _recheck;
        private readonly Button _apply;
        private ResourceGroupLifecycleEdits.Preview _preview;

        internal static VisualElement Create(AddressableAssetSettings settings, AddressableAssetGroup group,
            Operation operation, Action<AddressableAssetGroup> applied, Action cancel,
            Action<ResourceGroupLifecycleEdits.Preview> beforeCreate = null) =>
            new ResourceGroupLifecycleView(settings, group, operation, applied, cancel, beforeCreate).Root;

        private VisualElement Root
        {
            get;
        }

        private ResourceGroupLifecycleView(AddressableAssetSettings settings, AddressableAssetGroup group,
            Operation operation, Action<AddressableAssetGroup> applied, Action cancel,
            Action<ResourceGroupLifecycleEdits.Preview> beforeCreate)
        {
            _settings = settings;
            _group = group;
            _groupAssetGuid = group ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(group)) : null;
            _operation = operation;
            _applied = applied;
            _beforeCreate = beforeCreate;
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

            _result = new VisualElement { name = "workbench-group-lifecycle-result" };
            body.Add(_result);

            const string WriteWarning = "确认后立即写入磁盘，可能无法一步撤销。";
            var warning = operation switch
            {
                Operation.Rename => "改名可能改变下次构建的资源包文件名。\n" + WriteWarning,
                Operation.Delete => "组内条目将取消登记，保留原始资源文件。\n" + WriteWarning,
                Operation.SetDefault => "新条目默认加入此组，已有条目不移动。\n" + WriteWarning,
                _ => WriteWarning
            };
            Root.Add(Styled(Wrapped(warning), "yl-lifecycle-warning"));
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
                if (_operation == Operation.Create)
                {
                    _beforeCreate?.Invoke(_preview);
                }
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

            if (_operation == Operation.Rename && preview.CanApply)
            {
                _result.Add(Styled(Wrapped($"{preview.OriginalName} → {preview.Name}"), "yl-lifecycle-summary"));
                _result.Add(Wrapped($"保留组内 {preview.EntryCount} 个显式登记条目。"));
            }
            if (_operation == Operation.Delete && preview.Group)
            {
                // 预检未取得分组文件时尚未统计条目，不能将默认的 0 当作空组。
                string summary = preview.Paths.Count >= 2
                    ? $"分组「{preview.Name}」 · {preview.EntryCount} 个显式登记条目"
                    : $"分组「{preview.Name}」";
                _result.Add(Styled(Wrapped(summary), "yl-lifecycle-summary"));
                if (preview.HasFolderEntries)
                {
                    _result.Add(Wrapped("已登记文件夹下的隐式子项也会受影响。"));
                }
            }
            if (_operation == Operation.SetDefault && preview.Group)
            {
                var original = preview.PreviousDefault ? GroupName(preview.PreviousDefault) : "未设置";
                if (preview.IsOriginalDefaultFallback)
                {
                    original += "（当前后备组）";
                }
                _result.Add(Styled(Wrapped($"{original} → {preview.Name}"), "yl-lifecycle-summary"));
            }

            if (preview.Problems.Count != 0)
            {
                AddMessage($"请处理以下 {preview.Problems.Count} 项后重新检查。", HelpBoxMessageType.Warning);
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

            var paths = new Foldout
            {
                name = "workbench-group-lifecycle-paths",
                text = PathSummary(preview),
                value = false
            };
            var files = Styled(new VisualElement(), "yl-policy-path-block");
            paths.Add(files);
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
                if (files.childCount > 0)
                {
                    section.AddToClassList("yl-form-next");
                }
                section.Add(Styled(Wrapped(title), "yl-policy-path-title"));
                foreach (var path in locations)
                {
                    section.Add(Styled(Wrapped(path), "yl-policy-path-value"));
                }
                files.Add(section);
            }
        }

        private string PathSummary(ResourceGroupLifecycleEdits.Preview preview)
        {
            if (!preview.CanApply)
            {
                return "查看相关路径";
            }

            // 第一项是资源设置。重命名只移动分组和 Schema 文件。
            int fileCount = preview.Paths.Count - 1;
            var summary = _operation switch
            {
                Operation.Create => $"新建 {fileCount} 个文件 · 更新资源设置",
                Operation.Delete => $"分组配置 · 删除 {fileCount} 个文件 · 更新资源设置",
                Operation.Rename => $"移动 {preview.RenameMoves.Count} 个文件",
                _ => "更新资源设置"
            };
            return preview.NewFolders.Count == 0 ? summary : summary + $" · 新建 {preview.NewFolders.Count} 个目录";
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

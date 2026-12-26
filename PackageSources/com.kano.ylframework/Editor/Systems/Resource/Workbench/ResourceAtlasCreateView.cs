using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.U2D;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;

namespace YLFramework.Editor.Resource
{
    internal sealed class ResourceAtlasCreateView
    {
        private readonly AddressableAssetSettings _settings;
        private readonly AddressableAssetGroup[] _groups;
        private readonly List<Object> _sources = new();
        private readonly Action<AddressableAssetGroup, string> _created;
        private readonly VisualElement _requirement;
        private readonly VisualElement _sourceList;
        private readonly ResourceWorkbenchMenu.SelectField<string> _group;
        private readonly Label _sourceNotice;
        private readonly TextField _address;
        private readonly TextField _path;
        private readonly Label _publicationWarning;
        private readonly Label _status;
        private readonly Label _impact;
        private readonly Button _problem;
        private readonly Button _create;
        private bool _hasCustomPath;
        private bool _hasCustomAddress;
        private IVisualElementScheduledItem _pendingCheck;

        internal static VisualElement Create(AddressableAssetSettings settings, AddressableAssetGroup target,
            Action<AddressableAssetGroup, string> created, Action cancel) =>
            new ResourceAtlasCreateView(settings, target, created, cancel).Root;

        internal static bool CanOpenSourcesInInspector(string assetPath) =>
            !string.IsNullOrEmpty(assetPath) && AssetImporter.GetAtPath(assetPath) is SpriteAtlasImporter;

        internal static void OpenSourcesInInspector(string assetPath)
        {
            if (!CanOpenSourcesInInspector(assetPath))
            {
                return;
            }
            var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(assetPath);
            if (atlas)
            {
                // 对主资产打开 Unity 的独立 Inspector，和 Project 的 Properties 入口一致。
                EditorUtility.OpenPropertyEditor(atlas);
            }
        }

        private VisualElement Root
        {
            get;
        }

        private ResourceAtlasCreateView(AddressableAssetSettings settings, AddressableAssetGroup target,
            Action<AddressableAssetGroup, string> created, Action cancel)
        {
            _settings = settings;
            _created = created;
            _groups = settings.groups.Where(group => ResourceEntryEdits.IsAtlasTarget(settings, group))
                .Distinct().OrderBy(group => ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name, StringComparer.OrdinalIgnoreCase).ToArray();
            Root = Styled(new VisualElement { name = "workbench-atlas-create-dialog" }, "yl-card", "yl-entry-edit-dialog");
            Root.userData = this;
            Root.Add(Styled(LiteralLabel("创建图集"), "yl-card-title", "yl-entry-edit-title"));
            _requirement = Styled(new VisualElement { name = "workbench-atlas-requirement" },
                "yl-form-row", "yl-atlas-requirement");
            _requirement.Add(Styled(Wrapped("请先启用 Sprite Atlas V2。"), "yl-warning"));
            _requirement.Add(ActionButton("打开设置", "workbench-atlas-settings", "yl-secondary",
                () => SettingsService.OpenProjectSettings("Project/Editor")));
            Root.Add(_requirement);
            var scroll = Styled(new ScrollView(), "yl-entry-edit-scroll");
            Root.Add(scroll);
            var body = Styled(new VisualElement(), "yl-entry-edit-content");
            scroll.Add(body);

            var sourceActions = Styled(new VisualElement(), "yl-form-row", "yl-form-heading");
            body.Add(sourceActions);
            sourceActions.Add(Styled(LiteralLabel("图集来源"), "yl-card-title"));
            sourceActions.Add(ActionButton("导入 Project 选区", "workbench-atlas-import-selection", "yl-secondary",
                () => AddSources(Selection.objects)));
            sourceActions.Add(ActionButton("添加来源", "workbench-atlas-add-source", "yl-secondary", () =>
            {
                if (!_sources.Contains(null))
                {
                    _sources.Add(null);
                    DrawSources();
                }
                _sourceList.Q<ObjectField>("workbench-atlas-source-" + _sources.IndexOf(null))?.Focus();
            }));
            var drop = Styled(Wrapped("从 Project 拖入 Sprite、Texture2D 或文件夹"), "yl-muted");
            drop.name = "workbench-atlas-drop";
            BindSourceDrop(drop, () => DroppedSources().Any(ResourceAtlasGenerator.IsPackable),
                () => AddSources(DroppedSources()));
            body.Add(drop);
            _sourceNotice = Styled(Wrapped(""), "yl-muted");
            _sourceNotice.name = "workbench-atlas-source-notice";
            body.Add(_sourceNotice);
            _sourceList = new VisualElement { name = "workbench-atlas-sources" };
            body.Add(_sourceList);
            _sources.AddRange(Selection.objects.Where(ResourceAtlasGenerator.IsPackable).Distinct());
            DrawSources();

            body.Add(Styled(LiteralLabel("输出与登记"), "yl-card-title", "yl-form-section"));
            var pathRow = Styled(new VisualElement(), "yl-form-row", "yl-form-next");
            body.Add(pathRow);
            _path = Styled(new TextField("图集保存路径") { name = "workbench-atlas-path" }, "yl-form-field");
            pathRow.Add(_path);
            pathRow.Add(ActionButton("浏览…", "workbench-atlas-browse", "yl-secondary", BrowseDirectory));
            _path.RegisterValueChangedCallback(_ =>
            {
                _hasCustomPath = true;
                SuggestAddress();
                ScheduleCheck();
            });

            var identities = _groups.Select(ResourceAddressablesAuthoring.ReadGroupIdentity).ToArray();
            var groupLabels = new List<string> { "选择目标分组" };
            groupLabels.AddRange(identities.Select(item =>
                identities.Count(other => other.Name == item.Name) == 1 && item.Name != groupLabels[0]
                    ? item.Name
                    : $"{item.Name} [{item.Guid}]"));
            int selected = Array.IndexOf(_groups, target);
            if (selected < 0)
            {
                var (saved, isFallback) = ResourceGroupLifecycleEdits.GetDefault(settings);
                selected = isFallback ? -1 : Array.IndexOf(_groups, saved);
            }
            _group = Styled(new ResourceWorkbenchMenu.SelectField<string>("目标分组", groupLabels,
                groupLabels[selected + 1], name => name)
            {
                name = "workbench-atlas-group"
            }, "yl-form-field", "yl-form-next");
            body.Add(_group);
            _publicationWarning = Styled(Wrapped(string.Empty), "yl-warning");
            _publicationWarning.name = "workbench-atlas-publication-warning";
            body.Add(_publicationWarning);
            _group.RegisterValueChangedCallback(_ => Check());

            _address = Styled(new TextField("登记地址")
            {
                name = "workbench-atlas-address",
                tooltip = "运行时用此地址加载图集。默认取文件名，手动修改后保留。"
            }, "yl-form-field", "yl-form-next");
            _address.AddToClassList("yl-modal-initial-focus");
            _address.RegisterValueChangedCallback(_ =>
            {
                _hasCustomAddress = true;
                ScheduleCheck();
            });
            body.Add(_address);
            _status = Styled(Wrapped(string.Empty), "yl-muted");
            _status.name = "workbench-atlas-feedback";
            _status.style.display = DisplayStyle.None;
            _status.focusable = true;
            _status.tabIndex = -1;
            body.Add(_status);

            _impact = Styled(Wrapped("撤销仅取消登记，已创建的图集文件会保留。"), "yl-lifecycle-warning");
            _impact.name = "workbench-atlas-impact";
            Root.Add(_impact);
            var footer = Styled(Toolbar(), "yl-entry-edit-actions");
            _problem = ActionButton("查看问题", "workbench-atlas-problem", "yl-secondary", () =>
            {
                scroll.ScrollTo(_status);
                _status.Focus();
            });
            footer.Add(Styled(_problem, "yl-tool-action"));
            footer.Add(ActionButton("取消", "workbench-atlas-cancel", "yl-secondary", cancel));
            _create = ActionButton("创建图集", "workbench-atlas-submit", "yl-primary", Apply);
            _create.SetEnabled(false);
            footer.Add(_create);
            Root.Add(footer);
            Root.RegisterCallback<AttachToPanelEvent>(_ => _pendingCheck?.Resume());
            Root.RegisterCallback<DetachFromPanelEvent>(_ => _pendingCheck?.Pause());
            SourcesChanged();
        }

        private AddressableAssetGroup TargetGroup => _group.Index > 0 ? _groups[_group.Index - 1] : null;

        private static Object[] DroppedSources()
        {
            var objects = DragAndDrop.objectReferences;
            if (objects.Length > 0)
            {
                return objects;
            }
            return DragAndDrop.paths.Where(path => path.StartsWith("Assets/", StringComparison.Ordinal))
                .Select(AssetDatabase.LoadMainAssetAtPath).ToArray();
        }

        private void AddSources(Object[] selection)
        {
            var supported = selection.Where(ResourceAtlasGenerator.IsPackable).ToArray();
            var incoming = supported.Except(_sources).ToArray();
            foreach (var source in incoming)
            {
                int blank = _sources.FindIndex(value => !value);
                if (blank >= 0)
                {
                    _sources[blank] = source;
                }
                else
                {
                    _sources.Add(source);
                }
            }
            if (incoming.Length > 0)
            {
                DrawSources();
                SourcesChanged();
            }

            int skipped = selection.Length - supported.Length;
            if (selection.Length == 0)
            {
                ShowSourceNotice("请先在 Project 中选择来源，或手动添加。");
            }
            else if (skipped > 0)
            {
                ShowSourceNotice($"已添加 {incoming.Length} 项，跳过 {skipped} 项不支持的选区。");
            }
            else
            {
                ShowSourceNotice(incoming.Length == 0 ? "所选来源已在列表中。" : "");
            }
        }

        private void ShowSourceNotice(string message, bool isError = false)
        {
            _sourceNotice.text = message;
            _sourceNotice.EnableInClassList("yl-error", isError);
            _sourceNotice.EnableInClassList("yl-muted", !isError);
            _sourceNotice.style.display = message.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void DrawSources()
        {
            _sourceList.Clear();
            for (var i = 0; i < _sources.Count; i++)
            {
                AddSourceField(i);
            }
        }

        private void AddSourceField(int index)
        {
            var row = Styled(new VisualElement(), "yl-form-row", "yl-atlas-source-row");
            var field = Styled(new ObjectField()
            {
                name = "workbench-atlas-source-" + index,
                objectType = typeof(Object),
                allowSceneObjects = false
            }, "yl-form-field");
            field.SetValueWithoutNotify(_sources[index]);
            field.RegisterValueChangedCallback(change =>
            {
                if (change.newValue && !ResourceAtlasGenerator.IsPackable(change.newValue))
                {
                    field.SetValueWithoutNotify(change.previousValue);
                    ShowSourceNotice("请选择已保存的 Sprite、Texture2D 或 Project 文件夹。", isError: true);
                    return;
                }
                if (change.newValue && _sources.Contains(change.newValue))
                {
                    field.SetValueWithoutNotify(change.previousValue);
                    ShowSourceNotice("此来源已在列表中。");
                    return;
                }
                _sources[index] = change.newValue;
                SourcesChanged();
            });
            row.Add(field);
            row.Add(ActionButton("移除", "workbench-atlas-remove-source-" + index, "yl-secondary", () =>
            {
                _sources.RemoveAt(index);
                DrawSources();
                SourcesChanged();
                var next = _sources.Count > 0
                    ? (VisualElement)_sourceList.Q<ObjectField>("workbench-atlas-source-" + Math.Min(index, _sources.Count - 1))
                    : Root.Q<Button>("workbench-atlas-add-source");
                next?.Focus();
            }));
            _sourceList.Add(row);
        }

        private void BrowseDirectory()
        {
            var initial = Application.dataPath;
            try
            {
                var typedFolder = Path.GetDirectoryName(_path.value);
                if (!string.IsNullOrEmpty(typedFolder) && AssetDatabase.IsValidFolder(typedFolder.Replace(Path.DirectorySeparatorChar, '/')))
                {
                    initial = Path.GetFullPath(typedFolder);
                }
            }
            catch (ArgumentException)
            {
                // 路径可能尚未输入完整。此时从当前工程的 Assets 目录打开选择器。
            }

            var picked = EditorUtility.OpenFolderPanel("选择图集输出目录", initial, string.Empty);
            if (string.IsNullOrEmpty(picked))
            {
                return;
            }

            var folder = Path.GetFullPath(picked);
            var assets = Path.GetFullPath(Application.dataPath);
            var relative = Path.GetRelativePath(assets, folder).Replace('\\', '/');
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith("../", StringComparison.Ordinal))
            {
                ShowStatus("请选择当前工程 Assets 下的目录。", isError: true);
                return;
            }
            var fileName = FileName();
            if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".spriteatlasv2", StringComparison.Ordinal))
            {
                fileName = ResourceAtlasGenerator.DefaultFileName;
            }
            _hasCustomPath = true;
            _path.value = (relative == "." ? "Assets" : "Assets/" + relative) + "/" + fileName;
        }

        private void SourcesChanged()
        {
            ShowSourceNotice("");
            // 路径和地址分别记录手动修改。自动建议不能触发输入回调，否则第一次建议就会锁住后续更新。
            if (!_hasCustomPath)
            {
                _path.SetValueWithoutNotify(ResourceAtlasGenerator.SuggestNewPath(_sources.Where(value => value).Take(1)));
                SuggestAddress();
            }
            Check();
        }

        private string FileName() => (_path.value ?? "").Replace('\\', '/').Split('/').Last();

        private void SuggestAddress()
        {
            if (!_hasCustomAddress)
            {
                string name = FileName();
                int extension = name.LastIndexOf('.');
                _address.SetValueWithoutNotify(extension < 0 ? name : name.Substring(0, extension));
            }
        }

        internal void ScheduleCheck()
        {
            // 文件夹预检会枚举精灵，连续输入时只检查最后一次，等待期间禁止提交。
            _create.SetEnabled(false);
            ShowStatus("正在检查…");
            _pendingCheck?.Pause();
            _pendingCheck = Root.schedule.Execute(Check).StartingIn(120);
        }

        private void UpdatePublicationWarning()
        {
            var group = TargetGroup;
            var reason = group ? ResourceAddressablesAuthoring.GetAddressPublicationBlock(group) : null;
            _publicationWarning.text = reason == null ? string.Empty : reason + "。按地址加载图集需要发布地址键。";
            _publicationWarning.style.display = reason == null ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void Check()
        {
            _pendingCheck?.Pause();
            _pendingCheck = null;
            _create.SetEnabled(false);
            UpdatePublicationWarning();
            bool isAtlasV2Enabled = ResourceAtlasGenerator.IsSpriteAtlasV2Enabled;
            _requirement.style.display = isAtlasV2Enabled ? DisplayStyle.None : DisplayStyle.Flex;
            bool hasSources = isAtlasV2Enabled && _sources.Any(value => value);
            _impact.style.display = hasSources ? DisplayStyle.Flex : DisplayStyle.None;
            if (!hasSources)
            {
                ShowStatus(string.Empty);
                return;
            }
            try
            {
                var group = TargetGroup;
                if (!ResourceEntryEdits.IsAtlasTarget(_settings, group))
                {
                    throw new InvalidOperationException("请选择当前设置中的可写分组。");
                }
                var packables = ResourceAtlasGenerator.ValidateCreate(
                    _path.value, _sources.Where(value => value), group, _address.value);
                _create.SetEnabled(true);
                ShowStatus($"{packables.Length} 项有效来源。");
            }
            catch (Exception error) when (IsAuthoringError(error))
            {
                ShowStatus(error.Message, isError: true);
            }
        }

        private void Apply()
        {
            _create.SetEnabled(false);
            var group = TargetGroup;
            string guid;
            try
            {
                // 向导打开期间可能发生分组变更。这里重查目标归属，Create 再用当前来源和输出路径做完整校验。
                if (!ResourceEntryEdits.IsAtlasTarget(_settings, group))
                {
                    throw new InvalidOperationException("目标分组已变化，请重新检查。");
                }
                var atlas = ResourceAtlasGenerator.Create(
                    _path.value, _sources.Where(value => value), group, _address.value);
                guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(atlas));
            }
            catch (Exception error) when (IsAuthoringError(error))
            {
                Check();
                ShowStatus(error.Message, isError: true);
                return;
            }
            _created(group, guid);
        }

        private void ShowStatus(string text, bool isError = false)
        {
            _status.text = text;
            _status.EnableInClassList("yl-error", isError);
            _status.EnableInClassList("yl-muted", !isError);
            _status.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
            _problem.style.display = isError ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private static Button ActionButton(string caption, string id, string style, Action action)
        {
            var button = Button(caption, style, action);
            button.name = id;
            return button;
        }

        private static bool IsAuthoringError(Exception error) =>
            error is ArgumentException || error is InvalidOperationException || error is IOException ||
            error is UnauthorizedAccessException || error is UnityException;
    }
}

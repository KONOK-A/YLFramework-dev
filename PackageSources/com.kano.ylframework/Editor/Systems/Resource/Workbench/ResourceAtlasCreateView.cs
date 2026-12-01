using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;

namespace YLFramework.Editor.Resource
{
    internal sealed class ResourceAtlasCreateView
    {
        private const string DefaultFileName = "NewSpriteAtlas.spriteatlasv2";
        private readonly AddressableAssetSettings _settings;
        private readonly AddressableAssetGroup[] _groups;
        private readonly List<Object> _sources = new();
        private readonly Action<AddressableAssetGroup, string> _created;
        private readonly VisualElement _sourceList;
        private readonly DropdownField _group;
        private readonly TextField _address;
        private readonly TextField _path;
        private readonly Label _status;
        private readonly Button _create;

        internal static VisualElement Create(AddressableAssetSettings settings, AddressableAssetGroup target,
            Action<AddressableAssetGroup, string> created, Action cancel) =>
            new ResourceAtlasCreateView(settings, target, created, cancel).Root;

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
            Root.Add(Styled(LiteralLabel("创建图集"), "yl-card-title", "yl-entry-edit-title"));
            var scroll = Styled(new ScrollView(), "yl-entry-edit-scroll");
            Root.Add(scroll);
            var body = Styled(new VisualElement(), "yl-entry-edit-content");
            scroll.Add(body);

            body.Add(Styled(Wrapped("选用 Sprite、Texture2D 或文件夹作为图集来源。"), "yl-muted"));
            var sourceActions = Toolbar();
            body.Add(sourceActions);
            sourceActions.Add(ActionButton("使用 Project 选区", "workbench-atlas-import-selection", "yl-secondary", AddSelection));
            sourceActions.Add(ActionButton("添加来源", "workbench-atlas-add-source", "yl-secondary", () =>
            {
                _sources.Add(null);
                DrawSources();
                InvalidatePreview();
                _sourceList.Q<ObjectField>("workbench-atlas-source-" + (_sources.Count - 1))?.Focus();
            }));
            _sourceList = new VisualElement { name = "workbench-atlas-sources" };
            body.Add(_sourceList);
            _sources.Add(null);
            DrawSources();

            var identities = _groups.Select(ResourceAddressablesAuthoring.ReadGroupIdentity).ToArray();
            var groupLabels = new List<string> { "选择目标分组" };
            groupLabels.AddRange(identities.Select(item =>
                identities.Count(other => other.Name == item.Name) == 1 && item.Name != groupLabels[0]
                    ? item.Name
                    : $"{item.Name} [{item.Guid}]"));
            var defaultGroupIndex = Array.IndexOf(_groups, target);
            _group = Styled(new DropdownField("目标分组", groupLabels, defaultGroupIndex + 1) { name = "workbench-atlas-group" }, "yl-page-field");
            body.Add(_group);
            _group.RegisterValueChangedCallback(_ => InvalidatePreview());

            _address = TextInput(body, "资源地址", "workbench-atlas-address");
            _path = TextInput(body, "输出路径", "workbench-atlas-path");
            _path.SetValueWithoutNotify("Assets/" + DefaultFileName);
            var pathActions = Toolbar();
            body.Add(pathActions);
            pathActions.Add(ActionButton("浏览目录…", "workbench-atlas-browse", "yl-secondary", BrowseDirectory));
            _status = Styled(Wrapped(string.Empty), "yl-muted");
            _status.name = "workbench-atlas-feedback";
            _status.style.display = DisplayStyle.None;
            body.Add(_status);

            var footer = Styled(Toolbar(), "yl-entry-edit-actions");
            footer.Add(ActionButton("取消", "workbench-atlas-cancel", "yl-secondary", cancel));
            footer.Add(ActionButton("检查图集", "workbench-atlas-recheck", "yl-secondary", Check));
            _create = ActionButton("创建图集", "workbench-atlas-submit", "yl-primary", Apply);
            _create.SetEnabled(false);
            footer.Add(_create);
            Root.Add(footer);
            Root.RegisterCallback<AttachToPanelEvent>(_ => Root.schedule.Execute(() => _address.Focus()));
        }

        private AddressableAssetGroup TargetGroup => _group.index > 0 ? _groups[_group.index - 1] : null;

        private void AddSelection()
        {
            var selection = Selection.objects;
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
                InvalidatePreview();
            }

            int skipped = selection.Length - supported.Length;
            if (selection.Length == 0)
            {
                ShowStatus("请先在 Project 中选择来源，或手动添加。");
            }
            else if (skipped != 0)
            {
                ShowStatus($"已添加 {incoming.Length} 项，跳过 {skipped} 项不支持的选区。");
            }
            else if (incoming.Length == 0)
            {
                ShowStatus("所选来源已在列表中。");
            }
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
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            var field = Styled(new ObjectField("来源 " + (index + 1))
            {
                name = "workbench-atlas-source-" + index,
                objectType = typeof(Object),
                allowSceneObjects = false
            }, "yl-page-field");
            field.style.minWidth = 0;
            field.style.flexGrow = 1;
            field.SetValueWithoutNotify(_sources[index]);
            field.RegisterValueChangedCallback(change =>
            {
                if (change.newValue && !ResourceAtlasGenerator.IsPackable(change.newValue))
                {
                    field.SetValueWithoutNotify(change.previousValue);
                    ShowStatus("请选择已保存的 Sprite、Texture2D 或 Project 文件夹。", isError: true);
                    return;
                }
                if (change.newValue && _sources.Contains(change.newValue))
                {
                    field.SetValueWithoutNotify(change.previousValue);
                    ShowStatus("此来源已在列表中。");
                    return;
                }
                _sources[index] = change.newValue;
                InvalidatePreview();
            });
            row.Add(field);
            row.Add(ActionButton("移除", "workbench-atlas-remove-source-" + index, "yl-secondary", () =>
            {
                _sources.RemoveAt(index);
                DrawSources();
                InvalidatePreview();
            }));
            _sourceList.Add(row);
        }

        private TextField TextInput(VisualElement container, string caption, string id)
        {
            var field = Styled(new TextField(caption) { name = id }, "yl-page-field");
            field.RegisterValueChangedCallback(_ => InvalidatePreview());
            container.Add(field);
            return field;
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
            var fileName = Path.GetFileName(_path.value);
            if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".spriteatlasv2", StringComparison.Ordinal))
            {
                fileName = DefaultFileName;
            }
            _path.value = (relative == "." ? "Assets" : "Assets/" + relative) + "/" + fileName;
        }

        private void Check()
        {
            InvalidatePreview();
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
                ShowStatus($"检查通过 · {packables.Length} 项来源。撤销可取消条目登记，已创建的 .spriteatlasv2 文件会保留。");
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
                ShowStatus(error.Message, isError: true);
                return;
            }
            _created(group, guid);
        }

        private void InvalidatePreview()
        {
            _create.SetEnabled(false);
            _status.style.display = DisplayStyle.None;
        }

        private void ShowStatus(string text, bool isError = false)
        {
            _status.text = text;
            _status.EnableInClassList("yl-error", isError);
            _status.EnableInClassList("yl-muted", !isError);
            _status.style.display = DisplayStyle.Flex;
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

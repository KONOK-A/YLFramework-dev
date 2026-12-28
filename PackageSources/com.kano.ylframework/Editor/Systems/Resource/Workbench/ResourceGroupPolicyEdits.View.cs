using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using CompressionMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundleCompressionMode;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;

namespace YLFramework.Editor.Resource
{
    internal static partial class ResourceGroupPolicyEdits
    {
        internal sealed class ViewState
        {
            private readonly Dictionary<(string Settings, string Group), Draft> _drafts = new();

            internal Draft GetDraft((string Settings, string Group) key) =>
                _drafts.TryGetValue(key, out var draft) ? draft : null;

            internal void UpdateDraft((string Settings, string Group) key, Draft draft)
            {
                if (draft != null && draft.HasChanges)
                {
                    _drafts[key] = draft;
                }
                else
                {
                    _drafts.Remove(key);
                }
            }
        }

        internal static void RefreshView(VisualElement view) =>
            (view?.userData as Action)?.Invoke();

        internal static VisualElement CreateView(AddressableAssetGroup group, Action applied,
            Action setDefault = null, Action deleteGroup = null, ViewState state = null,
            AddressableAssetSettings settings = null, Action renameGroup = null)
        {
            state ??= new ViewState();
            settings = settings ? settings : ReadGroupSettings(group);
            var draftKey = (AssetIdentity(settings), AssetIdentity(group));
            var view = new VisualElement { name = "group-policy" };
            view.AddToClassList("yl-policy-view");
            var toolbar = new VisualElement { name = "group-policy-toolbar" };
            toolbar.AddToClassList("yl-policy-toolbar");
            view.Add(toolbar);
            var header = new VisualElement();
            header.AddToClassList("yl-policy-header");
            toolbar.Add(header);
            var heading = new VisualElement();
            heading.AddToClassList("yl-policy-heading");
            header.Add(heading);
            var groupTitle = new Label { name = "group-policy-title", enableRichText = false, focusable = true, tabIndex = -1 };
            groupTitle.AddToClassList("yl-policy-title");
            heading.Add(groupTitle);
            var badges = new VisualElement();
            badges.AddToClassList("yl-policy-badges");
            toolbar.Add(badges);
            var buildStatus = new Label { name = "group-policy-build-status" };
            buildStatus.AddToClassList("yl-group-status");
            badges.Add(buildStatus);
            var readOnlyBadge = new Label("只读") { name = "group-policy-readonly" };
            readOnlyBadge.AddToClassList("yl-group-status");
            readOnlyBadge.AddToClassList("yl-group-status-readonly");
            badges.Add(readOnlyBadge);
            var defaultBadge = new Label { name = "group-policy-default-badge" };
            defaultBadge.AddToClassList("yl-group-status");
            defaultBadge.AddToClassList("yl-group-status-default");
            badges.Add(defaultBadge);
            var renameButton = StyledButton("重命名分组…", renameGroup, "yl-secondary");
            renameButton.name = "group-policy-rename";
            renameButton.AddToClassList("yl-policy-rename");
            renameButton.AddToClassList("yl-tool-action");
            header.Add(renameButton);

            var pending = Help("");
            pending.name = "group-policy-pending";
            pending.focusable = true;
            toolbar.Add(pending);
            var policyActions = new VisualElement { name = "group-policy-actions" };
            policyActions.AddToClassList("yl-detail-actions");
            toolbar.Add(policyActions);
            var applyButton = StyledButton("应用分组策略", null, "yl-primary");
            applyButton.name = "group-policy-apply";
            policyActions.Add(applyButton);
            var discardButton = StyledButton("放弃更改", null, "yl-secondary");
            discardButton.name = "group-policy-discard";
            policyActions.Add(discardButton);
            var saveRow = new VisualElement();
            saveRow.AddToClassList("yl-detail-actions");
            toolbar.Add(saveRow);
            var saveCount = new Label { name = "group-policy-save-count" };
            saveCount.AddToClassList("yl-muted");
            saveRow.Add(saveCount);
            var saveButton = StyledButton("保存资源配置", null, "yl-secondary");
            saveButton.name = "group-policy-save";
            saveButton.tooltip = "仅将当前分组 Schema 中已应用的策略写入磁盘。";
            saveRow.Add(saveButton);
            var storageStatus = Help("");
            storageStatus.name = "group-policy-storage";
            toolbar.Add(storageStatus);
            var storageFiles = new Foldout { name = "group-policy-storage-files", value = false };
            var storagePaths = Help("");
            storagePaths.name = "group-policy-storage-paths";
            storageFiles.Add(storagePaths);
            var status = Help("");
            status.name = "group-policy-result";
            toolbar.Add(status);

            var scroll = new ScrollView { name = "group-policy-scroll" };
            scroll.AddToClassList("yl-policy-scroll");
            scroll.contentContainer.AddToClassList("yl-detail-body");
            view.Add(scroll);
            var groupActions = new VisualElement { name = "group-policy-lifecycle" };
            groupActions.AddToClassList("yl-card");
            var actions = new VisualElement();
            actions.AddToClassList("yl-detail-actions");
            var defaultButton = StyledButton("设为默认分组…", setDefault, "yl-secondary");
            defaultButton.name = "group-policy-set-default";
            var deleteButton = StyledButton("删除分组…", deleteGroup, "yl-danger");
            deleteButton.name = "group-policy-delete";
            groupActions.Add(actions);
            actions.Add(defaultButton);
            actions.Add(deleteButton);

            Draft draft = null;
            Action<bool> refreshFields = null;
            Action refreshPaths = null;
            ResourceConfigurationSave.Result savePreview = null;
            applyButton.clicked += Apply;
            discardButton.clicked += Discard;
            saveButton.clicked += Save;
            view.userData = (Action)Refresh;
            Render();
            return view;

            void Render(string message = null)
            {
                scroll.Clear();
                refreshFields = null;
                refreshPaths = null;
                var policyCard = AddCard("路径与打包", "workbench-help-packing",
                    "路径模板成对设置构建输出和运行时加载位置，实际值由当前 Profile 决定。" +
                    "按资源一起加载和更新的频率选择分包方式，再根据下载体积和加载开销选择压缩方式。关闭参与内容构建可将整组排除在正式内容之外。");
                policyCard.Add(storageFiles);
                try
                {
                    draft = state.GetDraft(draftKey) ?? new Draft(group);
                }
                catch (InvalidOperationException error)
                {
                    draft = null;
                    policyCard.Add(Help(error.Message));
                    AddInspectorButton(policyCard);
                    scroll.Add(groupActions);
                    RefreshControls();
                    Show(message);
                    return;
                }

                var values = new VisualElement();
                policyCard.Add(values);
                AddPathControls(values, policyCard);

                var packing = new YLEditorMenu.SelectField<PackingMode>("打包方式",
                    new List<PackingMode> { PackingMode.PackTogether, PackingMode.PackSeparately, PackingMode.PackTogetherByLabel },
                    draft.Packing, PackingLabel)
                {
                    name = "group-policy-packing",
                    tooltip = "合包时，场景与其他资源各自成包。按条目单独打包便于独立下载或更新，文件夹及其成员视为一个条目。" +
                        "按标签组合打包根据完整的标签集合分包。"
                };
                packing.RegisterValueChangedCallback(change =>
                {
                    draft.Packing = change.newValue;
                    InputChanged();
                });
                packing.AddToClassList("yl-policy-field");
                values.Add(packing);

                var compression = new YLEditorMenu.SelectField<CompressionMode>("压缩方式",
                    new List<CompressionMode> { CompressionMode.LZ4, CompressionMode.LZMA, CompressionMode.Uncompressed },
                    draft.Compression, CompressionLabel)
                {
                    name = "group-policy-compression",
                    tooltip = "LZ4 按块解压，适合频繁加载。LZMA 通常使下载包更小，需要整包解压。" +
                        "继承官方默认设置时，以构建报告中的压缩方式为准。"
                };
                compression.RegisterValueChangedCallback(change =>
                {
                    draft.Compression = change.newValue;
                    InputChanged();
                });
                compression.AddToClassList("yl-policy-field");
                values.Add(compression);

                if (draft.InheritsDefaults)
                {
                    compression.SetEnabled(draft.OverrideDefaults);
                    const string OverrideNote = "应用后使用本组设置。";
                    var inherited = Help(draft.OverrideDefaults ? OverrideNote :
                        "继承平台与路径默认值。上方为已存选项，实际压缩方式见构建报告。");
                    values.Add(inherited);
                    if (draft.CanOverrideDefaults)
                    {
                        Button overrideButton = null;
                        overrideButton = StyledButton("改用本组设置…", () =>
                        {
                            if (!EditorUtility.DisplayDialog("改用本组设置",
                                "应用后会关闭默认继承，并把当前平台上生效的资源包缓存、清理方式、CRC、命名及下载选项保存在这个组中。切换平台或路径后，这些值将继续使用本组设置。",
                                "继续编辑", "取消"))
                            {
                                return;
                            }

                            try
                            {
                                draft.UseGroupCompression();
                                compression.SetEnabled(true);
                                overrideButton.SetEnabled(false);
                                inherited.text = OverrideNote;
                                refreshPaths();
                                InputChanged();
                            }
                            catch (InvalidOperationException error)
                            {
                                inherited.text = error.Message;
                            }
                        }, "yl-secondary");
                        overrideButton.SetEnabled(!draft.OverrideDefaults);
                        values.Add(overrideButton);
                    }
                }

                AddToggle(values, "参与内容构建", "group-policy-in-build", draft.InBuild,
                    "关闭后，正式内容构建会跳过此组，生成常量时也会跳过此组的地址和标签。",
                    selected => draft.InBuild = selected, InputChanged);

                var catalog = AddCard("Catalog 发布键", "workbench-help-keys",
                    "选择正式 Catalog 发布的查询键。按地址加载需要地址键，AssetReference 需要 GUID 键，按标签查询或批量加载需要标签键。",
                    focusName: "group-policy-catalog-keys");
                var catalogValues = new VisualElement();
                catalog.Add(catalogValues);
                AddToggle(catalogValues, "发布地址", "group-policy-address-key", draft.AddressKey,
                    "让正式 Catalog 支持按此组条目的字符串地址加载。关闭后，生成常量时也会跳过这些地址。",
                    selected => draft.AddressKey = selected, InputChanged);
                AddToggle(catalogValues, "发布 GUID", "group-policy-guid-key", draft.GuidKey,
                    "让正式 Catalog 支持按资产 GUID 查找。使用 AssetReference 加载此组条目时请开启。",
                    selected => draft.GuidKey = selected, InputChanged);
                AddToggle(catalogValues, "发布标签", "group-policy-label-key", draft.LabelKey,
                    "让按标签查询或批量加载能够命中此组条目。关闭后，生成常量时也会跳过此组提供的标签。",
                    selected => draft.LabelKey = selected, InputChanged);
#if YL_ADDRESSABLES_5
                AddToggle(catalogValues, "发布文件夹键", "group-policy-folder-key", draft.FolderKey,
                    "将文件夹的地址发布为共享键，用于查询该文件夹的条目。",
                    selected => draft.FolderKey = selected, InputChanged);
                AddToggle(catalogValues, "发布文件夹中的单项地址", "group-policy-folder-child-address", draft.FolderChildAddress,
                    "发布文件夹键时，仍为继承条目保留单项地址。还需要开启地址键发布。",
                    selected => draft.FolderChildAddress = selected, InputChanged);
#endif
                AddInspectorButton(groupActions);
                scroll.Add(groupActions);
                refreshFields = editable =>
                {
                    values.SetEnabled(editable);
                    catalogValues.SetEnabled(editable);
                };

                RefreshControls();
                Show(message);
            }

            void AddPathControls(VisualElement values, VisualElement policyCard)
            {
                var pathChoices = new List<PathTemplate> { PathTemplate.Local, PathTemplate.Remote };
                if (draft.ContainsCustomPath)
                {
                    pathChoices.Insert(0, PathTemplate.Existing);
                }

                var path = new YLEditorMenu.SelectField<PathTemplate>("路径模板", pathChoices, draft.Path, PathLabel)
                {
                    name = "group-policy-path",
                    tooltip = "成对选择本地或远端的构建输出与加载路径，实际值由当前 Profile 决定。选择保留当前自定义组合可沿用原路径变量。"
                };
                path.AddToClassList("yl-policy-field");
                values.Add(path);

                // 路径详情在可编辑字段之外，只读分组也能展开核对。
                var pathNote = Help("");
                pathNote.name = "group-policy-path-note";
                policyCard.Add(pathNote);
                var details = new Foldout
                {
                    name = "group-policy-path-details",
                    text = "构建与加载路径",
                    value = draft.Path == PathTemplate.Existing
                };
                policyCard.Add(details);
                var pathBlock = new VisualElement { name = "group-policy-paths" };
                pathBlock.AddToClassList("yl-policy-path-block");
                details.Add(pathBlock);
                var buildTitle = AddPathLabel("group-policy-build-path-title", "yl-policy-path-title");
                var buildValue = AddPathLabel("group-policy-build-path-value", "yl-policy-path-value");
                var loadTitle = AddPathLabel("group-policy-load-path-title", "yl-policy-path-title");
                var loadValue = AddPathLabel("group-policy-load-path-value", "yl-policy-path-value");
                var resolve = StyledButton("解析当前 Profile 路径", () => ShowPaths(evaluate: true), "yl-secondary");
                resolve.name = "group-policy-resolve-paths";
                details.Add(resolve);
                refreshPaths = () => ShowPaths(evaluate: false);
                refreshPaths();

                path.RegisterValueChangedCallback(change =>
                {
                    draft.Path = change.newValue;
                    if (draft.Path == PathTemplate.Existing)
                    {
                        details.value = true;
                    }
                    refreshPaths();
                    InputChanged();
                });

                Label AddPathLabel(string name, string styleClass)
                {
                    var label = new Label { name = name, enableRichText = false };
                    label.AddToClassList(styleClass);
                    pathBlock.Add(label);
                    return label;
                }

                void ShowPaths(bool evaluate)
                {
                    try
                    {
                        var paths = draft.DescribePaths(evaluate);
                        pathBlock.style.display = paths.Error == null ? DisplayStyle.Flex : DisplayStyle.None;
                        buildTitle.text = PathTitle("构建路径", paths.Build.Variable);
                        buildValue.text = paths.Build.Value;
                        loadTitle.text = PathTitle("加载路径", paths.Load.Variable);
                        loadValue.text = paths.Load.Value;
                        SetPathNote(paths.HasMissingValue ? "构建或加载路径未配置，请核对当前 Profile。" : paths.Error);
                    }
                    catch (Exception error)
                    {
                        pathBlock.style.display = DisplayStyle.None;
                        SetPathNote("路径读取失败：" + error.Message);
                    }
                }

                void SetPathNote(string error)
                {
                    if (error != null && pathNote.text != error)
                    {
                        details.value = true;
                    }
                    bool mayChangeDefaults = draft.InheritsDefaults && !draft.OverrideDefaults && draft.HasPathChange;
                    pathNote.text = error ?? (mayChangeDefaults ? "路径切换也可能改变缓存、CRC 和资源包命名的默认值。" : "");
                    pathNote.style.display = string.IsNullOrEmpty(pathNote.text) ? DisplayStyle.None : DisplayStyle.Flex;
                }
            }

            void InputChanged()
            {
                state.UpdateDraft(draftKey, draft);
                Show(null);
                RefreshControls(refreshSave: false);
            }

            void Refresh()
            {
                // 仅在没有待应用改动时自动重读。已有草稿过期时保留用户输入，由 RefreshControls 禁止提交。
                if (draft == null || (!draft.HasChanges && !draft.IsCurrent()))
                {
                    Render();
                    return;
                }

                RefreshControls();
                if (!draft.HasChanges)
                {
                    refreshPaths?.Invoke();
                }
            }

            void RefreshControls(bool refreshSave = true)
            {
                var focused = view.focusController?.focusedElement as VisualElement;
                bool hadActionFocus = focused != null && (focused == applyButton || focused == discardButton ||
                    focused == saveButton);
                bool hasChanges = draft?.HasChanges == true;
                bool isForGroup = draft != null && draft.IsFor(settings, group);
                bool readOnly = !isForGroup || draft.IsReadOnly;
                bool isCurrent = isForGroup && draft.IsCurrent();
                bool canApply = hasChanges && isCurrent && !readOnly;
                refreshFields?.Invoke(isCurrent && !readOnly);
                readOnlyBadge.style.display = readOnly ? DisplayStyle.Flex : DisplayStyle.None;
                pending.text = isCurrent ? "有待应用更改" :
                    "分组策略或构建环境已变化。放弃草稿后可重新读取。";
                pending.style.display = hasChanges ? DisplayStyle.Flex : DisplayStyle.None;
                applyButton.style.display = canApply ? DisplayStyle.Flex : DisplayStyle.None;
                applyButton.SetEnabled(canApply);
                discardButton.text = isCurrent ? "放弃更改" : "放弃草稿并重新读取";
                discardButton.style.display = hasChanges ? DisplayStyle.Flex : DisplayStyle.None;
                discardButton.SetEnabled(hasChanges);
                if (refreshSave)
                {
                    RefreshTitle();
                    var schema = group ? FindStandardSchema(group) : null;
                    savePreview = ResourceConfigurationSave.InspectPolicy(settings, schema);
                    storageStatus.text = string.Join("\n", savePreview.Blocked);
                    storageStatus.style.display = savePreview.Blocked.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                    storageFiles.text = $"待保存文件（{savePreview.Pending.Count}）";
                    saveCount.text = $"待保存 {savePreview.Pending.Count} 个文件";
                    storagePaths.text = string.Join("\n", savePreview.Pending);
                    storageFiles.style.display = savePreview.Pending.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                }

                bool canSave = savePreview?.Pending.Count > 0;
                saveRow.style.display = canSave ? DisplayStyle.Flex : DisplayStyle.None;
                saveButton.SetEnabled(canSave);
                policyActions.style.display = hasChanges ? DisplayStyle.Flex : DisplayStyle.None;
                if (hadActionFocus && (focused.style.display.value == DisplayStyle.None || !focused.enabledInHierarchy))
                {
                    if (canSave)
                    {
                        saveButton.Focus();
                    }
                    else
                    {
                        groupTitle.Focus();
                    }
                }
            }

            void Apply()
            {
                if (draft?.HasChanges != true)
                {
                    return;
                }

                if (!draft.IsFor(settings, group))
                {
                    RefreshControls();
                    Show("分组归属已变化。");
                    return;
                }

                try
                {
                    if (draft.Apply())
                    {
                        state.UpdateDraft(draftKey, null);
                        Render(draft.NotificationWarning);
                        applied?.Invoke();
                    }
                }
                catch (InvalidOperationException error)
                {
                    RefreshControls();
                    Show(error.Message);
                }
            }

            void Discard()
            {
                state.UpdateDraft(draftKey, null);
                Render("已放弃策略草稿。");
            }

            void Save()
            {
                if (savePreview == null || savePreview.Pending.Count == 0)
                {
                    return;
                }

                // 保存只处理已应用且列在预览中的资产。表单中尚未应用的选项仍由草稿持有。
                var result = ResourceConfigurationSave.Save(savePreview);
                var messages = result.Saved.Select(path => "已保存分组策略 · " + path).Concat(result.Blocked).ToArray();
                RefreshControls();
                Show(messages.Length == 0 ? "没有需要保存的分组策略。" : string.Join("\n", messages));
                if (result.Saved.Count > 0)
                {
                    applied?.Invoke();
                }
            }

            void Show(string text)
            {
                status.text = text;
                status.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
            }

            void RefreshTitle()
            {
                var name = ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name;
                groupTitle.text = string.IsNullOrEmpty(name) ? "未命名分组" : name;

                var schema = group ? group.GetSchema<BundledAssetGroupSchema>() : null;
                bool inBuild = ResourceAddressablesAuthoring.IsGroupIncludedInBuild(group, schema);
                bool schemaEnabled = ResourceAddressablesAuthoring.IsBundleSchemaEnabled(schema);
                buildStatus.text = inBuild ? (schemaEnabled ? "参与构建" : "打包规则未启用") : "已排除";
                buildStatus.EnableInClassList("yl-group-status-success", inBuild && schemaEnabled);
                buildStatus.EnableInClassList("yl-group-status-warning", !inBuild || !schemaEnabled);
                buildStatus.style.display = schema ? DisplayStyle.Flex : DisplayStyle.None;

                var currentDefault = ResourceGroupLifecycleEdits.GetDefault(settings);
                var defaultLabel = ResourceWorkbenchQuery.GetDefaultLabel(group, currentDefault);
                defaultBadge.text = defaultLabel;
                defaultBadge.style.display = defaultLabel == null ? DisplayStyle.None : DisplayStyle.Flex;

                var manageable = ResourceGroupLifecycleEdits.CanManage(settings, group);
                var isEffectiveDefault = defaultLabel != null;
                var canShowSetDefault = manageable && setDefault != null &&
                    (!isEffectiveDefault || currentDefault.IsFallback);
                var canShowDelete = manageable && deleteGroup != null;
                bool canShowRename = renameGroup != null && ResourceGroupLifecycleEdits.CanRename(settings, group);
                renameButton.style.display = canShowRename ? DisplayStyle.Flex : DisplayStyle.None;
                renameButton.SetEnabled(canShowRename);
                defaultButton.style.display = canShowSetDefault ? DisplayStyle.Flex : DisplayStyle.None;
                deleteButton.style.display = canShowDelete ? DisplayStyle.Flex : DisplayStyle.None;
                deleteButton.SetEnabled(canShowDelete && !isEffectiveDefault);
                deleteButton.tooltip = isEffectiveDefault ? "请先将另一个分组设为默认分组。" : "取消此分组的 Addressables 登记。";
                actions.style.display = canShowSetDefault || canShowDelete ? DisplayStyle.Flex : DisplayStyle.None;
                groupActions.style.display = canShowSetDefault || canShowDelete || group ? DisplayStyle.Flex : DisplayStyle.None;
            }

            VisualElement AddCard(string title, string helpName, string description, string focusName = null)
            {
                var card = new VisualElement();
                card.AddToClassList("yl-card");
                var heading = new Label(title);
                if (focusName != null)
                {
                    heading.name = focusName;
                    heading.focusable = true;
                    heading.tabIndex = -1;
                }
                heading.AddToClassList("yl-card-title");
                card.Add(heading);
                YLEditorFeedback.AddSectionHelp(card, heading, helpName, description);
                scroll.Add(card);
                return card;
            }

            void AddInspectorButton(VisualElement card)
            {
                if (card.Q<Button>("group-policy-select-group") != null || !group)
                {
                    return;
                }

                var inspector = StyledButton("在项目中选中分组", () =>
                {
                    if (group)
                    {
                        Selection.activeObject = group;
                        EditorGUIUtility.PingObject(group);
                    }
                }, "yl-secondary");
                inspector.name = "group-policy-select-group";
                inspector.AddToClassList("yl-tool-action");
                card.Add(inspector);
            }
        }

        private static string AssetIdentity(UnityEngine.Object asset)
        {
            if (!asset)
            {
                return string.Empty;
            }

            return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long fileId)
                ? guid + "/" + fileId
                : asset.GetInstanceID().ToString();
        }

        private static void AddToggle(VisualElement container, string text, string name, bool value,
            string tooltip, Action<bool> changed, Action inputChanged)
        {
            var toggle = new Toggle { text = text, name = name, value = value, tooltip = tooltip };
            toggle.RegisterValueChangedCallback(change =>
            {
                changed(change.newValue);
                inputChanged();
            });
            container.Add(toggle);
        }

        private static Button StyledButton(string text, Action click, string className)
        {
            var button = new Button(click) { text = text };
            button.AddToClassList(className);
            return button;
        }

        private static Label Help(string text)
        {
            var label = new Label(text);
            label.AddToClassList("yl-muted");
            label.AddToClassList("yl-policy-note");
            label.enableRichText = false;
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        private static string PathTitle(string title, string variable) =>
            string.IsNullOrEmpty(variable) ? title : title + " · " + variable;

        internal static string DescribeTarget(AddressableAssetGroup group, bool hasLabels)
        {
            if (!group)
            {
                return ReferenceEquals(group, null) ? "" : "分组已失效，请重新选择。";
            }

            try
            {
                var policy = new Draft(group);
                var location = policy.ContainsCustomPath ? "自定义路径" : PathLabel(policy.Path);
                var settings = ReadGroupSettings(group);
                var profileId = ReadActiveProfileId(settings);
                if (string.IsNullOrEmpty(profileId) ||
                    string.IsNullOrEmpty(settings.profileSettings.GetProfileName(profileId)))
                {
                    location = "路径未知（缺少活动 Profile）";
                }
                var summary = $"{location} · {PackingLabel(policy.Packing)} · {CompressionLabel(policy.Compression)}";
                if (!policy.InBuild)
                {
                    return summary + " · 已排除出构建";
                }
                if (!ResourceAddressablesAuthoring.IsBundleSchemaEnabled(group.GetSchema<BundledAssetGroupSchema>()))
                {
                    return summary + " · 打包规则已禁用";
                }
                if (!policy.AddressKey)
                {
                    summary += " · 不发布地址";
                }
                if (hasLabels && !policy.LabelKey)
                {
                    summary += " · 不发布标签";
                }
                return summary;
            }
            catch (InvalidOperationException error)
            {
                return "策略未知 · " + error.Message;
            }
        }

        internal static string PathLabel(PathTemplate value)
        {
            return value switch
            {
                PathTemplate.Local => "本地",
                PathTemplate.Remote => "远端",
                _ => "保留当前自定义组合"
            };
        }

        internal static string PackingLabel(PackingMode value)
        {
            return value switch
            {
                PackingMode.PackTogether => "合包",
                PackingMode.PackSeparately => "按条目单独打包",
                PackingMode.PackTogetherByLabel => "按标签组合打包",
                _ => "未知"
            };
        }

        private static string CompressionLabel(CompressionMode value)
        {
            return value switch
            {
                CompressionMode.LZ4 => "LZ4",
                CompressionMode.LZMA => "LZMA",
                CompressionMode.Uncompressed => "不压缩",
                _ => "未知"
            };
        }
    }
}

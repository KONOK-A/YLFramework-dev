using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine.UIElements;
using CompressionMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundleCompressionMode;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;

namespace YLFramework.Editor.Resource
{
    internal static partial class ResourceGroupPolicyEdits
    {
        internal static void RefreshView(VisualElement view) =>
            (view?.userData as Action)?.Invoke();

        internal static VisualElement CreateView(AddressableAssetGroup group, Action applied,
            Action setDefault = null, Action deleteGroup = null)
        {
            var view = new VisualElement { name = "group-policy" };
            view.AddToClassList("yl-policy-view");
            var heading = new VisualElement();
            heading.AddToClassList("yl-policy-heading");
            var groupTitle = new Label { name = "group-policy-title", enableRichText = false };
            groupTitle.AddToClassList("yl-policy-title");
            heading.Add(groupTitle);
            var badges = new VisualElement();
            badges.AddToClassList("yl-policy-badges");
            heading.Add(badges);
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

            Render();
            return view;

            void Render(string message = null)
            {
                view.Clear();
                view.userData = (Action)(() => Render());
                RefreshTitle();
                view.Add(heading);
                var policyCard = AddCard("路径与打包");
                Draft draft;
                try
                {
                    draft = new Draft(group);
                }
                catch (InvalidOperationException error)
                {
                    buildStatus.style.display = DisplayStyle.None;
                    readOnlyBadge.style.display = DisplayStyle.Flex;
                    policyCard.Add(Help(error.Message));
                    AddInspectorButton(policyCard);
                    view.Add(groupActions);
                    return;
                }

                var values = new VisualElement();
                policyCard.Add(values);

                var pathChoices = new List<PathTemplate> { PathTemplate.Local, PathTemplate.Remote };
                if (draft.ContainsCustomPath)
                {
                    pathChoices.Insert(0, PathTemplate.Existing);
                }

                var path = new PopupField<PathTemplate>("路径模板", pathChoices, draft.Path, PathLabel, PathLabel)
                {
                    name = "group-policy-path",
                    tooltip = "同时选择同一模板下的构建路径与加载路径。"
                };
                path.AddToClassList("yl-policy-field");
                values.Add(path);

                var pathBlock = new VisualElement { name = "group-policy-paths" };
                pathBlock.AddToClassList("yl-policy-path-block");
                values.Add(pathBlock);
                var pathRows = new VisualElement();
                pathBlock.Add(pathRows);
                var buildTitle = AddPathLabel("group-policy-build-path-title", "yl-policy-path-title");
                var buildValue = AddPathLabel("group-policy-build-path-value", "yl-policy-path-value");
                var loadTitle = AddPathLabel("group-policy-load-path-title", "yl-policy-path-title");
                var loadValue = AddPathLabel("group-policy-load-path-value", "yl-policy-path-value");
                var pathNote = Help("");
                pathBlock.Add(pathNote);
                ShowPaths(false);

                path.RegisterValueChangedCallback(change =>
                {
                    draft.Path = change.newValue;
                    ShowPaths(false, draft.InheritsDefaults && !draft.OverrideDefaults
                        ? "路径切换也可能改变缓存、CRC 和资源包命名的默认值。"
                        : null);
                });
                values.Add(StyledButton("解析当前环境路径", () =>
                {
                    try
                    {
                        ShowPaths(true);
                    }
                    catch (Exception error)
                    {
                        pathRows.style.display = DisplayStyle.None;
                        SetPathNote("路径解析失败：" + error.Message);
                    }
                }, "yl-secondary"));

                var packing = new PopupField<PackingMode>("打包方式",
                    new List<PackingMode> { PackingMode.PackTogether, PackingMode.PackSeparately, PackingMode.PackTogetherByLabel },
                    draft.Packing, PackingLabel, PackingLabel)
                {
                    name = "group-policy-packing",
                    tooltip = "合包会分开场景和其他条目。按条目打包会把文件夹及其成员视作一个条目。按标签组合打包以完整的标签集合为准。"
                };
                packing.RegisterValueChangedCallback(change => draft.Packing = change.newValue);
                packing.AddToClassList("yl-policy-field");
                values.Add(packing);

                var compression = new PopupField<CompressionMode>("压缩方式",
                    new List<CompressionMode> { CompressionMode.LZ4, CompressionMode.LZMA, CompressionMode.Uncompressed },
                    draft.Compression, CompressionLabel, CompressionLabel)
                {
                    name = "group-policy-compression",
                    tooltip = "选择资源包的压缩方式。实际结果可查看构建报告。"
                };
                compression.RegisterValueChangedCallback(change => draft.Compression = change.newValue);
                compression.AddToClassList("yl-policy-field");
                values.Add(compression);

                if (draft.InheritsDefaults)
                {
                    compression.SetEnabled(false);
                    var inherited = Help("此组继承官方平台与路径默认设置。字段显示已存储的压缩选项，实际结果请查看构建报告。");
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
                                inherited.text = "应用后使用本组设置。";
                            }
                            catch (InvalidOperationException error)
                            {
                                inherited.text = error.Message;
                            }
                        }, "yl-secondary");
                        values.Add(overrideButton);
                    }
                }

                UpdateBuildStatus(draft.InBuild);
                AddToggle(values, "参与内容构建", "group-policy-in-build", draft.InBuild,
                    "关闭后，此组不生成正式内容，也不会生成新的地址与标签常量。",
                    selected =>
                    {
                        draft.InBuild = selected;
                        UpdateBuildStatus(selected);
                    });

                var catalog = AddCard("资源目录发布键");
                AddToggle(catalog, "发布地址", "group-policy-address-key", draft.AddressKey,
                    "关闭后，不能按此组的资源地址加载。", selected => draft.AddressKey = selected);
                AddToggle(catalog, "发布 GUID", "group-policy-guid-key", draft.GuidKey,
                    "关闭后，不能通过此组条目的 AssetReference 按 GUID 查找。", selected => draft.GuidKey = selected);
                AddToggle(catalog, "发布标签", "group-policy-label-key", draft.LabelKey,
                    "关闭后，按标签查询无法命中此组的条目。", selected => draft.LabelKey = selected);

                var status = Help(message ?? (draft.IsReadOnly ? "此分组策略资产为只读。" : string.Empty));
                status.name = "group-policy-result";
                status.style.display = string.IsNullOrEmpty(status.text) ? DisplayStyle.None : DisplayStyle.Flex;
                catalog.Add(status);
                var applyButton = StyledButton("应用分组策略", () =>
                {
                    try
                    {
                        if (draft.Apply())
                        {
                            Render(draft.NotificationWarning ?? "已应用。正式构建前请显式保存分组策略。");
                            applied?.Invoke();
                        }
                        else
                        {
                            Show("没有需要应用的改动。");
                        }
                    }
                    catch (InvalidOperationException error)
                    {
                        Show(error.Message);
                    }
                }, "yl-primary");
                applyButton.name = "group-policy-apply";
                var policyActions = new VisualElement();
                policyActions.AddToClassList("yl-detail-actions");
                catalog.Add(policyActions);
                policyActions.Add(applyButton);
                policyActions.Add(StyledButton("重新读取分组策略", () => Render(), "yl-secondary"));
                AddInspectorButton(policyActions);
                view.Add(groupActions);

                bool readOnly = draft.IsReadOnly;
                readOnlyBadge.style.display = readOnly ? DisplayStyle.Flex : DisplayStyle.None;
                values.SetEnabled(!readOnly);
                catalog.Q<Toggle>("group-policy-address-key").SetEnabled(!readOnly);
                catalog.Q<Toggle>("group-policy-guid-key").SetEnabled(!readOnly);
                catalog.Q<Toggle>("group-policy-label-key").SetEnabled(!readOnly);
                applyButton.SetEnabled(!readOnly);

                var initialInput = CurrentInput();
                view.userData = (Action)(() =>
                {
                    RefreshTitle();
                    if (draft.IsCurrent() && draft.IsReadOnly == readOnly)
                    {
                        if (initialInput.Equals(CurrentInput()))
                        {
                            ShowPaths(false);
                        }

                        return;
                    }

                    if (initialInput.Equals(CurrentInput()))
                    {
                        Render();
                    }
                    else
                    {
                        Show("分组或构建环境已在其他工具中变更。重新读取后才能应用，请先核对当前草稿。");
                    }
                });

                (PathTemplate, PackingMode, CompressionMode, bool, bool, bool, bool, bool) CurrentInput() =>
                    (draft.Path, draft.Packing, draft.Compression, draft.InBuild, draft.AddressKey, draft.GuidKey,
                        draft.LabelKey, draft.OverrideDefaults);

                Label AddPathLabel(string name, string styleClass)
                {
                    var label = new Label { name = name, enableRichText = false };
                    label.AddToClassList(styleClass);
                    pathRows.Add(label);
                    return label;
                }

                void ShowPaths(bool evaluate, string note = null)
                {
                    var paths = draft.DescribePaths(evaluate);
                    pathRows.style.display = paths.Error == null ? DisplayStyle.Flex : DisplayStyle.None;
                    buildTitle.text = PathTitle("构建路径", paths.Build.Variable);
                    buildValue.text = paths.Build.Value;
                    loadTitle.text = PathTitle("加载路径", paths.Load.Variable);
                    loadValue.text = paths.Load.Value;
                    SetPathNote(paths.Error ?? note);
                }

                void SetPathNote(string note)
                {
                    pathNote.text = note;
                    pathNote.style.display = string.IsNullOrEmpty(note) ? DisplayStyle.None : DisplayStyle.Flex;
                }

                void Show(string text)
                {
                    status.text = text;
                    status.style.display = DisplayStyle.Flex;
                }
            }

            void RefreshTitle()
            {
                var name = ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name;
                groupTitle.text = string.IsNullOrEmpty(name) ? "未命名分组" : name;

                var settings = ReadGroupSettings(group);
                var currentDefault = ResourceGroupLifecycleEdits.GetDefault(settings);
                var defaultLabel = ResourceWorkbenchQuery.GetDefaultLabel(group, currentDefault);
                defaultBadge.text = defaultLabel;
                defaultBadge.style.display = defaultLabel == null ? DisplayStyle.None : DisplayStyle.Flex;

                var manageable = ResourceGroupLifecycleEdits.CanManage(settings, group);
                var isEffectiveDefault = defaultLabel != null;
                var canShowSetDefault = manageable && setDefault != null &&
                    (!isEffectiveDefault || currentDefault.IsFallback);
                var canShowDelete = manageable && deleteGroup != null;
                defaultButton.style.display = canShowSetDefault ? DisplayStyle.Flex : DisplayStyle.None;
                deleteButton.style.display = canShowDelete ? DisplayStyle.Flex : DisplayStyle.None;
                deleteButton.SetEnabled(canShowDelete && !isEffectiveDefault);
                deleteButton.tooltip = isEffectiveDefault ? "请先将另一个分组设为默认分组。" : "取消此分组的 Addressables 登记。";
                groupActions.style.display = canShowSetDefault || canShowDelete ? DisplayStyle.Flex : DisplayStyle.None;
            }

            void UpdateBuildStatus(bool inBuild)
            {
                buildStatus.text = inBuild ? "参与构建" : "已排除";
                buildStatus.EnableInClassList("yl-group-status-success", inBuild);
                buildStatus.EnableInClassList("yl-group-status-warning", !inBuild);
                buildStatus.style.display = DisplayStyle.Flex;
            }

            VisualElement AddCard(string title)
            {
                var card = new VisualElement();
                card.AddToClassList("yl-card");
                var heading = new Label(title);
                heading.AddToClassList("yl-card-title");
                card.Add(heading);
                view.Add(card);
                return card;
            }

            void AddInspectorButton(VisualElement card)
            {
                if (group)
                {
                    card.Add(StyledButton("在项目中选中分组", () =>
                    {
                        if (group)
                        {
                            Selection.activeObject = group;
                            EditorGUIUtility.PingObject(group);
                        }
                    }, "yl-secondary"));
                }
            }
        }

        private static Toggle AddToggle(VisualElement container, string text, string name, bool value,
            string tooltip, Action<bool> changed)
        {
            var toggle = new Toggle { text = text, name = name, value = value, tooltip = tooltip };
            toggle.RegisterValueChangedCallback(change => changed(change.newValue));
            container.Add(toggle);
            return toggle;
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

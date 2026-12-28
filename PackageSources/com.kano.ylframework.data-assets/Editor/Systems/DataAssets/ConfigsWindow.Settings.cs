using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.DataAssets;
using YLFramework.Editor.Common;
using Controller = YLFramework.Editor.DataAssets.ScriptableObjectConfigsController;

namespace YLFramework.Editor.DataAssets
{
    public sealed partial class ConfigsWindow
    {
        private SerializedObject _rootFields;
        private readonly List<SerializedProperty> _rootDrawers = new();
        private int? _readOnlyRootVersion;
        private Label _assetName;
        private Label _bindingName;
        private ObjectField _script;
        private Button _clearBinding;
        private VisualElement _problems;
        private Button _initialize;
        private Button _more;
        private bool _scrollToDiagnostics;

        private void ReleaseSettings()
        {
            if (_rootFields != null)
            {
                _settings.Unbind();
                _settings.Clear();
                ReleaseDrawers(_rootDrawers);
                _rootFields.Dispose();
                _rootFields = null;
            }
        }

        private void BuildSettings()
        {
            _rootFields = new SerializedObject(current);
            var rootPanel = AddRegion(_settings, "yl-card");
            if (!_canEditRoot)
            {
                rootPanel.Add(new HelpBox("当前配表只读。", HelpBoxMessageType.Info));
            }
            var displayName = new TextField("显示名称")
            {
                name = "data-display-name",
                value = current.displayName ?? ""
            };
            if (_canEditRoot)
            {
                displayName.bindingPath = nameof(current.displayName);
            }
            displayName.SetEnabled(_canEditRoot);
            AddDataField(rootPanel, displayName);

            _assetName = new Label { enableRichText = false };
            _assetName.AddToClassList("yl-muted");
            rootPanel.Add(_assetName);
            using var property = _rootFields.GetIterator();
            bool enter = true;
            while (property.NextVisible(enter))
            {
                enter = false;
                if (ScriptableObjectConfigsInspector.IsCustomField(property))
                {
                    AddCustomProperty(rootPanel, property, _canEditRoot);
                }
            }
            if (_canEditRoot)
            {
                rootPanel.Bind(_rootFields);
            }
            _bindingName = new Label();
            rootPanel.Add(_bindingName);
            _script = new ObjectField("基类脚本")
            {
                name = "data-class",
                objectType = typeof(MonoScript),
                allowSceneObjects = false,
                tooltip = "留空时用 ScriptableObjectData 作为条目基类。新建菜单列出可实例化的基类及派生类。"
            };
            var root = current;
            _script.RegisterValueChangedCallback(evt => ChangeBinding(root, (MonoScript)evt.newValue));
            _script.SetEnabled(_canEditRoot);
            AddDataField(rootPanel, _script);
            _clearBinding = AddButton(rootPanel, "data-clear-class", "清除无效绑定", () => ChangeBinding(root, null));
            _clearBinding.SetEnabled(_canEditRoot);

            _problems = AddRegion(_settings, "yl-card");
            _problems.name = "data-problems";
            _initialize = AddButton(_settings, "data-initialize", "初始化空列表", () =>
            {
                if (!_isRootChangePending && root == current && Controller.CanEditRoot(root) && root.configs == null)
                {
                    Undo.RegisterCompleteObjectUndo(root, "修复通用数据条目列表");
                    root.configs = new List<ScriptableObjectData>();
                    EditorUtility.SetDirty(root);
                    RequestRefresh();
                }
            });
            _more = AddButton(_settings, "data-more", "更多", () =>
            {
                var menu = new YLEditorMenu();
                menu.Add("删除配表…", () => DeleteRoot(root), _canEditRoot ? null : "当前配表只读", isDangerous: true);
                menu.Open(_more);
            });
            YLEditorIcon.Dropdown(_more);
            YLEditorMenu.BindTrigger(_more);
        }

        private void ChangeBinding(ScriptableObjectConfigs root, MonoScript script)
        {
            if (!_isRootChangePending && root == current && Controller.CanEditRoot(root))
            {
                RunAuthorCommand(() => Controller.SetDataType(root, script), "绑定条目基类失败");
            }
        }

        private void RefreshSettings()
        {
            // 可编辑配表依赖序列化绑定。只读配表不运行绘制器，外部修改后需重建值快照。
            int? readOnlyVersion = _canEditRoot ? null : _rootVersion;
            if (_rootFields == null || _readOnlyRootVersion != readOnlyVersion)
            {
                ReleaseSettings();
                _readOnlyRootVersion = readOnlyVersion;
                BuildSettings();
            }
            _assetName.text = $"资产名 · {current.name}";
            _assetName.tooltip = "ScriptableObjectManager.GetConfig 使用此资产名查询。\n" + AssetDatabase.GetAssetPath(current);
            _script.SetValueWithoutNotify(AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(current.typeScriptGuid)));
            try
            {
                var type = current.GetDataType();
                _bindingName.text = $"条目基类 · {type.Name}";
                _bindingName.tooltip = type.FullName;
                _clearBinding.style.display = DisplayStyle.None;
            }
            catch (InvalidOperationException error)
            {
                _bindingName.text = "条目基类 · 绑定失效";
                _bindingName.tooltip = error.Message;
                _clearBinding.style.display = DisplayStyle.Flex;
            }
            _initialize.style.display = current.configs == null ? DisplayStyle.Flex : DisplayStyle.None;
            _initialize.SetEnabled(_canEditRoot);
            _problems.Clear();
            var title = new Label("诊断");
            title.AddToClassList("yl-card-title");
            _problems.Add(title);
            if (_diagnostics.Count == 0)
            {
                _problems.Add(new Label("未发现问题"));
            }
            var root = current;
            foreach (var issue in _diagnostics)
            {
                string text = issue.Row >= 0 ? $"第 {issue.Row + 1} 行 · {issue.Message}" : issue.Message;
                _problems.Add(new HelpBox(text, HelpBoxMessageType.Error));
                if (issue.Row < 0)
                {
                    continue;
                }
                var actions = AddRegion(_problems, "data-actions");
                AddButton(actions, "data-locate-issue", "定位列表行", () => LocateDiagnostic(root, issue));
                if (_canEditRoot)
                {
                    AddButton(actions, "data-unlink", "解除引用（可撤销）", () =>
                    {
                        if (IsCurrentDiagnostic(root, issue))
                        {
                            RunAuthorCommand(() => Controller.RemoveReference(root, issue.Row, issue.SlotAsset), "解除引用失败");
                        }
                    });
                }
            }

            if (_scrollToDiagnostics)
            {
                _scrollToDiagnostics = false;
                // 新建的标题得到布局后再滚动，避免首次打开设置时按尚未测量的高度定位。
                title.RegisterCallback<GeometryChangedEvent>(ScrollToTitle);
            }

            void ScrollToTitle(GeometryChangedEvent evt)
            {
                title.UnregisterCallback<GeometryChangedEvent>(ScrollToTitle);
                if (page == Page.Settings && title.panel != null)
                {
                    _settings.ScrollTo(title);
                }
            }
        }

        private void OpenDiagnostics()
        {
            OpenPage(Page.Settings);
            _scrollToDiagnostics = page == Page.Settings;
        }

        private void LocateDiagnostic(ScriptableObjectConfigs root, DataAssetDiagnostic issue)
        {
            if (!IsCurrentDiagnostic(root, issue))
            {
                return;
            }
            if (string.IsNullOrEmpty(_search.value))
            {
                FilterEntries();
            }
            else
            {
                _search.value = string.Empty;
            }
            _entries.SetSelection(new[] { issue.Row });
            UpdateSelection();
            OpenPage(_split.IsCompact ? Page.Entries : Page.Details);
            _list.schedule.Execute(() => _list.ScrollToItem(_list.selectedIndex));
        }

        private bool IsCurrentDiagnostic(ScriptableObjectConfigs root, DataAssetDiagnostic issue)
        {
            // 其他窗口可能已修复问题或重排列表。重复 ID 和缺失项也要同时匹配原槽位、引用和诊断内容。
            if (!_isRootChangePending && current && current == root && Controller.Validate(current).Any(candidate =>
                candidate.Row == issue.Row && ReferenceEquals(candidate.SlotAsset, issue.SlotAsset) &&
                candidate.Message == issue.Message))
            {
                return true;
            }
            RequestRefresh();
            ShowNotification(new GUIContent("诊断已更新，请重新选择。"));
            return false;
        }

        private void DeleteRoot(ScriptableObjectConfigs root)
        {
            if (_isRootChangePending || current != root || !Controller.CanEditRoot(root))
            {
                return;
            }
            if (EditorUtility.DisplayDialog("删除配表",
                $"删除配表「{TableName(root)}」及其自有条目资产？此操作无法撤销。仅引用的外部资产会保留。",
                "删除", "取消"))
            {
                RunAuthorCommand(() =>
                {
                    if (!_isRootChangePending && current == root && Controller.DeleteRoot(root, true))
                    {
                        SetCurrentConfigs(null);
                    }
                }, "删除配表失败");
            }
        }
    }
}

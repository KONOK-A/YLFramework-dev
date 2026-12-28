using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    public partial class FsmEditorWindow
    {
        private ObjectField _assetField;
        private Button _hostMenu;
        private Button _locate;
        private Button _save;
        private Button _more;
        private Button _create;
        private Button _fit;
        private Button _preview;
        private YLEditorIcon _previewIcon;
        private VisualElement _liveSlot;
        private Toggle _liveToggle;
        private Button _expand;
        private Button _conditions;
        private Button _zoom;
        private Button _zoomIn;
        private Button _zoomOut;
        private VisualElement _zoomTools;
        private bool _compactTools;
        private int _zoomPercent;
        private VisualElement _path;
        private string[] _layers;
        private Button _overflow;
        private Label _currentLayer;

        private void BuildToolbar(VisualElement root)
        {
            var toolbar = new VisualElement { name = "fsm-toolbar" };
            toolbar.AddToClassList("yl-topbar");
            root.Add(toolbar);
            toolbar.Add(new FsmGraphIcon(FsmGlyph.Graph, 18) { name = "fsm-identity" });
            _assetField = new ObjectField
            {
                name = "fsm-controller",
                objectType = typeof(RuntimeFsmController),
                allowSceneObjects = false
            };
            _assetField.RegisterValueChangedCallback(evt =>
            {
                var asset = evt.newValue as RuntimeFsmController;
                if (asset != _sourceAsset)
                {
                    SelectConfigurationAsset(asset);
                }
            });
            toolbar.Add(_assetField);
            BindAssetCaption(_assetField);
            _hostMenu = AddButton(toolbar, "fsm-host", "", ShowControllerMenu);
            YLEditorIcon.Dropdown(_hostMenu);
            YLEditorMenu.BindTrigger(_hostMenu);
            toolbar.Add(new YLEditorIcon("chevron-right", 13) { name = "fsm-path-start" });
            _layers = null;
            _path = new VisualElement { name = "fsm-path" };
            _path.RegisterCallback<GeometryChangedEvent>(_ => FitBreadcrumbs());
            toolbar.Add(_path);

            _liveSlot = new VisualElement { name = "fsm-live-slot" };
            _liveToggle = null;
            toolbar.Add(_liveSlot);
            _create = AddButton(toolbar, "fsm-create", "创建", ShowCreateMenu);
            YLEditorIcon.Leading(_create, "plus");
            YLEditorIcon.Dropdown(_create);
            _create.AddToClassList("yl-primary");
            YLEditorMenu.BindTrigger(_create);
            _save = AddButton(toolbar, "fsm-save", "保存", () => SaveConfiguration(_sourceAsset));
            YLEditorIcon.Leading(_save, "save");
            _preview = AddButton(toolbar, "fsm-preview", "预览说明", Preview);
            _previewIcon = YLEditorIcon.Leading(_preview, "info");
            _locate = IconButton(toolbar, "fsm-locate", "locate", "定位配置", () =>
            {
                if (_host)
                {
                    ShowToolbarMenu(_locate);
                }
                else if (_sourceAsset)
                {
                    EditorGUIUtility.PingObject(_sourceAsset);
                }
            });
            _more = AddButton(toolbar, "fsm-more", "更多", () => ShowToolbarMenu(_more));
            YLEditorIcon.Dropdown(_more);
            YLEditorMenu.BindTrigger(_more);
            _expand = IconButton(toolbar, "fsm-expand", "panel-right-open", "展开侧栏",
                () => ToggleSidebar(false));
        }

        private static void BindAssetCaption(ObjectField field)
        {
            var caption = field.Q<Label>(className: "unity-object-field-display__label");
            if (caption == null)
            {
                return;
            }

            // 原生字段可能在项目刷新后再次写入带类型的名称。只同步显示文字，保留原生选择与拖放。
            caption.enableRichText = false;
            caption.displayTooltipWhenElided = false;
            caption.RegisterValueChangedCallback(_ => Refresh());
            Refresh();

            void Refresh()
            {
                var asset = field.value;
                ((INotifyValueChanged<string>)caption).SetValueWithoutNotify(asset ? asset.name : "选择配置");
                field.tooltip = asset ? AssetDatabase.GetAssetPath(asset) : "选择或拖入状态机配置";
            }
        }

        private static Button IconButton(VisualElement parent, string name, string glyph, string tooltip,
            System.Action clicked)
        {
            var button = AddButton(parent, name, "", clicked);
            button.AddToClassList("fsm-icon-button");
            button.tooltip = tooltip;
            button.Add(new YLEditorIcon(glyph, 16));
            return button;
        }

        private void Preview()
        {
            if (IsRuntimePreview(_controller) && _sourceAsset)
            {
                SelectConfigurationAsset(_sourceAsset);
                return;
            }
            ShowNotification(EditorApplication.isPlaying
                ? "选择带有 FsmController 的场景对象，即可查看实时状态。"
                : "进入 Play 模式，选择带有 FsmController 的场景对象。");
        }

        private void ArrangeTools()
        {
            float width = WindowWidth;
            bool compact = width < 650;
            bool narrow = width < 480;
            _create.parent.EnableInClassList("fsm-tight", narrow);
            _create.style.paddingLeft = narrow ? 6 : 23;
            bool hasSidebar = _isWide && !_collapsed;
            float canvas = width - (hasSidebar ? _appliedSidebarWidth + DividerWidth : 0);
            _compactTools = canvas < 490;
            _footer.style.paddingRight = hasSidebar ? _appliedSidebarWidth + DividerWidth + 8 : 8;
            SetVisible(_save, !compact && !IsRuntimePreview(_controller));
            SetVisible(_preview, width >= 770);
            SetVisible(_locate, !compact);
            SetVisible(_more, compact || width < 770 || _compactTools);
            SetVisible(_expand, _isWide && _collapsed);
            SetVisible(_fit, IsCanvasVisible);
            SetVisible(_conditions, IsCanvasVisible && canvas >= 400);
            SetVisible(_zoomTools, IsCanvasVisible && !_compactTools);
            _hostMenu.style.maxWidth = Mathf.Clamp(width * .32f, 88, 300);
            _assetField.style.maxWidth = Mathf.Clamp(width * .29f, 88, 240);
        }

        private void RefreshToolbar()
        {
            SetVisible(_hostMenu, _host);
            SetVisible(_assetField, !_host);
            if (_host)
            {
                string caption = GetHostCaption(_host, Context.Instance.FsmControllerIndex);
                if (_hostMenu.tooltip != caption)
                {
                    _hostMenu.text = caption;
                    _hostMenu.tooltip = caption;
                    // 末端有下拉箭头，给两侧内边距、边框和缩放后的取整留足宽度。
                    const float HostButtonInsets = 32;
                    float width = _hostMenu.MeasureTextSize(caption, 0, VisualElement.MeasureMode.Undefined,
                        0, VisualElement.MeasureMode.Undefined).x;
                    _hostMenu.style.width = Mathf.Ceil(width) + HostButtonInsets;
                }
            }
            else if (!ReferenceEquals(_assetField.value, _sourceAsset))
            {
                _assetField.SetValueWithoutNotify(_sourceAsset);
            }

            _locate.SetEnabled(_host || _sourceAsset);
            _locate.tooltip = _host ? "定位配置资产或场景宿主" : "在项目中定位当前配置";
            _save.SetEnabled(CanSave(_sourceAsset));
            bool playing = EditorApplication.isPlayingOrWillChangePlaymode;
            _save.tooltip = playing ? "运行期间不能保存配置" : !_sourceAsset ? "请先选择配置" :
                _save.enabledSelf ? "保存当前配置资产" : "当前配置没有未保存的修改";
            _create.SetEnabled(!playing);
            _create.tooltip = playing ? "运行期间不能创建状态" : "新建控制器，或在画布中心创建状态";
            bool preview = IsRuntimePreview(_controller);
            SetVisible(_create, !preview);
            SetVisible(_save, !preview && WindowWidth >= 650);
            RefreshLiveToggle(preview);
            _preview.text = preview ? "查看源配置" : "预览说明";
            _previewIcon.SetGlyph(preview ? "eye" : "info");
            _preview.tooltip = preview ? "查看源配置，保留场景运行" : "查看如何在 Play 模式观察状态机";
            _preview.EnableInClassList("fsm-live", preview);
            _newController.SetEnabled(!playing);
            _fit.SetEnabled(_graphGui.StateNodes.Count > 0);
            _conditions.SetEnabled(_controller);
            bool show = _graphGui.Transition.ShowConditions;
            _conditions.EnableInClassList("fsm-active", show);
            _conditions.tooltip = show ? "隐藏连线条件" : "显示连线条件";
            int percent = Mathf.RoundToInt(_graphGui.scale * 100);
            if (percent != _zoomPercent)
            {
                _zoom.text = percent + "%";
                _zoomPercent = percent;
            }
            _zoomIn.SetEnabled(_graphGui.scale < 3f);
            _zoomOut.SetEnabled(_graphGui.scale > .1f);
        }

        private void RefreshLiveToggle(bool preview)
        {
            var owner = _controller;
            var flag = preview && owner.parameters?.Count == 1 ? owner.parameters[0] : null;
            if (flag == null || flag.parameterType != ParameterType.Bool || string.IsNullOrWhiteSpace(flag.name))
            {
                if (_liveToggle != null)
                {
                    _liveSlot.Clear();
                    _liveToggle = null;
                }
                return;
            }

            if (_liveToggle == null || _liveToggle.userData != flag)
            {
                _liveSlot.Clear();
                var toggle = new Toggle(flag.name) { name = "fsm-live-bool", userData = flag };
                toggle.labelElement.enableRichText = false;
                toggle.tooltip = "只修改当前运行层的 " + flag.name;
                _liveSlot.Add(toggle);
                _liveToggle = toggle;
                toggle.RegisterValueChangedCallback(evt =>
                {
                    if (_liveToggle == toggle && toggle.panel != null &&
                        owner && owner.parameters?.Count == 1 && owner.parameters[0] == flag &&
                        flag.parameterType == ParameterType.Bool)
                    {
                        _paramLayer.ChangeLiveValue(owner, flag, evt.newValue ? 1 : 0);
                    }
                });
            }
            _liveToggle.SetValueWithoutNotify(flag.Value == 1);
            SetVisible(_liveSlot, WindowWidth >= 880);
        }

        private void ShowControllerMenu()
        {
            var context = Context.Instance;
            var host = _host;
            if (!host)
            {
                return;
            }
            var source = _sourceAsset;
            var menu = new YLEditorMenu();
            int index = 0;
            foreach (var layer in host.RuntimeFsmControllerLayers)
            {
                var controller = layer.controller;
                if (!controller)
                {
                    continue;
                }

                int selectedIndex = index++;
                menu.Add(GetControllerLabel(layer.name, controller), () =>
                {
                    if (!host || context.FsmController != host)
                    {
                        return;
                    }
                    // 宿主复用配置列表。菜单显示期间可能已增删执行层或退出播放。
                    var controllers = context.RuntimeFsmControllers;
                    if (selectedIndex < controllers.Count && controllers[selectedIndex] == controller)
                    {
                        context.FsmControllerIndex = selectedIndex;
                        RefreshContext(true);
                    }
                }, isChecked: selectedIndex == context.FsmControllerIndex);
            }

            if (index > 0)
            {
                menu.AddSeparator();
            }
            menu.Add("转到配置资产", () =>
            {
                if (host && context.FsmController == host && _sourceAsset == source)
                {
                    SelectConfigurationAsset(source);
                }
            });
            menu.Open(_hostMenu);
        }

        private void ShowToolbarMenu(Button anchor)
        {
            var menu = new YLEditorMenu();
            var source = _sourceAsset;
            var host = _host;
            menu.Add("定位配置资产", () =>
            {
                if (source)
                {
                    EditorGUIUtility.PingObject(source);
                }
            }, source ? null : "请先选择配置");
            if (host)
            {
                menu.Add("定位宿主", () =>
                {
                    if (host)
                    {
                        EditorGUIUtility.PingObject(host.gameObject);
                    }
                });
            }
            if (anchor == _more)
            {
                menu.Add("保存配置", () =>
                {
                    if (source == _sourceAsset)
                    {
                        SaveConfiguration(source);
                    }
                }, CanSave(source) ? null : _save.tooltip);
            }
            if (anchor == _more)
            {
                menu.Add(IsRuntimePreview(_controller) ? "查看源配置" : "预览说明", Preview);
                if (_compactTools && IsCanvasVisible)
                {
                    menu.AddSeparator();
                    menu.Add("条件文字", ToggleConditions, _controller ? null : "请先选择配置",
                        isChecked: _graphGui.Transition.ShowConditions);
                    menu.Add("缩小", () => ZoomBy(1 / 1.2f));
                    menu.Add("放大", () => ZoomBy(1.2f));
                    menu.Add("恢复 100%", () => ZoomTo(1));
                    menu.Add("适应画布", () => _graphGui.FitLayer(), _fit.enabledSelf ? null : "画布中没有节点", "A");
                }
            }
            menu.Open(anchor);
        }

        private static string GetHostCaption(FsmController host, int currentIndex)
        {
            int index = 0;
            foreach (var layer in host.RuntimeFsmControllerLayers)
            {
                if (layer.controller && index++ == currentIndex)
                {
                    return host.name + " · " + GetControllerLabel(layer.name, layer.controller);
                }
            }

            return host.name + " · 无可用配置";
        }

        private static string GetControllerLabel(string layer, RuntimeFsmController controller)
        {
            string name = controller.name;
            return string.IsNullOrEmpty(layer) ? name : layer + " · " + name;
        }

        internal static bool OpenConfiguration(RuntimeFsmController asset)
        {
            if (!asset || !EditorUtility.IsPersistent(asset))
            {
                return false;
            }

            // 刷新绑定可能写入源资产的类型名。播放和切入播放期间仅切换查看目标。
            if (!EditorApplication.isPlayingOrWillChangePlaymode)
            {
                asset.RefreshStateScripts();
            }
            var window = GetWindow<FsmEditorWindow>();
            window.SelectConfigurationAsset(asset);
            window.Show();
            return true;
        }

        private void SelectConfigurationAsset(RuntimeFsmController asset)
        {
            if (asset && !EditorUtility.IsPersistent(asset))
            {
                return;
            }

            var context = Context.Instance;
            context.FsmControllerInstanceId = 0;
            context.FsmControllerIndex = 0;
            context.RuntimeFsmControllerGuid = asset ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset)) :
                string.Empty;
            RefreshContext(false);
        }

        private static bool CanSave(RuntimeFsmController asset) =>
            asset && !EditorApplication.isPlayingOrWillChangePlaymode && EditorUtility.IsPersistent(asset) &&
            EditorUtility.IsDirty(asset);

        private static void SaveConfiguration(RuntimeFsmController asset)
        {
            if (CanSave(asset))
            {
                AssetDatabase.SaveAssetIfDirty(asset);
            }
        }

        private static void CreateController()
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorApplication.ExecuteMenuItem("Assets/Create/YLFramework/玩法/状态机控制器");
            }
        }

        private void ShowCreateMenu()
        {
            var controller = _controller;
            var layer = _parentLayer;
            var menu = new YLEditorMenu();
            string reason = !controller ? "请先选择配置" : !IsCanvasVisible ? "请先切到画布" : null;
            menu.Add("创建状态", () => Create(false), reason);
            menu.Add("创建子状态机", () => Create(true), reason);
            menu.AddSeparator();
            menu.Add("新建控制器", CreateController);
            menu.Open(_create);

            void Create(bool isSubStateMachine)
            {
                var context = Context.Instance;
                if (controller && IsCanvasVisible && context.RuntimeFsmController == controller && context.LayerParent == layer &&
                    !EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    _graphGui.CreateAtViewCenter(isSubStateMachine);
                }
            }
        }

        private void RefreshBreadcrumbs()
        {
            var layers = Context.Instance.Layers;
            if (_layers != null && _layers.SequenceEqual(layers))
            {
                return;
            }

            _layers = layers.ToArray();
            _path.Clear();
            string fullPath = _layers.Length == 0 ? "基础层" : "基础层 › " + string.Join(" › ", _layers);
            _path.tooltip = _layers.Length > 0 ? fullPath : null;
            for (int i = 0; i < _layers.Length; i++)
            {
                int depth = i;
                var link = AddButton(_path, "fsm-crumb-" + depth, Caption(depth), () => NavigateTo(depth));
                link.tooltip = fullPath;
                link.AddToClassList("fsm-crumb");
                AddSeparator();
            }
            _overflow = AddButton(_path, "fsm-crumb-overflow", "", ShowBreadcrumbMenu);
            _overflow.Add(new YLEditorIcon("ellipsis", 16));
            _overflow.tooltip = fullPath;
            _overflow.AddToClassList("fsm-crumb");
            YLEditorMenu.BindTrigger(_overflow);
            AddSeparator();
            _currentLayer = new Label(Caption(_layers.Length))
            {
                name = "fsm-current-layer",
                enableRichText = false,
                tooltip = _layers.Length > 0 ? fullPath : null
            };
            _path.Add(_currentLayer);
            // 新标题得到字体和实际布局之后再量，避免未布局的文本宽度把所有祖先误折叠。
            _currentLayer.RegisterCallback<GeometryChangedEvent>(_ => FitBreadcrumbs());

            void AddSeparator()
            {
                _path.Add(new YLEditorIcon("chevron-right", 12));
            }
        }

        private string Caption(int depth) => depth == 0 ? "基础层" : _layers[depth - 1];

        private void FitBreadcrumbs()
        {
            if (_layers == null || !(_path.layout.width > 0))
            {
                return;
            }

            // 各级以原生字体度量，空间不足时优先留下基础层、当前名称和可访问所有隐藏层的菜单。
            const float Separator = 12f;
            const float Overflow = 28f + Separator;
            float required = TextWidth(_currentLayer);
            float first = 0;
            for (int i = 0; i < _layers.Length; i++)
            {
                float width = TextWidth((Button)_path[i * 2]) + Separator;
                required += width;
                if (i == 0)
                {
                    first = width;
                }
            }
            bool allFit = required <= _path.layout.width;
            bool showRoot = allFit || _path.layout.width >= first + 46f + (_layers.Length > 1 ? Overflow : 0);
            for (int i = 0; i < _layers.Length; i++)
            {
                bool visible = allFit || i == 0 && showRoot;
                SetVisible(_path[i * 2], visible);
                SetVisible(_path[i * 2 + 1], visible);
            }
            bool overflow = !allFit && _layers.Length > (showRoot ? 1 : 0);
            SetVisible(_overflow, overflow);
            SetVisible(_path[_layers.Length * 2 + 1], overflow);

            static float TextWidth(TextElement label) =>
                Mathf.Ceil(label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x) + 16;
        }

        private void ShowBreadcrumbMenu()
        {
            var owner = _controller;
            var layers = _layers;
            var menu = new YLEditorMenu();
            int firstDepth = _path[0].style.display.value == DisplayStyle.None ? 0 : 1;
            for (int i = firstDepth; i < layers.Length; i++)
            {
                int depth = i;
                menu.Add(Caption(depth), () =>
                {
                    var context = Context.Instance;
                    if (context.RuntimeFsmController == owner && layers.SequenceEqual(context.Layers))
                    {
                        NavigateTo(depth);
                    }
                });
            }
            menu.Open(_overflow);
        }

        private void NavigateTo(int depth)
        {
            _graphGui.ReturnToLayer(depth);
            RefreshContext(true);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Core
{
    internal sealed class UICreationWindow : EditorWindow
    {
        private const string CreateScript = "/YLFramework/创建 UI 脚本";
        internal const string MenuPath = "GameObject" + CreateScript;

        private UIScriptRequest _request;
        private UIScriptAssembly _assembly;
        private YLEditorForm _form;
        private VisualElement _args;
        private TextField _argsName;
        private VisualElement _preset;
        private Toggle _bind;
        private Label _path;
        private Label _counts;
        private Foldout _preview;
        private Label _assemblyName;
        private Label _highlight;
        private bool _isDark;
        private Button _copy;
        private Label _issue;
        private Label _source;
        private Button _create;

        [MenuItem(MenuPath, true)]
        private static bool CanOpen() => Selection.gameObjects.Length == 1 &&
            !EditorUtility.IsPersistent(Selection.activeGameObject) && !EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem("Assets" + CreateScript, true)]
        private static bool CanCreateForAsset() => Selection.objects.Length == 1 &&
            Selection.activeObject is GameObject root && PrefabUtility.IsPartOfPrefabAsset(root) &&
            UIBindingWriter.CanEdit(root, out _);

        [MenuItem("Assets" + CreateScript, false, 21)]
        [MenuItem(MenuPath, false, 49)]
        private static void Open(MenuCommand command)
        {
            var root = command.context as GameObject ?? Selection.activeObject as GameObject;
            if (root)
            {
                ShowFor(root);
            }
        }

        internal static UICreationWindow ShowFor(GameObject root)
        {
            var window = CreateInstance<UICreationWindow>();
            window._request = new UIScriptRequest { Root = root, ClassName = Identifier(root.name, "NewPanel") };
            window.titleContent = new GUIContent("创建 UI 脚本");
            window.minSize = new Vector2(400, 330);
            window.position = new Rect(window.position.position, new Vector2(560, 560));
            window.ShowUtility();
            return window;
        }

        private void OnDisable()
        {
            rootVisualElement.UnregisterCallback<KeyDownEvent>(HandleKey);
            rootVisualElement.Clear();
            _form = null;
        }

        private void CreateGUI()
        {
            var content = rootVisualElement;
            content.Clear();
            if (_request == null || !_request.Root)
            {
                content.schedule.Execute(Close);
                return;
            }
            if (!YLEditorTheme.Apply(content))
            {
                return;
            }

            content.UnregisterCallback<KeyDownEvent>(HandleKey);
            content.RegisterCallback<KeyDownEvent>(HandleKey);
            _form = new YLEditorForm(content, "脚本与目标",
                "只新建一个脚本，之后由你维护。改选对象不会更换原目标。显示预设以此处为准，不根据布局推断。" +
                (EditorUtility.IsPersistent(_request.Root)
                    ? "挂载成功后会保存项目 Prefab，新脚本和资产请自行管理。"
                    : "场景和 Prefab 模式中的挂载与引用可撤销，文件需自行管理。"), "组件引用");
            _form.SetFailure(null, null);
            YLEditorForm.AdaptToWidth(_form.Fields);
            AddOptions();
            AddComponents();
            _preview = new Foldout { text = "预览源码", name = "creation-preview", value = false };
            _preview.AddToClassList("yl-form-next");
            _preview.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _preview && evt.newValue)
                {
                    Refresh();
                }
            });
            _form.Preview.Add(_preview);
            _form.Status.name = "creation-action";
            _issue = YLEditorForm.AddIssue(content, "creation-issue");
            _issue.style.marginLeft = 12;
            _issue.style.marginRight = 12;
            _issue.style.marginBottom = 6;
            _form.Actions.Add(new Button(Close) { text = "取消", tooltip = "Esc" });
            _create = new Button(Generate)
            {
                text = "创建脚本",
                name = "creation-create",
                tooltip = "Ctrl + Enter / ⌘ + Enter"
            };
            _create.AddToClassList("yl-primary");
            _form.Actions.Add(_create);
            Refresh();
        }

        private void AddOptions()
        {
            var fields = _form.Fields;
            var target = new ObjectField("挂载目标")
            {
                name = "creation-root",
                objectType = typeof(GameObject),
                value = _request.Root
            };
            target.SetEnabled(false);
            target.AddToClassList("yl-form-field");
            fields.Add(target);
            var kinds = new YLEditorMenu.SelectField<UIScriptKind>("脚本类型",
                Enum.GetValues(typeof(UIScriptKind)).Cast<UIScriptKind>().ToList(), _request.Kind,
                kind => kind == UIScriptKind.PanelWithArgs ? "Panel<TArgs>" : kind.ToString())
            {
                name = "creation-kind"
            };
            AddField(fields, kinds, _request.Kind, kind => _request.Kind = kind);
            _args = new VisualElement();
            _args.AddToClassList("yl-form-row");
            _args.AddToClassList("yl-form-item");
            fields.Add(_args);
            _argsName = new TextField("参数类型")
            {
                name = "creation-args",
                tooltip = "输入完整类型名，或输入名称的一部分后点击查找。例如 System.String。"
            };
            YLEditorForm.AddField(_args, _argsName, _request.ArgsType?.FullName ?? "", _ => Refresh());
            _args.Add(new Button(ChooseArgs) { text = "查找" });
            AddField(fields, new TextField("类名") { name = "creation-name" }, _request.ClassName,
                value => _request.ClassName = value);
            var directory = new ObjectField("业务目录")
            {
                name = "creation-directory",
                objectType = typeof(DefaultAsset),
                allowSceneObjects = false
            };
            var folder = AssetDatabase.LoadAssetAtPath<DefaultAsset>(_request.Directory);
            AddField<UnityEngine.Object>(fields, directory, folder, asset =>
            {
                _request.Directory = AssetDatabase.GetAssetPath(asset);
                _assembly = null;
            });
            var settings = new Foldout { name = "creation-settings", text = "更多设置", value = false };
            settings.AddToClassList("yl-form-next");
            fields.Add(settings);
            AddField(settings, new TextField("命名空间") { name = "creation-namespace", tooltip = "可以留空" },
                _request.Namespace, value => _request.Namespace = value);
            AddField(settings, new Toggle("编译后挂载") { name = "creation-attach" }, _request.Attach, value =>
            {
                _request.Attach = value;
                if (!value)
                {
                    _bind.SetValueWithoutNotify(false);
                    _request.Bind = false;
                }
            });
            _bind = new Toggle("自动绑定") { name = "creation-bind" };
            AddField(settings, _bind, _request.Bind, value => _request.Bind = value);

            string[] labels = { "普通", "全屏", "模态", "HUD" };
            var presets = new YLEditorMenu.SelectField<UIWindowPreset>("显示预设",
                Enum.GetValues(typeof(UIWindowPreset)).Cast<UIWindowPreset>().ToList(), _request.Preset,
                preset => labels[(int)preset])
            {
                name = "creation-preset"
            };
            _preset = presets;
            AddField(settings, presets, _request.Preset, value => _request.Preset = value);
        }

        private void AddField<T>(VisualElement parent, BaseField<T> field, T initial, Action<T> change)
        {
            YLEditorForm.AddField(parent, field, initial, value =>
            {
                change(value);
                Refresh();
            });
        }

        private void ChooseArgs()
        {
            string term = _argsName.value.Trim();
            var menu = new YLEditorMenu();
            var types = TypeCache.GetTypesDerivedFrom<object>()
                .Where(type => type.IsVisible && !type.IsGenericType && !(type.IsAbstract && type.IsSealed) &&
                    type.FullName.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(type => type.FullName, StringComparer.Ordinal).Take(31).ToArray();
            foreach (var type in types.Take(30))
            {
                menu.Add(type.FullName, () => _argsName.value = type.FullName);
            }
            if (types.Length == 0 || types.Length > 30)
            {
                menu.Add(types.Length == 0 ? "没有匹配的公开类型" : "仅显示前 30 项", null, "请在参数类型中细化名称");
            }
            menu.Open(_argsName);
        }

        private void AddComponents()
        {
            _counts = new Label { name = "creation-counts" };
            _counts.AddToClassList("yl-muted");
            _form.PreviewHeading.Add(_counts);

            var other = new Foldout { name = "creation-other", value = false };
            var components = UIComponentScanner.Scan(_request.Root);
            var descriptions = UIComponentScanner.DescribeChoices(components,
                component => UIComponentScanner.Describe(_request.Root, component));
            var names = new HashSet<string>();
            for (int i = 0; i < components.Count; i++)
            {
                var component = components[i];
                var chosen = _request.Fields.Find(field => field.Component == component);
                var field = chosen ?? new UIScriptField(component, SuggestName(component, names));
                if (chosen == null)
                {
                    field.GenerateEvent = field.SupportsEvent && !field.HasPersistentListener;
                }
                names.Add(field.Name);
                var group = component is UnityEngine.UI.Selectable or UnityEngine.UI.Graphic ? _form.Preview : other;
                AddComponent(group, field, descriptions[i], chosen != null);
            }
            if (other.childCount > 0)
            {
                other.text = $"其他组件  ·  {other.childCount} 项";
                other.AddToClassList("yl-form-item");
                _form.Preview.Add(other);
            }
        }

        private void AddComponent(VisualElement group, UIScriptField field, string description, bool selected)
        {
            var include = new Toggle { name = "creation-include", value = selected, tooltip = "生成此字段" };
            var details = new Foldout
            {
                name = "creation-component",
                text = string.IsNullOrEmpty(field.Component.name) ? "未命名" : field.Component.name,
                value = false
            };
            var summary = YLEditorForm.AddChoice(group, include, details);
            string type = field.Component.GetType().Name;
            summary.parent.tooltip = description;
            UpdateSummary();

            TextField name = null;
            Toggle listener = null;
            include.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue)
                {
                    _request.Fields.Add(field);
                }
                else
                {
                    _request.Fields.Remove(field);
                }
                name?.SetEnabled(evt.newValue);
                listener?.SetEnabled(evt.newValue);
                listener?.SetValueWithoutNotify(evt.newValue && field.GenerateEvent);
                UpdateSummary();
                Refresh();
            });
            details.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != details || !evt.newValue || name != null)
                {
                    return;
                }
                name = new TextField("字段名") { name = "creation-field" };
                name.SetEnabled(include.value);
                AddField(details, name, field.Name, value => field.Name = value);
                if (field.SupportsEvent)
                {
                    listener = new Toggle(field.Component is UnityEngine.UI.Button ? "生成点击事件" : "生成值变化事件")
                    {
                        name = "creation-listener",
                        tooltip = field.HasPersistentListener ? "已有持久事件，默认不额外生成监听。" : "生成监听和处理方法。"
                    };
                    listener.SetEnabled(include.value);
                    AddField(details, listener, include.value && field.GenerateEvent, value =>
                    {
                        field.GenerateEvent = value;
                        UpdateSummary();
                    });
                }
                var path = new Label(description) { enableRichText = false };
                path.AddToClassList("yl-muted");
                path.AddToClassList("yl-form-item");
                path.style.whiteSpace = WhiteSpace.Normal;
                details.Add(path);
            });

            void UpdateSummary()
            {
                summary.text = include.value && field.GenerateEvent ? type + "  ·  事件" : type;
            }
        }

        private static string Identifier(string input, string fallback)
        {
            string value = Regex.Replace(input, "[^A-Za-z0-9_]", "");
            return value.Length == 0 || char.IsDigit(value[0]) ? fallback : char.ToUpperInvariant(value[0]) + value.Substring(1);
        }

        private static string SuggestName(Component component, HashSet<string> names)
        {
            string type = component.GetType().Name;
            string id = Identifier(component.name, type);
            if (!id.EndsWith(type, StringComparison.OrdinalIgnoreCase))
            {
                id += type;
            }
            if (id is "Transform" or "GameObject")
            {
                id = "Root" + id;
            }
            string candidate = char.ToLowerInvariant(id[0]) + id.Substring(1);
            string name = candidate;
            for (int suffix = 2; names.Contains(name); suffix++)
            {
                name = candidate + suffix;
            }
            return name;
        }

        private void CreatePreview()
        {
            _path = YLEditorForm.AddOutput(_preview, "新脚本", "creation-path");
            var row = new VisualElement();
            row.AddToClassList("yl-form-row");
            row.AddToClassList("yl-form-item");
            _preview.Add(row);
            _assemblyName = new Label { enableRichText = false };
            _assemblyName.AddToClassList("yl-muted");
            _assemblyName.style.flexGrow = 1;
            _assemblyName.style.minWidth = 0;
            _assemblyName.style.whiteSpace = WhiteSpace.Normal;
            row.Add(_assemblyName);
            _copy = new Button(() => YLEditorFeedback.CopyToClipboard(_copy, _source.text, "已复制源码"))
            {
                text = "复制源码",
                name = "creation-copy"
            };
            row.Add(_copy);

            var scroll = new ScrollView(ScrollViewMode.VerticalAndHorizontal) { name = "creation-code" };
            scroll.AddToClassList("yl-form-code");
            _preview.Add(scroll);
            var text = new VisualElement();
            // 借用 Editor 随附的等宽字体。Unity 2022 的 TextCore 无法读取动态系统字体的字形。
            var font = EditorGUIUtility.Load("Fonts/RobotoMono/RobotoMono-Regular.ttf") as Font;
            if (font)
            {
                text.style.unityFontDefinition = FontDefinition.FromFont(font);
            }
            scroll.Add(text);

            // 原文负责测量、选择和复制。着色层不参与命中，富文本标记不会进入选区。
            _source = new Label { name = "creation-source", enableRichText = false, parseEscapeSequences = false };
            _source.AddToClassList("yl-code-source");
            _source.selection.isSelectable = true;
            _highlight = new Label
            {
                name = "creation-highlight",
                enableRichText = true,
                parseEscapeSequences = true,
                pickingMode = PickingMode.Ignore
            };
            _highlight.AddToClassList("yl-code-highlight");
#if UNITY_6000_2_OR_NEWER
            _source.style.whiteSpace = WhiteSpace.Pre;
            _highlight.style.whiteSpace = WhiteSpace.Pre;
#else
            _source.style.whiteSpace = WhiteSpace.NoWrap;
            _highlight.style.whiteSpace = WhiteSpace.NoWrap;
#endif
            text.Add(_source);
            text.Add(_highlight);
            _source.RegisterCallback<CustomStyleResolvedEvent>(_ =>
            {
                if (_preview.value && _isDark != rootVisualElement.ClassListContains("yl-dark"))
                {
                    HighlightSource();
                }
            });
        }

        private void HighlightSource()
        {
            _isDark = rootVisualElement.ClassListContains("yl-dark");
            _highlight.text = CSharpCodeRenderer.ToRichText(_source.text, _isDark);
        }

        private void OnProjectChange()
        {
            _assembly = null;
            Refresh();
        }

        private void Refresh()
        {
            if (_form == null || _create == null)
            {
                return;
            }
            _args.style.display = _request.Kind == UIScriptKind.PanelWithArgs ? DisplayStyle.Flex : DisplayStyle.None;
            _preset.style.display = _request.Attach && _request.IsPanel ? DisplayStyle.Flex : DisplayStyle.None;
            _bind.SetEnabled(_request.Attach);
            _counts.text = $"{_request.Fields.Count} 个字段 · {_request.Fields.Count(field => field.GenerateEvent)} 个事件";
            _form.Status.text = !_request.Attach ? "仅创建文件" :
                _request.Bind && _request.Fields.Count > 0 ? "创建、挂载并绑定" : "创建并挂载";
            if (_request.Attach && _request.Root && EditorUtility.IsPersistent(_request.Root))
            {
                _form.Status.text += "，保存 Prefab";
            }
            _form.Status.tooltip = _request.Path;
            if (_preview.value)
            {
                if (_preview.childCount == 0)
                {
                    CreatePreview();
                }
                _path.text = _request.Path;
            }
            _form.SetFailure(null, null);
            try
            {
                if (_request.Kind == UIScriptKind.PanelWithArgs)
                {
                    string name = _argsName.value.Trim();
                    var matches = string.IsNullOrEmpty(name)
                        ? Array.Empty<Type>() : UIScriptAssembly.FindTypes(name).ToArray();
                    if (matches.Length != 1)
                    {
                        throw new InvalidOperationException("请查找并选择唯一的公开参数类型，或输入包含命名空间的完整类型名。");
                    }
                    _request.ArgsType = matches[0];
                }
                UIScriptGenerator.CheckClassName(_request.ClassName);
                _assembly ??= new UIScriptAssembly(_request.Directory, _request.Path);
                string source = UIScriptGenerator.Preview(_request, _assembly);
                if (_preview.value)
                {
                    _assemblyName.text = _assembly.Name;
                    _source.text = source;
                    HighlightSource();
                    _copy.SetEnabled(true);
                }
                bool manualBinding = _request.Attach && !_request.Bind && _request.Fields.Count > 0;
                _issue.RemoveFromClassList("yl-error");
                YLEditorForm.SetIssue(_issue, manualBinding ? "挂载后请在 Inspector 中补齐所选引用。" : null);
                _create.SetEnabled(true);
            }
            catch (Exception error)
            {
                if (_preview.value)
                {
                    _source.text = "";
                    _highlight.text = "";
                    _assemblyName.text = "";
                    _copy.SetEnabled(false);
                }
                _form.Status.text = "请核对输入";
                _issue.AddToClassList("yl-error");
                YLEditorForm.SetIssue(_issue, error.Message);
                _create.SetEnabled(false);
            }
        }

        private void HandleKey(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape)
            {
                evt.StopPropagation();
                Close();
            }
            else if (evt.actionKey && evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter && _create.enabledSelf)
            {
                evt.StopPropagation();
                Generate();
            }
        }

        private void Generate()
        {
            try
            {
                UIScriptGenerator.Create(_request);
                Close();
            }
            catch (Exception error)
            {
                _form.SetFailure(error.Message, error.ToString());
                _form.Scroll.scrollOffset = Vector2.zero;
            }
        }
    }
}

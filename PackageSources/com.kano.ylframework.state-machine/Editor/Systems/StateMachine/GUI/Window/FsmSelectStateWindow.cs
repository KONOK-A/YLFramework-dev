using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CSharp;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>节点脚本选择弹窗，支持绑定已有状态脚本，或创建新文件并等待编译后绑定。</summary>
    public class FsmSelectStateWindow : PopupWindowContent
    {
        private const string ScriptNameField = "FsmNewStateScriptName";
        private readonly RuntimeFsmController _controller;
        private readonly FsmStateNodeData _nodeData;
        private readonly Rect _rect;
        private readonly List<MonoScript> _rows = new();
        private string _scriptName;
        private string _requestedScriptName;
        private bool _closed;

        internal Func<bool> MayApply
        {
            private get; set;
        }

        /// <summary>绑定目标配置和节点，并以传入矩形尺寸建立脚本选择弹窗。</summary>
        /// <param name="rect">弹窗尺寸来源，位置不参与窗口大小计算。</param>
        /// <param name="controller">拥有目标节点的配置。</param>
        /// <param name="nodeData">接收脚本绑定的节点。</param>
        public FsmSelectStateWindow(Rect rect, RuntimeFsmController controller, FsmStateNodeData nodeData)
        {
            _controller = controller;
            _rect = rect;
            _nodeData = nodeData;
        }

        /// <summary>返回构造时指定的弹窗宽高。</summary>
        /// <returns>弹窗尺寸。</returns>
        public override Vector2 GetWindowSize() => _rect.size;

        /// <summary>打开时查询可用状态脚本。列表和新建表单在同一弹窗内切换。</summary>
        public override void OnOpen()
        {
            base.OnOpen();
            BuildContent(editorWindow.rootVisualElement);
        }

        internal void BuildContent(VisualElement root)
        {
            _closed = false;
            var source = EditorWindow.focusedWindow;
            var scripts = StateMachineEditorTools.GetAllStatesType();
            var aliases = DescribeNames(scripts);
            var list = new ListView
            {
                itemsSource = _rows,
                fixedItemHeight = aliases.Count == 0 ? 28 : 42,
                makeItem = () => new ScriptRow(),
                bindItem = (item, index) => ((ScriptRow)item).Bind(_rows[index], aliases)
            };
            var empty = new Label("没有匹配的状态脚本");
            var issue = new Label { name = "fsm-state-issue" };
            issue.AddToClassList("yl-warning");
            issue.style.whiteSpace = WhiteSpace.Normal;
            string query = "";
            var picker = YLEditorPicker.Add(root, "fsm-state-picker", "搜索状态脚本或命名空间", list,
                Filter, Choose, ClosePopup);
            if (picker == null)
            {
                return;
            }
            empty.AddToClassList("yl-empty-copy");
            empty.style.alignSelf = Align.Center;
            picker.Add(empty);
            picker.Add(issue);
            Filter("");

            var create = new Button { text = "新建脚本", name = "fsm-state-new" };
            create.AddToClassList("yl-secondary");
            create.style.alignSelf = Align.Stretch;
            create.style.marginBottom = 6;
            picker.Add(create);

            // 两页同级，名称框的 Enter 不会同时提交搜索结果。
            var form = new VisualElement { name = "fsm-state-form" };
            form.style.display = DisplayStyle.None;
            root.Add(form);
            YLEditorTheme.Apply(form);
            YLEditorTheme.SetDark(form, picker.ClassListContains("yl-dark"));
            var toolbar = new VisualElement();
            toolbar.AddToClassList("yl-topbar");
            var back = new Button(ShowPicker) { text = "返回", name = "fsm-state-back" };
            YLEditorIcon.Leading(back, "arrow-left");
            back.AddToClassList("yl-secondary");
            back.style.alignSelf = Align.Center;
            back.style.minWidth = 64;
            toolbar.Add(back);
            toolbar.Add(new Label("新建脚本"));
            form.Add(toolbar);
            var fields = new VisualElement();
            fields.AddToClassList("yl-card");
            fields.style.marginTop = 6;
            form.Add(fields);
            fields.Add(new Label("脚本名称"));
            var name = new TextField { name = ScriptNameField };
            YLEditorForm.AddField(fields, name, "", value => _scriptName = value);
            var submit = new Button(RequestScriptCreation) { text = "创建并添加", name = "fsm-state-create" };
            submit.AddToClassList("yl-primary");
            submit.style.alignSelf = Align.Stretch;
            form.Add(submit);

            create.clicked += ShowForm;
            create.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter) ||
                    !string.IsNullOrEmpty(Input.compositionString))
                {
                    return;
                }
                evt.StopImmediatePropagation();
#if !UNITY_6000_0_OR_NEWER
                evt.PreventDefault();
#endif
                ShowForm();
            }, TrickleDown.TrickleDown);
            form.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (!string.IsNullOrEmpty(Input.compositionString))
                {
                    return;
                }
                if (evt.keyCode == KeyCode.Escape)
                {
                    ShowPicker();
                }
                else if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter &&
                    evt.target is VisualElement target && (name == target || name.Contains(target)))
                {
                    RequestScriptCreation();
                }
                else
                {
                    return;
                }
                evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);

            void ShowForm()
            {
                // 同一次回车也可能触发按钮的默认提交，不能再次清空草稿。
                if (_closed || form.style.display.value == DisplayStyle.Flex)
                {
                    return;
                }
                YLEditorInteraction.InheritInput(form, picker);
                picker.style.display = DisplayStyle.None;
                form.style.display = DisplayStyle.Flex;
                _scriptName = "";
                name.SetValueWithoutNotify("");
                FocusAfterSwitch(form, name);
            }

            void ShowPicker()
            {
                CancelScriptCreation();
                YLEditorInteraction.InheritInput(picker, form);
                form.style.display = DisplayStyle.None;
                picker.style.display = DisplayStyle.Flex;
                FocusAfterSwitch(picker, create);
            }

            void FocusAfterSwitch(VisualElement page, VisualElement field)
            {
                // 2022 切页时，刚恢复显示的控件可能仍然不能接收键盘焦点。
                field.schedule.Execute(() =>
                {
                    if (!_closed && page.style.display.value == DisplayStyle.Flex)
                    {
                        field.Focus();
                    }
                });
            }

            void Choose(int index)
            {
                if (_closed)
                {
                    return;
                }
                if (!CanEdit(_controller, _nodeData) || MayApply != null && !MayApply())
                {
                    if (editorWindow)
                    {
                        ClosePopup();
                    }
                    if (source)
                    {
                        source.ShowNotification(new GUIContent("状态已变化，请重新选择。"));
                    }
                    return;
                }
                if (index < 0 || index >= _rows.Count || !_rows[index] || _rows[index].GetClass() == null)
                {
                    list.SetSelectionWithoutNotify(Array.Empty<int>());
                    Filter(query);
                    YLEditorForm.SetIssue(issue, "脚本已变化，请重新核对。");
                    return;
                }
                if (TryAdd(_controller, _nodeData, _rows[index], this))
                {
                    ClosePopup();
                }
            }

            void Filter(string text)
            {
                query = text;
                YLEditorForm.SetIssue(issue, null);
                _rows.Clear();
                foreach (var script in scripts)
                {
                    Type type = script ? script.GetClass() : null;
                    if (type != null && (string.IsNullOrEmpty(text) ||
                        type.FullName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        _rows.Add(script);
                    }
                }
                list.RefreshItems();
                bool hasMatches = _rows.Count > 0;
                list.style.display = hasMatches ? DisplayStyle.Flex : DisplayStyle.None;
                empty.style.display = hasMatches ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }

        // 仅重名脚本占用第二行，常见的长公共命名空间前缀不遮住区分段。
        private static Dictionary<MonoScript, string> DescribeNames(IEnumerable<MonoScript> scripts)
        {
            var aliases = new Dictionary<MonoScript, string>();
            var candidates = scripts.Where(script => script && script.GetClass() != null);
            foreach (var group in candidates.GroupBy(script => script.GetClass().Name))
            {
                if (group.Count() < 2)
                {
                    continue;
                }
                var types = group.Select(script => script.GetClass()).ToArray();
                foreach (var script in group)
                {
                    Type type = script.GetClass();
                    if (types.Count(other => other.FullName == type.FullName) > 1)
                    {
                        aliases[script] = AssetDatabase.GetAssetPath(script);
                        continue;
                    }

                    string caption = YLEditorPicker.ShortTypeName(type, types);
                    int prefix = caption.Length - type.Name.Length - 1;
                    aliases[script] = prefix > 0 ? caption.Substring(0, prefix) : "全局";
                }
            }
            return aliases;
        }

        private sealed class ScriptRow : VisualElement
        {
            private readonly Label _name = new() { enableRichText = false };

            private readonly Label _source = new() { enableRichText = false };

            internal ScriptRow()
            {
                style.flexDirection = FlexDirection.Row;
                style.alignItems = Align.Center;
                var icon = new Image { image = EditorGUIUtility.IconContent("cs Script Icon").image };
                icon.style.width = icon.style.height = 16;
                icon.style.marginLeft = 6;
                icon.style.marginRight = 4;
                Add(icon);
                var labels = new VisualElement();
                labels.style.flexGrow = 1;
                labels.style.minWidth = 0;
                Add(labels);
                _source.AddToClassList("yl-muted");
                _source.style.fontSize = 11;
                foreach (var label in new[] { _name, _source })
                {
                    label.style.overflow = Overflow.Hidden;
                    label.style.whiteSpace = WhiteSpace.NoWrap;
                    label.style.textOverflow = TextOverflow.Ellipsis;
                    labels.Add(label);
                }
            }

            internal void Bind(MonoScript script, Dictionary<MonoScript, string> aliases)
            {
                var type = script ? script.GetClass() : null;
                _name.text = type == null ? "脚本已失效" : type.Name;
                _source.text = script && aliases.TryGetValue(script, out string suffix) ? suffix : "";
                _source.style.display = _source.text.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                tooltip = script ? $"{type?.FullName}\n{AssetDatabase.GetAssetPath(script)}" : null;
            }
        }

        internal static bool TryAdd(RuntimeFsmController controller, FsmStateNodeData node,
            MonoScript script, FsmSelectStateWindow picker)
        {
            if (!CanEdit(controller, node) || !script)
            {
                return false;
            }

            try
            {
                Undo.RecordObject(controller, "添加状态机状态脚本");
                node.AddStateScript(script);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                if (!picker.editorWindow)
                {
                    throw;
                }
                picker.editorWindow.ShowNotification(new GUIContent(error.Message));
                return false;
            }
            controller.Save();
            return true;
        }

        private static bool CanEdit(RuntimeFsmController controller, FsmStateNodeData node) =>
            !EditorApplication.isPlayingOrWillChangePlaymode && controller && node != null &&
            controller.states?.Contains(node) == true && !node.IsAnyState && !node.IsEntryState && !node.IsUpState;

        /// <summary>内容通过 UI Toolkit 挂载，保留已有派生类的绘制入口。</summary>
        /// <param name="rect">宿主提供的内容区域。</param>
        public override void OnGUI(Rect rect)
        {
        }

        private void RequestScriptCreation()
        {
            if (_closed || _requestedScriptName != null || !string.IsNullOrEmpty(Input.compositionString))
            {
                return;
            }

            // 合并同一轮的提交请求。等当前事件结束后再检查目标是否仍可写并创建文件。
            _requestedScriptName = _scriptName;
            EditorApplication.delayCall += CreateAndAddScript;
        }

        private void CancelScriptCreation()
        {
            _requestedScriptName = null;
            EditorApplication.delayCall -= CreateAndAddScript;
        }

        /// <summary>取消尚未执行的创建请求并释放候选。已登记的编译后绑定继续生效。</summary>
        public override void OnClose()
        {
            _closed = true;
            _rows.Clear();
            CancelScriptCreation();
            base.OnClose();
        }

        private void ClosePopup()
        {
            _closed = true;
            CancelScriptCreation();
            if (editorWindow)
            {
                editorWindow.Close();
            }
        }

        /// <summary>为旧 IMGUI 调用方关闭选择器并终止当前绘制。窗口不存在时仅取消创建请求。</summary>
        public void Close()
        {
            bool wasOpen = editorWindow;
            ClosePopup();
            if (wasOpen)
            {
                GUIUtility.ExitGUI();
            }
        }

        /// <summary>重新校验目标和名称后在配置目录新建脚本，登记编译后的绑定。</summary>
        private void CreateAndAddScript()
        {
            string scriptName = _requestedScriptName;
            CancelScriptCreation();
            if (scriptName == null || !editorWindow || EditorWindow.focusedWindow != editorWindow)
            {
                return;
            }

            if (!TryGetControllerFolder(out string folder))
            {
                editorWindow.ShowNotification(new GUIContent("请在编辑模式下选择本地目录中的状态机主资产及有效节点。"));
                return;
            }

            if (!IsBareScriptName(scriptName))
            {
                editorWindow.ShowNotification(new GUIContent("请输入有效的 C# 类名。"));
                return;
            }

            if (Context.Instance.RuntimeFsmController == _controller)
            {
                FsmStateGraphView.SavePrefsSelection(_nodeData.name);
            }

            bool isCreated = FsmStateCreator.CreateFsmState($"{folder}/{scriptName}.cs", false, _controller, _nodeData);
            if (!isCreated && editorWindow)
            {
                editorWindow.ShowNotification(new GUIContent($"无法创建脚本「{scriptName}」，请检查名称和目录后重试。"));
            }
        }

        private bool TryGetControllerFolder(out string folder)
        {
            folder = null;
            if (!CanEdit(_controller, _nodeData) || !EditorUtility.IsPersistent(_controller) ||
                string.IsNullOrEmpty(_nodeData.name) || MayApply != null && !MayApply())
            {
                return false;
            }

            string controllerPath = AssetDatabase.GetAssetPath(_controller);
            if (string.IsNullOrEmpty(controllerPath) || AssetDatabase.LoadMainAssetAtPath(controllerPath) != _controller)
            {
                return false;
            }

            folder = Path.GetDirectoryName(controllerPath)?.Replace('\\', '/');
            return !string.IsNullOrEmpty(folder) && Directory.Exists(folder) && AssetDatabase.IsValidFolder(folder);
        }

        private static bool IsBareScriptName(string scriptName)
        {
            if (string.IsNullOrEmpty(scriptName) || !char.IsLetter(scriptName[0]))
            {
                return false;
            }

            using var provider = new CSharpCodeProvider();
            if (!provider.IsValidIdentifier(scriptName))
            {
                return false;
            }

            return Application.platform != RuntimePlatform.WindowsEditor ||
                !Regex.IsMatch(scriptName, @"\A(?:CON|PRN|AUX|NUL|(?:COM|LPT)[0-9\u00b9\u00b2\u00b3])\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

    }
}

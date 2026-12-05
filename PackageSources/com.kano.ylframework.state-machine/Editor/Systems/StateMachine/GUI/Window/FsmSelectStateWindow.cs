using System;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.CSharp;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.StateMachine;

#if UNITY_6000_2_OR_NEWER
using TreeView = UnityEditor.IMGUI.Controls.TreeView<int>;
using TreeViewState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
using TreeViewItem = UnityEditor.IMGUI.Controls.TreeViewItem<int>;
#endif

namespace YLFramework.Editor.StateMachine
{



    /// <summary>节点脚本选择弹窗，支持绑定已有状态脚本，或创建新文件并等待编译后绑定。</summary>
    public class FsmSelectStateWindow : PopupWindowContent
    {


        #region 字段

        private readonly RuntimeFsmController _controller;

        // 搜索框
        private SearchField _searchField;
        private Rect _searchRect;
        const float SearchHeight = 25f;

        // 标签
        private Rect _labelRect;
        const float LabelHeight = 30f;

        // 参数列表
        private FsmStateListTree _stateTree;
        private TreeViewState _stateState;
        private Rect _stateRect;

        private Rect _rect;

        private readonly FsmStateNodeData _nodeData;

        private const string ScriptNameField = "FsmNewStateScriptName";
        private bool _showCreateScriptGui;
        private string _scriptName = string.Empty;
        private string _requestedScriptName;
        #endregion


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
        public override Vector2 GetWindowSize()
        {
            return new Vector2(this._rect.width, this._rect.height);
        }

        /// <summary>根据当前模式绘制已有脚本搜索页或新脚本创建页。</summary>
        /// <param name="rect">弹窗内容区域。</param>
        public override void OnGUI(Rect rect)
        {
            if (!_showCreateScriptGui)
            {
                OnGuiSearchScripts(rect);
            }
            else
            {
                OnGuiCreateScripts(rect);
            }

        }

        /// <summary>建立可搜索的状态脚本树，并提供切换到新脚本创建页的入口。</summary>
        private void OnGuiSearchScripts(Rect rect)
        {
            if (_stateTree == null)
            {
                if (_stateState == null)
                {
                    _stateState = new TreeViewState();
                }

                _stateTree = new FsmStateListTree(_stateState, _controller, this._nodeData, this);
                _stateTree.Reload();
            }

            // 搜索框
            if (_searchField == null)
            {
                _searchField = new SearchField();
            }
            _searchRect.Set(rect.x + 5, rect.y + 5, rect.width - 5, SearchHeight);
            _stateTree.searchString = _searchField.OnGUI(_searchRect, _stateTree.searchString);

            // 标签
            _labelRect.Set(rect.x, rect.y + SearchHeight, rect.width, LabelHeight);
            EditorGUI.LabelField(_labelRect, "状态脚本", GUI.skin.GetStyle("AC BoldHeader"));

            // 参数列表

            _stateRect.Set(rect.x, rect.y + SearchHeight + LabelHeight - 5, rect.width, rect.height - SearchHeight - LabelHeight - 20);
            _stateTree.OnGUI(_stateRect);

            _stateRect.Set(rect.x, _stateRect.y + _stateRect.height, rect.width, 23);
            if (GUI.Button(_stateRect, "新建脚本", "AppToolbarButtonMid"))
            {
                _showCreateScriptGui = true;
                _scriptName = string.Empty;
            }
        }

        /// <summary>保留输入草稿，点击创建或在名称字段按回车时提交。</summary>
        private void OnGuiCreateScripts(Rect rect)
        {

            EditorGUI.BeginDisabledGroup(true);

            // 搜索框
            if (_searchField == null)
            {
                _searchField = new SearchField();
            }
            _searchRect.Set(rect.x + 5, rect.y + 5, rect.width - 5, SearchHeight);
            _stateTree.searchString = _searchField.OnGUI(_searchRect, _stateTree.searchString);

            EditorGUI.EndDisabledGroup();

            // 标签
            _labelRect.Set(rect.x, rect.y + SearchHeight, rect.width, LabelHeight);

            if (GUI.Button(_labelRect, "新建脚本", "AC BoldHeader"))
            {
                _showCreateScriptGui = false;
                CancelScriptCreation();
                return;
            }
            _labelRect.y -= 3;
            GUI.Label(_labelRect, EditorGUIUtility.IconContent("ArrowNavigationLeft"));

            // 参数列表

            _stateRect.Set(rect.x, rect.y + SearchHeight + LabelHeight - 5, rect.width, rect.height - SearchHeight - LabelHeight - 20);

            var currentEvent = Event.current;
            bool shouldSubmitWithEnter = GUI.enabled && currentEvent.type == EventType.KeyDown &&
                (currentEvent.keyCode is KeyCode.Return or KeyCode.KeypadEnter) &&
                GUI.GetNameOfFocusedControl() == ScriptNameField && string.IsNullOrEmpty(Input.compositionString);
            if (shouldSubmitWithEnter)
            {
                currentEvent.Use();
            }

            GUILayout.BeginArea(_stateRect);
            GUILayout.Space(10);
            GUILayout.Label("脚本名称");
            GUI.SetNextControlName(ScriptNameField);
            _scriptName = EditorGUILayout.TextField(_scriptName);
            GUILayout.EndArea();

            _stateRect.Set(rect.x, rect.height - 23, rect.width, 23);
            bool shouldSubmitWithButton = GUI.Button(_stateRect, "创建并添加", "AppToolbarButtonMid");
            if (shouldSubmitWithEnter || shouldSubmitWithButton)
            {
                GUI.FocusControl(null);
                RequestScriptCreation();
            }
        }

        private void RequestScriptCreation()
        {
            if (_requestedScriptName != null)
            {
                return;
            }

            _requestedScriptName = _scriptName;
            EditorApplication.delayCall += CreateAndAddScript;
        }

        private void CancelScriptCreation()
        {
            _requestedScriptName = null;
            EditorApplication.delayCall -= CreateAndAddScript;
        }

        /// <summary>在搜索页请求重绘，弹窗不再聚焦时解除此更新订阅。</summary>
        private void Update()
        {

            if (!_showCreateScriptGui && editorWindow != null)
            {
                editorWindow.Repaint();
            }

            if (EditorWindow.focusedWindow != editorWindow)
            {
                EditorApplication.update -= Update;
            }
        }


        /// <summary>弹窗打开时订阅编辑器更新以刷新脚本搜索显示。</summary>
        public override void OnOpen()
        {
            base.OnOpen();
            EditorApplication.update += Update;
        }

        /// <summary>弹窗关闭时解除编辑器更新订阅并取消尚未执行的创建请求。</summary>
        public override void OnClose()
        {
            base.OnClose();
            EditorApplication.update -= Update;
            CancelScriptCreation();
        }

        /// <summary>解除编辑器订阅并关闭弹窗，随后终止当前 IMGUI 绘制流程。</summary>
        public void Close()
        {
            EditorApplication.update -= Update;
            CancelScriptCreation();
            if (editorWindow == null)
            {
                return;
            }

            editorWindow.Close();
            GUIUtility.ExitGUI();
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
            if (EditorApplication.isPlayingOrWillChangePlaymode || !_controller ||
                !EditorUtility.IsPersistent(_controller) || _nodeData == null ||
                _controller.states?.Contains(_nodeData) != true || string.IsNullOrEmpty(_nodeData.name) ||
                _nodeData.IsAnyState || _nodeData.IsEntryState || _nodeData.IsUpState)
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

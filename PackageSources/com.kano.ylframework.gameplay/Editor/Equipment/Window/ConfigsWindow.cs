using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Equipment;

#if UNITY_6000_2_OR_NEWER
using TreeViewState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#endif

namespace YLFramework.Editor.Equipment
{
    /// <summary>以装备定义列表与内嵌 Inspector 维护配表，运行或切换 PlayMode 时禁用作者修改入口。</summary>
    public sealed class ConfigsWindow : SplitWindow
    {
        private const string SelectionKey = "YLFramework.Equipment.SelectedConfig";

        [SerializeField] private EquipmentsConfig currentEquipmentConfig;
        [SerializeField] private TreeViewState state = new();
        [SerializeField] private bool showDetails;

        internal EquipmentListTree EquipmentListTree;

        private readonly GameplayWindowGUI _gui = new();
        private EquipmentConfigDataInspector _entryEditor;
        private EquipmentConfigData _detail;
        private int _selectedCount;
        private Vector2 _scroll;
        private bool _restoreTable;

        private static bool CanWrite => !EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem("YLFramework/玩法/装备配置", false, 36)]
        private static void Open()
        {
            bool existing = HasOpenInstances<ConfigsWindow>();
            var window = GetWindow<ConfigsWindow>();
            if (!existing && !window.docked)
            {
                window.position = new Rect(window.position.position, new Vector2(900, 600));
            }
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("YL 装备配置");
            minSize = new Vector2(300, 240);
            SetCurrentConfigs(currentEquipmentConfig ? currentEquipmentConfig : FindRememberedTable());
        }

        private void OnProjectChange()
        {
            _restoreTable = !currentEquipmentConfig;
            Repaint();
        }

        private void OnDisable() => ReleaseTree();

        private static EquipmentsConfig FindRememberedTable()
        {
            // 旧版使用全局偏好。保留首次读取，新的配表选择由当前工程记住。
            string guid = EditorUserSettings.GetConfigValue(SelectionKey);
            if (string.IsNullOrEmpty(guid))
            {
                guid = EditorPrefs.GetString(SelectionKey);
            }
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var root = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<EquipmentsConfig>(path);
            return root ? root : EquipmentsConfigController.GetAllEquipmentsConfig().FirstOrDefault();
        }

        private void ReleaseTree()
        {
            if (EquipmentListTree != null)
            {
                EquipmentListTree.DetailsRequested -= OpenDetails;
                EquipmentListTree.Dispose();
                EquipmentListTree = null;
            }
            ReleaseDetail();
            _detail = null;
            _selectedCount = 0;
        }

        private void ReleaseDetail()
        {
            if (_entryEditor)
            {
                DestroyImmediate(_entryEditor);
            }
            _entryEditor = null;
            _scroll = Vector2.zero;
        }

        /// <summary>释放旧树与检查器，切换配表并重建选择状态；null 会清空当前配表。</summary>
        /// <param name="root">目标源配表。有效资产的 GUID 会保存为当前工程的上次选择。</param>
        public void SetCurrentConfigs(EquipmentsConfig root)
        {
            ReleaseTree();
            if (Event.current != null)
            {
                GUI.FocusControl(null);
            }
            currentEquipmentConfig = root;
            showDetails = false;
            state = new TreeViewState();
            if (root)
            {
                string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(root));
                if (!string.IsNullOrEmpty(guid) && EditorUserSettings.GetConfigValue(SelectionKey) != guid)
                {
                    EditorUserSettings.SetConfigValue(SelectionKey, guid);
                }
                EquipmentListTree = new EquipmentListTree(state, root);
                EquipmentListTree.DetailsRequested += OpenDetails;
            }
            _restoreTable = false;
            Repaint();
        }

        /// <summary>按装备业务 ID 选择并显示定义；尚无装备树时不处理。</summary>
        /// <param name="id">当前表内的装备业务 ID。列表存在时先清除搜索，未匹配时清空选择。</param>
        public void SetSelection(int id)
        {
            if (EquipmentListTree == null)
            {
                return;
            }
            EquipmentListTree.searchString = string.Empty;
            EquipmentListTree.SelectEquipment(id);
            if (EquipmentListTree.Selected)
            {
                OpenDetails();
            }
            Repaint();
        }

        private void OpenDetails()
        {
            showDetails = true;
            Repaint();
        }

        /// <summary>在布局阶段恢复配表，绘制工具栏与当前装备定义的编辑区域。</summary>
        protected override void OnGUI()
        {
            if (_restoreTable && Event.current.type == EventType.Layout)
            {
                SetCurrentConfigs(FindRememberedTable());
            }

            float width = position.width;
            if (!currentEquipmentConfig || EquipmentListTree == null)
            {
                var empty = new Rect(0, 0, width, position.height);
                if (CanWrite)
                {
                    GameplayWindowGUI.DrawEmpty(empty, "尚未创建装备配表", "新建配表", CreateRoot);
                }
                else
                {
                    GameplayWindowGUI.DrawEmpty(empty, "尚无装备配表。退出运行模式后可新建。");
                }
                return;
            }

            UpdateDetail();
            _gui.DrawTableToolbar(width, currentEquipmentConfig, EquipmentsConfigController.GetAllEquipmentsConfig,
                root => string.IsNullOrWhiteSpace(root.displayName) ? root.name : root.displayName, SetCurrentConfigs,
                CreateRoot, RefreshEntries, CanWrite, refreshTooltip: "刷新当前配表条目和项目中的装备脚本绑定");
            _gui.DrawBody(this, ref horizontalSplitPercent, ref showDetails, "装备", DrawGuiLeft, DrawGuiRight, StatusText());
        }

        /// <summary>绘制装备搜索、条目列表及创建入口，播放期间保留查看和选择。</summary>
        /// <param name="rect">分配给装备列表的窗口区域。</param>
        protected override void DrawGuiLeft(Rect rect)
        {
            _gui.DrawEntries(rect, EquipmentListTree, "装备", currentEquipmentConfig.Equipments.Count,
                EquipmentListTree.ShowCreateMenu, CanWrite);
        }

        private string StatusText()
        {
            int total = currentEquipmentConfig.Equipments.Count;
            string count = string.IsNullOrEmpty(EquipmentListTree.searchString)
                ? $"共 {total} 项"
                : $"匹配 {EquipmentListTree.MatchCount} / {total} 项";
            string mode = CanWrite ? string.Empty : "    ·    运行期间只读";
            return $"{count}    ·    已选择 {_selectedCount} 项{mode}";
        }

        private void UpdateDetail()
        {
            if (Event.current.type != EventType.Layout)
            {
                return;
            }

            EquipmentListTree.RefreshRows();
            var rows = EquipmentListTree.GetVisibleSelection().ToArray();
            var data = rows.Length == 1 ? EquipmentListTree.GetDefinition(rows[0]) : null;
            _selectedCount = rows.Length;
            if (ReferenceEquals(_detail, data))
            {
                return;
            }
            // 新一轮布局开始再切换对象，阻止延迟输入被提交到另一条定义。
            if (_entryEditor && EditorGUIUtility.editingTextField && !_gui.SearchHasFocus)
            {
                GUI.FocusControl(null);
            }
            ReleaseDetail();
            _detail = data;
        }

        /// <summary>为单个选中的有效定义创建或复用内嵌 Inspector，其他状态显示提示。</summary>
        /// <param name="rect">分配给装备详情的窗口区域。</param>
        protected override void DrawGuiRight(Rect rect)
        {
            if (!_detail)
            {
                string message = _selectedCount switch
                {
                    0 => "请选择要编辑的装备",
                    1 => "这条装备引用已失效",
                    _ => $"已选择 {_selectedCount} 项装备，请选择单个条目进行编辑"
                };
                GameplayWindowGUI.DrawEmpty(rect, message);
                return;
            }

            _gui.DrawDetail(rect, EquipmentListTree.DisplayName(_detail), $"ID {_detail.id}", _detail, ref _scroll, DrawFields);
        }

        private void DrawFields()
        {
            try
            {
                if (!_entryEditor)
                {
                    _entryEditor = (EquipmentConfigDataInspector)UnityEditor.Editor.CreateEditor(_detail,
                        typeof(EquipmentConfigDataInspector));
                }
                string oldName = _detail.equipmentName;
                _entryEditor.DrawWindowGUI();
                if (_detail.equipmentName != oldName && !string.IsNullOrEmpty(EquipmentListTree.searchString))
                {
                    EquipmentListTree.RefreshRows();
                    if (!EquipmentListTree.GetVisibleSelection().Any())
                    {
                        // 修改后的名称可以脱离筛选结果。保留条目与输入焦点，让用户能继续编辑。
                        EquipmentListTree.searchString = string.Empty;
                        var selection = EquipmentListTree.GetSelection();
                        if (selection.Count != 0)
                        {
                            EquipmentListTree.FrameItem(selection[0]);
                        }
                    }
                }
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                EditorGUILayout.HelpBox(error.Message, MessageType.Error);
            }
        }

        private void RefreshEntries()
        {
            if (!CanWrite || !currentEquipmentConfig)
            {
                return;
            }
            try
            {
                EquipmentsConfigController.RefreshEntries(currentEquipmentConfig);
                ScriptBindController.RefreshBindings();
                EquipmentListTree.Reload();
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                EditorUtility.DisplayDialog("无法刷新装备配表", error.Message, "关闭");
            }
        }

        private void CreateRoot()
        {
            if (!CanWrite)
            {
                return;
            }
            var path = EditorUtility.SaveFilePanelInProject("新建装备配表", "EquipmentsConfig", "asset", "选择新配表位置");
            if (string.IsNullOrEmpty(path) || !CanWrite)
            {
                return;
            }
            if (File.Exists(path) || Directory.Exists(path) || File.Exists(path + ".meta"))
            {
                EditorUtility.DisplayDialog("无法新建装备配表", "所选路径已存在，请选用新的文件名。", "关闭");
                return;
            }

            var root = CreateInstance<EquipmentsConfig>();
            try
            {
                root.name = Path.GetFileNameWithoutExtension(path);
                root.displayName = root.name;
                root.startId = checked(EquipmentsConfigController.GetAllEquipmentsConfig().Select(config => config.startId)
                    .DefaultIfEmpty(0).Max() + 1000);
                AssetDatabase.CreateAsset(root, path);
                SetCurrentConfigs(root);
                if (Event.current != null)
                {
                    GUIUtility.ExitGUI();
                }
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                if (root && !EditorUtility.IsPersistent(root))
                {
                    DestroyImmediate(root);
                }
                EditorUtility.DisplayDialog("无法新建装备配表", error.Message, "关闭");
            }
        }
    }
}

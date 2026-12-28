using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Equipment;

namespace YLFramework.Editor.Equipment
{
    public sealed partial class ConfigsWindow
    {
        private void ShowCreateMenu(Button button)
        {
            if (CanEditTable())
            {
                var menu = new YLEditorMenu();
                AddCreationItems(menu, "");
                menu.Open(button);
            }
        }

        private void AddCreationItems(YLEditorMenu menu, string prefix)
        {
            var table = currentEquipmentConfig;
            Type parent;
            try
            {
                parent = table.GetDataType();
            }
            catch (InvalidOperationException error)
            {
                menu.Add("无法创建装备", null, error.Message);
                return;
            }

            var rows = _rows;
            foreach (var type in EquipmentListTree.GetAllEquipmentConfigTypes(parent))
            {
                string caption = type == typeof(EquipmentConfigData) ? "基础配置" : type.FullName;
                menu.Add(prefix + caption, () =>
                {
                    if (IsMenuCurrent(table, rows))
                    {
                        RunMutation(() => SetSelection(EquipmentsConfigController.CreateEquipmentConfigData(type, table)));
                    }
                });
            }
        }

        private bool IsMenuCurrent(EquipmentsConfig table, EquipmentRowState[] rows) =>
            table == currentEquipmentConfig && CanEditTable() && ReferenceEquals(rows, _rows) && _entries?.IsCurrent() == true;

        private void ShowContextMenu(int slot, Vector2 position)
        {
            if (!_view.CommitFields() || !_entries.IsCurrent())
            {
                return;
            }

            var table = currentEquipmentConfig;
            var rows = _rows;
            var menu = new YLEditorMenu();
            if (CanEditTable())
            {
                AddCreationItems(menu, "新建 · ");
            }
            else
            {
                menu.Add("新建装备", null, "当前配表只读");
            }

            if (slot >= 0 && _entries.VisibleSlots.Contains(slot))
            {
                var selection = _entries.VisibleSelection;
                var slots = (selection.Contains(slot) ? selection : new[] { slot })
                    .Where(i => table.Equipments[i]).ToArray();
                if (slots.Length > 0)
                {
                    var targets = slots.Select(i => table.Equipments[i]).ToArray();
                    bool IsCurrent() => IsMenuCurrent(table, rows) && slots.All(i => rows[i].Matches(table.Equipments[i]));
                    string reason = CanEditTable() ? null : "当前配表只读";
                    menu.AddSeparator();
                    menu.Add("创建副本", () =>
                    {
                        if (IsCurrent())
                        {
                            RunMutation(() =>
                            {
                                int first = table.Equipments.Count;
                                foreach (var data in targets)
                                {
                                    EquipmentsConfigController.CopyEquipmentConfigData(data, table);
                                }
                                SelectAndReveal(Enumerable.Range(first, targets.Length));
                            });
                        }
                    }, reason);
                    if (targets.Length == 1)
                    {
                        menu.Add("定位装备资产", () =>
                        {
                            if (targets[0])
                            {
                                EditorGUIUtility.PingObject(targets[0]);
                            }
                        });
                    }
                    menu.AddSeparator();
                    menu.Add("删除…", () =>
                    {
                        if (IsCurrent() && EquipmentListTree.ConfirmRemoval(table, targets, EditorUtility.DisplayDialog)
                            && IsCurrent())
                        {
                            RunMutation(() =>
                            {
                                RemoveSlots(table, slots);
                                RefreshList(Array.Empty<int>());
                            });
                        }
                    }, reason, isDangerous: true);
                }
            }
            menu.Open(_list, position);
        }

        // 删除部分重复引用时只解除选中的槽位。最后一处引用才按归属执行原删除和撤销流程。
        internal static void RemoveSlots(EquipmentsConfig table, int[] slots)
        {
            if (!table || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }
            var items = table.Equipments;
            foreach (int slot in slots.OrderByDescending(index => index))
            {
                var entry = items[slot];
                if (items.IndexOf(entry) != items.LastIndexOf(entry))
                {
                    Undo.RecordObject(table, "解除重复装备引用");
                    items.RemoveAt(slot);
                    table.ClearCache();
                    EditorUtility.SetDirty(table);
                }
                else
                {
                    EquipmentsConfigController.DeleteEquipmentConfigData(entry, table);
                }
            }
            AssetDatabase.SaveAssetIfDirty(table);
        }

        private void RunMutation(Action command)
        {
            try
            {
                command();
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                RefreshList();
                EditorUtility.DisplayDialog("无法完成装备操作", error.Message, "关闭");
            }
        }

        private void RefreshEntries()
        {
            if (CanEditTable())
            {
                RunMutation(() =>
                {
                    EquipmentsConfigController.RefreshEntries(currentEquipmentConfig);
                    ScriptBindController.RefreshBindings();
                    ReleaseDetail();
                    RefreshList();
                });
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

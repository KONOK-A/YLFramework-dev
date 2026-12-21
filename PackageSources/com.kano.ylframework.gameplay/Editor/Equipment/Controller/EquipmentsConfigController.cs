using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Domain;
using YLFramework.Editor.Common;
using YLFramework.Equipment;

namespace YLFramework.Editor.Equipment
{
    /// <summary>维护装备配表的定义资产、全项目 ID 分配及显式目录刷新，不创建运行装备。</summary>
    public static class EquipmentsConfigController
    {
        /// <summary>扫描并返回项目内所有可加载的装备配表，不修改或保存资产。</summary>
        /// <returns>本次扫描的根资产新列表，跳过无法加载的结果。</returns>
        public static List<EquipmentsConfig> GetAllEquipmentsConfig() => AssetDatabase.FindAssets("t:" + typeof(EquipmentsConfig).FullName)
            .Select(g => AssetDatabase.LoadAssetAtPath<EquipmentsConfig>(AssetDatabase.GUIDToAssetPath(g))).Where(c => c).ToList();

        /// <summary>查询项目内全部装备配表是否已有指定 ID 的有效定义。</summary>
        /// <param name="id">要检查的装备业务 ID。</param>
        /// <returns>任意可加载配表有此 ID 的有效条目时为 true，未登记到运行时的配表也参与检查。</returns>
        public static bool ContainsId(int id) => GetAllEquipmentsConfig().Any(c => c.Equipments.Any(d => d && d.id == id));
        /// <summary>解析装备配表创建条目时允许的数据基类。</summary>
        /// <param name="root">持有数据脚本 GUID 的装备配表。</param>
        /// <returns>未绑定时返回 EquipmentConfigData，否则返回绑定的具体配置类型。</returns>
        /// <exception cref="InvalidOperationException">已绑定的脚本缺失或不是可实例化的装备配置类型。</exception>
        public static Type GetDataType(EquipmentsConfig root) => EquipmentAuthoring.GetDataType(root);

        /// <summary>按已保存的 Assets 主配表 GUID 取得定义目录，不自动创建目录。</summary>
        /// <param name="root">已保存到 Assets 目录内的装备配表主资产。</param>
        /// <returns>以该配表 GUID 为末级目录名的项目相对路径。</returns>
        /// <exception cref="InvalidOperationException">根无效、不是主资产或不在 Assets 目录下。</exception>
        public static string GetEquipmentConfigDataPath(EquipmentsConfig root)
        {
            if (!root || !AssetDatabase.IsMainAsset(root))
            {
                throw new InvalidOperationException("装备配表必须是已保存的主资产。");
            }

            var path = AssetDatabase.GetAssetPath(root);
            if (!path.StartsWith("Assets/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("只允许编辑 Assets 内的装备配表。");
            }

            return "Assets/YLFrameworkData/Equipment/" + AssetDatabase.AssetPathToGUID(path);
        }

        /// <summary>从本表最大 ID 与起始基数之后查找全项目未占用的 ID，整数溢出时抛错。</summary>
        /// <param name="root">提供起始编号和当前装备列表的配表。</param>
        /// <returns>大于起始编号及本表有效 ID 的第一个可用整数，调用本身不占用编号。</returns>
        /// <exception cref="OverflowException">没有更大的可用 ID。</exception>
        public static int GenerateId(EquipmentsConfig root)
        {
            var next = root.Equipments.Where(d => d).Select(d => d.id).Append(root.startId).Max();
            var occupied = new HashSet<int>(GetAllEquipmentsConfig().SelectMany(c => c.Equipments).Where(d => d).Select(d => d.id));
            do
            {
                next = checked(next + 1);
            } while (occupied.Contains(next));
            return next;
        }

        /// <summary>创建符合配表类型限制的具体数据实例，再交给实例入口保存并登记。</summary>
        /// <param name="type">可实例化且符合配表数据基类约束的配置类型。</param>
        /// <param name="root">已保存的目标配表。</param>
        /// <returns>分配给新定义的全项目未占用 ID。</returns>
        /// <exception cref="InvalidOperationException">配表位置或类型绑定无效，或给定类型不可创建。</exception>
        /// <exception cref="OverflowException">找不到更大的可用 ID。</exception>
        /// <exception cref="IOException">无法创建配表的装备目录。</exception>
        public static int CreateEquipmentConfigData(Type type, EquipmentsConfig root)
        {
            if (type == null || !DomainTypeRules.IsConcrete(root.GetDataType(), type))
            {
                throw new InvalidOperationException("无效的装备配置类型: " + type);
            }

            var data = (EquipmentConfigData)ScriptableObject.CreateInstance(type);
            try
            {
                return CreateEquipmentConfigData(data, root);
            }
            catch
            {
                if (data && !EditorUtility.IsPersistent(data))
                {
                    UnityEngine.Object.DestroyImmediate(data);
                }
                throw;
            }
        }

        /// <summary>把尚未持久化的独立定义写为本根目录下的资产，登记 Undo、配表引用并保存。</summary>
        /// <param name="data">尚未保存的独立实例。将重写 ID、父根和资产对象名，显示名为空时按新 ID 命名。</param>
        /// <param name="root">位于 Assets 内且已保存为主资产的配表。</param>
        /// <returns>新分配的装备 ID。</returns>
        /// <remarks>资产创建、列表登记与保存依次执行，异常不承诺整体回滚。</remarks>
        /// <exception cref="InvalidOperationException">配表无效、对象为空或已持久化，或数据类型不符合绑定。</exception>
        /// <exception cref="OverflowException">找不到更大的可用 ID。</exception>
        /// <exception cref="IOException">无法创建配表的装备目录。</exception>
        public static int CreateEquipmentConfigData(EquipmentConfigData data, EquipmentsConfig root)
        {
            var folder = GetEquipmentConfigDataPath(root);
            if (!data || EditorUtility.IsPersistent(data))
            {
                throw new InvalidOperationException("创建入口要求尚未保存的独立装备定义。");
            }

            if (!root.GetDataType().IsInstanceOfType(data))
            {
                throw new InvalidOperationException("装备配置类型不符合配表绑定的数据类型。");
            }

            var id = GenerateId(root);
            DomainAssetOwnership.EnsureFolder(folder);
            data.id = id;
            data.parent = root;
            data.name = id.ToString();
            if (string.IsNullOrEmpty(data.equipmentName))
            {
                data.equipmentName = "装备:" + id;
            }

            AssetDatabase.CreateAsset(data, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + id + ".asset"));
            Undo.RegisterCreatedObjectUndo(data, "创建装备");
            Undo.RecordObject(root, "添加装备");
            root.Equipments.Add(data);
            root.ClearCache();
            EditorUtility.SetDirty(root);
            AssetDatabase.SaveAssetIfDirty(data);
            AssetDatabase.SaveAssetIfDirty(root);
            return id;
        }

        /// <summary>复制定义并在目标配表中创建新资产，分配新 ID 与表内不重名的显示名。</summary>
        /// <param name="source">要复制的有效装备定义，派生字段随副本保留。</param>
        /// <param name="root">接收新资产的目标配表。</param>
        /// <returns>为副本分配的装备 ID。</returns>
        /// <exception cref="InvalidOperationException">目标配表无效或不允许源定义的类型。</exception>
        /// <exception cref="OverflowException">找不到更大的可用 ID。</exception>
        /// <exception cref="IOException">无法创建配表的装备目录。</exception>
        public static int CopyEquipmentConfigData(EquipmentConfigData source, EquipmentsConfig root)
        {
            var copy = UnityEngine.Object.Instantiate(source);
            copy.equipmentName = GetCopyName(source.equipmentName, root);
            try
            {
                return CreateEquipmentConfigData(copy, root);
            }
            catch
            {
                if (copy && !EditorUtility.IsPersistent(copy))
                {
                    UnityEngine.Object.DestroyImmediate(copy);
                }
                throw;
            }
        }

        /// <summary>按归属删除独立文件或同根子资产，外部借用资产仅解除引用；独立文件另记录 Undo 恢复资料。</summary>
        /// <param name="data">当前配表中的装备定义。未在列表中时无操作。</param>
        /// <param name="root">已保存在 Assets 下的配表主资产。</param>
        /// <remarks>撤销独立文件删除会尝试恢复原 GUID 和未保存字段。遇到路径占用时不会覆盖替代文件。</remarks>
        /// <exception cref="InvalidOperationException">配表无效或不在 Assets 下。</exception>
        /// <exception cref="IOException">无法读取删除前的文件和元数据，或独立文件删除失败。</exception>
        public static void DeleteEquipmentConfigData(EquipmentConfigData data, EquipmentsConfig root)
        {
            var folder = GetEquipmentConfigDataPath(root);
            var path = AssetDatabase.GetAssetPath(data);
            if (DomainAssetOwnership.HasParent(root, data) && root.Equipments.Contains(data) &&
                DomainAssetOwnership.OwnedFile(data, path, folder))
            {
                EquipmentAssetDeletion.Delete(data, root, path);
            }
            else
            {
                DomainAssetOwnership.DeleteEntry(root, root.Equipments, data, folder);
            }

            root.ClearCache();
        }

        /// <summary>显式扫描本根目录，保留已有顺序并按 GUID 顺序追加遗漏的本根定义，校验后记录 Undo 并保存。</summary>
        /// <param name="root">已保存的装备配表主资产。专属目录不存在时不扫描，也不校验原列表。</param>
        /// <exception cref="InvalidOperationException">配表路径无效，或合并后的列表含空条目或重复装备 ID。</exception>
        public static void RefreshEntries(EquipmentsConfig root)
        {
            var folder = GetEquipmentConfigDataPath(root);
            if (!AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            var next = new List<EquipmentConfigData>(root.Equipments);
            foreach (var guid in AssetDatabase.FindAssets("t:" + typeof(EquipmentConfigData).FullName, new[] { folder }).OrderBy(g => g, StringComparer.Ordinal))
            {
                var data = AssetDatabase.LoadAssetAtPath<EquipmentConfigData>(AssetDatabase.GUIDToAssetPath(guid));
                if (data && ReferenceEquals(data.parent, root) && !next.Contains(data))
                {
                    next.Add(data);
                }
            }
            var ids = new HashSet<int>();
            foreach (var data in next)
            {
                if (!data || !ids.Add(data.id))
                {
                    throw new InvalidOperationException("刷新装备配表发现空条目或重复 ID: " + (data ? data.id.ToString() : "缺失"));
                }
            }

            if (next.SequenceEqual(root.Equipments))
            {
                return;
            }

            Undo.RecordObject(root, "刷新装备条目");
            root.Equipments.Clear();
            root.Equipments.AddRange(next);
            root.ClearCache();
            EditorUtility.SetDirty(root);
            AssetDatabase.SaveAssetIfDirty(root);
        }

        /// <summary>在 Assets 目录下以唯一文件路径创建并选中资产，不登记配表关系或创建 Undo 记录。</summary>
        /// <param name="value">尚待保存的数据对象。</param>
        /// <param name="path">Assets 下的子目录，不含文件名或末尾斜杠。缺失的层级会尝试创建。</param>
        /// <param name="ping">默认在 Project 中高亮新资产，关闭高亮仍会选中它。</param>
        /// <exception cref="ArgumentException">目录不在 Assets 下或包含非法层级。</exception>
        /// <exception cref="IOException">目标目录无法创建。</exception>
        public static void CreateAsset(ScriptableObject value, string path, bool ping = true)
        {
            DomainAssetOwnership.EnsureFolder(path);
            AssetDatabase.CreateAsset(value, AssetDatabase.GenerateUniqueAssetPath(path.TrimEnd('/') + "/" + value.GetType().Name + ".asset"));
            Selection.activeObject = value;
            if (ping)
            {
                EditorGUIUtility.PingObject(value);
            }
        }

        /// <summary>去掉已有数字后缀，再从一开始查找目标表内未占用的复制名称。</summary>
        /// <param name="name">源定义的显示名。传入 null 时以“装备”为基础名称。</param>
        /// <param name="root">用于检查名称占用的配表。</param>
        /// <returns>附有括号编号的可用名称。不会自动更新装备定义。</returns>
        public static string GetCopyName(string name, EquipmentsConfig root)
        {
            var stem = Regex.Replace(name ?? "装备", @"\s*\([0-9]+\)$", "").TrimEnd();
            var i = 1;
            while (root.Equipments.Any(d => d && d.equipmentName == stem + " (" + i + ")"))
            {
                i++;
            }

            return stem + " (" + i + ")";
        }
    }
}

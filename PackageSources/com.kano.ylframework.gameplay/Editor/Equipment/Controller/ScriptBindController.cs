using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Domain;
using YLFramework.Equipment;

namespace YLFramework.Editor.Equipment
{
    /// <summary>为普通装备类提供作者侧类型筛选、脚本定位与 GUID 绑定刷新。</summary>
    public static class ScriptBindController
    {
        /// <summary>脚本域加载后延迟刷新绑定，避免在初始化回调内直接遍历修改资产。</summary>
        [InitializeOnLoadMethod]
        private static void Initialize() => EditorApplication.delayCall += RefreshBindings;

        /// <summary>判断类型是否为可用 public 无参构造创建的普通 IEquipment 类，排除 Unity 对象与开放泛型。</summary>
        /// <param name="type">候选运行类型，允许传入 null。</param>
        /// <returns>可作为 Script 装备实例化时为 true。空值、抽象类或不符合构造条件时返回 false。</returns>
        public static bool IsEquipmentType(Type type) =>
            type != null && type.IsClass && !typeof(UnityEngine.Object).IsAssignableFrom(type) &&
            DomainTypeRules.CanBind(typeof(IEquipment), type);

        /// <summary>按类型名查找脚本，再核对 MonoScript 对应的实际类型。</summary>
        /// <param name="type">要定位的非空装备类型。</param>
        /// <returns>首个类型完全匹配的脚本 GUID。未找到时返回空字符串。</returns>
        public static string GetScriptGuid(Type type) => AssetDatabase.FindAssets(type.Name + " t:MonoScript")
            .FirstOrDefault(g =>
            {
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(g));
                return script && script.GetClass() == type;
            }) ?? "";

        /// <summary>在编辑模式按现有 GUID 修正项目内 Script 装备的运行类型全名，逐项记录 Undo 并保存。</summary>
        /// <remarks>遍历所有可加载装备配表的条目，跳过无效绑定。播放或切换播放模式时无操作。</remarks>
        public static void RefreshBindings()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            foreach (var root in EquipmentsConfigController.GetAllEquipmentsConfig())
            {
                foreach (var data in root.Equipments)
                {
                    if (!data || data.equipmentType != EquipmentType.Script || string.IsNullOrEmpty(data.equipmentClassGuid))
                    {
                        continue;
                    }

                    var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(data.equipmentClassGuid));
                    var type = script ? script.GetClass() : null;
                    if (!IsEquipmentType(type) || data.equipmentClassFullName == type.FullName)
                    {
                        continue;
                    }

                    Undo.RecordObject(data, "刷新装备脚本绑定");
                    data.equipmentClassFullName = type.FullName;
                    EditorUtility.SetDirty(data);
                    AssetDatabase.SaveAssetIfDirty(data);
                }
            }
        }
    }
}

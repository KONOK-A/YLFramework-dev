#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Buff;
using YLFramework.Equipment;
using YLFramework.Foundation;
using YLFramework.Mission;
using YLFramework.Skill;
using YLFramework.Resource;
using YLFramework.Editor.Buff;
using YLFramework.Editor.Domain;
using YLFramework.Editor.Mission;
using YLFramework.Editor.Equipment;
using YLFramework.Editor.Skill;
using YLFramework.Integrations.Excel.Editor;

namespace YLFramework.Integrations.DomainExcel.Editor
{
    /// <summary>将玩法配表接入 Excel 预览和导出，导入只修改定义资产，不创建或刷新运行实例。</summary>
    /// <remarks>
    /// <para>条目导入会检查旧行归属，确认后删除表中缺失的自有行并使作者缓存失效。任务与参数分开提交。</para>
    /// <para>预览前退出播放模式并保存目标。根检查与附加校验可能直接抛错，工作簿和暂存行错误通过计划报告。</para>
    /// </remarks>
    public static class DomainExcelCommands
    {
        private const string PreviewEntriesMenu = "Assets/YLFramework/玩法数据/预览条目导入";
        private const string ExportEntriesMenu = "Assets/YLFramework/玩法数据/导出条目";
        private const string PreviewParametersMenu = "Assets/YLFramework/玩法数据/预览任务参数导入";
        private const string ExportParametersMenu = "Assets/YLFramework/玩法数据/导出任务参数";
        private const string OpenEquipmentWorkbookMenu = "Assets/YLFramework/玩法数据/打开装备工作簿目录";

        /// <summary>预览 skills 工作表，对全部类型化暂存行校验技能脚本，未变化的非法行也不能提交。</summary>
        /// <param name="root">已保存、无未保存改动的技能配表根，须在非 Play 模式使用。</param>
        /// <param name="path">包含 skills 工作表的 .xlsx 路径。</param>
        /// <returns>须由调用方确认、取消或释放的一次性计划；领域校验异常可直接抛出。</returns>
        /// <exception cref="InvalidOperationException">配表未保存、存在未保存的修改、正在播放或即将播放，或附加校验发现技能脚本不可用。</exception>
        public static ExcelImportPlan PreviewImport(SkillsConfig root, string path)
        {
            RequireEditableRoot(root);
            var rows = new List<SkillConfigData>();
            var scripts = new DomainScriptIndex(typeof(SkillBase), DomainScriptIndex.Scripts);
            var plan = ExcelAuthoring.PreviewScriptableObjects(path, root.skills, root, Folder(SkillsConfigController.GetSkillConfigDataPath(root)),
                "skills", data => data.parent = root, root.GetDataType(), data =>
                {
                    RequireType<SkillBase>(data.skillClassFullName, data.id);
                    data.skillClassGuid = scripts.GuidForClass(data.skillClassFullName);
                    rows.Add(data);
                });
            try
            {
                plan.PreviewNameField = nameof(SkillConfigData.skillName);
                CheckEntryOwners(plan, root, root.skills);
                if (plan.CanCommit)
                {
                    plan.AddValidation(() =>
                    {
                        RequireEditableRoot(root);
                        foreach (var data in rows)
                        {
                            RequireType<SkillBase>(data.skillClassFullName, data.id);
                        }
                    });
                }
                plan.InvalidateAfterApply(root.ClearCache);
                return plan;
            }
            catch
            {
                plan.Dispose();
                throw;
            }
        }
        /// <summary>预览 buffs 工作表，对全部暂存行校验 Buff 脚本，并在提交前复核真实效果资产。</summary>
        /// <param name="root">已保存、无未保存改动的 Buff 配表根，须在非 Play 模式使用。</param>
        /// <param name="path">包含 buffs 工作表的 .xlsx 路径。</param>
        /// <returns>须由调用方确认、取消或释放的一次性计划；领域校验异常可直接抛出。</returns>
        /// <remarks>效果列由既有转换器解析为真实 EffectData 引用，不导入或创建全局效果库。</remarks>
        /// <exception cref="InvalidOperationException">配表未保存、存在未保存的修改、正在播放或即将播放，或附加校验发现脚本或效果引用失效。</exception>
        public static ExcelImportPlan PreviewImport(BuffsConfig root, string path)
        {
            RequireEditableRoot(root);
            var folder = BuffsConfigController.GetBuffConfigDataPath(root);
            var rows = new Dictionary<BuffConfigData, int[]>();
            var scripts = new DomainScriptIndex(typeof(BuffBase), DomainScriptIndex.Scripts);
            var plan = ExcelAuthoring.PreviewScriptableObjects(path, root.buffs, root, Folder(folder), "buffs", data => data.parent = root,
                root.GetDataType(), data =>
                {
                    RequireType<BuffBase>(data.buffClassFullName, data.id);
                    data.buffClassGuid = scripts.GuidForClass(data.buffClassFullName);
                    if (data.effects == null || data.effects.Any(effect => !effect))
                    {
                        throw new InvalidOperationException($"Buff {data.id} 的效果引用无效。");
                    }
                    rows.Add(data, data.effects.Select(effect => effect.id).ToArray());
                });
            try
            {
                plan.PreviewNameField = nameof(BuffConfigData.buffName);
                CheckEntryOwners(plan, root, root.buffs);
                if (plan.CanCommit)
                {
                    plan.AddValidation(() =>
                    {
                        RequireEditableRoot(root);
                        foreach (var entry in rows)
                        {
                            RequireType<BuffBase>(entry.Key.buffClassFullName, entry.Key.id);
                            if (entry.Key.effects.Any(effect => !effect) || !entry.Key.effects.Select(effect => effect.id).SequenceEqual(entry.Value))
                            {
                                throw new InvalidOperationException($"Buff {entry.Key.id} 的效果资产在预览后变化。");
                            }
                        }
                    });
                }
                plan.InvalidateAfterApply(root.ClearCache);
                return plan;
            }
            catch
            {
                plan.Dispose();
                throw;
            }
        }
        /// <summary>预览 missions 工作表的全部暂存行，并在预览及提交前复核当前参数定义。</summary>
        /// <param name="root">已保存、无未保存改动且已有所需参数定义的任务配表根。</param>
        /// <param name="path">包含 missions 工作表的 .xlsx 路径。</param>
        /// <returns>须由调用方确认、取消或释放的一次性计划；领域校验异常可直接抛出。</returns>
        /// <remarks>条件必须引用根中已有参数；参数定义不随本计划导入。</remarks>
        /// <exception cref="InvalidOperationException">配表未保存、存在未保存的修改、正在播放或即将播放，或附加校验发现参数引用或脚本无效。</exception>
        public static ExcelImportPlan PreviewImport(MissionsConfig root, string path)
        {
            RequireEditableRoot(root);
            var folder = MissionAuthoring.GeneratedDirectory(root);
            var rows = new List<MissionConfigData>();
            var scripts = new DomainScriptIndex(typeof(MissionBase), DomainScriptIndex.Scripts);
            var plan = ExcelAuthoring.PreviewScriptableObjects(path, root.missions, root, Folder(folder), "missions", data => data.parent = root,
                root.GetDataType(), data =>
                {
                    ValidateMission(root, data);
                    data.missionTypeGuid = scripts.GuidForClass(data.missionTypeClassFullName);
                    rows.Add(data);
                });
            try
            {
                plan.PreviewNameField = nameof(MissionConfigData.missionName);
                CheckEntryOwners(plan, root, root.missions);
                if (plan.CanCommit)
                {
                    plan.AddValidation(() =>
                    {
                        RequireEditableRoot(root);
                        foreach (var data in rows)
                        {
                            ValidateMission(root, data);
                        }
                    });
                }
                plan.InvalidateAfterApply(root.ClearCache);
                return plan;
            }
            catch
            {
                plan.Dispose();
                throw;
            }
        }

        /// <summary>预览 equipments 工作表，按装备类型检查脚本或资源地址，并在提交前复核跨根 ID。</summary>
        /// <param name="root">已保存且没有待保存修改的装备主资产根，新条目进入本根专属目录。</param>
        /// <param name="path">包含 equipments 工作表的 .xlsx 文件。</param>
        /// <returns>调用方负责提交、取消或释放的一次性计划，直接提交不会记录最近工作簿路径。</returns>
        /// <remarks>地址校验不加载 Prefab，也不验证其装备组件。预览和取消不创建条目目录。</remarks>
        /// <exception cref="InvalidOperationException">根不是已保存且无待保存修改的主资产、正在播放或即将播放，或附加校验发现跨根 ID 冲突。</exception>
        public static ExcelImportPlan PreviewImport(EquipmentsConfig root, string path)
        {
            RequireEditableRoot(root);
            var rows = new List<EquipmentConfigData>();
            // 即使目录尚不存在，也明确选择本根的独占条目目录；预览/取消不创建目录。
            var plan = ExcelAuthoring.PreviewScriptableObjects(path, root.Equipments, root,
                EquipmentsConfigController.GetEquipmentConfigDataPath(root), "equipments", data => data.parent = root,
                root.GetDataType(), data =>
                {
                    var type = data.equipmentType == EquipmentType.Script ? AssemblyTool.GetType(data.equipmentClassFullName) : null;
                    data.equipmentClassGuid = YLFramework.Editor.Equipment.ScriptBindController.IsEquipmentType(type) ? YLFramework.Editor.Equipment.ScriptBindController.GetScriptGuid(type) : "";
                    ValidateEquipment(data);
                    rows.Add(data);
                });
            try
            {
                plan.PreviewNameField = nameof(EquipmentConfigData.equipmentName);
                CheckEntryOwners(plan, root, root.Equipments);
                if (plan.CanCommit)
                {
                    var ids = new HashSet<int>(rows.Select(data => data.id));
                    plan.AddValidation(() =>
                    {
                        RequireEditableRoot(root);
                        foreach (var data in rows)
                        {
                            ValidateEquipment(data);
                        }
                        foreach (var other in EquipmentsConfigController.GetAllEquipmentsConfig().Where(config => config != root))
                        {
                            foreach (var data in other.Equipments.Where(data => data))
                            {
                                if (ids.Contains(data.id))
                                {
                                    throw new InvalidOperationException($"装备 ID {data.id} 与配表 '{other.name}' 冲突。");
                                }
                            }
                        }
                    });
                }
                plan.InvalidateAfterApply(root.ClearCache);
                return plan;
            }
            catch
            {
                plan.Dispose();
                throw;
            }
        }

        // 以已保存装备根的 GUID 生成编辑器偏好键，避免资产改名导致最近路径丢失。
        private static string EquipmentWorkbookKey(EquipmentsConfig root)
        {
            if (!root || !AssetDatabase.IsMainAsset(root))
            {
                throw new InvalidOperationException("装备配表必须是已保存的主资产。");
            }
            return "YLFramework.Equipment.Excel." + AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(root));
        }
        /// <summary>读取按装备根 GUID 记住的本机工作簿路径，不校验文件是否仍存在。</summary>
        /// <param name="root">已保存的装备主资产根。</param>
        /// <returns>最近记录的路径；没有记录时为空字符串。</returns>
        /// <exception cref="InvalidOperationException">装备根为空、已销毁或不是主资产。</exception>
        public static string GetEquipmentWorkbook(EquipmentsConfig root) => EditorPrefs.GetString(EquipmentWorkbookKey(root), "");
        // 仅在编辑器偏好中记住完整工作簿路径，不将本机路径写入配置资产。
        private static void RememberEquipmentWorkbook(EquipmentsConfig root, string path) => EditorPrefs.SetString(EquipmentWorkbookKey(root), Path.GetFullPath(path));
        /// <summary>导出装备定义到单一 equipments 工作表，成功后记住工作簿路径。</summary>
        /// <param name="root">已保存、无未保存改动且绑定数据类型有效的装备配表主资产。</param>
        /// <param name="path">父目录已存在的 .xlsx 输出路径，将替换整个工作簿。</param>
        /// <exception cref="InvalidOperationException">根不满足编辑条件、行与类型绑定不兼容或 ID 校验失败。</exception>
        /// <exception cref="FormatException">输出文件扩展名不符或资产引用无法稳定导出。</exception>
        /// <exception cref="DirectoryNotFoundException">输出目录不存在。</exception>
        public static void ExportEquipment(EquipmentsConfig root, string path) =>
            ExportEquipmentWorkbook(root, new ExcelOutput(path));

        private static void ExportEquipmentWorkbook(EquipmentsConfig root, ExcelOutput output)
        {
            RequireEditableRoot(root);
            ExcelAuthoring.ExportScriptableObjects(root.Equipments, output, "equipments", root.GetDataType());
            RememberEquipmentWorkbook(root, output.Path);
        }
        // 在系统文件浏览器中定位当前装备根记住的工作簿。
        [MenuItem(OpenEquipmentWorkbookMenu, false, 2115)]
        private static void OpenEquipmentWorkbook()
        {
            var path = SelectedEquipmentWorkbook();
            if (File.Exists(path))
            {
                EditorUtility.RevealInFinder(path);
            }
        }

        // 导入会删除工作簿中省略的旧行，因此所有旧行都要复核，不能只检查暂存行。
        private static void CheckEntryOwners(ExcelImportPlan plan, ScriptableObject root,
            IEnumerable<ScriptableObject> existing)
        {
            if (!plan.CanCommit)
            {
                return;
            }
            try
            {
                plan.AddValidation(() =>
                {
                    foreach (var row in existing)
                    {
                        if (!DomainAssetOwnership.HasParent(root, row))
                        {
                            throw new InvalidOperationException($"条目归属与当前配表不符，请先核对父根：{AssetDatabase.GetAssetPath(row)}");
                        }
                    }
                });
            }
            catch (InvalidOperationException error)
            {
                plan.Error(error.Message);
            }
        }

        // 只有选中装备根且最近工作簿仍存在时才启用定位菜单。
        [MenuItem(OpenEquipmentWorkbookMenu, true)]
        private static bool HasEquipmentWorkbook() => File.Exists(SelectedEquipmentWorkbook());

        private static string SelectedEquipmentWorkbook()
        {
            var root = SelectedRoot() as EquipmentsConfig;
            return root && AssetDatabase.IsMainAsset(root) ? GetEquipmentWorkbook(root) : null;
        }

        private static void ValidateMission(MissionsConfig root, MissionConfigData data)
        {
            RequireType<MissionBase>(data.missionTypeClassFullName, data.id);
            if (data.conditions == null)
            {
                throw new InvalidOperationException($"任务 {data.id} 的条件必须为数组。");
            }
            foreach (var condition in data.conditions)
            {
                if (condition == null || !root.parameters.Exists(parameter => parameter != null && parameter.name == condition.paramName))
                {
                    throw new InvalidOperationException($"任务 {data.id} 的参数不存在: {condition?.paramName}，请先显式导入参数。");
                }
            }
        }

        private static void ValidateEquipment(EquipmentConfigData data)
        {
            if (data.equipmentType == EquipmentType.Script)
            {
                if (!YLFramework.Editor.Equipment.ScriptBindController.IsEquipmentType(AssemblyTool.GetType(data.equipmentClassFullName)))
                {
                    throw new InvalidOperationException($"装备 {data.id} 脚本类型无效: {data.equipmentClassFullName}");
                }
            }
            else if (data.equipmentType == EquipmentType.Asset)
            {
                _ = new ResourceAddress(data.projectName, data.assetName);
            }
            else
            {
                throw new InvalidOperationException($"装备 {data.id} equipmentType 无效: {data.equipmentType}");
            }
        }

        /// <summary>将任务参数定义导出到独立工作簿的 params 工作表，不同时导出任务条目。</summary>
        /// <param name="values">待导出的任务参数定义集合。</param>
        /// <param name="path">父目录已存在的 .xlsx 输出路径，将替换整个工作簿。</param>
        /// <exception cref="ArgumentNullException">参数集合为 null。</exception>
        /// <exception cref="InvalidOperationException">参数集合含空行对象。</exception>
        /// <exception cref="FormatException">输出文件扩展名不符或字段内容无法按协议导出。</exception>
        /// <exception cref="DirectoryNotFoundException">输出目录不存在。</exception>
        public static void ExportParameters(IEnumerable<MissionParameter> values, string path) => ExcelAuthoring.ListToExcel(values, path, "params");
        /// <summary>按参数名称为键预览 params 工作表对定义列表的整表替换。</summary>
        /// <param name="path">包含 params 工作表的 .xlsx 路径。</param>
        /// <param name="values">确认后替换内容的参数定义列表。</param>
        /// <returns>须由调用方确认、取消或释放的一次性列表计划。</returns>
        /// <remarks>此重载不知所属根，不检查任务条件引用、不保存根资产，也不刷新运行时管理器。</remarks>
        public static ExcelImportPlan PreviewParameters(string path, List<MissionParameter> values) => ExcelAuthoring.PreviewList(path, values, "params");
        /// <summary>预览 params 工作表对任务根的参数替换，确认后保存根并使参数索引失效。</summary>
        /// <param name="root">已保存且可编辑的任务主资产，已有任务条件必须能引用变更后的参数。</param>
        /// <param name="path">包含 params 工作表的 .xlsx 文件。</param>
        /// <returns>调用方须提交、取消或释放的一次性计划，提交前重新核对字段引用、列表内容和任务条件。</returns>
        /// <remarks>此入口记录根的 Undo 并保存资产，不同时导入任务。只替换独立列表时使用路径在前的重载。</remarks>
        /// <exception cref="InvalidOperationException">根不可编辑、列表并非根实际持有的序列化字段，或预览将移除任务仍在使用的参数。</exception>
        public static ExcelImportPlan PreviewParameters(MissionsConfig root, string path)
        {
            RequireEditableRoot(root);
            var plan = ExcelAuthoring.PreviewOwnedList(root, root.parameters, path, "params", root.ClearCache);
            try
            {
                if (plan.CanCommit)
                {
                    plan.AddValidation(() =>
                    {
                        RequireEditableRoot(root);
                        ValidateParameterReferences(root, plan);
                    });
                }
                return plan;
            }
            catch
            {
                plan.Dispose();
                throw;
            }
        }
        // 计算应用差异后的参数名集合，拒绝当前任务仍引用将被移除的名称。
        private static void ValidateParameterReferences(MissionsConfig root, ExcelImportPlan plan)
        {
            var names = new HashSet<string>(root.parameters.Select(parameter => parameter.name), StringComparer.Ordinal);
            foreach (var change in plan.Changes)
            {
                if (change.Kind == ExcelChangeKind.Delete)
                {
                    names.Remove(change.Key);
                }
                else
                {
                    names.Add(change.Key);
                }
            }
            foreach (var data in root.missions)
            {
                foreach (var condition in data.conditions)
                {
                    if (!names.Contains(condition.paramName))
                    {
                        throw new InvalidOperationException($"仍有任务引用参数: {condition.paramName}，请用普通作者工具改名/同步条件后再导入。");
                    }
                }
            }
        }

        // 提交时由计划使领域缓存失效。窗口仅在装备计划应用成功后额外记录本机工作簿路径。
        [MenuItem(PreviewEntriesMenu, false, 2111)]
        private static void ImportSelected()
        {
            var root = SelectedRoot();
            if (!root)
            {
                throw new InvalidOperationException("请选择技能、Buff、任务或装备配表，或其中的条目。");
            }
            var path = EditorUtility.OpenFilePanel("预览玩法配表导入", string.Empty, "xlsx");
            if (path.Length == 0)
            {
                return;
            }
            ShowEntriesPreview(root, path);
        }

        /// <summary>以与菜单相同的规则打开技能、Buff、任务或装备条目预览，由窗口管理计划。</summary>
        /// <param name="root">已保存的领域主配表。</param>
        /// <param name="path">用户选定的工作簿路径。</param>
        /// <returns>持有本次导入计划的预览窗口。</returns>
        /// <exception cref="ArgumentException">根不是支持的技能、Buff、任务或装备配置。</exception>
        /// <exception cref="InvalidOperationException">领域根不满足编辑条件或附加校验拒绝本次导入。</exception>
        public static ExcelPreviewWindow ShowEntriesPreview(ScriptableObject root, string path)
        {
            var ownerPath = AssetDatabase.GetAssetPath(root);
            var plan = root switch
            {
                SkillsConfig skill => PreviewImport(skill, path),
                BuffsConfig buff => PreviewImport(buff, path),
                MissionsConfig mission => PreviewImport(mission, path),
                EquipmentsConfig equipment => PreviewImport(equipment, path),
                _ => throw new ArgumentException("请选择技能、Buff、任务或装备配表。", nameof(root))
            };
            var window = ExcelAuthoringCommands.ShowPreviewWithContext(plan, path, ownerPath);
            if (root is EquipmentsConfig applied)
            {
                window.Applied += () => RememberEquipmentWorkbook(applied, path);
            }
            return window;
        }
        // 按领域选择对应工作表导出定义条目，不把任务参数并入同次导出。
        [MenuItem(ExportEntriesMenu, false, 2112)]
        private static void ExportSelected()
        {
            var root = SelectedRoot();
            if (!root)
            {
                throw new InvalidOperationException("请选择技能、Buff、任务或装备配表，或其中的条目。");
            }
            var path = EditorUtility.SaveFilePanel("导出条目工作簿", string.Empty, root.name, "xlsx");
            ExportWorkbook(root, path, isMissionParameterWorkbook: false, ConfirmOverwrite);
        }

        private static bool ConfirmOverwrite(string message) =>
            EditorUtility.DisplayDialog("覆盖整个工作簿", message, "覆盖", "取消");

        private static void ExportWorkbook(ScriptableObject root, string path, bool isMissionParameterWorkbook,
            Func<string, bool> confirmOverwrite)
        {
            string message = "现有工作表及格式将被替换。";
            if (isMissionParameterWorkbook)
            {
                message += "请将任务参数导出到独立的 .params.xlsx 文件。";
            }
            var output = ExcelAuthoringCommands.ConfirmOutput(path, destination => confirmOverwrite(message + "\n" + destination));
            if (output == null || !root)
            {
                return;
            }

            if (isMissionParameterWorkbook)
            {
                ExcelAuthoring.ExportList(((MissionsConfig)root).parameters, output, "params");
            }
            else if (root is SkillsConfig skill)
            {
                ExcelAuthoring.ExportScriptableObjects(skill.skills, output, "skills", skill.GetDataType());
            }
            else if (root is BuffsConfig buff)
            {
                ExcelAuthoring.ExportScriptableObjects(buff.buffs, output, "buffs", buff.GetDataType());
            }
            else if (root is MissionsConfig mission)
            {
                ExcelAuthoring.ExportScriptableObjects(mission.missions, output, "missions", mission.GetDataType());
            }
            else if (root is EquipmentsConfig equipment)
            {
                ExportEquipmentWorkbook(equipment, output);
            }
        }
        // 参数复用公共预览，计划负责两阶段只读校验；成功后才保存根并刷新缓存。
        [MenuItem(PreviewParametersMenu, false, 2113)]
        private static void ImportParameters()
        {
            var root = SelectedRoot() as MissionsConfig;
            if (!root)
            {
                throw new InvalidOperationException("请选择任务配表或其中的条目。");
            }
            var path = EditorUtility.OpenFilePanel("预览任务参数工作表（params）", string.Empty, "xlsx");
            if (path.Length == 0)
            {
                return;
            }
            var ownerPath = AssetDatabase.GetAssetPath(root);
            ExcelAuthoringCommands.ShowPreviewWithContext(PreviewParameters(root, path), path, ownerPath);
        }
        // 将所选任务根的参数定义导出到单独工作簿。
        [MenuItem(ExportParametersMenu, false, 2114)]
        private static void ExportMissionParameters()
        {
            var root = SelectedRoot() as MissionsConfig;
            if (!root)
            {
                throw new InvalidOperationException("请选择任务配表或其中的条目。");
            }
            var path = EditorUtility.SaveFilePanel("导出任务参数工作簿", string.Empty, root.name + ".params", "xlsx");
            ExportWorkbook(root, path, isMissionParameterWorkbook: true, ConfirmOverwrite);
        }

        [MenuItem(PreviewEntriesMenu, true)]
        private static bool CanImportEntries() => GetAuthoringError(SelectedRoot()) == null;

        [MenuItem(ExportEntriesMenu, true)]
        private static bool CanExportEntries()
        {
            var root = SelectedRoot();
            // 只有装备导出还会按根 GUID 记录路径，并要求配表已保存。
            return root && (root is not EquipmentsConfig || GetAuthoringError(root) == null);
        }

        [MenuItem(PreviewParametersMenu, true)]
        private static bool CanImportParameters() => GetAuthoringError(SelectedRoot() as MissionsConfig) == null;

        [MenuItem(ExportParametersMenu, true)]
        private static bool CanExportParameters() => SelectedRoot() is MissionsConfig root && root;

        // 从选中的领域根或条目的 parent 解析作者操作目标。
        private static ScriptableObject SelectedRoot() => Selection.activeObject switch
        {
            SkillsConfig root => root,
            BuffsConfig root => root,
            MissionsConfig root => root,
            EquipmentsConfig root => root,
            SkillConfigData data => data.parent,
            BuffConfigData data => data.parent,
            MissionConfigData data => data.parent,
            EquipmentConfigData data => data.parent,
            _ => null
        };

        // 菜单和实际读写共用前置检查。装备工作簿按主资产 GUID 记录，须在写文件前排除子资产。
        private static string GetAuthoringError(ScriptableObject root)
        {
            if (!root || !EditorUtility.IsPersistent(root) || EditorUtility.IsDirty(root))
            {
                return "领域配表必须是已保存且无未保存改动的资产。";
            }
            if (root is EquipmentsConfig && !AssetDatabase.IsMainAsset(root))
            {
                return "装备配表必须是已保存的主资产。";
            }
            return EditorApplication.isPlayingOrWillChangePlaymode ? "请退出 Play 模式后再操作领域配表。" : null;
        }

        private static void RequireEditableRoot(ScriptableObject root)
        {
            var error = GetAuthoringError(root);
            if (error != null)
            {
                throw new InvalidOperationException(error);
            }
        }

        // 已有领域目录使用独立条目模式，目录不存在则选择后端的根内子资产模式。
        private static string Folder(string path) => AssetDatabase.IsValidFolder(path) ? path : null;
        // 要求领域脚本可解析、可赋给目标基类型且具备公开无参构造，不在此创建实例。
        private static void RequireType<T>(string name, int id)
        {
            var type = string.IsNullOrEmpty(name) ? null : AssemblyTool.GetType(name);
            if (!DomainTypeRules.CanBind(typeof(T), type))
            {
                throw new InvalidOperationException($"领域脚本类型无效: ID={id}, class={name}");
            }
        }
    }
}
#endif

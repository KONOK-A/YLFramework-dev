# Gameplay 工作簿

Excel 包内置 Skill、Buff、Mission、Equipment 的 Editor 适配，将工作簿导入连接到各域的配置作者流程；它只修改定义资产，不创建或刷新运行实例。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 适配由 `com.kano.ylframework.excel` 提供，需同时安装 `com.kano.ylframework.gameplay`、`com.kano.ylframework` 和 `com.kano.ylframework.data-assets`。UPM 解析 `com.unity.addressables` 和 `com.unity.nuget.newtonsoft-json`。 |
| 程序集 | 自定义 Editor 预览脚本直接引用 `YLFramework.Domain.Excel.Editor`、`YLFramework.Excel.Editor` 及 `YLFramework.Skill`、`YLFramework.Buff`、`YLFramework.Mission`、`YLFramework.Equipment`。 |
| 命名空间 | 领域命令用 `YLFramework.Integrations.DomainExcel.Editor`，公共预览用 `YLFramework.Integrations.Excel.Editor`。配置根的命名空间与各域程序集同名。 |
| 初始化 | 安装 Gameplay 后由程序集局部条件 `YL_GAMEPLAY_PACKAGE` 启用。退出 Play 并保存配表后，在 Project 菜单或 Editor 脚本中发起预览。 |
| 生命周期与释放 | 调用方或接管计划的窗口负责确认、取消并释放 `ExcelImportPlan`。导入后由应用管理运行时配置的重新登记。 |

## 前置与启用

四个框架包使用同一源码修订。本地 / Git 来源须为全部自有包提供地址，完整步骤见[公共安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)。

适配位于本包 `Editor/Gameplay/`，由 Version Define 检测 Gameplay 包，无需设置全局 scripting symbol。

不装 Gameplay 仍可使用通用 SO / List / JSON 与 DataAssets 工作簿。Gameplay 不装 Excel 也可正常使用运行时及普通作者工具。直接使用下方 Project 菜单无需创建业务程序集。

## 最小流程

1. 退出 Play，选择已保存且无未保存改动的领域根，或该根的条目。先用各域普通作者工具完成类型绑定和基础配置。
2. 在 Project 中右键单击配表根或所属条目，选择 `YLFramework/玩法数据/导出条目`，按需要编辑对应工作表。
3. 在同一菜单下选择 `预览条目导入` 并打开 `.xlsx` 文件。检查错误和新增、更新、删除项，再点击「应用全部变更…」并在对话框中确认，或在预览窗口点击「取消」放弃预览。
4. 仅 `Applied` 后执行菜单接线的缓存刷新；Equipment 同时记录最近工作簿路径。运行时重新登记按应用生命周期完成，不由作者导入隐式接管。

| 根 | 工作表 | 主要校验 |
| --- | --- | --- |
| `SkillsConfig` | `skills` | `SkillBase` 具体类型可解析，具备 public 无参构造 |
| `BuffsConfig` | `buffs` | `BuffBase` 类型及真实 `EffectData` 引用 |
| `MissionsConfig` | `missions` | `MissionBase` 类型，条件数组引用根中已存在的参数 |
| `EquipmentsConfig` | `equipments` | Script 装备类型或 Asset 资源地址，跨根 ID 唯一 |

上述路径是 Project 菜单，不是包安装或生成目录。导出替换整个目标工作簿，不保留其他 sheet 或格式。

菜单按当前选中的根或条目判断可用性。导入预览和装备导出要求退出 Play 并保存配表。装备根还必须是主资产，校验通过后才会写入工作簿。技能、Buff、任务及任务参数的导出可以读取当前编辑值。定位装备工作簿目录只要求该主资产有仍然有效的工作簿记录。

## API 与校验责任

自定义预览脚本放在仅限 Editor 的程序集中。`DomainExcelCommands.PreviewImport` 为四类根分别提供同名重载，即使只传入 `SkillsConfig`，编译器也要解析另外三种参数类型。`ExcelAuthoringCommands.ShowPreview` 由 `YLFramework.Excel.Editor` 提供。使用自定义 asmdef 时，将下列六项合并到已有的 `references`，保留其他引用。

```json asmdef
{
  "references": [
    "YLFramework.Domain.Excel.Editor",
    "YLFramework.Excel.Editor",
    "YLFramework.Skill",
    "YLFramework.Buff",
    "YLFramework.Mission",
    "YLFramework.Equipment"
  ]
}
```

**完整示例** 将 `SkillWorkbookPreview.cs` 放入上述 Editor 程序集。调用 `Open` 时传入已保存且无待保存修改的技能根和用户选择的工作簿路径，窗口成功打开后接管计划。仅在应用变更后清除该配置根的查询缓存，让下一次按 ID 查询读取最新条目。

```csharp
using YLFramework.Integrations.DomainExcel.Editor;
using YLFramework.Integrations.Excel.Editor;
using YLFramework.Skill;

public static class SkillWorkbookPreview
{
    public static void Open(SkillsConfig root, string path)
    {
        var plan = DomainExcelCommands.PreviewImport(root, path);
        ExcelPreviewWindow window;
        try
        {
            window = ExcelAuthoringCommands.ShowPreview(plan);
        }
        catch
        {
            plan.Dispose();
            throw;
        }

        window.Applied += () =>
        {
            if (root)
            {
                root.ClearCache();
            }
        };
    }
}
```

根不合法或领域外部约束错误可能直接抛出，不能假设所有错误都只在 `plan.Errors`。全部类型化暂存行通过 `afterImport` 规范化和校验，未变化的非法行也会阻止提交；显示差异中的 JSON 不是领域对象传输格式。

`AddValidation` 在预览及写入前复核根状态、类型、效果 / 参数引用和跨根 ID，不在预览期间写资源，也不在提交后修补。脚本可解析或地址合法只表示定义通过该阶段校验，不表示实际 Prefab 已加载、组件完整或目标 Player 已保留类型。

## Buff 与 Equipment

Buff 的效果列通过领域转换器解析为真实 `EffectData` 引用。效果资产在提交前再次核对；本适配不导入或创建全局 Buff Effect 库。

Equipment 在暂存阶段同步 Script 类型及 `equipmentClassGuid`。Script 模式要求普通、具体且有 public 无参构造的 `IEquipment` 实现；Asset 模式校验 `projectName/assetName` 可组成 `ResourceAddress`，不在导入时加载 Prefab 或检查其 `IEquipment` 组件。

Equipment 采用本根独占目录 `Assets/YLFrameworkData/Equipment/<根GUID>/`，即使目录尚不存在也不回退到不明确的输出；预览 / 取消不创建该目录。跨根 ID 在预览和提交前复核，失败不作为部分导入成功。

`ExportEquipment(root, path)` 导出并记录路径，`GetEquipmentWorkbook(root)` 从本机偏好键 `YLFramework.Equipment.Excel.<根GUID>` 读取记录。通过菜单成功导入后也会记录路径。`打开装备工作簿目录` 在文件存在时启用。最近工作簿入口专用于装备配表，路径仅保存到本机偏好。

## Mission 参数

任务条目与参数使用独立工作簿、独立提交，没有跨 sheet 的原子导入。推荐先准备参数，再导入引用它们的任务条件；不能把两次覆盖同一工作簿当作合并导出。

- `ExportParameters(values, path)` 输出单独的 `params` 工作表，建议使用不同的 `.params.xlsx` 文件。
- 选中任务配表根或所属条目后，可在 Project 右键菜单 `YLFramework/玩法数据` 使用 `导出任务参数` 或 `预览任务参数导入`。参数导入使用公共 `ExcelPreviewWindow`。
- 根感知参数计划在预览和提交前检查根为干净状态，以及变更后所有任务条件仍能找到参数；改名或删除会破坏引用时，先通过普通作者工具同步条件。
- 只有 `Applied` 后菜单才保存根并 `ClearCache()`。计划自身承担只读约束，不依赖窗口来维持提交前检查。
- public 的 `PreviewParameters(path, List<MissionParameter>)` 是通用列表计划，不知道所属根，不检查任务条件、不保存根、不刷新 Manager；自定义调用者承担这些额外责任，不能把该重载当成根感知事务。

参数 `name` 是稳定行键。当前 JSON / Excel 协议中的 `param_name/only_can_set_in_progress/only_can_set_larger/des/custom_data` 按显式声明解释，不从 C# 字段拼写推断。

## 错误、所有权与限制

调用方或预览窗口拥有一次性计划，关闭或取消释放暂存对象；确认后检查实际 `Result/Errors`。预览过期、引用变化或验证失败时重新生成计划，不跳过约束重试提交。

SO / List / JSON 的提交和恢复边界分别由[通用 Excel 手册](README.md#错误恢复与限制)说明。SO 失败会尝试恢复本次文件和内存状态，回滚不完整保留恢复目录；不承诺多工作簿事务、通用 Undo 或回滚任意业务副作用。

## 相关文档

- [Excel 使用手册](README.md)
- [Gameplay 使用手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.gameplay/Documentation~/README.md)
- [适配源码与许可入口](../Editor/Gameplay/README.md)

跨包链接指向源码仓库当前文档。

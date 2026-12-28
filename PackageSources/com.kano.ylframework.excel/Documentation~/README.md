# Excel 使用手册

Excel 包把 `.xlsx` 作为作者输入：先解析和校验为一次性预览计划，再由用户明确确认写入。支持 ScriptableObject 定义资产、普通 List 与 JSON 输出，三种后端的所有权和恢复能力不同。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | `com.kano.ylframework.excel` 依赖 `com.kano.ylframework`、`com.kano.ylframework.data-assets` 和 `com.unity.nuget.newtonsoft-json`。领域工作簿和本地化引用分别选装 `com.kano.ylframework.gameplay` 和 `com.kano.ylframework.localization`。 |
| 程序集 | Editor 脚本引用 `YLFramework.Excel.Editor`。直接使用根、作者 API 或字段特性时，分别加 `YLFramework.DataAssets`、`YLFramework.DataAssets.Editor` 或 `YLFramework.Runtime`。Excel 窗口自身引用 `YLFramework.Editor`，调用方无需为此添加引用。 |
| 命名空间 | 工作簿用 `YLFramework.Integrations.Excel.Editor`，字段特性用 `YLFramework.Excel`，数据根和作者 API 分别用 `YLFramework.DataAssets`、`YLFramework.Editor.DataAssets`。 |
| 初始化 | 无需启动运行时服务。退出 Play 并保存目标资产后，在 Editor 选择工作簿并生成预览。 |
| 生命周期与释放 | 预览窗口接管后在关闭时释放 `ExcelImportPlan`。自行处理时由调用方确认或取消，并在所有退出路径上释放计划。 |

## 前置与程序集

作者脚本放在使用工程的 Editor 目录或 Editor-only asmdef 中。随包 MiniExcel 1.31.2 只在 Editor 使用，无需另行下载或复制 DLL。主包 `YLFramework.Excel` 仅定义字段 Attribute、转换器基类与 `ExcelFieldsType`，不提供运行时 xlsx 读写。

## 最小作者流程

1. 在使用工程创建并保存 DataAssets 根，使用 DataAssets 工具创建条目、修复诊断；根和条目不能有未保存改动。
2. 打开 `YLFramework/数据/Excel 数据工作簿`，选择「配表」，点击「导出工作簿…」并选择输出文件。父目录必须存在。导出无需先填下方的导入路径。
3. 编辑导出的 `.xlsx`，保留三行表头和稳定 ID。导出会替换整个目标工作簿，包括其他工作表与格式，覆盖前先确认。
4. 在「从现有工作簿预览导入」区浏览或输入工作簿路径，点击「预览导入」。可在分类中搜索 ID、行键或输出路径。若预览包含名称，输入旧名或新名的一部分也能定位条目。没有可靠名称时按键搜索。在确认区核对整批数量、删除数量和当前显示数量，再点击「应用全部变更…」并确认。筛选只改变可见条目，确认后仍会应用整批变更。错误页始终显示全部错误，返回变更页会恢复搜索。请先修复错误并重新预览。在确认对话框点击「取消」会返回预览。点击预览窗口底部的「取消」或关闭窗口才会放弃预览。
5. 确认成功后检查资产字段和引用。文件、目标或依赖引用在预览后变化时，重新生成预览，不能强行复用原计划。

通过工作簿窗口、玩法数据导出菜单或 `ExcelAuthoringCommands.ExportList`、`ExportScriptableObjects` 选择路径时，工具会核对选定的目标。导出期间若原文件被改写或移除，或者新路径被占用，请核对后重新选择路径。直接给底层导出 API 传入路径仍允许覆盖，调用方负责确认。写入前的检查不能代替跨进程文件锁。

窄窗下选中条目可在列表和详情间切换。对于可准确比较的同类型简单快照，更新项优先展示变动字段，例如 `Price` 从 `20` 改成 `35`。字符串保留引号，`null`、空字符串与缺失字段分开显示。展开「查看完整数据」核对原文。类型不同、含嵌套结构、原文过长或无法无损比较时，窗口说明原因并显示原文预览。同一 ID 更换类型仍计入更新，导入 ScriptableObject 时会替换原对象，原引用可能失效。预览文字过长时，点击「复制全文」可取得完整原文。若已应用但暂存清理失败，先查看错误和已写入的目标，不要重复提交。

也可以在 Project 中右键单击 DataAssets 根，选择 `YLFramework/编辑数据工作簿` 打开绑定该根的面板。普通 DataAssets Inspector 可独立使用。安装 YLFramework Localization 后，原有窗口和 `DataAssetsExcelCommands` 自动校验官方本地化引用。导出在临时副本上转换稳定身份，导入在暂存行上解析并于提交前复核，允许修复现有的失效引用。成功导出或应用导入后，最近工作簿按配表 GUID 保存在本机 `EditorPrefs`，键前缀为 `YLFramework.DataAssets.LastWorkbook.`。路径旁的 `⋯` 菜单提供「定位工作簿」和「清除路径记录」。

## 工作簿格式

| 行 | 内容 |
| --- | --- |
| 第 1 行 | 字段协议名，大小写精确，不能重复 |
| 第 2 行 | `Int/Float/Double/String/Bool/Long/Json/ObjectReference/Enum` 列型，不区分大小写 |
| 第 3 行 | 描述，导出时取字段 `Tooltip` |
| 第 4 行起 | 数据，完全空白的行跳过 |

`boolean` 作为 `Bool`，`int64` 作为 `Long` 解释；`None` 不能作为有效列型。数值转换使用 `InvariantCulture`，非有限浮点数拒绝；长整型和浮点导出使用文本避免工作簿数值精度损失。只支持 `.xlsx`，不是通用 Excel 格式或公式计算引擎。

**完整示例** 在引用 `YLFramework.Runtime` 的程序集中定义普通列表行 `ItemRow`。默认列名为 `field.Name`，用 `ExcelColumnName` 将 `displayName` 映射到 `display_name`。

```csharp refs=YLFramework.Runtime
using YLFramework.Excel;

public sealed class ItemRow
{
    [ExcelScriptableObjectId] public int id;
    [ExcelColumnName("display_name")] public string displayName;
    public int price;
}
```

`ExcelIgnore` / `JsonIgnore` 排除字段。字段可以是 public，或显式标记 `SerializeField/SerializeReference` 的实例字段；readonly、非序列化字段不参与，属性不是普通列字段。反射转换资格不等于 Unity 一定能把该字段持久化。

SO 必须有唯一 `ExcelScriptableObjectId` 标记字段，或可识别的 `id` 字段。ID 限稳定的 string、enum 或整数，不能空、重复，不能使用自定义 ID 转换。SO 导出包含 `DATA_TYPE_FULL_CLASS_NAME` 列，导入只接受与绑定数据类型兼容、可实例化且唯一可解析的具体类型。

`ObjectReference` 使用 `GUID[:localFileID]`，SO / List 导入会解析真实资产并检查目标类型；JSON 输出只校验格式并保留文本。`Json` 列解释为 JSON 值，enum 使用枚举文本；不根据 namespace、程序集或 Unity 字段别名猜列名。

## Excel 转 JSON

1. 打开 `YLFramework/数据/Excel 转 JSON`，在「工作簿」输入或浏览选择 `.xlsx` 文件。
2. 「工作表」默认使用工作簿中的第一张表，也可从列表指定。填写「JSON 输出路径」，输出文件的父目录须已存在。「导出选项」中的「排除字段前缀」是可选项，按大小写精确匹配列名。
3. 点击「生成预览」，检查错误以及「新建文件」「覆盖已有文件」或「内容相同」的提示。有变更时可查看拟导出的 JSON，覆盖时也可切换查看现有 JSON。预览保留 JSON 缩进，长行可横向滚动。长内容只显示片段，可点击「复制全文」。生成预览不会写入输出文件。有预览时可用「重新预览」更新结果。
4. 点击「核对导出…」，在当前窗口核对输出路径和新建或覆盖提示，再点击「导出」或「覆盖并导出」。点击「取消」会返回原预览。可点击「放弃预览」结束本次预览。修改设置后需重新生成预览。写入前会复核工作簿和输出文件的哈希，文件已变化时需重新预览。
5. 导出成功后，可「复制路径」或「定位输出」。

窗口较宽时，设置与预览并排显示。缩窄时，通过「设置」和「预览与结果」两个页签切换。在预览页修改工作簿路径会撤销旧预览。路径有误时，先在输入框下方查看原因，修正后按「返回设置」重新生成预览。

## 代码入口

### SO、List 与 JSON

| 任务 | API 与边界 |
| --- | --- |
| SO 导出 | `ExcelAuthoring.ScriptableObjectToExcel(values, path, sheetName, dataType)`，稳定 ID 与具体类型列 |
| SO 预览 | `PreviewScriptableObjects(path, values, owner, assetFolder, ...)`，`values` 必须是 owner 实际序列化列表，不接受副本 |
| List 导出 | `ListToExcel<T>`，按声明行类型导出字段，无 `class, new()` 泛型约束 |
| List 预览 | `PreviewList<T>`，要求 `T : class, new()`；确认后用新行替换整个列表，不在原行合并 |
| JSON 预览 | `PreviewJson(path, jsonPath, excludePrefix, sheetName)`；输出 JSON 数组，输入输出必须不同 |
| DataAssets | `DataAssetsExcelCommands.Export(root, path)` / `PreviewImport(root, path)`，校验根绑定与条目所有权 |
| 公共预览窗口 | `ExcelAuthoringCommands.ShowPreview(plan)`，窗口持有并在关闭时释放计划 |

以下两个片段放在 Editor 方法体中，文件顶部引入 `YLFramework.Integrations.Excel.Editor`。`string path` 是用户选择的绝对 `.xlsx` 路径。

**方法片段** 传入已保存的 `YLFramework.DataAssets.ScriptableObjectConfigs root` 和上述 `path`。窗口成功打开后由它持有计划，打开失败时由调用方释放并传递异常。

```csharp
var plan = DataAssetsExcelCommands.PreviewImport(root, path);
try
{
    ExcelAuthoringCommands.ShowPreview(plan);
}
catch
{
    plan.Dispose();
    throw;
}
```

**方法片段** 自行处理上文的 `ItemRow` 时，传入 `System.Collections.Generic.List<ItemRow> rows`、上述 `path` 和 `System.Func<ExcelImportPlan, bool> confirm`。由 `confirm` 展示本次 `Changes`，仅在用户确认后返回 `true`。

```csharp
using var plan = ExcelAuthoring.PreviewList<ItemRow>(path, rows);
if (plan.CanCommit)
{
    UnityEngine.Debug.Log(plan.Commit(confirm(plan)));
}
foreach (var error in plan.Errors)
{
    UnityEngine.Debug.LogError(error);
}
```

`CanCommit` 表示待处理、无已记录错误且有应用回调，不预先执行提交校验。`Changes` 为空也可能仍有应用回调；不要只凭差异数量跳过必要的规范化和校验。

### 扩展校验与转换

SO 的 `initialize` 仅初始化暂存对象，`afterImport` 在每一行字段转换后、差异生成前规范化暂存对象，不得改外部资产或全局状态。自定义字段转换也必须控制副作用，后端不能回滚任意外部行为。

`ExcelImportPlan.AddValidation(check)` 用于只读约束：添加时立即执行，成功后在真正写入前再次执行。添加时异常直接抛出；提交时异常记入计划错误。它不是提交后修补入口。

## 所有权与提交

`ExcelImportPlan` 是一次性 `IDisposable`。`Commit(true)` 明确确认，`Commit(false)` 永久取消；已终结计划只返回原 `Result`。终态为 `Applied/Cancelled/Failed`，`Dispose()` 取消仍待处理的计划并释放暂存对象，不撤销已应用结果。

SO 默认只管理 owner 同文件的子资产；`assetFolder` 显式选择独占目录中的独立主资产。owner 必须是 `Assets/` 下已保存的主 SO，操作不在 Play / 即将进入 Play 时进行。导入检查实际列表、现有条目所有权与输出路径，拒绝覆盖不属于本次操作的资产。Unity 会按文件保存，根文件中未参与导入的子资产有未保存改动时也会阻止预览和提交。

同 ID 同类型条目在暂存副本导入，确认时原位复制；新增或换型创建新资产，不保证换型保留资产身份。缺少于输入的自有条目可被删除，预览必须核对删除差异。DataAssets 导入使用本根 GUID 目录，非本根所有的条目会使预检失败。

提交前复核工作簿、owner、列表、原条目、暂存状态、外部资产引用、磁盘文件与目标路径。过期输入被拒绝，修复后重新预览。成功导入保存目标资产，但不自动刷新已登记的 Runtime 领域实例。

## 错误、恢复与限制

- 工作簿解析、单元格转换、重复列 / ID、非空未知列等错误进入 `Errors` 并阻止提交。即使只有三行表头，定义了 ID 的列表和 SO 也必须包含绑定类型的 ID 列，列名和列型必须匹配。有数据的多态 SO 表按每行具体类型识别 ID，显式标记优先于基类的约定字段。合法空表仍可预览删除全部现有条目，确认后才会应用。没有 ID 字段的普通列表继续按行号匹配。
- 取消和仅预览不写目标；提交失败会记录异常。暂存清理异常可直接传播，不能只看 `Result` 忽略释放失败。
- SO 提交前会备份资产、配套 `.meta` 和内存状态。提交失败时按原始字节恢复文件。已读取文件内容后遇到短暂共享冲突时，整批最多额外等待 150 毫秒。首次读取被拒绝、等候期间内容改变，或待重建的路径被其他文件占用时，停止覆盖并保留备份。
- 回滚不完整时，错误信息会给出 `Temp/Extensions.Data.Excel/Recovery/<标识>/` 的路径。请在关闭 Editor 前保存其中的原文件与清单，检查实际资产状态，再决定恢复或重试。
- SO 导入不是跨文件原子事务，也不提供通用 Undo 撤销保证；普通作者字段编辑的 Undo 不等于工作簿导入可整批 Undo。批量导入前使用版本控制或备份，不依赖预览成功替代提交验证。
- List 只替换目标容器；JSON 使用临时文件替换目标文件。两者不与 SO 或其他工作簿组成原子事务，源文件哈希检查也不是持续文件锁。
- 本包只用于 Editor。输出配置、工作簿与最近路径属于使用工程，更新或移除包不会自动覆盖 / 删除它们。
- 同时安装 Gameplay 才启用[领域工作簿](Gameplay.md)。本地化引用继续使用同一 DataAssets 工作簿窗口导入和导出。安装 Localization 后自动启用[配置表引用校验](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.localization/Documentation~/README.md#配置表引用)。

## 相关文档与来源

- [包入口](../README.md)
- [Gameplay 适配](Gameplay.md)
- [DataAssets 配置手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.data-assets/Documentation~/README.md)
- [公共安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)与[框架快速开始](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/QuickStart.md)
- [MiniExcel 许可证](../Editor/Licenses/MiniExcel-LICENSE.txt)、[署名](../Editor/Licenses/MiniExcel-ATTRIBUTION.txt)与[依赖来源声明](../Editor/Dependencies.json)

跨包资料按包 ID 和包内路径定位。

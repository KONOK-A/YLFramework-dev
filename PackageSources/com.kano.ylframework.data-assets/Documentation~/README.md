# DataAssets 使用手册

DataAssets 用于组织共享 ScriptableObject 定义：根保存有序条目引用，条目以业务 ID 标识，管理器只登记明确提供的根，不扫描资产或自动加载。运行实例应把可变状态保存在自己的对象中。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | `com.kano.ylframework.data-assets` 依赖 `com.kano.ylframework`。工作簿导入另装 `com.kano.ylframework.excel`。 |
| 程序集 | 业务 asmdef 引用 `YLFramework.DataAssets`。[通过 Resource 加载](#通过-resource-加载)时再引用 `YLFramework.Runtime`。作者 API 只供 Editor 引用 `YLFramework.DataAssets.Editor`。 |
| 命名空间 | 根和条目用 `YLFramework.DataAssets`，资源用 `YLFramework.Resource`，作者工具用 `YLFramework.Editor.DataAssets`。 |
| 初始化 | 查询前在主线程用 `AddConfig` 登记已有根，或在应用启动 `ResourceStartup` 后按地址加载。 |
| 生命周期与释放 | 借读结束后，登记者释放 `ScriptableObjectRegistration` 或异步加载句柄。外部根由提供方保活，应用最后停止资源系统。 |

## 前置与配置

1. 通过 Project 的 `Create/YLFramework/通用数据配置` 创建 `ScriptableObjectConfigs`，保存在使用工程的 `Assets/` 下。
2. 打开 `YLFramework/数据/通用数据配置`，在顶栏选择或新建配表。在「配表设置」中，通过「基类脚本」可绑定 `ScriptableObjectData` 或其派生类。
3. 在列表上方点击「新建条目」并选择具体类型。在详情中填写根内唯一的 `id`、`configName` 及业务字段，再点击顶栏「保存」。新条目位于 `Assets/YLFrameworkData/DataAssets/<根GUID>/`。

窄窗用「条目」「条目详情」和「配表设置」切换。按名称或 ID 搜索后，详情与右键操作只针对可见的选中项。批量「解除引用」可一次撤销，原资产会保留。点击 ID 或名称表头会调整整张表的顺序，包含当前被筛掉的条目。表头箭头反映整表的当前顺序。改名、改 ID、追加或撤销导致顺序不再符合所选规则时，箭头消失，条目不会自动重排。手动拖动排序前先清除搜索。顶栏「定位配表」和详情「定位条目」分别定位根资产与当前数据。若名称或 ID 编辑期间发生外部修改，窗口会保留新的外部值，并在字段旁提示核对。请根据最新值重新输入后再保存。

自定义条目继承 `ScriptableObjectData`；`typeScriptGuid` 为空时使用默认基类，非空时必须解析为可用且无开放泛型参数的条目类型。切换绑定不能排除根中已有条目。

**添加业务字段**　在条目派生类中声明 `[UnityEngine.Header("奖励")] public int amount = 3;`。按上面的步骤新建该类型的条目，展开详情的「自定义属性」，应看到「奖励」小标题和初始值 3。改成 5 后点「保存」，再用「定位条目」找到资产，在默认 Inspector 的「自定义属性」中核对数值。

窗口按 Unity 的可见顺序收集顶层序列化字段。条目的新增字段放在「自定义属性」，`ScriptableObjectConfigs` 派生根的新增字段放在「配表设置」。「图标」里的 Project ID 和项目内路径共同决定右侧的预览。可手动填写，也可以在「Project ID」右侧点下箭头选项目，再点路径右侧的圆点选项目内资源。Inspector 多选时保留文本编辑，选择菜单只在单选时可用。点击有效预览可定位主资产，未配置、地址不完整或解析失败时不能定位。列表和嵌套对象保留 Unity 的展开方式。`[Header]` 只添加小标题。

可编辑的自有条目若有专用 `CustomEditor`，详情优先显示该编辑器。使用默认详情或「配表设置」时，可给可编辑的新增字段标注 [主包的 `CustomPropertyGui` 派生特性](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/Attributes.md#custompropertygui)，单独替换该字段的绘制方式。当前表借用的外部条目只展示数据，不调用条目的自定义编辑器或字段绘制器。

## 最小用法

**完整示例** 将 `DataAssetsExample.cs` 挂到场景对象，把已保存的配置根赋给 `root`，并填写要查询的条目 ID。

```csharp refs=YLFramework.DataAssets
using UnityEngine;
using YLFramework.DataAssets;

public sealed class DataAssetsExample : MonoBehaviour
{
    [SerializeField] private ScriptableObjectConfigs root;
    [SerializeField] private int entryId = 1;
    private ScriptableObjectRegistration registration;

    private void OnEnable()
    {
        registration = ScriptableObjectManager.AddConfig(root);
        var entry = registration.Config.GetScriptableObjectData(entryId);
        Debug.Log(entry ? entry.configName : "未找到配置");
    }

    private void OnDisable()
    {
        registration?.Dispose();
        registration = null;
    }
}
```

这里的条目是借读引用。业务对象停止使用条目后才能释放登记；直接引用根的外部 owner 仍须保证根和条目在使用期间存活。

## 常用任务

### 查询根与条目

- `ScriptableObjectManager.GetConfig(name)` 使用登记时的资产对象名 `root.name`，不是 `displayName`。也可先用 `StringToHash(name)` 取得哈希；不同根的名称或哈希冲突会在登记时拒绝。
- `GetScriptableObjectData(id)`、`GetScriptableObjectData<T>(id)` 和名称重载借读条目；缺失或泛型类型不符返回 null。名称按 Ordinal 精确匹配，重名歧义抛错，不按列表顺序任选一项。
- `TryGetIdRange` 区分空根与包含 ID 0 的根；`MinId/MaxId` 在空根中均为 0。索引忽略空槽，但拒绝重复 ID。
- `GenerateId()` 只计算当前未占用的正 ID，不创建条目、不预留 ID。`GetIcon(id)` 只返回定位信息，不加载图片。
- `ClearCache()` 丢弃查询索引，不清空条目或释放资产。共享定义不应在运行时被业务逻辑改写。

### 通过 Resource 加载

先由应用启动并持有 `ResourceStartup`。以下两段均从 `ResourceStartup.Resources` 借用 `ResourceSystem resources`，文件顶部引入 `UnityEngine`、`YLFramework.DataAssets` 和 `YLFramework.Resource`。将配置根登记为官方 Addressables 条目，例如 `game/config/items`。`new ResourceAddress("game", "config/items")` 对应该地址，不挂载私有 Catalog，也不登记另一套资产类型清单。

| 入口 | 返回值与责任 |
| --- | --- |
| `AddConfig(root)` | `ScriptableObjectRegistration`；借用外部根，不取得其资源所有权 |
| `Load(resources, address)` | `ScriptableObjectRegistration`；只增持 YL 已持有的根，登记持有独立 `AssetLease` |
| `LoadAsync(resources, address)` | `ScriptableObjectAsset<ScriptableObjectConfigs>`；拥有本消费者请求、成功根租约及关联登记 |

冷资源使用 `LoadAsync`。同步 `Load` 未命中已加载租约时抛 `ResourceException`，`Kind == ResourceError.InProgress`；不会发起加载、阻塞等待或返回 null。只让外部 Addressables 持有资产，不等于它已经进入 YL 的热资源集合。

**方法片段** 放入返回 `System.Collections.IEnumerator` 的协程，使用上文的 `resources` 查询 ID 1。让协程运行到结束，以便退出时归还句柄。

```csharp refs=YLFramework.DataAssets,YLFramework.Runtime
using var owner = ScriptableObjectManager.LoadAsync(resources, new ResourceAddress("game", "config/items"));
yield return owner;
if (owner.Status != ResourceRequestStatus.Succeeded || !owner.IsValid)
{
    Debug.LogException(owner.Error ?? new System.OperationCanceledException());
    yield break;
}

var entry = owner.Asset.GetScriptableObjectData(1);
Debug.Log(entry ? entry.configName : "未找到配置");
// 此处借读已结束；using 退出后不能继续保留 entry 使用。
```

等待完成本身不会释放句柄。若协程可能被中断，或 UI 需要长期借读，把 owner 存入业务所有者，在停用、销毁或取消时显式 `Dispose()`。`IsDone` 只表示请求已终结，`IsValid` 才表示当前仍持有有效租约。失败原因见 `Error`。

**方法片段** 放入主线程的 `async Task` 方法，沿用上文的引入和 `resources`。调用 `Load` 时保留预加载租约，方法退出时依次释放登记和租约，获取或登记异常由等待方处理。

```csharp refs=YLFramework.DataAssets,YLFramework.Runtime
var address = new ResourceAddress("game", "config/items");
using var warm = await resources.AcquireAssetAsync<ScriptableObjectConfigs>(address);
using var registration = ScriptableObjectManager.Load(resources, address);
Debug.Log(registration.Config.name);
```

### 单例配置与作者操作

`SingletonScriptableObjectConfigs<T>` 供以自身具体类型封闭的 SO 子类使用。`LoadAsync` 显式加载，`Instance` 仅借读有效结果，不会自动创建或加载。已有有效或在途加载时再次加载会拒绝；`Release()` 或 owner `Dispose()` 结束责任。

作者窗口支持条目复制、改名、排序和诊断。字段编辑、改名、排序等操作保留相应 Undo；创建新条目不注册创建 Undo。删除会核对根引用、`parent` 和实际资产位置，只删除本根拥有的条目；外部条目只解除引用。独立主资产和根的物理删除不可 Undo，须明确确认，根内子资产删除使用 Undo；删除根按顺序处理，不提供整批失败回滚。保存是显式操作，不把 getter 当成扫描或写盘入口。

宽窗口可以拖动分隔线。窄窗口使用「条目」「详情」「配表设置」切换，双击条目可打开详情。底栏的问题数能跳到配表诊断，从诊断选「定位列表行」可找到重复 ID 或缺失引用所在的行。右键「创建副本」会为选中的条目创建新资产并分配新的 ID。如果筛选会隐藏新建或刚改名的条目，窗口会自动清除筛选并保留当前操作的条目。手动清除筛选仍会恢复此前隐藏的选项。

编辑条目名称或 ID 后可直接点击顶栏「保存」。外部引用在当前配表窗口中只读，可从可编辑配表的列表右键解除引用，或通过「定位条目」找到原资产。

需要工作簿时，安装 Excel 包并打开 `YLFramework/数据/Excel 数据工作簿`。工作簿路径只按根 GUID 保存到本机 `EditorPrefs`。MiniExcel 和 Excel Editor 后端归 Excel 包所有。安装 Localization 包并添加官方本地化引用字段后，继续使用同一工作簿窗口。引用将由选装适配器在导入、导出时检查。

## 字段与地址

| 数据 | 当前字段与含义 |
| --- | --- |
| 配置根 | `displayName` 是显示名，`configs` 保存条目列表，`typeScriptGuid` 保存「配表设置 → 基类脚本」绑定的脚本 GUID |
| 配置条目 | `parent/id/configName/icon/description`；所属根、根内 ID、名称、图标定位和说明 |
| 图标定位 | 序列化字段 `projectName/iconName` 分别对应 Project ID 和项目内路径，共同组成 Addressables 地址 `projectId/path`。`TryGetAddress` 构造地址。 |
| 条目工作簿表头 | `configName` 对应 `config_name`，`description` 对应 `des`。自定义条目的列按实际字段及 `ExcelColumnName` 声明确定 |

DataAssets 工作簿读写 `root.configs` 中的条目，按配置根已绑定的条目类型解释各列。`type_script_guid` 是根字段 `typeScriptGuid` 的列名声明，不属于常规条目工作簿。要更换条目类型，请在「配表设置」中修改绑定。

配置资产和生成数据属于使用工程。更新或移除包不会删除这些数据。

## 所有权、错误与限制

- 同一根可由多个 owner 登记，每份返回值只释放自己的登记和租约。普通消费者用自身句柄 `Dispose()`；`RemoveConfig` 会撤销匹配根的全部登记，只用于明确的域级管理。
- `Clear()` 关闭 DataAssets 的所有登记与加载，包括单例配置，不关闭应用共享的 `ResourceSystem`。普通 owner 退出只释放自己；只有应用明确结束整个 DataAssets 域时才调用 `Clear()`。
- 先让 UI 和业务停止借读配置，再释放登记或加载句柄、调用所持单例的 `Release()`，最后由应用执行 `await startup.StopAsync()`。若抛出 `Kind == ResourceError.Busy` 的 `ResourceException`，应由实际持有人归还阻塞租约，再用原 `ResourceStartup` 重试。
- Resource Scope 只管理其接纳的资源租约，不是业务 registry。关闭 Scope 不等于 `ScriptableObjectManager.Clear()`，也不能把 `ScriptableObjectRegistration` 或 `ScriptableObjectAsset<T>` 当成可交给 `Scope.Own` 的资源租约；业务 owner 仍负责注销。
- 在 Unity 主线程使用这些 API。根和条目都是 Unity 对象，不提供后台访问或复制隔离。
- 注册失败、重复 ID、名称歧义或失效登记会明确报错。异步加载成功取得资源后仍可能因登记校验失败而 `Failed`，并归还本次根租约；这不撤销其他 owner 的成功登记。加载未完成时 Dispose 只撤销本消费者等待，不取消其他消费者，也不让迟到结果重新登记。
- 配置根要求精确的主资产地址。官方地址未找到、类型不符或资源会话不可用时检查 `Error`；同步热路径的 `InProgress` 不能当成“配置不存在”。
- 资源通过官方 Addressables 内容流程与 Player 一起构建、发布和验证，不手工维护私有 Catalog 或摘要，也不能把一次 Editor 读取当成 Player / AOT 验证。
- 自定义派生类型、反射成员及其 IL2CPP 保留由应用负责；仅登记根类型不等于保留全部业务子类。

## 相关文档

- [包入口](../README.md)
- [Excel 作者手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.excel/Documentation~/README.md)
- [Resource 使用说明](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/Resource.md)
- [公共安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)与[框架快速开始](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/QuickStart.md)

跨包资料按包 ID 和包内路径定位。

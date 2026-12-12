# 窗口与视图（UI）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

[打开第一个窗口](#打开第一个窗口) · [Module 与 MVC](#module-与-mvc) · [打开与配置](#打开与配置) · [实例与请求](#实例与请求) · [生命周期与显示](#生命周期与显示) · [根与资产](#根与资产) · [输入边界](#输入边界) · [Tips 与控件](#资源tips-与控件)

## 打开第一个窗口

在 Package Manager 的 YLFramework → Samples 导入 **Basic Panels**，打开 `BasicPanels.unity` 并进入 Play。依次点击 **Open A → Present B → Run A callback**，可以看到 A 的迟到回调无法关闭仍在展示的 B。**Close current** 关闭 B，**Open guide** 演示无参窗口。样例的 Module 使用空启动配置，直接引用两个 Prefab。 [Basic Panels 样例](../../Samples~/BasicPanels/README.md)

### 从空场景接入

1. 从 Project 的 Packages 中把 `Packages/com.kano.ylframework/Runtime/Core/Resources/YLFramework/Core/Canvas.prefab` 拖到空场景的 Hierarchy。这个 Prefab 自带 `UIRootContext`、`GraphicRaycaster` 和已绑定的 Layer 0 容器。Play 时框架会为可用的根借用或创建 `EventSystem`。
2. 新建 `ItemDetailsPanel.cs`。在 Layer 0 容器下临时创建一个 uGUI Panel，添加 uGUI `Text` 子物体作为标题。把脚本挂在窗口根的 RectTransform 对象上，在 Inspector 把文本拖进 **Title**。把窗口从 Hierarchy 拖到 `Assets` 保存为 Prefab，然后移除场景里的临时窗口。

```csharp
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

public sealed class ItemDetailsPanel : Panel<int>
{
    [SerializeField] private Text title;

    protected override void OnOpen(int itemId)
    {
        title.text = $"Item {itemId}";
    }
}
```

3. 新建 `ItemMenuStartup.cs`，把 `ItemMenuStartup` 挂到场景中独立的空 GameObject。将场景里的 Canvas 实例拖进 **UI Root**，将 Project 中的窗口 Prefab 拖进 **Details Prefab**。脚本等待 Module 启动完成，再绑定 `PanelRoot` 并打开窗口。

```csharp
using System.Collections;
using UnityEngine;
using YLFramework.Core;

public sealed class ItemMenuStartup : MonoBehaviour
{
    [SerializeField] private UIRootContext uiRoot;
    [SerializeField] private ItemDetailsPanel detailsPrefab;
    private ItemMenuModule _owner;

    private IEnumerator Start()
    {
        var request = ModuleManager.StartUpModule<ItemMenuModule>();
        yield return request;
        if (request.Exception != null)
        {
            Debug.LogException(request.Exception, this);
            yield break;
        }

        _owner = (ItemMenuModule)request.Module;
        _owner.PanelRoot = uiRoot;
        _owner.OpenPanel(detailsPrefab, 42);
    }

    private void OnDestroy()
    {
        if (_owner?.State == ModuleState.Running)
        {
            _owner.Close();
        }
    }
}

public sealed class ItemMenuModule : Module
{
    public override void OnStart()
    {
    }
}
```

进入 Play 后，标题会显示 `Item 42`，窗口实例位于场景 Canvas 的 Layer 0 容器下。这个示例沿用 Module 默认的空启动配置，使用直接 Prefab 引用。业务使用 asmdef 时按[安装指南](../Installation.md#最小主包)引用 `YLFramework.Runtime`。

无参窗口继承 `Panel`，有数据的窗口继承 `Panel<TArgs>`。关闭按钮可通过 UnityEvent 绑定当前窗口的 `Close()`。如需延迟关闭，在打开后保存 `var handle = window.CaptureHandle();`，回调返回 Unity 主线程后调用 `handle.TryClose()`。

## 职责与依赖

`Module` 拥有业务窗口和在途请求。`PanelBase : View` 复用 Core 的 Model、事件和实例归还机制；`PanelManager` 协调同源打开、排序与输入。窗口使用 UGUI，直接 Prefab 入口无需资源 Provider。普通 View 使用 `LoadView / AttachView` 和 `LoadViewArgs`；场景窗口使用 `AttachPanel`。开窗、显示和句柄操作均在 Unity 主线程执行。 [Module 窗口入口](../../Runtime/Core/Modules/Module.Panels.cs) · [窗口基类](../../Runtime/Core/UI/Windows/PanelBase.cs) · [View](../../Runtime/Core/MVC/Views/View.cs)

## Module 与 MVC

`Module` 持有自己的 Model、Controller 和 View。创建具体子类并实现 `OnStart()`，在应用启动协程中调用 `ModuleManager.StartUpModule<T>()`。返回请求可由协程等待，只有请求成功且 `State == ModuleState.Running` 后才进入正常业务；`GetModule<T>()` 可能返回仍在 Starting 的实例，查询可见不代表启动结束。

下面是应用启动协程中的方法体片段，`MenuModule` 是项目自定义、具有无参构造并实现 `OnStart()` 的 Module：

```csharp
var request = ModuleManager.StartUpModule<MenuModule>();
yield return request;
if (request.Exception != null)
{
    Debug.LogException(request.Exception);
    yield break;
}
var owner = (MenuModule)request.Module;
// 在应用决定结束本模块时调用 owner.Close()。
```

默认空配表和空启动场景无需资源 Provider；设置 `PreloadConfigTables` 或 `DefaultStartUpScene` 后，须先按 [Resource](Resource.md#最小接入)装配 `ICoreResourceProvider`。`ProjectName` 是资源地址的业务命名空间，不是 Module 的完整类型注册名；它应在启动前确定。

- Model 管理业务状态，Controller 组织行为，View 负责表现。通过所属 Module 创建和查询，不把一个 Module 的对象交给另一 Module 结束。
- `ClearModel` 和 `ClearController` 只清理调用时快照中的那次登记。若 `OnExit` 移除并重新登记了另一个对象，即使沿用原实例和 ID，新登记也会保留。某项退出抛错会中断后续清理。
- `StartUpModule` 对运行中的同一实例不重复启动，启动请求不支持 `Abort`；Starting 期间不允许 Close 或 Shutdown。
- 启动请求捕获原 manager 和执行会话。退出 Play/应用、会话重置或实际协程宿主 GameObject 失活/销毁时，以 `InvalidOperationException` 登记失效，不覆盖已经发生的原始失败；沿原启动失败管线执行 `OnClose`、退出所属 MVC 对象、注销并进入 Closed，普通完成通知和 `AsTask()` 完成前已释放当前资源请求消费者。业务回调仍在栈内时先登记失效，返回后才回滚，不在 `OnStart` 内重入关闭。
- 旧请求首次异常与终态保持稳定，清理错误附在 `Exception.Data["YLFramework.Core.CleanupException"]`；旧 provider 迟到结果不能重启旧工作或写入新 manager。构造异常仍同步抛出，启动过程异常通过请求交付；失败不承诺撤销场景切换或外部业务副作用。
- 外部 MVC 构造、初始化或退出中发生启动失效时，同样等最外层真实事务、异常回滚及输入归还结束后，再同步关闭所属模块；完成通知不会早于对象退出、注销和消费者释放，不依赖下一帧续接。
- 宿主失活后不会自动替换，也不恢复旧协程；手动重新激活后需重新发起启动。宿主销毁后，后续显式启动会创建新宿主；已 Closed 的干净模块实例可以复用。仅禁用 CoroutineStarter 组件不算停产，即使先禁用该组件，后续 GameObject 失活仍会被独立内部监听收束。这只处理在途启动，不代替应用显式关闭已 Running 模块，也不把 Close/Shutdown 扩展成启动取消接口。
- 普通模块由 `Close()` / `CloseModule<T>()` 结束；基础模块由应用的 `ModuleManager.Shutdown()` 统一关闭。关闭先把当时在途的 View、Panel 请求全部标记为失效，再释放消费者并退出所属 MVC 对象。注销并进入 Closed 后才交付失效通知。正在执行的 Provider 调用先返回并交还本次取得的输入，清理错误保留在原始异常上。
- View 子类使用 `OnViewEnabled`、`OnViewDisabled`、`OnClosed` 接入生命周期，不声明竞争框架消息的 `OnEnable/OnDisable/OnDestroy`；使用诊断见 [Attributes](Attributes.md#core-使用诊断)。
- `View.ViewRemoved` 已从委托字段改为 C# 事件。旧代码将赋值改为 `view.ViewRemoved += handler`，提前退订用 `view.ViewRemoved -= handler`。要结束会话请调用 `view.Close()`。框架在解绑前按订阅快照逐个通知，清理时移除本会话的全部订阅，复用实例需重新订阅。反射订阅改用 `GetEvent`，预编译调用方需重新编译。

## 打开与配置

`OpenPanel` 和 `OpenPanelAsync` 可从具体窗口 Prefab 或明确的项目内路径打开。直接传组件时，编译器从 Prefab 和参数推断类型。调用者持有直接来源的资产时，需要让其资源租约覆盖使用期。

```csharp
// colorPrefab 的类型为 ColorSelectorWindow，owner 是已启动的 Module。
owner.PanelRoot = uiRoot;
owner.BindPanelRules(new[]
{
    new PanelRule(colorPrefab.gameObject, new PanelOverrides { Modal = true, Priority = 10 })
});
var window = owner.OpenPanel(colorPrefab, new ColorSelectorArgs(initialColor, OnColorChanged));
window.UpdateDisplay(new PanelOverrides { Priority = 0, Modal = false });
window.Close();
```

按路径加载需要先绑定 `ICoreResourceProvider`。例如 `ProjectName == "game"` 且官方 Addressables 键为 `game/ui/ItemDetails.prefab`，传给窗口的路径是 `ui/ItemDetails.prefab`。路径按原大小写传给接受时捕获的 Provider；省略项目名可以避免重复拼接。正式 Provider 的冷同步调用会报告 `InProgress`，首次使用路径时选择异步入口。资源预热并保持相应租约后也可同步打开。

```csharp
var request = owner.OpenPanelAsync<ItemDetailsPanel, int>("ui/ItemDetails.prefab", 42);
yield return request;
if (request.Status == PanelOpenStatus.Succeeded)
{
    PanelHandle shown = request.Handle;
    // 稍后的回调可用 shown.TryClose() 关闭这一次展示。
}
else if (request.Status == PanelOpenStatus.Failed)
{
    Debug.LogException(request.Exception);
}
```

`owner.AttachPanel(scenePanel, args)` 原位纳管已有组件，使用祖先 `UIRootContext`。重复挂载已受管的同一会话保持幂等。`AttachViews` 扫描普通 View 和无参窗口，遇到尚未显式挂载的有参窗口时跳过其子树，直到业务提供实际数据。

例如 Module 的 `ProjectName` 为 `game` 时，路径规则和打开调用使用同一个字符串。官方资源 Provider 把项目和路径拼成 Addressables 键 `game/ui/Menu.prefab`。在规则里填入这个资源键不会命中下面的调用。

```csharp
const string path = "ui/Menu.prefab";
owner.BindPanelRules(new[] { new PanelRule(path, new PanelOverrides { Modal = true }) });
var menu = owner.OpenPanelAsync<MenuPanel>(path); // MenuPanel 继承 Panel
```

场景中已放好的有参窗口可按下例初始化。重复挂载同一会话保留首次数据和句柄；更新已挂载窗口的内容可通过它的 Model 或业务方法。

```csharp
owner.AttachPanel(details, 42);        // details 的类型为 ItemDetailsPanel
owner.AttachViews(details.gameObject); // 接着挂载普通后代和无参窗口
details.gameObject.SetActive(true);    // 设计为初始停用时，由业务决定何时显示
```

更深层尚未提供参数的窗口仍会跳过。如果窗口声明为 `ItemPanel : Panel<IItem>`，把参数声明为它所接收的接口类型即可使用类型推断。

```csharp
IItem item = selectedItem;
owner.OpenPanel(itemPrefab, item);
owner.OpenPanel<ItemPanel, IItem>(itemPrefab, selectedItem);
owner.OpenPanel(itemPrefab, (IItem)null); // 仅在窗口支持空参数时使用
```

每次打开按以下顺序逐字段合并，顺序靠后的已指定字段覆盖前者：

1. Prefab 的序列化默认 `settings`。
2. Module 最近一次成功绑定的规则快照。
3. 本次 `PanelOverrides`。

| PanelConfig / PanelOverrides | 默认 | 含义 |
|---|---|---|
| layer / Layer | 0 | 根内明确配置的层索引，不存在就拒绝 |
| priority / Priority | 0 | 同层同 Modal 分组内的业务优先级，不是 Canvas 原始顺序 |
| modal / Modal | false | 阻挡同根低于它的标准 UI 输入 |
| coversRoot / CoversRoot | false | 声明完整覆盖，允许低于它的同根 Panel 停绘，不改 RectTransform |
| participatesInTop / ParticipatesInTop | true | 是否进入 Top 查询，与 Modal 独立 |
| instanceMode / InstanceMode | Single | 同 Module、同实际根、同可证明来源的实例模式 |
| cacheOnClose / CacheOnClose | true | 有效会话正常结束时是否允许既有后端缓存 |

配置值类型为 `YLFramework.Core.PanelConfig`，避免与 UI Toolkit 的同名设置类混淆。`PanelConfig.Default` 才是框架默认值，结构体零值并不等价。Panel 的序列化字段为 `settings`，成员见上表。`PanelOverrides` 的 nullable 字段用 null 表示未指定，显式 false/0 必须生效，不作 Inspector 序列化。

`BindPanelRules` 先枚举、复制并完整校验，再原子替换；失败保留旧快照。null/空集合清空可选规则。在途请求不追随重绑，活跃会话不被静默修改。规则按与 OpenPanel 完全一致的项目内路径或 Prefab 引用二选一；重复身份、空白地址、销毁引用、非法值以及资源解析后证明的多规则冲突均失败，不任意挑选一条。同一资源可有多个业务地址，但不会建立跨会话的永久别名表。

## 实例与请求

`Single` 的范围由 Module、实际根和已证明相同的 Prefab 决定。重开健康的 Single 时，`OnOpen` 接收新数据，并按本轮规则重新计算显示配置。`Multiple` 每次建立独立会话。不同路径可并行解析，只有证明同源后才会合流。路径资源和直接 Prefab 共用实例时，来源租约随实际会话交还。

每次 `OpenPanelAsync` 都返回独立的 `OpenPanelRequest<TPanel>`。错误的接受参数、失效的明确根或无效的 Module 可在返回请求前同步抛错。接受成功先返回 `Pending`，即便使用缓存或直接 Prefab，也不会在接受栈内运行数据钩子。协程用 `yield return request`，任务用 `await request.AsTask()`；两者均在完成后读取 `Status`。

| `PanelOpenStatus` | 调用方观察到的结果 |
|---|---|
| `Pending` | 等待解析、创建、业务提交或清理 |
| `Succeeded` | 此调用的数据已提交，可读取 `Panel` 和按本次展示冻结的 `Handle` |
| `Superseded` | 提交前被同一 Single 的较新有效调用替代，`Panel` 与 `Exception` 为空，句柄无效 |
| `Canceled` | 本调用在提交前接受了 `Abort()` |
| `Invalidated` | Module、真实根、来源、协程宿主或原会话已失效 |
| `Failed` | 资源、配置、初始化或清理出错，`Exception` 提供原因 |

### 常见用例

- A、B 的数据在同一 Single 首次提交前都已就绪，且 B 更新，只展示 B。若 B 在提交前取消，A 仍可展示；取消 A 也不影响 B。业务初始化已经开始后，`Abort()` 保留当次既定结果。
- A 曾成功展示，B 后来成功重开同一物理组件。A 的历史请求仍为 `Succeeded`，A 的 `Handle.IsValid` 为 false。此时 `A.Handle.TryClose()` 返回 false，B 可继续使用。`Hide / Show / BringToFront` 和更新显示配置都保持当前展示代次。
- 在 `OnOpen` 内调用 `CaptureHandle()` 可交给本次业务回调。句柄在本次成功提交后生效。关闭、池复用或业务回调抛错导致实例被丢弃后，旧句柄无法操作新的展示。`Panel.Close()` 始终关闭组件的当前会话。
- 后端预检失败时原有健康窗口继续展示。若 `OnOpen` 已开始并抛错，部分写入的实例会被丢弃。实际协程宿主的 GameObject 停用或销毁时，在途请求失效；只禁用 `CoroutineStarter` 组件时协程仍可推进。业务回调内发生失效时先退出回调与回滚，再交付终态。

## 生命周期与显示

同一 Module、同一实际根内，子窗从 A 移到 B 后保留当前会话。关闭 A 保留子窗，关闭 B 时由 B 触发它退出。通过 `OpenPanel` 独立取得的子窗用自己的租约归还。父 Prefab 自带的有参子窗在父实例归池时停用，复用后重新传参挂载并显式启用。运行时移进来的借用子窗停用后移出父缓存，场景持有方可以再次接入。移走了预置子窗的父实例会被丢弃。跨 Module 或跨实际根接入时，先结束旧会话，再在新归属挂载或打开。

关闭 Single 时，以进入本次关闭前已接受的请求为界。早先的路径请求稍后解析为同一根、同一来源时会以 `Invalidated` 结束。在 `OnRemove` 打开的新会话和随后提交的更新可以正常完成。

首次打开依次完成 View 所属关系、根和 Canvas 准备、一次 `OnPanelLoaded()`、设置 loaded、`OnOpen()` 或 `OnOpen(TArgs)`、恢复事件与 `OnViewEnabled`，最后交付。`OnPanelLoaded` 适合首次绑定 Model；`OnOpen` 用本次数据更新表现。`OnRemove` 在正常退出和初始化回滚时清理本轮订阅或回调。普通 View 仍在 `OnLoaded(LoadViewArgs)` 借读参数，Panel 使用自行声明的强类型数据。

在 `OnOpen` 中用受保护的 `OpeningSettings` 读取本次目标配置。首开时它包含 `OnPanelLoaded` 已提交的显示调整，Single 重开时它随本次参数一起更新。钩子外读取会抛出 `InvalidOperationException`。`EffectiveSettings` 和 `SortingOrder` 始终描述当时已应用的配置和原生 Canvas 顺序，因此重开钩子里仍可能看到上一次展示。需要最终顺序时，在成功返回或请求完成后读取，或监听 `OnSortingOrderChange`。实际 `Root` 在接受时固定。钩子内不能 Close 当前 Panel/owner、重入同 Module 的同步或异步 Panel 打开，也不能 Hide/Show/BringToFront/UpdateDisplay；这些操作立即抛错，不排队。关闭禁令同样作用于 Module.ClearView 的统一出口和会退役当前 Panel 的 backend 祖先，不允许批量出口先产生部分退出副作用；真实销毁与内部 rollback 仍可清理。其他业务操作沿既有 Core 契约。OnPanelLoaded/OnViewEnabled 中允许的显示调整会保留，初始化尾部不会重放初始 overrides 覆盖它们。自有准备/数据/启用失败回滚或丢弃，其他会话观察异常独立报告。

- `Hide/Show` 只改变显示意图，保留 Module、Model、事件和 Session，不重新初始化或调用 OnOpen。根临时停用、Canvas 临时禁用同样暂停显示/输入，而不是另开会话。
- `UpdateDisplay` 只接收 Layer、Priority、Modal、CoversRoot、ParticipatesInTop，先完成校验再原子提交；拒绝另外两个生命周期字段，不调用 OnOpen。换层使用 `SetParent(false)` 保留局部布局，不拉伸。各层容器的尺寸、锚点或 pivot 不同时，即使保留窗口局部布局参数，屏幕位置/尺寸也可能改变；这不是跨层自动对齐承诺，需由层容器或业务布局配置解决，不要求所有层相同。
- 顺序为 Layer → 同层 Modal 分组 → Priority → 最近接受/前置序号。`BringToFront` 只改最后一项，不能穿越层、模态或优先级；生成 `SortingOrder` 只读，并预留模态遮罩槽位。
- `GetTopPanel(root)` 可返回被更高模态阻挡但仍可见且参与 Top 的 Panel；`GetModalPanel` 包含不参与 Top 的模态。Focus 与 EventSystem 实际选择不等价。
- CoversRoot 只停绘低于它的同根 Panel，不决定布局、实例模式或 Modal；不会影响另一根。`PanelManager.CullCoveredPanels` 默认 true，关闭时只停用这种覆盖停绘，不改变 Modal 阻挡或 View 会话。旧会话 Close 后的显示命令不能复活它，销毁对象的 IsTop/HasFocus 为 false。

## 根与资产

请求根优先级：显式 root → `Module.PanelRoot` → `YLFrameworkRoot` 宿主默认根。接受时固定真实根；显式或绑定根销毁就失败，不回退或换根。Audio/Action/非 UI Module 不会因为访问普通宿主层级而创建 UI。

首次显式传入 inactive 根也直接校验其场景、原生组件和明确层映射并准备 Panel，不依赖该根先执行 OnEnable；不会强行激活。inactive 仅暂停可见/输入，恢复时仍是原 Session；必需组件或层容器销毁则属于结构失效，不能与暂停混淆。

`UIRootContext` 仅保存 Canvas、GraphicRaycaster、明确层映射与可选遮罩，既不拥有 Module，也不决定场景寿命。注册自定义根不会使其变成宿主默认根或调用 DontDestroyOnLoad，也不触发 CanvasCreated；宿主预绑定和懒建默认根在同一执行代次首次准备完成时统一通知一次，保留防重入事务。重复宿主有明确诊断。查询不创建根。

Camera/RenderMode 直接配置原生 Canvas；分辨率和 match 使用原生 CanvasScaler 与 `AutomaticAdaptationCanvasScaler`，根不再保存另一份配置。层 0 也必须明确配置，没有 UIRootContext、缺层、外根映射、损坏的必需组件或遮罩都不能运行时补齐。已有窗口的 AttachPanel 只认真实祖先根，不搬去默认根，也不加入资源 Single 合流范围。

### 资产准备

UPM 包内已保存下列正式资产，路径相对逻辑包根 `Packages/com.kano.ylframework/`，不属于 `Samples~`。可显式调用 `YLFramework.Editor.Core.UIPanelAssetValidator.ValidateAssets()`（菜单 `YLFramework/维护/校验框架 UI 资产`）只读检查。对于自己的 Prefab，在 Project 中选定后执行 `YLFramework/诊断/校验选中 UI 资产`；按诊断中的资产路径、对象和字段修复绑定。校验会按 `UITipsPresenter` 所属 UI 根检查外部提示 Prefab 的默认层，使用默认 Layer 4 的 Variant 时，根必须包含有效的 Layer 4。

| 资产 | 准备内容 |
|---|---|
| `Runtime/Core/Resources/YLFramework/Core/Canvas.prefab` | 显式 Layer0，保留自身 CanvasScaler 配置 |
| `Prefabs/YLFramework.prefab` | 用 Unity Prefab API 引用基础根，保留层、Camera、Tips、非 UI 内容和差异化缩放值，绑定宿主默认根 |
| `Prefabs/UITips.prefab` | Layer0、Multiple、非 Modal、不覆盖、不参与 Top |
| `Prefabs/UITipsOverlay.prefab` | UITips 的 Variant，仅覆盖 Layer4；完整模板的 Presenter 引用该 Variant |
| `Prefabs/ColorSelector.prefab` | 显式保存 Panel 默认配置 |

包资产损坏时先核对安装来源并重新安装，不通过编辑 PackageCache 或启动时重建修补。自定义模板放在使用工程的自有目录，使用 Unity Prefab API 检查真实层映射、Tips 绑定和继承关系，不覆盖未知资产，不保存带 Missing Script 的场景。资产写入约定见 [Editor](Editor.md#资产编辑)。只读校验不是 PlayMode、输入或 Player 验证，运行时不依赖仓库测试夹具。

## 输入边界

本节描述标准 UGUI 输入合同，不能由字段或辅助编译外推兼容性。一个 GameObject 只能有一个 CanvasGroup；框架不尝试追加第二组，也不延迟销毁后同帧争用该组件槽。

标准 UGUI 有效阻挡与业务原始值相互独立：每个所属 Canvas 有框架 ICanvasRaycastFilter，每个所属 Selectable 使用独立自有门禁，按最近的 Panel 与实际 UIRootContext 划界。同根未挂 Panel 的标准 UGUI（例如 Launcher）归入背景，模态会接管背景的指针、拖拽、滚轮、导航、Submit、Cancel 和文本编辑。框架在标准下拉框的生成列表与遮挡物上沿用原控件归属。可交互模态即使不参与 Top 也能得到首个可导航控件，没有候选则清除背景选择。最后一层模态关闭时，恢复仍有效的原选择；另一根的有效焦点由另一根保留。没有业务组时保留 self group，已有业务组时才使用自有祖先隔离节点。不会保存/恢复业务 `interactable/enabled/raycastTarget/blocksRaycasts`，同值写入也不会丢失。

新增组和过滤组件是可观察的框架门禁，不改业务 CanvasGroup 的 alpha、交互、raycast 或 ignoreParentGroups。自有组由物理实例上的绑定标记识别，旧会话不能中性化新会话接管的组；关闭只释放绑定，不同帧 Destroy/Add。祖先 ignoreParentGroups、嵌套 overrideSorting Canvas 与独立子 Panel 分别校验；若更近业务组确实跳过自有祖先门禁，明确诊断并丢弃该会话，绝不退回覆盖业务字段。

业务应持有自己创建/序列化绑定的组引用，不把“第一个组”或组件总数当成业务所有权。已有业务组的对象仍只有原来的那一组；引擎不能运行时 Add 第二组，业务组应在接管前配置，不能把框架自有组件当作业务数据。隔离节点不加 Canvas、Graphic 或输入 handler；坐标节点保留原父坐标系和控件局部参数。自动布局通过真实槽位及计算/控制接口桥接，保持文本、Fitter、缩放与重建顺序，不是复制一次尺寸或强制拉伸控件。Panel 根自身需要隔离时，换层移动自有外壳并同步坐标基准，仍先校验缺层和排序溢出。

布局桥接按原生横纵计算/控制阶段处理 H/V/Grid（包括派生 H/V）、Text/ContentSizeFitter 和 ignoreLayout。只读访问 `RectTransform.drivenProperties`，`link.xml` 仅保留此 getter；不会写原生 driven flags 或完整 Preserve 引擎程序集。每次可能触发原生回调的写入后复核绑定代次与父级，清理也只处理本轮自有子节点快照，不把回调新挂入的业务子树连壳销毁。

独立子 Panel 不能嵌在另一 Panel 的 Selectable 子树内：父 Selectable 的框架组会向下影响子控件，而隔离该组又会跳过业务祖先组。请将独立子 Panel 移到该控件外的同级容器；不通过临时改写子树或恢复旧业务快照伪造支持。

捕获固定最近窗口、Session、epoch、模块、pointerId、逻辑按钮与 device/touch 身份，不能长期把池化 PointerEventData 的可变身份当原始身份。仅定向取消自己的 native press/raw/last/drag/raycast/click 镜像，不 Reset 整个模块或关闭 input actions。ScrollRect 原生结束拖动并停止惯性，仍允许 Elastic/Clamped 自然回位；Scrollbar 结束持续点击，InputField 在物理阻挡前 Deselect/EndEdit。每个回调后核验原 Session。旧手势不能续拖或点击，新的合法手势可恢复。普通 Button 不会被新增为拖拽目标。

设备移除或原模块结束时，即使模块已清空/回收 eventData，也需按固定原设备与会话收尾原控件，不能只删除记录。此路径不再改写池化事件镜像，后来的主手势不会被旧设备收尾；仅 eventData 被复用成其他活动手势时直接丢弃旧记录。指针移除停止按压/拖选，不强行结束仍能由键盘继续的文本编辑；因 Modal/隐藏需要失焦时，仍由独立的合法 Deselect/EndEdit 路径完成。

Input System 适配集中在 InputSystemBridge，验证私有字段布局并对值类型逐层写回，保留物理 isPressed/framePressState/pressTime。布局或 IL2CPP 元数据不匹配是明确失败，不假成功；不预先堆 link.xml。引擎、包版本或裁剪方式变化后，必须重新验证真实 Editor/Player 行为。

EventSystem 借用具备有效 UI 输入路由的外部系统。ActionMap 或其资产显式限定设备时，至少一个可用 UI Action 需要能解析到控件；未限定设备的有效绑定可等待设备接入。交接先撤销旧捕获并结束旧输入框编辑，原生选择上锁时等解锁后交接。缺失时自建，Both 优先 Input System，Legacy-only 使用 Standalone，New-only 不静默退 Legacy；最后有效根退出释放自建对象。多系统/不可用模块有诊断，不改外部寿命。自定义 raw handler、业务 ActionMap、Physics/world-space 非 UI 输入仍由业务查询 Panel 状态或自行管理，不在标准 UGUI 取消承诺内。

在原生 OnSelect/Deselect 的 alreadySelecting 期间不改 EventSystem 锁，不把逻辑 Blocked 当作完成：标准字段收尾、自有组物理阻挡在当前调用内完成，真实选择的解除显式保留到解锁后。UGUI InputField 与已安装的 TMP_InputField 还需检查并取消原生延迟激活状态，避免 LateUpdate 在门禁后又激活 caret；对应私有布局同样必须通过实际 UGUI/IL2CPP 验证，不能用业务 enabled 回退。切层 SetParent 等同步原生回调后也复核原 Session，不把旧写回施加给池化复用的新会话。

## 资源、Tips 与控件

named/direct 解析到同一 Prefab 可共享 Single，但成功实例的租约由既有 Core backend 拥有，不依赖临时 prefab lease。若 named 并入已有 direct 会话，来源 pin 随实例会话保留；Foundation 缓存不能接管该 pin，因此结束时先 discard 实例再释放来源，不把不安全实例放回池。协调器 reset 也不提前释放它。规则、类型或原生布局失败不会污染可复用缓存。

`UITipsPresenter.Show(owner, ...)` 保留 unscaled 时间、位置、淡入淡出、句柄和普通呈现池协议；每次借用通过 Module.AttachPanel 与强类型展示参数，完成/取消/owner 结束沿 View 收尾。不再编码 Overlay 类型或占业务 key；通用 Tips 默认 Layer0、Multiple、非 Modal、不覆盖、不参与 Top，完整模板引用仅覆盖 Layer4 的 UITipsOverlay Variant，Graphics 不拦截射线。

### 取色控件（ColorSelector）

取色控件和窗口位于 `Runtime/Utilities/UI/ColorSelector/`，namespace 为 `YLFramework.UI`；Panel/View 主体为 `YLFramework.Core`，两者同属 `YLFramework.Runtime`。取色工具消费 Core，不新增 UI DLL。

正式 `Prefabs/ColorSelector.prefab` 的窗口通过 `owner.OpenPanel(colorPrefab, new ColorSelectorArgs(initial, changed), root)` 打开；`CurrentColor` 可读，重开替换值和回调，不重放旧通知。独立 `ColorSelector.BeginSession/EndSession`、SDR RGB、Alpha 保持、色环/三角网格和自有 UI 用法不变，无 Panel 时不强制创建 owner。当前实现为 YL 自有代码。

`UIPointer.CheckPositionOnUI/CheckMouseOnUI` 读取实际 EventSystem 的 UGUI 命中，包含真实模态遮罩；没有系统时返回 false，不创建宿主。

## 排错与限制

- 根、层或原生组件缺失时先修正自己的根/模板配置；不要依赖运行时补齐，也不要修改包缓存。
- 请求完成先检查 `Status/Exception`，不要用 `Progress == 1` 或非空 Panel 引用推断会话仍存活。
- 自定义输入处理器、业务 ActionMap 与物理输入不自动受标准 UGUI 门禁管理；根据 Panel 状态建立自己的输入边界。
- Input System / UGUI 私有布局与裁剪变化需在对应 Editor/Player 验证，编译成功不证明实际手势取消或布局行为正确。
- 源码仓库的自动化与原生输入检查统一见[测试工具说明](https://github.com/KONOK-A/YLFramework-dev/blob/main/Tools/Testing/README.md)，本页不记录阶段结果。

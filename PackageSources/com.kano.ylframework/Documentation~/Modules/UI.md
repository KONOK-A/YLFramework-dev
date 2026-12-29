# 窗口与视图（UI）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

[打开第一个窗口](#打开第一个窗口) · [Module 与 MVC](#module-与-mvc) · [打开与配置](#打开与配置) · [实例与请求](#实例与请求) · [生命周期与显示](#生命周期与显示) · [根与资产](#根与资产) · [输入边界](#输入边界) · [Tips 与控件](#资源tips-与控件)

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` 依赖 uGUI（`com.unity.ugui`）。使用新版输入时需要 `com.unity.inputsystem`。直接引用 Prefab 无需资源 Provider，按路径加载需装配 `ICoreResourceProvider`。 |
| 程序集 | 业务 asmdef 引用 `YLFramework.Runtime`，直接使用 uGUI 控件时另引 `UnityEngine.UI`。 |
| 命名空间 | 窗口、视图和模块使用 `YLFramework.Core`，订阅使用 `YLFramework.Events`，取色控件使用 `YLFramework.UI`。 |
| 初始化 | 在主线程准备好 `UIRootContext`。无预载时用 `ModuleManager.Start<T>()`，有表或默认场景时用 `await ModuleManager.StartAsync<T>()`，取得运行中的模块后开窗。 |
| 生命周期与释放 | 业务调用 `Close()` 关闭当前窗口，延迟回调用 `PanelHandle.TryClose()`。模块所有者在退出时关闭模块，统一结束所属窗口和在途请求。 |

## 打开第一个窗口

在 Package Manager 的 YLFramework → Samples 导入 **Basic Panels**，打开 `BasicPanels.unity` 并进入 Play。依次点击 **Open A → Present B → Run A callback**，可以看到 A 的迟到回调无法关闭仍在展示的 B。**Close current** 关闭 B，**Open guide** 演示无参窗口。样例的 Module 使用空启动配置，直接引用两个 Prefab。 [Basic Panels 样例](../../Samples~/BasicPanels/README.md)

### 从空场景接入

按[安装指南](../Installation.md#最小主包)接入主包。下面两个脚本放在同一业务程序集一起编译。自定义 asmdef 需要上表的两项引用，默认的 `Assembly-CSharp` 无需手动添加引用。

1. 从 Project 的 Packages 中把 `Packages/com.kano.ylframework/Runtime/Core/Resources/YLFramework/Core/Canvas.prefab` 拖到空场景的 Hierarchy。这个 Prefab 自带 `UIRootContext`、`GraphicRaycaster` 和已绑定的 Layer 0 容器。Play 时框架会为可用的根借用或创建 `EventSystem`。
2. 新建 `ItemDetailsPanel.cs`。在 Layer 0 容器下临时创建一个 uGUI Panel，添加 uGUI `Text` 子物体作为标题。把脚本挂在窗口根的 RectTransform 对象上，在 Inspector 把文本拖进 **Title**。把窗口从 Hierarchy 拖到 `Assets` 保存为 Prefab，然后移除场景里的临时窗口。

**完整示例** 开窗示例的第一个脚本 `ItemDetailsPanel.cs` 在每次打开时刷新标题。

```csharp group=ItemMenu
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

3. 新建 `ItemMenuStartup.cs`，把 `ItemMenuStartup` 挂到场景中独立的空 GameObject。将场景里的 Canvas 实例拖进 **UI Root**，将 Project 中的窗口 Prefab 拖进 **Details Prefab**。示例由一个启动器独占 `ItemMenuModule`，在所有同时加载的场景中只放一份。脚本为自己创建的实例设置 `PanelRoot`，等启动成功后打开窗口。

**完整示例** 开窗示例的第二个脚本 `ItemMenuStartup.cs` 依赖上面的 `ItemDetailsPanel.cs`，启动器销毁时关闭自己启动的模块。

```csharp group=ItemMenu
using System.Collections;
using UnityEngine;
using YLFramework.Core;

public sealed class ItemMenuStartup : MonoBehaviour
{
    [SerializeField] private UIRootContext uiRoot;
    [SerializeField] private ItemDetailsPanel detailsPrefab;
    private ItemMenuModule _owner;

    private void Start()
    {
        if (!uiRoot || !detailsPrefab)
        {
            Debug.LogError("请绑定 UI Root 和 Details Prefab。", this);
            return;
        }

        _owner = ModuleManager.Start<ItemMenuModule>();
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
}
```

进入 Play 后，标题会显示 `Item 42`，窗口实例位于场景 Canvas 的 Layer 0 容器下。这个示例沿用 Module 默认的空启动配置，使用直接 Prefab 引用。

无参窗口继承 `Panel`，有数据的窗口继承 `Panel<TArgs>`。关闭按钮可通过 UnityEvent 绑定当前窗口的 `Close()`。如需延迟关闭，在打开后保存 `var handle = window.CaptureHandle();`，回调返回 Unity 主线程后调用 `handle.TryClose()`。

## 职责与依赖

`Module` 拥有业务窗口和在途请求。`PanelBase : View` 复用 Core 的 Model、事件和实例归还机制；`PanelManager` 协调同源打开、排序与输入。窗口使用 UGUI，直接 Prefab 入口无需资源 Provider。普通 View 使用 `LoadView / AttachView`，动态参数按需传入；场景窗口使用 `AttachPanel`。开窗、显示和句柄操作均在 Unity 主线程执行。 [Module 窗口入口](../../Runtime/Core/Modules/Module.Panels.cs) · [窗口基类](../../Runtime/Core/UI/Windows/PanelBase.cs) · [View](../../Runtime/Core/MVC/Views/View.cs)

需要按时关闭普通 View 时，将 [CloseView](../../Runtime/Core/MVC/Views/Components/CloseView.cs) 挂在同一个 GameObject 上。每次启用都会按 `duration`（秒）重新计时，到期调用 `View.Close()`。默认计时随 `Time.timeScale` 暂停。暂停时仍需计时，勾选“忽略时间缩放”或设置 `ignoreTimeScale = true`。

## Module 与 MVC

最小项目只需一个 `Module` 派生类。使用 `ModuleManager.Start<T>()` 时，无资源模块同步完成且不创建协程宿主。已运行的同类型实例会直接返回。若模块仍在启动，或新启动需要等待预载表或场景，同步入口会在发起新加载前拒绝。使用 `await ModuleManager.StartAsync<T>()` 等待本轮结果，原始失败会抛给调用方。两者只返回本轮有效且已 Running 的实例。`GetModule<T>()` 只查登记，可能看到 Starting。

启动先登记模块，再加载可选配表。用 `protected override void OnRegister()` 创建受管 Model 和 Controller。随后加载可选默认场景，挂接其中的 View，调用 `protected override void OnStart()` 开始业务。这样 View 首次加载就能查询已登记的 Controller。任一启动步骤失败都会清理该轮已经登记的业务对象，`OnClose` 应能处理尚未完成的初始化。

**方法片段** 在应用启动协程中沿用 `ItemMenuStartup.cs` 的 using。此处用泛型入口取得上面的 `ItemMenuModule`，应用统一管理该实例，不同时运行前面的独占启动器。

```csharp
var request = ModuleManager.StartUpModule<ItemMenuModule>();
yield return request;
if (request.Exception != null)
{
    Debug.LogException(request.Exception);
    yield break;
}
var owner = (ItemMenuModule)request.Module;
if (!request.IsCurrent || owner.State != ModuleState.Running)
{
    yield break;
}
// 这里可以使用已启动的模块。应用结束该模块的业务时调用 owner.Close()。
```

默认空配表和空启动场景无需资源 Provider；设置 `PreloadConfigTables` 或 `DefaultStartUpScene` 后，须先按 [Resource](Resource.md#最小接入)装配 `ICoreResourceProvider`。`ProjectName` 是资源地址的业务命名空间，不是 Module 的完整类型注册名；它应在启动前确定。

命名开窗和加载 View 默认只查所属模块的 `ProjectName`。需要共享资源时，在请求前调用 `owner.BindViewFallbackProjects(new[] { "shared-ui", "common" })`。每次请求按接纳时的顺序尝试，只有缺失或允许回退的加载错误才会换项目。`IsBaseModule` 只决定关闭方式。传 `null` 清除备用列表，直接传 Prefab 不读取任何项目配置。

- Model 管理业务状态，Controller 组织行为，View 负责表现。构造阶段只准备数据。在 `OnRegister` 或运行期间通过 `AddModel`、`AddController` 登记已有对象。Model 按实际类型和业务 ID 区分，Controller 每个实际类型限一份。
- `GetModel<T>()` 与 `GetController<T>()` 只查询。需要自动创建时用 `GetOrCreateModel<T>()` 和 `GetOrCreateController<T>()`。同型 Model 有多份时用 `GetModel<T>(id)`。若重复登记应视为错误，用 `CreateController<T>()`。动态调用传入明确的 `Type`。
- 在 Model 或 Controller 中重写 `protected override void OnInit()` 与 `OnExit()`。钩子由所属 Module 调度，退出和失败回滚都能访问原归属。借用其他模块的对象时，释放权仍在原模块。
- `ClearModel` 和 `ClearController` 只清理调用时快照中的那次登记。若 `OnExit` 移除并重新登记了另一个对象，即使沿用原实例和 ID，新登记也会保留。某项退出抛错会中断后续清理。
- `StartUpModule<T>()` 会复用已登记的同类型实例。多个场景共享 Module 时，由应用统一设置 `PanelRoot` 并决定关闭时机。局部使用者不要在场景卸载时关闭共享实例。
- 显式调用 `StartUpModule(module)` 时，若同名位置已登记其他实例，会同步抛出 `InvalidOperationException`。同一实例在 Starting 时返回原请求，在 Running 时返回已成功的请求。启动请求只供观察。`IsCurrent` 表示本轮登记仍有效，持有历史成功结果无法控制同一实例的下一轮。构造或启动中禁止整体 Shutdown，Starting 期间不能关闭该模块。
- 启动请求捕获原 manager 和执行会话。退出 Play/应用、会话重置或实际协程宿主 GameObject 失活/销毁时，以 `InvalidOperationException` 登记失效，不覆盖已经发生的原始失败；沿原启动失败管线执行 `OnClose`、退出所属 MVC 对象、注销并进入 Closed，普通完成通知和 `AsTask()` 完成前已释放当前资源请求消费者。业务回调仍在栈内时先登记失效，返回后才回滚，不在 `OnStart` 内重入关闭。
- 旧请求首次异常与终态保持稳定，清理错误附在 `Exception.Data["YLFramework.Core.CleanupException"]`；旧 provider 迟到结果不能重启旧工作或写入新 manager。`Start<T>()` 和按类型调用的 `StartUpModule` 同步抛出构造异常。请求入口通过请求报告启动过程异常。使用 `StartAsync<T>()` 时通过 `await` 观察构造或启动异常。失败不会自动撤销场景切换和外部业务副作用。
- 外部 MVC 构造、初始化或退出中发生启动失效时，同样等最外层真实事务、异常回滚及输入归还结束后，再同步关闭所属模块；完成通知不会早于对象退出、注销和消费者释放，不依赖下一帧续接。
- 宿主失活后不会自动替换，也不恢复旧协程；手动重新激活后需重新发起启动。宿主销毁后，后续需要加载资源的启动会创建新宿主。同步无预载的启动不占用宿主；已 Closed 的干净模块实例可以复用。仅禁用 CoroutineStarter 组件不算停产，即使先禁用该组件，后续 GameObject 失活仍会被独立内部监听收束。这只处理在途启动，不代替应用显式关闭已 Running 模块，也不把 Close/Shutdown 扩展成启动取消接口。
- `IsBaseModule` 在每轮登记时读取一次。普通模块由 `Close()` 或按实际类型匹配的 `CloseModule<T>()` 结束。应用调用 `ModuleManager.Shutdown()` 时先关闭普通模块，再关闭基础模块，组内按登记逆序。关闭先把当时在途的 View、Panel 请求全部标记为失效，再释放消费者并退出所属 MVC 对象。注销并进入 Closed 后才交付失效通知。正在执行的 Provider 调用先返回并交还本次取得的输入，清理错误保留在原始异常上。
- View 子类使用 `OnViewEnabled`、`OnViewDisabled`、`OnClosed` 接入生命周期，不声明竞争框架消息的 `OnEnable/OnDisable/OnDestroy`；使用诊断见 [Attributes](Attributes.md#core-使用诊断)。
- 模板子 View 跟随根实例复用。运行时借入的场景子树在归池前脱离，独立租用的实例各自归还。自定义 `CorePrefabLease` 在交付前主动激活实例时，应在首次激活前调用 `RecordTemplate(instance)`，以区分模板成员和激活回调新挂入的对象。
- 异步加载普通 View 时，停用或销毁实际协程宿主的 GameObject 会让在途请求以 `Invalidated` 结束并释放输入。只禁用协程组件不会取消请求。
- `GetView<T>()`、`GetViews<T>()` 和 `ClearView<T>()` 都包含派生类型。单查没有匹配时返回 `null`，匹配多个时应传入实例 ID。ID 存在但类型不匹配会抛出 `InvalidCastException`。
- `View.ViewRemoved` 是 C# 事件。用 `view.ViewRemoved += handler` 订阅，提前退订用 `view.ViewRemoved -= handler`。调用 `view.Close()` 结束会话。框架在解绑前按订阅快照逐个通知，清理时移除本会话的全部订阅。复用实例时需重新订阅。

## 打开与配置

`OpenPanel` 和 `OpenPanelAsync` 可从具体窗口 Prefab 或明确的项目内路径打开。直接传组件时，编译器从 Prefab 和参数推断类型。调用者持有直接来源的资产时，需要让其资源租约覆盖使用期。

以下片段分别在业务方法中使用，沿用 `ItemMenuStartup.cs` 的 using。`owner` 是已启动的 `Module`，由应用持有并在业务结束时关闭。

**方法片段** 取色窗口还需引入 `YLFramework.UI`。传入场景根 `UIRootContext uiRoot` 和 `ColorSelectorWindow colorPrefab`，演示配置规则、修改显示和关闭。

```csharp
owner.PanelRoot = uiRoot;
owner.BindPanelRules(new[]
{
    new PanelRule(colorPrefab.gameObject, new PanelOverrides { Modal = true, Priority = 10 })
});
var args = new ColorSelectorArgs(Color.white, color => Debug.Log(color));
var window = owner.OpenPanel(colorPrefab, args);
try
{
    window.UpdateDisplay(new PanelOverrides { Priority = 0, Modal = false });
}
finally
{
    window.Close();
}
```

按路径加载需要先绑定 `ICoreResourceProvider`。例如 `ProjectName == "game"` 且官方 Addressables 键为 `game/ui/ItemDetails.prefab`，传给窗口的路径是 `ui/ItemDetails.prefab`。路径按原大小写传给接受时捕获的 Provider；省略项目名可以避免重复拼接。正式 Provider 的冷同步调用会报告 `InProgress`，首次使用路径时选择异步入口。资源预热并保持相应租约后也可同步打开。

**方法片段** 在 `IEnumerator` 协程中按路径打开上面的 `ItemDetailsPanel`。成功后用句柄在两秒后尝试关闭本次展示，失败时记录异常，其余终态不操作窗口。

```csharp
var request = owner.OpenPanelAsync<ItemDetailsPanel, int>("ui/ItemDetails.prefab", 42);
yield return request;
if (request.Status == PanelOpenStatus.Failed)
{
    Debug.LogException(request.Exception);
}
if (request.Status != PanelOpenStatus.Succeeded)
{
    yield break;
}

PanelHandle shown = request.Handle;
yield return new WaitForSecondsRealtime(2f);
shown.TryClose();
```

`owner.AttachPanel(scenePanel, args)` 原位纳管已有组件，使用祖先 `UIRootContext`。重复挂载已受管的同一会话保持幂等。`AttachViews` 扫描普通 View 和无参窗口，遇到尚未显式挂载的有参窗口时跳过其子树，直到业务提供实际数据。

例如 Module 的 `ProjectName` 为 `game` 时，路径规则和打开调用使用同一个字符串。官方资源 Provider 把项目和路径拼成 Addressables 键 `game/ui/Menu.prefab`。在规则里填入这个资源键不会命中下面的调用。

**方法片段** 在另一个 `IEnumerator` 协程中打开项目自定义的无参窗口 `MenuPanel : Panel`。成功后由菜单的关闭按钮调用 `Close()`。

```csharp
const string Path = "ui/Menu.prefab";
owner.BindPanelRules(new[] { new PanelRule(Path, new PanelOverrides { Modal = true }) });
var menu = owner.OpenPanelAsync<MenuPanel>(Path);
yield return menu;
if (menu.Status == PanelOpenStatus.Failed)
{
    Debug.LogException(menu.Exception);
}
```

场景中已放好的有参窗口可按下例初始化。重复挂载同一会话保留首次数据和句柄；更新已挂载窗口的内容可通过它的 Model 或业务方法。

**方法片段** 将祖先包含 `UIRootContext` 的场景组件 `ItemDetailsPanel details` 传入业务方法，结束展示时调用 `details.Close()`。

```csharp
owner.AttachPanel(details, 42);
owner.AttachViews(details.gameObject); // 接着挂载普通后代和无参窗口
details.gameObject.SetActive(true);    // 设计为初始停用时，由业务决定何时显示
```

更深层尚未提供参数的窗口仍会跳过。如果窗口声明为 `ItemPanel : Panel<IItem>`，把参数声明为它所接收的接口类型即可使用类型推断。

**API 示意** 项目提供 `IItem`、`ItemPanel itemPrefab` 和实现该接口的 `selectedItem`。以下三种传参写法任选其一。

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

首次打开时，框架先确定 View 所属关系，准备根和 Canvas，调用一次 `OnLoaded()`，标记已加载，再调用 `OnOpen()` 或 `OnOpen(TArgs)`。此后的订阅和交付顺序取决于 Panel 的激活状态。

- 组件已启用且所在层级已激活时，先恢复事件订阅并调用 `OnViewEnabled()`，再交付窗口。
- 组件未启用或所在层级未激活时，窗口仍可成功交付。只要会话仍有效，等组件和层级都启用后才恢复订阅并调用 `OnViewEnabled()`。打开请求成功不保证启用钩子已经执行。

`OnLoaded` 适合首次绑定 Model，`OnOpen` 用本次数据更新表现。`OnRemove` 在正常退出和初始化回滚时清理本轮订阅或回调。普通 View 只有在显式传入 `LoadViewArgs` 时才借用参数。在 `protected override void OnLoaded()` 内用 `LoadArgs` 读取，未传时为空。退出回调前框架清除借用引用。业务不能保存参数袋。

按需要选择订阅的有效期。

| 有效期 | 注册与清理 |
| --- | --- |
| View 启用期间 | 在 `Awake` 方法体用 `RegisterEvent` 声明。框架在启用时注册，停用时精确退订。字符串、整数、枚举和类型键彼此独立。 |
| 整次会话 | 在 `OnLoaded` 保存注册返回的 `IUnregister`，在 `OnRemove` 注销。 |
| 本次展示 | 每次 `OnOpen` 先清理上次的订阅，`OnRemove` 清理最后一次。多条订阅可放在同一个 `SubscriptionScope`。 |

**完整示例** 把 `RecordDetailsPanel.cs` 挂在窗口根上，绑定标题文本。记录重命名时更新当前标题，记录删除时关闭对应的展示。已经进入派发快照的旧回调仍需检查捕获的句柄。

```csharp
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;
using YLFramework.Events;

public sealed class RecordDetailsPanel : Panel<int>
{
    [SerializeField] private Text title;
    private SubscriptionScope _display;

    protected override void OnOpen(int recordId)
    {
        _display?.Dispose();
        _display = new SubscriptionScope();
        var handle = CaptureHandle();
        title.text = $"Record {recordId}";
        _display.Add(EventBus.Default.Register<int, string>("RecordRenamed", (id, name) =>
        {
            if (id == recordId && handle.IsValid)
            {
                title.text = name;
            }
        }));
        _display.Add(EventBus.Default.Register<int>("RecordRemoved", id =>
        {
            if (id == recordId)
            {
                handle.TryClose();
            }
        }));
    }

    protected override void OnRemove() => _display?.Dispose();
}
```

只监听一条消息时直接持有注册返回的句柄即可。关闭窗口时只注销自己建立的订阅。

在 `OnOpen` 中用受保护的 `OpeningSettings` 读取本次目标配置。首开时它包含 `OnLoaded` 已提交的显示调整，Single 重开时它随本次参数一起更新。钩子外读取会抛出 `InvalidOperationException`。`EffectiveSettings` 和 `SortingOrder` 始终描述当时已应用的配置和原生 Canvas 顺序，因此重开钩子里仍可能看到上一次展示。需要最终顺序时，在成功返回或请求完成后读取，或监听 `OnSortingOrderChange`。实际 `Root` 在接受时固定。钩子内不能 Close 当前 Panel/owner、重入同 Module 的同步或异步 Panel 打开，也不能 Hide/Show/BringToFront/UpdateDisplay；这些操作立即抛错，不排队。关闭禁令同样作用于 Module.ClearView 的统一出口和会退役当前 Panel 的 backend 祖先，不允许批量出口先产生部分退出副作用；真实销毁与内部 rollback 仍可清理。其他业务操作沿既有 Core 契约。OnLoaded/OnViewEnabled 中允许的显示调整会保留，初始化尾部不会重放初始 overrides 覆盖它们。自有准备/数据/启用失败回滚或丢弃，其他会话观察异常独立报告。

- `Hide/Show` 只改变显示意图，保留 Module、Model、事件和 Session，不重新初始化或调用 OnOpen。根临时停用、Canvas 临时禁用同样暂停显示/输入，而不是另开会话。
- `UpdateDisplay` 只接收 Layer、Priority、Modal、CoversRoot、ParticipatesInTop，先完成校验再原子提交；拒绝另外两个生命周期字段，不调用 OnOpen。换层使用 `SetParent(false)` 保留局部布局，不拉伸。各层容器的尺寸、锚点或 pivot 不同时，即使保留窗口局部布局参数，屏幕位置/尺寸也可能改变；这不是跨层自动对齐承诺，需由层容器或业务布局配置解决，不要求所有层相同。
- 顺序为 Layer → 同层 Modal 分组 → Priority → 最近接受/前置序号。`BringToFront` 只改最后一项，不能穿越层、模态或优先级；生成 `SortingOrder` 只读，并预留模态遮罩槽位。
- `GetTopPanel(root)` 可返回被更高模态阻挡但仍可见且参与 Top 的 Panel；`GetModalPanel` 包含不参与 Top 的模态。Focus 与 EventSystem 实际选择不等价。
- CoversRoot 只停绘低于它的同根 Panel，不决定布局、实例模式或 Modal；不会影响另一根。`PanelManager.CullCoveredPanels` 默认 true，关闭时只停用这种覆盖停绘，不改变 Modal 阻挡或 View 会话。旧会话 Close 后的显示命令不能复活它，销毁对象的 IsTop/HasFocus 为 false。

## 窗口过渡与可见性

在 Package Manager 中导入 [Panel Transitions](../../Samples~/PanelTransitions/README.md)，打开 `PanelTransitions.unity`，点击 **Pause time → Replay**。通过 [Action](Action.md) 驱动内容节点的淡入、缩放和滑动，暂停游戏仍能入场。点击 **Fade out** 后立刻 **Replay**，旧动作结束时新展示仍在。

- 在 `OnOpen` 设置本次入场。主动退场前捕获 `PanelHandle`，动作完成后只尝试关闭该展示。替换展示、同步关闭和模块退出时取消自己的动作并还原内容节点。
- 在 `Visible()` 和 `Invisible()` 中启停窗口独占的预览。来回点击 **Cover → Return** 或 **Hide / Show**，星环应停下再继续。覆盖和隐藏都保留本次展示。需要在缓存前释放的绑定仍由 `OnRemove` 清理。

同一套窗口也能使用 [UI List 样例](../../Samples~/UIList/README.md) 的背包网格和 [Dialog 样例](../../Samples~/Dialog/README.md) 的确认流程。按物品 ID 执行删除前先核对发起窗口的展示句柄和数据源，避免旧确认影响刚打开的背包。

## 根与资产

请求根优先级：显式 root → `Module.PanelRoot` → `YLFrameworkRoot` 宿主默认根。接受时固定真实根；显式或绑定根销毁就失败，不回退或换根。Audio/Action/非 UI Module 不会因为访问普通宿主层级而创建 UI。

首次显式传入 inactive 根也直接校验其场景、原生组件和明确层映射并准备 Panel，不依赖该根先执行 OnEnable；不会强行激活。inactive 仅暂停可见/输入，恢复时仍是原 Session；必需组件或层容器销毁则属于结构失效，不能与暂停混淆。

`UIRootContext` 仅保存 Canvas、GraphicRaycaster、明确层映射与可选遮罩，既不拥有 Module，也不决定场景寿命。注册自定义根不会使其变成宿主默认根或调用 DontDestroyOnLoad，也不触发 CanvasCreated；宿主预绑定和懒建默认根在同一执行代次首次准备完成时统一通知一次，保留防重入事务。重复宿主有明确诊断。查询不创建根。

在 Canvas 上配置 Camera 和 RenderMode，在 CanvasScaler 与 `AutomaticAdaptationCanvasScaler` 上配置分辨率和 match。须明确配置层 0。缺失的根、层映射、必需组件或遮罩不会在运行时自动补齐，映射不能指向其他根。`AttachPanel` 只采用真实祖先根，不会把已有窗口移到默认根或并入资源 Single 请求。

### 资产准备

UPM 包内已保存下列正式资产，路径相对逻辑包根 `Packages/com.kano.ylframework/`，不属于 `Samples~`。可显式调用 `YLFramework.Editor.Core.UIPanelAssetValidator.ValidateAssets()`（菜单 `YLFramework/维护/校验框架 UI 资产`）只读检查。对于自己的 Prefab，在 Project 中选定后执行 `YLFramework/诊断/校验选中 UI 资产`；按诊断中的资产路径、对象和字段修复绑定。校验会按 `UITipsPresenter` 所属 UI 根检查外部提示 Prefab 的默认层，使用默认 Layer 4 的 Variant 时，根必须包含有效的 Layer 4。

| 资产 | 准备内容 |
|---|---|
| `Runtime/Core/Resources/YLFramework/Core/Canvas.prefab` | 显式 Layer0，保留自身 CanvasScaler 配置 |
| `Prefabs/YLFramework.prefab` | 用 Unity Prefab API 引用基础根，保留层、Camera、Tips、非 UI 内容和差异化缩放值，绑定宿主默认根 |
| `Prefabs/UITips.prefab` | Layer0、Multiple、非 Modal、不覆盖、不参与 Top |
| `Prefabs/UITipsOverlay.prefab` | UITips 的 Variant，仅覆盖 Layer4；完整模板的 Presenter 引用该 Variant |
| `Prefabs/ColorSelector.prefab` | 显式保存 Panel 默认配置 |
| `Prefabs/UIList.prefab`、`Prefabs/UIListItem.prefab` | [UIList](UIList.md) 的滚动容器和默认条目，可在独立 Canvas 使用 |
| `Prefabs/Dialog.prefab` | [Dialog](Dialog.md) 的模态消息与确认模板，由所属 Module 打开 |
| `Editor/Core/UI/Templates/` | [窗口布局](UIAuthoring.md)，复制后在业务根上挂载具体 Panel 才能打开 |

包资产损坏时先核对安装来源并重新安装。自定义模板放在使用工程的自有目录，使用 Unity Prefab API 检查层映射、Tips 绑定和继承关系，不覆盖未知资产，不保存带 Missing Script 的场景。资产写入约定见 [Editor](Editor.md#资产编辑)。静态校验后仍需在目标环境验证显示和输入。

## 输入边界

### 模态与焦点

标准 uGUI 控件按最近的 Panel 和实际 `UIRootContext` 划分归属。未挂 Panel 的同根控件（例如 Launcher）属于背景。标准下拉框生成的列表和遮挡物沿用原控件归属。

- 模态窗口阻止同根背景接收指针、拖拽、滚轮、导航、Submit、Cancel 和文本编辑。可交互模态即使不参与 Top 也能获得首个可导航控件的焦点。没有候选时清除背景选择。
- 最后一层模态关闭时，恢复仍有效的原选择。其他 UI 根的有效焦点不受影响。
- 在 `OnSelect` 或 `OnDeselect` 中改变窗口状态时，输入阻挡立即生效，选择变更要等 EventSystem 解锁。框架会取消 uGUI 和已安装 TMP 输入框的延迟激活，避免下一帧重新取得焦点。

### CanvasGroup 与布局

每个 GameObject 只能挂一个 `CanvasGroup`。请在接管前配置并保存业务组引用，不要按组件顺序或数量判断归属。框架不覆盖业务组的 `alpha`、`interactable`、`blocksRaycasts` 和 `ignoreParentGroups`，也不会在解除阻挡时还原过期的业务值。

- 没有业务组时，框架在对象上使用自有组。已有业务组时，框架通过祖先节点隔离输入。若祖先组、`ignoreParentGroups` 或嵌套的 `overrideSorting` Canvas 使阻挡失效，框架会报告错误并丢弃该会话。
- 隔离节点不添加 Canvas、Graphic 或输入处理器。控件保留局部坐标和布局参数，支持水平、垂直、网格布局，以及 Text、ContentSizeFitter 和 `ignoreLayout`。Panel 根需要隔离时，换层会连同外壳移动。
- 独立子 Panel 请放在父 Panel 的 Selectable 子树之外，例如控件的同级容器。嵌入控件子树会让父控件的输入阻挡影响独立子窗口。

### 手势与输入设备

阻挡生效时，框架只取消对应窗口和设备的原手势，不重置整个输入模块或关闭业务 Input Actions。旧手势不能继续拖拽或触发点击，新手势可正常开始。

- ScrollRect 结束拖动并停止惯性，Elastic / Clamped 模式仍允许自然回位。Scrollbar 结束持续点击。需要失焦时，InputField 先结束编辑。
- 设备移除或输入模块结束时，原控件的按压和拖选会收尾，不影响后来接入的设备。单独移除指针不会强行终止仍可用键盘继续的文本编辑。
- 自定义原始输入处理器、业务 Action Map、物理射线和其他非 UI 输入由业务根据 Panel 状态自行控制。

### EventSystem 与平台限制

存在有效 UI 输入路由时，框架借用外部 EventSystem。若 Action Map 或资产限定了设备，至少一个可用 UI Action 必须能解析到控件。未限定设备的有效绑定可以等待设备接入。切换系统前先取消原手势并结束编辑，选择上锁时等待解锁。

缺少 EventSystem 时框架按需创建。Both 优先使用 Input System，Legacy-only 使用 Standalone，New-only 不会回退到 Legacy。最后一个有效根退出时释放自建对象。多个系统或不可用模块会产生诊断，外部系统仍由创建者管理。

输入适配依赖 Input System、uGUI 和 TMP 的字段布局以及 IL2CPP 裁剪后可用的元数据。升级引擎、依赖包或更换裁剪设置后，请在 Editor 和目标 Player 中复核拖拽取消、文本编辑、模态焦点和设备切换。

## 资源、Tips 与控件

named/direct 解析到同一 Prefab 可共享 Single，但成功实例的租约由既有 Core backend 拥有，不依赖临时 prefab lease。若 named 并入已有 direct 会话，来源 pin 随实例会话保留；Foundation 缓存不能接管该 pin，因此结束时先 discard 实例再释放来源，不把不安全实例放回池。协调器 reset 也不提前释放它。规则、类型或原生布局失败不会污染可复用缓存。

`UITipsPresenter.Show(owner, ...)` 使用非缩放时间，支持位置、淡入淡出和句柄控制。每次展示通过 `Module.AttachPanel` 传入强类型参数，完成、取消或所属 Module 结束时随 View 清理。通用 Tips 默认使用 Layer 0 和 Multiple，非模态、不覆盖其他窗口、不参与 Top。`UITipsOverlay` 变体使用 Layer 4。两者都不拦截射线。

### 取色控件（ColorSelector）

取色控件和窗口位于 `Runtime/Utilities/UI/ColorSelector/`，命名空间为 `YLFramework.UI`。Panel 和 View 使用 `YLFramework.Core`。两者同属 `YLFramework.Runtime`。

使用 `owner.OpenPanel(colorPrefab, new ColorSelectorArgs(initial, changed), root)` 打开 `Prefabs/ColorSelector.prefab`。通过 `CurrentColor` 读取当前颜色。重开会替换颜色和回调，不重放旧通知。独立使用时调用 `ColorSelector.BeginSession/EndSession`，无需创建 Panel 或 Module。支持 SDR RGB、保留 Alpha 和色环/三角网格。

`UIPointer.CheckPositionOnUI/CheckMouseOnUI` 读取实际 EventSystem 的 UGUI 命中，包含真实模态遮罩；没有系统时返回 false，不创建宿主。

## 排错与限制

引用失效时，在目标或脚本组件菜单中使用 **YLFramework → 检查 UI 引用**，按需要[只绑定缺失的本地字段](UIAuthoring.md#只补手写字段)。在开发构建中，若窗口已打开但看不到或不能点击，可用[运行时调试器](Debugger.md)的 UI 页手动采集当前根、显示顺序、模态和焦点。

- 根、层或原生组件缺失时先修正自己的根/模板配置；不要依赖运行时补齐，也不要修改包缓存。
- 请求完成先检查 `Status/Exception`，不要用 `Progress == 1` 或非空 Panel 引用推断会话仍存活。
- 自定义输入处理器、业务 ActionMap 与物理输入不自动受标准 UGUI 门禁管理；根据 Panel 状态建立自己的输入边界。
- Input System / UGUI 私有布局与裁剪变化需在对应 Editor/Player 验证，编译成功不证明实际手势取消或布局行为正确。

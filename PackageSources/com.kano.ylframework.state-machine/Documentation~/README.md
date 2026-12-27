# 配置式状态机使用手册

> [包入口](../README.md)

本包用 `RuntimeFsmController` 保存节点、参数和过渡，由场景中的 `FsmController` 为每个运行层创建独立实例并驱动状态脚本。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | `com.kano.ylframework.state-machine` 依赖主包 `com.kano.ylframework`，无需输入包或其他选装包。 |
| 程序集 | 状态脚本和运行时代码引用 `YLFramework.StateMachine`。直接调用图编辑器或脚本生成 API 的 Editor 程序集另引用 `YLFramework.StateMachine.Editor`。 |
| 命名空间 | 运行时使用 `YLFramework.StateMachine`，作者工具使用 `YLFramework.Editor.StateMachine`。 |
| 初始化 | 给 `FsmController` 配置运行层，按需在其 `Start` 前设置 `UserData`。控制器在 `Start` 初始化，无需 Root 或 Module。 |
| 生命周期与释放 | 控制器驱动更新，默认在禁用时重置，移除层或销毁时释放对应克隆。源资产由使用工程持有，外部订阅由订阅者解除。 |

## 前置与程序集

本地 UPM 与 Git 接入都要为主包和本包指定来源，见[安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)。

Runtime 依赖主包 `YLFramework.Runtime`；Editor 依赖本包 Runtime 与主包 `YLFramework.Editor`。在自有 asmdef 下生成的状态脚本也必须引用本包 Runtime，生成器不会替使用工程修改 asmdef。使用 `Assembly-CSharp` 时采用 Runtime 的正常自动引用。

需要纯代码、由调用方自行推进的状态机时，使用主包的[轻量 FSM](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/FSM.md)。两者不共享运行状态和结束责任，本包也不自动转换其他状态机的资产。

## 创建第一套配置

1. 在 Project 中选择自己的资产目录，通过 `Assets/Create/YLFramework/玩法/状态机控制器` 创建带有内置节点的配置。
2. 打开 `YLFramework/玩法/状态机编辑器`，从顶栏选择配置，也可从「创建」菜单新建控制器。添加普通状态，在节点右键菜单中选择「设为层默认状态」。按需要增加子状态机、参数和过渡。
3. 通过 `Assets/Create/YLFramework/玩法/状态机状态脚本` 创建状态脚本。选中状态，在详情的「状态脚本」旁点「＋ 添加」选择现有脚本，也可通过「新建脚本 → 创建并添加」生成并绑定脚本。
4. 在自己的 GameObject 上添加 `FsmController`，在运行层中填入名称与配置；需要共享数据时，在它的 `Start` 前设置 `UserData`。
5. 进入 Play Mode，控制器在 `Start` 初始化，之后转发 `Update`、`LateUpdate`、`FixedUpdate`。先观察状态进入，再接入实际业务。

**完整示例** 将 `IdleState.cs` 放入使用工程的源码目录，绑定到默认状态。它是普通 C# 类，不挂到 GameObject，也不能在构造器中依赖尚未注入的 `Controller`。

```csharp refs=YLFramework.StateMachine
using UnityEngine;
using YLFramework.StateMachine;

public sealed class IdleState : FsmState
{
    public override void OnEnter()
    {
        Debug.Log("Entered IdleState", Controller);
    }
}
```

状态类型必须是具体的 `FsmState` 派生类并有 public 无参构造。使用 IL2CPP 时，使用工程须定向保留实际通过反射创建的类型；类型名存在于资产中不等于裁剪器会保留它。

## 参数与过渡

| 操作 | 当前 API |
| --- | --- |
| 布尔参数 | `SetBool` / `GetBool` |
| 浮点参数 | `SetFloat` / `GetFloat` |
| 整数参数 | `SetInt` / `GetInt` |
| 一次触发 | `SetTrigger` / `GetTrigger` / `ResetTrigger` |
| 参数存在性 | `ContainsParameter(name, ParameterType)` |
| 名称哈希 | `FsmController.StringToHash` |
| 当前状态 | `GetCurrentStateInfo(layerName, subStateName)` 或索引重载 |

`SetBool`、`SetInt`、`SetFloat` 和 `SetTrigger` 提供名称与哈希重载，写入按名称和参数类型向各层广播。只读一层时使用 `TryGetBool`、`TryGetInt`、`TryGetFloat` 或 `TryGetTrigger`。例如 `controller.TryGetInt("Gameplay", "Level", out var level)` 返回 true 表示命中，`level` 可以为零。布尔值为 false 同样是有效结果。层名、参数名或类型不匹配时返回 false。读取 Trigger 不消费触发次数。

同名但不同类型的参数不应当作一个值；整数参数底层仍以浮点数存储，不应作为任意精度整数容器。

条件组内是 AND，组间是 OR。过渡按配置顺序求值，主动扫描采用首个满足项；参数变化也可能同步触发切换，因此 Set 后不能假设仍处于原状态。空条件链只有在 `autoSwitch=true` 时才自动切换。AnyState、Trigger 与层级进入/退出也应通过图中的显式连接配置。

Trigger 已置位时再次触发会排队；需要撤销时使用 `ResetTrigger`，不要直接改共享配置中的参数列表。

## 运行层与状态回调

`AddRuntimeFsmController(source, layerName)` 可以在 `Start` 前登记源配置，也可以在运行时添加命名层。层名须非空白且在同一宿主内唯一，大小写敏感。空白或重复时记录警告并拒绝添加。

`RemoveRuntimeFsmController` 按索引只移除当前列表中的一层。按名称移除时优先匹配活动实例的启动名称，未命中时可取消同名的待启动配置。播放中在 Inspector 修改源层名后，已经启动的实例仍按原名查询和移除。不要直接增删 `RuntimeFsmControllerLayers` 返回的内部列表来替代这些方法。

- 每个运行层克隆配置、状态与过渡引用，运行数据不写回源资产。`UserData` 在状态节点创建时注入，之后修改控制器属性不会自动重绑已经创建的状态脚本。
- 同一运行节点中，**每条状态脚本绑定**各自最多执行一次 `OnCreate()`，在该脚本首次执行 `OnEnter()` 前调用。若前一个脚本在回调中切走状态，尚未轮到的脚本可在下次进入时首次执行 `OnCreate()`。
- 节点每次进入时按绑定顺序调用 `OnEnter()`。退出时对已调用过 `OnCreate()` 的脚本调用 `OnExit()`。若 `OnCreate()` 中同步切换状态，`OnExit()` 可能在 `OnEnter()` 开始前就执行。退出清理须能处理尚未开始或尚未完成的初始化。
- 在 `OnExit()` 中读取 `NextState` 可得到本次过渡的目标名。例如配置中存在 `Idle → Idle` 的显式自环时，退出回调读到 `"Idle"`，随后重新进入时已清空。关闭运行层时没有目标，退出回调读到空字符串。
- 控制器向活动节点转发 `OnUpdate`、`OnFixedUpdate` 和 `OnLateUpdate`。每次推进以调用开始时的活动节点为准，嵌套推进不会改写外层遍历范围。
- `OnEnter` 或 `StateChanged` 中同步切到其他状态时，`GetCurrentTransition(index)` 保留最后一次完成的过渡，旧调用返回时不会覆盖新过渡。子节点退出回调切走父层时，原来排定的子节点不会再进入。退出回调触发禁用或移除当前层时，已摘下的子树仍按父到子顺序逐项退出一次，清理结束前不能重启同一实例。祖先层已开始退出时，后代节点的过渡不会消耗 Trigger，也不会中断祖先层正在进行的切换。
- 默认 `resetOnDisable=true`，禁用时关闭活动状态、清空 Trigger 和过渡记录、恢复参数默认值，保留可重启克隆且不重置脚本创建标记；重新启用后在逻辑更新阶段重启，不重复已执行的 OnCreate。关闭此选项则不能依赖禁用自动重置状态。
- 移除层或销毁控制器时只释放本层创建的克隆。`RuntimeFsmControllerInstance.RuntimeFsmController` 和 `LayerName` 由实例管理，调用方只读。退出异常会先尝试其余层清理，再传播首个错误。
- 回调中增删层、禁用、销毁或重入会使旧流程失效，不能让旧调用栈继续推进已移除实例。循环切换有每帧状态与链路预算，诊断不依赖 scaled Time。

`Initialized` 表示初始层处理流程结束，不保证每一层都成功启动；无效配置与脚本构造问题会记录诊断。`RuntimeFsmController` 属性复用同一个列表，运行时返回活动克隆，否则返回源配置，不是可以长期保存的快照。

### 通知订阅

`FsmController.Initialized`、`FsmController.StateChanged`、`FsmParameterData.ValueChanged`、`FsmCondition.ConditionMet` 和 `FsmConditionGroup.ConditionMet` 都是 C# 事件。使用 `+=` 订阅、`-=` 退订自己的处理器。外部代码不能覆盖、清空或直接调用事件。

初始化前的参数请求仍按 `Initialized` 订阅顺序执行。运行时通过控制器的 `SetBool`、`SetFloat`、`SetInt` 或 `SetTrigger` 更新参数，由参数变化驱动条件检查。需要观察具体参数时请订阅活动层克隆上的 `ValueChanged`，该层释放时会清空订阅。

## 作者工具与资产所有权

`FsmController` 的 Inspector 将「配置层」和「生命周期」分别显示。配置层编辑源定义，窄栏分两行显示层名与配置资产。点击添加会创建带唯一 `Layer N` 名称的新层。手动改名时须填写当前宿主内唯一的名称，已有空层名、重复层名与缺失引用在「配置诊断」中提示。多选时分别添加到各对象的列表末尾，移除前需选中共同的一行。单选可排序。

`RuntimeFsmController` 的 Inspector 提供「打开状态机编辑器」，并在「配置概览」中列出节点、过渡与参数数量。校验失败时可复制首条配置错误。

派生组件和配置资产都可以保留默认 Inspector。例如，在 `FsmController` 派生组件中声明 `public bool traceTransitions;`，选中挂有该组件的对象，在「扩展字段」中可见这个开关。若将字段声明在 `RuntimeFsmController` 派生类中，选中该类型的配置资产即可在「配置概览」下方编辑。节点、过渡与参数仍在图编辑器中维护。为派生类型提供自己的 `CustomEditor` 时，Unity 优先使用该编辑器。

### 在画布中工作

从 Project 双击配置，或用 Inspector 的「打开状态机编辑器」。顶栏可拖入或更换配置、定位资产、创建状态和保存修改。编辑模式打开配置时会刷新脚本绑定，切入 Play 期间和播放中打开不会改写源绑定。若配置有错误，可展开诊断并复制错误信息。

| 画布标识 | 含义与操作 |
| --- | --- |
| 绿色 Entry 和金色虚线 | 指向本层默认状态。菱形标出默认节点。虚线只指示起点，不计入过渡，不能选中或删除 |
| 红色分叉图标 Any State | 可从同层任意状态发起过渡 |
| 圆环、叠层、返回箭头 | 分别对应普通状态、子状态机、返回上层。双击子状态机或单击卡片箭头进入，双击返回节点或点顶栏路径返回。层级较深时从「…」选择祖先层 |
| 实线和圆形箭头 | 箭头指向目标，两个方向可分别选择。悬停连线或详情中的关系行可查看对应路径。单击线、箭头或可见条件查看详情，画布聚焦时按 Esc 返回上次选中的节点。已选中一条边时，实心蓝标表示选中，悬停另一条只提亮线和外圈 |
| 蓝色轮廓、绿色播放标记 | 蓝色标出选择，绿色标记和底条指示正在运行的节点。短暂高亮的路径表示实际发生的过渡 |

底栏「条件」控制连线文字。画布上的 `发现目标` 表示 Bool 为真，`!发现目标` 表示为假。常规 Trigger 只显示名称，数值保留比较式，多个条件只显示数量。悬停连线或查看详情可读完整判断，例如 `发现目标 == false`。`&&` 表示组内全部满足，`||` 表示任一非空组满足。缩得太小、文字挤不下或开始拖动时，画布隐藏摘要。

点百分比恢复 100%，点「适应画布」或聚焦画布后按 A 取景。窄窗可从「更多」找到收起的工具。紧密旧图会使用单行节点，双击卡片仍可进入子层。拖动时按 Esc 恢复原坐标和尺寸。取景、折叠和切换主题不修改节点坐标。

宽窗可拖动分隔线调宽侧栏，收起后用顶栏按钮恢复。窄窗通过「画布」「参数」「详情」切换。默认选中节点或过渡会在宽窗显示详情。主动点「参数」后，在同层看图仍保留参数页。切换配置、宿主或图层后恢复自动展示。单选详情右上角可在 Inspector 中打开当前目标，已锁定的 Inspector 保留原目标。多选显示状态数量。

清空选择后，详情列出当前层的状态。选 Entry 可以定位默认状态，选子状态机可以定位直接子项。选中过渡时，点击详情标题中的起点或终点可回到相应节点。条件行的「⋯ → 查看参数」可定位该参数和本层的关联过渡。

浏览路径、平移和缩放按资产 GUID 在当前窗口会话内保存。切换配置再返回时可以继续浏览，关闭窗口或重载域后重新取景。旧图的 `viewPosition`、`viewScale`、`layers` 和克隆定位字段不再序列化。节点坐标、连接、脚本和参数仍保存在资产中。

### 验证一组守卫状态

1. 在自己的控制器配置中创建默认状态「巡逻」和子状态机「战斗」。进入「战斗」，创建默认子状态「追击」，用路径返回基础层。
2. 在「参数」页点「添加参数」，选 `Bool`，将名称改成 `HasTarget`，默认值保留 `False`。窄窗先切回「画布」。右键「巡逻」选择「创建过渡」，单击「战斗」。选中连线，在「详情 → 切换条件」点「+ 条件」，选择 `HasTarget`，点 `True`。反向再建一条过渡，使用同一个参数并选 `False`。接线时按 Esc 可取消。
3. 保存该配置，挂到场景对象的 `FsmController` 配置层。用 Unity 的 Play 按钮开始运行，然后选中该对象。窗口里的「预览说明」提示如何进入实况。进入实况后，顶栏可切换宿主配置层。
4. 在参数页打开 `HasTarget`，应从巡逻进入战斗，底栏显示「战斗 / 追击」。关闭后回到巡逻。配置只有一个参数、类型为 Bool 且窗口宽度至少 880 点时，顶栏也可切换它。选择一条边观察条件时，「满足」只说明该项当前比较成立，多条边同时满足时以实际运行路径为准。
5. 实时修改只作用于所选层的运行副本。「查看源配置」返回只读源资产，Unity 仍在运行。停止 Play 后再打开配置，确认原默认值未变。

### 编辑与保存

参数由当前控制器定义。添加参数后可直接输入名称，已有参数可双击改名。Enter 或移开焦点提交，Esc 放弃这次改名并保留参数。拖动参数到列表上下边缘可向前或向后滚动，按 Esc 取消重排。选中参数后可删除。有引用时会列出受影响的过渡，确认后同时移除这些条件，保留过渡本身。

点条件行的参数名可改选绑定。按实际名称或参数类型搜索，如 `Float` 或「浮点」。只有当前绑定可唯一确定时才显示勾号。重名、名称为空或类型无效的候选会标明原因，请先到参数页修复。方向键在可选项间移动，Enter 提交高亮项，Esc 取消。新增条件和组也要先选择参数，取消不会留下空项。参数列表变化时请重新核对。

| 参数类型 | 条件目标 |
| --- | --- |
| Bool | 点 `True` 或 `False`。改选 Bool 时，原目标为 1 则保留为真，其他值归零 |
| Float | 选 `>` 或 `<`，输入阈值 |
| Int | 选 `>`、`<`、`==` 或 `!=`，输入整数 |
| Trigger | 选中后以置位为条件，无需填值。未置位的默认值显示为「—」 |

特殊比较或非整数目标会按存储的运算符和数值显示。比如把 `Distance > 1.5` 的 Float 条件改绑到 Int 参数后，窗口详情和原生 Inspector 都保留 `1.5`，不会把它显示为 `1`。主动改回该类型的常规目标后，详情恢复对应控件。运行时参数页仅调整所选层的实时值。Trigger 的「触发」「重置」操作只改当前值，业务代码需要广播或清理排队触发时请用控制器 API。

同组多个条件用 `AND` 连接。点「+ 条件」右侧的小箭头选择「添加条件组」，再选择该组的第一个参数。已有多组时，每组下方的「+ 条件」只添加到本组，标题右侧的「+ 条件组」另建一组。例如 `HasTarget == false` 与 `Distance > 5.0` 同组，`ForceReturn` 放在另一组，则前两项均满足或收到触发信号时可切换。可以在组内拖动排序，也可通过「⋯」移动或删除。删除最后一项后检查「自动切换」。

选择状态脚本时同样可用方向键和 Enter 确认候选项。同名脚本可通过第二行区分，焦点在「新建脚本」时按 Enter 进入创建表单。

图编辑器支持节点与过渡创建、拖拽、参数和条件组编辑、Delete / Undo / Redo。文本输入中的 Delete 保留文本编辑行为。内置保护节点和运行时结构由作者操作的既有规则保护。

脚本绑定使用明确的 GUID 和类名。「创建并添加」会在实际导入、编译和程序集重载后绑定脚本。目标文件已存在或编译失败时会报告错误。脚本保留 GUID 但类型名变化时，可在状态详情的脚本菜单中选择「刷新脚本绑定」。程序化运行配置可以直接填写 `className`。

内置状态由标记与内置名称共同决定，不能仅用普通 `name` 推断。缺失类型、参数或父节点时，作者工具保留可修复数据，不自动删除全部配置。

配置资产、Prefab、生成的脚本及它们的 `.meta` 属于使用工程。编辑和重命名须保留真实资产身份，不手补 YAML 或覆盖未知输出。卸载本包前先处理使用工程的组件、asmdef 与 API 引用。卸载不会删除用户配置或生成代码。

## 排错与限制

| 现象 | 检查项 |
| --- | --- |
| 状态脚本编译失败 | 自有 asmdef 是否引用 `YLFramework.StateMachine`，是否误把普通状态类当组件 |
| 初始化后没有活动状态 | 配置是否通过 `ValidateConfiguration(out error)`，类型是否有 public 无参构造、默认状态与父层是否有效 |
| 没有自动过渡 | 参数类型、条件组与连接顺序，以及空条件链的 `autoSwitch` |
| Player 缺少状态类型 | IL2CPP 定向保留、精确类名、资产中实际脚本绑定 |
| 禁用后状态没有重置 | `resetOnDisable` 配置及使用工程自身的事件和外部资源关闭责任 |

配置验证、图窗口交互、序列化、IL2CPP 裁剪与实际业务运行是不同验证范围。复用同一资产不等于共享运行层，也不代表外部订阅和资源会自动关闭。

# 公共计时（Timing）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

本页导航：[投递与时钟](#投递入口) · [状态与控制](#任务状态与控制) · [命名与范围](#命名与-timerscope) · [复用与收集](#显式复用与收集) · [生命周期](#宿主与生命周期) · [终态等待](#终态等待)

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework`，无需选装包、UI 或资源服务。 |
| 程序集 | 业务 asmdef 引用 `YLFramework.Runtime`。 |
| 命名空间 | `YLFramework.Timing`。 |
| 初始化 | Play 期间首次在主线程向 `Timer` 投递时自动创建驱动，无需 Root 或 Module。也可自行创建 `TimerScheduler` 并调用 `Advance`。 |
| 生命周期与释放 | 所有者提前结束时取消句柄，释放自建的 Scope、复用槽或手动调度器。应用关闭默认服务时调用 `Timer.Shutdown()`。 |

## 定位

提供 Scaled / Unscaled 秒、rendered frame、有限 / 无限周期、暂停、精确句柄、Scope、显式复用与 GameObject 生命周期绑定。默认服务和手动实例共享 Foundation 到期调度内核。

逐帧进度、插值、条件和动作树仍交给 ActionKit。Timer 不改写 Action 的首步、Delay、Sequence、Repeat 或执行所有权，也不接管 Audio 播放链。

| 需求 | 选择 |
| --- | --- |
| 到期回调、周期投递、冻结剩余秒/帧 | Timer / TimerHandle，默认 Unscaled |
| 一个组件或表现会话拥有多个计时 | TimerScope，所有者退出时 Dispose，重新启用新建 |
| 显式复用一个计时槽 | ReusableTimer；旧代次不能操作新 run |
| 收集已有精确句柄或只观察终态 | TimerHandleGroup / TimerWait；等待结束不等于成功 |
| 插值、条件、逐帧顺序/并行流程 | [Action](Action.md)，默认 Scaled，不强行统一两套时序 |

## 位置与接入

- 运行时位于 [`Runtime/Foundation/Timing/`](../../Runtime/Foundation/Timing/)。Inspector 组件 [`TimerObject`](../../Runtime/Foundation/Timing/Components/TimerObject.cs) 使用 `delay`、`ignoreTimeScale`、`onCompleted` 与 `onAborted` 配置每次启用的计时。
- 源码入口：[`Timer.cs`](../../Runtime/Foundation/Timing/Timer.cs)、[`TimerScheduler.cs`](../../Runtime/Foundation/Timing/TimerScheduler.cs)、[`TimerHandle.cs`](../../Runtime/Foundation/Timing/TimerHandle.cs)、[`TimerScope.cs`](../../Runtime/Foundation/Timing/TimerScope.cs)。

## 投递入口

**方法片段** 在 `MonoBehaviour.Start` 中投递，文件顶部引入 `UnityEngine` 和 `YLFramework.Timing`。第一项立即取消，GameObject 停用时取消其余尚未完成的任务。

```csharp
var once = Timer.Delay(1, () => Debug.Log("completed")); // 默认 Unscaled。
once.Cancel(); // 仅取消捕获的 run，不关闭宿主。

Timer.Delay(1, clock: TimerClock.Scaled).BindTo(gameObject); // 省略回调，供纯等待使用。
Timer.Repeat(0, 1, tick => Debug.Log(tick), count: 5).BindTo(gameObject);
Timer.DelayFrames(2).BindTo(gameObject);
```

- `Timer.Delay` / `Repeat` 默认 Unscaled，显式 `TimerClock.Scaled` 受 timeScale 影响；`DelayFrames` / `RepeatFrames` 按渲染 Update 帧，不按 FixedUpdate 或 Action.Execute 次数。
- `Repeat` 的 firstDelay 与 interval 独立；count 为含首轮的正数总次数，null 为无限，回调 long 轮数从 1 开始。拒绝负 delay、非有限秒、非正 interval/count；零首次 delay 合法。
- `Timer.At(DateTimeOffset, callback)` 只在接受请求时换算一次非负 Unscaled delay；过去目标按零等待，不持续跟踪墙钟、不提供后台闹钟。
- 显式 `new TimerScheduler(0, 0, 0)` 用 `Advance(scaled, unscaled, renderedFrame)` 输入有限、非负、非回拨样本；不读 Unity Time、不创建宿主。自动实例没有手动推进入口。

### 时钟与时序

- 到期包含等号（now >= deadline）；同一域按 deadline、登记序号稳定排序，各域依次 Unscaled、Scaled、Frame，不承诺跨域物理时间全序。
- 登记不 inline，也不进入登记帧/当前 callback 派发；fixed-delay 为实际派发 now + interval，每任务每帧最多一次、不补发。递归 Advance 为空操作。
- 已知登记帧时 n>0 表示 n 个未来渲染帧，0 等同下一合法帧。冷启动尚无合法 Update 样本时，首个 Update 建立登记帧后再等 max(1,n) 帧。
- 首个合法 Update 前秒任务未锚定；Awake/Fixed 中登记的秒等待在下个合法 Update 锚定。已就绪的非 Fixed 登记/控制/查询使用同一渲染样本协议，不把 fixed time 当渲染秒时间。
- 三域使用索引堆，取消/暂停为 O(log N)；显式 GO owner 的存活兜底每次推进为 O(B)，失效 owner 再清理其绑定。暂停任务仍受生命周期约束。

## 任务状态与控制

`TimerHandle` 只控制捕获的 owner/run 代次，普通句柄保留稳定终态；默认值与复用槽旧代次为 Invalidated。

| 状态 | 含义 | RemainingSeconds |
|---|---|---|
| `Scheduled` | 等待当前一轮到期 | 所属时钟的 deadline - now，截断为非负 |
| `Executing` | 当前用户回调正在执行 | 0 |
| `Paused` | 等待已暂停 | 冻结的当前一轮剩余时间 |
| `Completed` / `Cancelled` / `Faulted` / `Invalidated` | 完成 / 取消 / 故障 / owner 或代次失效 | 0，终态清理归属、监听和委托 |

- 单次/末轮在 callback 前消费责任，释放名称与绑定；此时 IsActive=false、IsFinished=false、Status=Executing。正常退出 Completed，抛错 Faulted，不能以 !IsActive 当成功。
- `Pause()` 冻结当前剩余秒/帧；非末轮 callback 内冻结下一完整 interval，退出前仍为 Executing。同 callback Resume 可撤销暂停。Resume 排除当前派发，终态不能复活。
- `Cancel()` 先提交 Cancelled、撤销调度及引用，再通知 onCancelled；执行中的非末轮可以取消后续轮次，末轮取消无效。owner 结束为 Invalidated；故障不是取消，不触发 onCancelled。
- 失败任务停止重复，其余就绪任务继续；默认运行边界逐项日志报告，手动操作在必要收尾后传播原始/聚合异常。重复取消不重复通知。
- `RemainingSeconds` / `RemainingFrames` 是所属时钟最近合法样本的快照，只表示当前一轮；非对应时钟、执行中和终态为零。

## 命名与 TimerScope

**方法片段** 在下文 `ScopedTimerExample.OnEnable` 中保留 `_scope = new TimerScope();`，用以下代码替换原来的 `_scope.Delay(...)`。组件停用时仍由 `OnDisable` 释放范围。

```csharp
var run = _scope.PostNamed("refresh", 1, 1, tick => Debug.Log(tick), count: null);

_scope.Pause("refresh");
Debug.Log(run.RemainingSeconds);
_scope.Resume("refresh");
_scope.ReplaceNamed("refresh", 2, () => Debug.Log("replacement"));
```

- 名称须非空白，使用 Ordinal；活跃同名投递拒绝，不同 Scope 和 Action 可同名。提供 Contains、TryGet(out TimerHandle)、按名 Cancel/Pause/Resume，以及秒/帧匿名和命名入口。
- `ReplaceNamed` 和 `ReplaceNamedFrames` 先校验参数和截止时间，再取消旧任务。参数非法或截止时间溢出时，旧任务仍有效。
- 取消回调中成功投递的同名任务优先，外层返回默认句柄。若回调捕获了嵌套替换的截止时间溢出，外层合法替换仍可继续。正式登记时会按最新时钟重新计算截止时间，已取消的任务不会因后续失败而恢复。
- CancelAll 捕获并尝试本轮全部责任，重入新增留下一轮；Scope 仍可复用。Dispose 先永久关闭再清理，关闭后不接受投递。
- Scope 不创建独立调度器，不自动绑定任意场景或对象。同会话 host 重建后可显式重投，旧 Scope/复用槽不跨新 session 收养。手动 Scope 永久绑定显式实例。

## 显式复用与收集

**方法片段** 在 Play 期间的主线程方法中演示两次启动和取消，文件顶部引入 `YLFramework.Timing`。方法退出时释放复用槽。

```csharp
using var slot = new ReusableTimer();
var oldRun = slot.Start(1);
oldRun.Cancel();
var newRun = slot.StartFrames(1); // oldRun 现在为 Invalidated，不能控制 newRun。

var group = new TimerHandleGroup();
group.Add(newRun);
group.Clear(); // 取消并释放已交付的旧句柄，不改变 Scope 归属。
```

若由业务推进时钟，可将已有的 `TimerScheduler` 实例传给 `ReusableTimer` 构造器。活跃 run 须先显式 Cancel 才能重启；末轮 callback 内可直接 Start，新代次不受旧 finally 影响。普通句柄保留终态，复用槽不永久保存全部历史结果，需要时在下次 Start 前复制。预热复用槽与缓存委托可避免任务状态分配，不保证绑定适配对象、闭包、扩容、异常或等待器全链路零 GC；GO 绑定每次接受新 run 会创建适配记录。

## 宿主与生命周期

秒和帧入口在获取默认宿主前校验延迟、间隔、次数和适用的时钟。非法请求不会创建宿主。首次在有效 Play 会话投递时，框架创建跨场景宿主 `YLFramework.Timing.TimerDriver`。查询、控制和清理不会创建宿主。非 Play 会话、应用退出或默认宿主不可运行时，投递抛出 `InvalidOperationException`。

停用宿主会终止本轮任务，重新启用不会恢复。需要重新投递时，先由应用调用 `Timer.Shutdown()`，再建立新的计时会话。

**方法片段** 在 `MonoBehaviour` 实例方法中绑定 GameObject，沿用投递示例的两个 using。若要在对象停用时继续计时，给 `BindTo` 传入第二个参数 `TimerGameObjectLifetime.CancelOnDestroy`。

```csharp
TimerHandle run = Timer.Delay(1, () => Debug.Log("计时完成"));
if (!run.BindTo(gameObject))
{
    Debug.LogWarning($"计时未绑定，当前状态为 {run.Status}");
}
```

- BindTo 只接受活跃的精确 run，可重绑，先清旧对象。已销毁或停用策略下已 inactive 的 owner 立即取消并返回 false，不执行成功 callback；终态/旧代次返回 false。
- paused run 仍受生命周期约束。从未 active 的对象销毁可能没有 OnDestroy，由默认 Update/手动 Advance 存活兜底结束。绑定不把停用解释为暂停，也不把单个组件禁用当成 GO 停用。
- 生命周期取消通知中不要嵌套对正在 SetActive 的同一个 GO 再调用 SetActive，Unity 会拒绝重入激活。可在后续帧重新启用、重绑其他对象，或按组件自己的启停边界重启。
- TimerObject 每次启用启动复用槽，读取本轮 delay/ignoreTimeScale，自身组件禁用也精确取消。`onCompleted` 只通知正常到期，`onAborted` 只通知取消或 owner 失效；成功 callback 自停用和 Faulted 不触发中断，取消只通知一次，回调内合法重启不会被旧收尾取消。修改字段不影响已登记的本轮。
- TimerObject.delay 必须有限且非负；-1、NaN、正负 Infinity 在启用时保留 fail-fast，不钳制、不静默忽略。Unity 生命周期入口按原异常/日志边界报告，失败不会通知两个业务事件；更正字段并重新启用可正常开始新一轮。
- 无 owner 的默认任务跨场景；模块/View/Panel 不自动接管外部任务。普通所有者用自有 handle、Scope 或 Group 清理，不调用全局 Shutdown 代替局部结束。
- View 的临时停用不等于 Close。若选择表现会话所有权，可在 OnLoaded 创建自有 TimerScope、在 OnRemove Dispose，下一次加载新建 Scope；只有明确选择 GO 停用取消时才 BindTo。不要让旧会话 Scope 或复用槽控制新 Play 会话。
- Timer.Shutdown、driver 失效、session reset 只结束 Timer owner 的旧责任，不清公共 Update/Events/Action/CoroutineStarter，不自动续跑旧任务。

**完整示例** 将 `ScopedTimerExample.cs` 挂到场景对象。组件每次启用时新建范围，停用时结束本轮计时。

```csharp
using UnityEngine;
using YLFramework.Timing;

public sealed class ScopedTimerExample : MonoBehaviour
{
    private TimerScope _scope;

    private void OnEnable()
    {
        _scope = new TimerScope();
        _scope.Delay(1, () => Debug.Log("计时正常完成"));
    }

    private void OnDisable()
    {
        _scope?.Dispose();
        _scope = null;
    }
}
```

若另开协程观察 TimerWait，观察者负责停止自己的协程，Timer 的所有者仍负责 Cancel/Dispose；不要以停止等待代替结束生产责任。需要 GO 停用时继续计时的组件不要照搬此 OnDisable 策略，应明确选择销毁或其他业务退出边界。

## 终态等待

**方法片段** 在返回 `System.Collections.IEnumerator` 的协程中观察参数 `TimerHandle run`，文件顶部引入 `UnityEngine` 和 `YLFramework.Timing`。调用方保留取消任务的责任。

```csharp
TimerWait wait = run.WaitForTermination();
yield return wait; // 仅观察，不拥有 Timer。
if (!wait.IsCompleted)
{
    Debug.Log($"计时未正常完成，终态为 {wait.Status}");
    yield break;
}
Debug.Log("计时正常完成");
```

停止等待协程不取消 Timer。TimerWait 捕获精确 run，首次看到终态后保存快照；复用槽在观察前重启时旧结果只能为 Invalidated，不跟随新任务。

需要观察原生 Coroutine 而非 Timer 时，使用 [Async 的 CoroutineObservation](Async.md#观察边界)。其 Dispose 只停止观察 wrapper，不停止生产者；原生等待结束也不等于业务成功。

在 `YLFramework/帮助` 中选择 Foundation / Tools 并打开 Timing，可浏览精选 API 与可编译的完整组件和观察者示例。Audio 的 `timer` 页也指引读者查看 Timing 指南。读取帮助不会创建 Timer / Action 宿主。 [音频诊断与帮助](Audio/Advanced.md#诊断与帮助)

## 公开类型

| namespace / 目录 | 类型 |
|---|---|
| `YLFramework.Timing` / `Foundation/Timing` | Timer、TimerScheduler、TimerHandle、TimerState、TimerClock、TimerCancellationReason、TimerScope、ReusableTimer、TimerHandleGroup、TimerWait、TimerGameObjectLifetime、TimerGameObjectExtensions、TimerObject |
| `YLFramework.Async` / `Foundation/Async` | CoroutineObservation（不调度计时任务） |

## 使用边界

不提供线程安全、跨线程调度、持久化任务、后台运行或高精度时钟保证。全部 Unity 对象访问与任务操作应在 Unity 主线程进行。

性能边界以本页说明的算法成本和显式复用范围为准，不保证整个调用链零分配。逐帧进度、插值与组合流程使用 [Action](Action.md)，共享三相位订阅使用 [Update](Update.md)，它们不共用 Timer 的范围和句柄。

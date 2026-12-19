# 协程与异步请求（Async）

> [文档首页](../README.md) · [安装](../Installation.md) · [公共计时](Timing.md) · [逐帧更新](Update.md)

`YLFramework.Async` 为普通 C# 调用者提供跨场景协程宿主、原生协程观察，以及可供 `yield return` 或 `AsTask()` 等待的请求基类。三者不合并生产任务、等待和资源释放的所有权，也不自动将工作移到后台线程。

源码见 [Foundation/Async](../../Runtime/Foundation/Async/)。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` |
| 程序集 | `YLFramework.Runtime` |
| 命名空间 | `YLFramework.Async` |
| 初始化 | 在 Play 会话的 Unity 主线程启动协程，首次调用时自动创建跨场景宿主。 |
| 生命周期与释放 | 观察者调用 `Dispose()` 结束观察。生产协程由启动方用 `CoroutineStarter.Stop` 停止。 |

## 选择入口

| 需求 | 入口 | 责任 |
| --- | --- | --- |
| 没有 MonoBehaviour 的调用者启动协程 | `CoroutineStarter.Start(enumerator)` | 返回的 `Coroutine` 由调用方保存，需要时交给同一入口的 `Stop` |
| 观察一个已有 Coroutine | `CoroutineObservation.Observe(producer, callback)` | 仅拥有观察 wrapper，`Dispose` 不停止 producer |
| 定义可等待的请求对象 | `CustomAsyncOperation<T>` | 派生类负责启动、推进与提交结果，按实际能力提供取消 |
| 在 async 方法等待同一请求 | `request.AsTask()` | 按需缓存 `Task<T>`。请求实例可赋给 `T` 时返回该实例，成功与取消按具体请求判断 |
| 等待秒数、帧数或周期回调 | [Timing](Timing.md) | 使用精确 Timer 句柄，不必创建自定义协程 |
| 组合条件、插值和多个步骤 | [Action](Action.md) | 由动作执行器管理组合与回收 |

## 启动与观察

**完整示例** 将 `CoroutineExample.cs` 挂到场景对象上。启用时启动协程，停用时显式结束观察并停止生产协程。

```csharp
using System.Collections;
using UnityEngine;
using YLFramework.Async;

public sealed class CoroutineExample : MonoBehaviour
{
    private Coroutine _producer;
    private CoroutineObservation _observation;

    private void OnEnable()
    {
        _producer = CoroutineStarter.Start(Produce());
        if (_producer == null)
        {
            Debug.LogWarning("没有取得可用的生产协程句柄");
            return;
        }

        _observation = CoroutineObservation.Observe(
            _producer, () => Debug.Log("原生协程等待结束"));
        if (!_observation.IsStarted)
        {
            Debug.LogWarning("观察未启动，不能据此判断生产任务是否结束");
        }
    }

    private IEnumerator Produce()
    {
        yield return new WaitForSecondsRealtime(0.5f);
        Debug.Log("生产协程到达末尾");
    }

    private void OnDisable()
    {
        _observation?.Dispose();
        _observation = null;
        CoroutineStarter.Stop(_producer);
        _producer = null;
    }
}
```

正常运行时先输出生产协程的日志，再输出观察回调。日志表示本例控制流到达相应位置，不是通用的业务成功协议。

## 协程宿主与停止

- `Start` 仅在有效 Play 会话的 Unity 主线程使用，首次启动惰性创建独立 DDOL 宿主 `YLFramework.Foundation.CoroutineStarter`，不依附调用方场景对象。
- 启动保留 Unity 的同步首步行为，迭代器可在 `Start` 返回前执行到首次 yield，甚至已经结束或使宿主失效。返回 null 只表示没有可用句柄，不保证用户代码从未执行。
- 非 Play、应用退出或宿主不可运行时返回 null；启动时抛出的异常不会转成统一请求状态。
- `Stop(coroutine)` 幂等，只路由到静态 `Start` 记录的原宿主。null、无记录、旧会话或已失效宿主均为空操作，不创建替代宿主，也不停止其他 MonoBehaviour 的协程。
- 场景切换不会停止 Starter 的工作。外部销毁或使其 GameObject 失活会结束相应协程，不恢复旧工作；单独禁用 MonoBehaviour 不等于停止 Unity 协程。
- 新 Play 会话会结束旧宿主并切断旧句柄路由，禁用 Domain Reload 时也适用。退出过程中拒绝新工作，不应由业务直接停用或销毁共享宿主。
- 原生停止不保证迭代器的 `finally` 被执行，也不意味着外部请求、Task、租约或业务资源已取消或释放。资源应有独立且可确定执行的清理入口。

## 观察边界

[`CoroutineObservation`](../../Runtime/Foundation/Async/CoroutineObservation.cs) 只包装原生 `yield return producer`。

- producer 与 callback 都不能为 null，否则抛 `ArgumentNullException`。
- `IsStarted` 记录是否取得观察句柄，不是实时存活状态；观察启动后宿主仍可能失效。
- Unity 对同一 Coroutine 的原生等待有限制，已有 waiter 时观察可能无法启动，必须检查 `IsStarted`。观察器不建立多播或轮询状态系统。
- callback 只表示原生等待结束，不证明业务成功、未取消或资源已释放。producer 被停止或其 owner 销毁时，不保证等待恢复或 callback 执行。
- 正常结束先标记观察已结束并释放自身引用，再同步调用 callback；回调异常不在观察器内隔离。
- `Dispose()` 幂等，只停止自己的 wrapper 并释放 callback，不停止 producer。需要取消生产任务时，由其原 owner 另行处理。

## 自定义可等待请求

[`CustomAsyncOperation<T>`](../../Runtime/Foundation/Async/CustomAsyncOperation.cs) 继承 Unity `CustomYieldInstruction`。要让完成回调和 `AsTask()` 取得请求本身，**实际请求实例必须能赋给 `T`**。通常直接写成下面的 `NumberRequest : CustomAsyncOperation<NumberRequest>`。

例如，`OtherRequest : CustomAsyncOperation<NumberRequest>` 可以通过编译，但 `OtherRequest` 实例无法转换为 `NumberRequest`。此时 `this as T` 得到 null，回调参数和 Task 结果也都会是 null。

**完整示例** 将 `NumberRequest` 保存为普通 C# 类。生产者应在工作结束时调用 `Succeed` 或 `Fail`。本例用非空的 `Error` 表示失败，`Fail` 在未提供消息时也会填入默认错误。

```csharp
using YLFramework.Async;

public sealed class NumberRequest : CustomAsyncOperation<NumberRequest>
{
    public int Value { get; private set; }

    public void Succeed(int value)
    {
        if (IsDone)
        {
            return;
        }
        Value = value;
        Complete();
    }

    public void Fail(string error)
    {
        if (IsDone)
        {
            return;
        }
        Complete(string.IsNullOrEmpty(error) ? "请求失败" : error);
    }
}
```

**方法片段** 在协程中使用上面的 `NumberRequest`。这里同步完成请求，实际异步工作由生产者决定何时结束。

```csharp
var request = new NumberRequest();
request.AddCompleteEvent(result => UnityEngine.Debug.Log(result.Value));
request.Succeed(42); // 本次调用中同步输出 42。
yield return request; // 已结束，不再等待；不会自动抛出 Error。
```

## 完成、订阅与取消

- `IsDone` 只表示等待结束，`keepWaiting` 为其反值。等待中的 `Progress` 由派生类写入，基类不限制 0..1；结束后固定为 1，迟到写入不再改变它。成功判定以具体请求合同为准。
- 未结束时 `Error` 固定为“正在检测中...”；结束后保留完成入口传入的值，包括 null 与空字符串。
- `Complete(error)` 仅首次提交 Error、结束状态与进度，再同步通知，最后调用 `OnCompleted()`。后续完成或取消均不改写首次结果；派生类仍应先检查终态，再写自己的领域结果字段。
- `CompleteWithoutNotify(error)` 使用同一完成内核，跳过当时的普通订阅，但仍调用 `OnCompleted()` 并结束 Task。两种完成都会断开保存的订阅引用。
- 派生类通过只读的 `IsCompleted` 检查终态，通过 `Complete(error)` 或 `CompleteWithoutNotify(error)` 结束请求。已结束的请求不能重新打开。
- `AddCompleteEvent` 重复注册会分别通知；请求已结束时只立即同步调用本次委托，不再保存它，异常直接传给注册者。
- 保存同一委托并配对调用 `RemoveCompleteEvent`；一次只移除一个匹配。`RemoveAllCompleteEvent` 清全部完成订阅，不能用来清理其他 owner 的请求。
- 常规通知按委托顺序 fail-fast，回调中的增删不撤回原通知快照；重入完成不会重发或改写结果。前序通知抛错仍会执行一次 `OnCompleted()`；首次以 `CompleteAborted` 提交的请求还会执行一次 `OnAbort()`。单个异常原样传播，多处异常按发生顺序保存在 `AggregateException` 中。
- 基类仅向调用方提供等待和完成通知。支持取消的派生请求可以公开 `Abort()`，负责停止实际工作、释放持有的资源，再以受保护的 `CompleteAborted(error)` 提交终态。重复提交无副作用。[HTTP](Http.md)、[Resource](Resource.md) 和 [Audio](Audio.md) 各自拥有不同的结果与取消责任。
- 创建、完成、订阅和取得 Task 由请求 owner 串行使用；基类不保证并发线程安全，通知仍在调用线程同步执行，不自动切回 Unity 主线程。

## 使用 async / await

**方法片段** 在 `async Task` 方法中等待生产者传入的 `NumberRequest request`。读取结果前先检查错误。

```csharp
var result = await request.AsTask(); // result 与 request 是同一对象。
if (string.IsNullOrEmpty(result.Error))
{
    UnityEngine.Debug.Log(result.Value);
}
else
{
    UnityEngine.Debug.LogWarning(result.Error);
}
```

- 第一次 `AsTask()` 才创建桥，多次调用返回同一 Task，可供多个消费者反复 await；不使用它的请求不分配 Task 桥，不启动后台任务、协程或轮询。
- 普通通知、`OnCompleted` 和取消终态的 `OnAbort` 结束后，Task 交付与完成回调相同的 `T` 类型结果。重入调用 `AsTask()`、回调抛错、静默完成或 `RemoveAllCompleteEvent` 都不会丢失完成信号。
- 业务失败、取消或失效不会自动使 Task 进入 Faulted 或 Canceled 状态。检查派生请求的 `Status`、`Exception`、`Error` 等结果。取消由请求拥有者通过 `Abort()` 等入口发起。
- 桥使用 `RunContinuationsAsynchronously`，但已完成 Task 的 await 仍可能同步继续。未完成等待遵守正常 Task/UnitySynchronizationContext 调度，不承诺每次延后一帧；不得用 `.Wait()` 或 `.Result` 阻塞 Unity 主线程。
- 等待不取得或释放业务资源，通用基类也不保证任意生产者停止后一定提交终态。自定义请求若只停协程而不交付结果，Task 仍可能一直 Pending。
- Core 的 `StartUpModuleRequest` 绑定接受时的 manager 与执行会话；退出、会话重置、实际宿主 GameObject 失活/销毁时，会内部失败收束、回滚模块并归还本次资源请求消费者，之后结束协程/Task 等待。正在执行的业务回调会先返回，再进行回滚。详见 [Module 与 MVC](UI.md#module-与-mvc)。启动请求只供观察，不提供取消入口。
- 仅将宿主组件的 `enabled` 设为 false 不停止协程；GameObject 失活不会自动恢复旧工作，显式重新激活后需重新发起启动。绕过请求 owner 任意调用原生 StopCoroutine/StopAllCoroutines 仍不等于受支持的请求取消，不能依赖其执行 finally。HTTP 使用独立的原生完成与会话收束，不依赖此宿主。

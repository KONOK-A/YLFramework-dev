# 日志会话（Logging）

> [文档首页](../README.md) · [安装](../Installation.md) · [架构总览](../Architecture.md)

日志会话为 Unity 日志提供同步过滤、转发、订阅和可选文件输出。默认不安装处理器或创建日志文件。

需要在游戏内回看日志时，可再启用[运行时调试器](Debugger.md#第一次运行)。它通过当前会话的 `OnLogEvent` 收集有限历史，不改变 Console 或文件过滤规则。隐藏窗口继续收集，关闭调试器只撤销观察。调试器手动导出的报告与本模块的日志文件分开存放。

源码见 [Systems/Logging](../../Runtime/Systems/Logging/)。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` |
| 程序集 | `YLFramework.Runtime` |
| 命名空间 | `YLFramework.Logging` |
| 初始化 | 在有效 Play 会话的 Unity 主线程调用一次 `LoggerManager.TryEnable(out session)`。 |
| 生命周期与释放 | 应用负责 `LoggerManager.Disable(session)`，其他使用者只退订自己的处理器。 |

## 最小接入

**完整示例** 保存为 `LoggingExample.cs`，在 Play 会话中只挂载一次。已有日志会话时跳过启用，组件销毁时只关闭自己创建且仍在使用的会话。

```csharp
using UnityEngine;
using YLFramework.Logging;

public sealed class LoggingExample : MonoBehaviour
{
    private LoggerSession _session;
    private int _received;

    public int ReceivedCount => System.Threading.Volatile.Read(ref _received);

    private void Start()
    {
        if (!LoggerManager.TryEnable(out _session))
        {
            return;
        }

        _session.OnLogEvent += OnLog;
        Debug.Log("日志会话已启用");
    }

    private void OnLog(LogType type, string message)
    {
        // 回调可能来自工作线程。只计数，避免在这里再次写日志。
        System.Threading.Interlocked.Increment(ref _received);
    }

    private void OnDestroy()
    {
        if (_session == null)
        {
            return;
        }
        _session.OnLogEvent -= OnLog;
        LoggerManager.Disable(_session);
        _session = null;
    }
}
```

`ReceivedCount` 记录本组件收到的日志条数。只有成功启用者持有关闭责任。已有会话时 `TryEnable` 返回 `false`，输出为 `null`。其他消费者通过 `LoggerManager.Current` 借用会话，订阅后应自行退订。

## 文件与过滤配置

**方法片段** 在上例文件顶部添加 `using System.Collections.Generic;`。用下段替换 `Start()` 的方法体，保留原有销毁清理。

```csharp
var options = new LoggerOptions
{
    WriteToFile = true,
    FileFilter = new Dictionary<LogType, bool>
    {
        [LogType.Warning] = true,
        [LogType.Error] = true,
        [LogType.Exception] = true
    }
};
if (!LoggerManager.TryEnable(out _session, options))
{
    return;
}
_session.OnLogEvent += OnLog;
Debug.LogWarning("测试文件日志");
if (_session.LastError != null)
{
    // 在这里处理写入错误，避免向同一个文件重复报告。
    UnityEngine.Debug.LogWarning("日志文件不可用，请检查输出目录和写入权限。");
}
else if (_session.LogFilePath != null)
{
    Debug.Log("日志文件已创建");
}
```

- `WriteToFile` 默认 false。Manager 未收到 Directory 时使用 `Application.persistentDataPath/YLFramework/Logs`；可传应用明确拥有且可写的目录。
- `ConsoleFilter` 与 `FileFilter` 独立：null 表示所有已知 LogType 开启，空字典表示全关，非空字典只放行明确为 true 的类型。过滤不影响 `OnLogEvent`。
- 创建会话时复制过滤配置；之后修改原 options 或字典不改变当前会话。已有会话时，`TryEnable` 返回 `false`，输出为 `null`，原配置继续生效。要更换配置，由启用者先调用 `LoggerManager.Disable(session)`，再用新配置启用。
- 只有首条通过文件过滤的日志才创建目录和文件，此前 `LogFilePath` 为 null。文件采用独占新建的唯一名称、UTF-8 无 BOM，按 UTC 时间、LogType、正文写入并逐条 Flush。
- 没有自动轮转、大小配额、压缩、上传或旧日志清理。文件输出是同步 IO，不是后台写入队列；路径权限、容量和保留策略由应用管理。
- 日志可能包含账号、令牌或个人信息，写盘和上传前由应用筛选或脱敏。关闭会话不删除已写文件。

## 订阅、线程与异常

- `OnLogEvent` 通过 `+=` / `-=` 配对管理，参数为 `LogType` 与格式化文本，不包含 Unity context。关闭时清空订阅，关闭后新增订阅抛 `ObjectDisposedException`。
- 通知同步运行在产生日志的原线程，并持有会话锁；不保证 Unity 主线程，回调中不能直接操作场景对象，也不能等待另一条会记录日志的线程，以免死锁。
- 同线程重入同一会话的日志被丢弃并累加 `SuppressedRecursiveCount`，包括格式化 `ToString()` 或订阅中再次产生日志的情况。
- 处理顺序为格式化、尝试目标转发、尝试文件输出、按订阅顺序通知。事件使用委托快照，回调中新订阅不进入本轮；普通退订不撤回本轮快照，回调中 Dispose 会停止后续订阅。
- 目标处理器或单个订阅抛异常时记录到 `LastError`，仍继续后续处理。捕获到的格式错误使用标记文本；用户参数 `ToString()` 抛出的非格式异常不保证被隔离。
- 可捕获的文件 IO、权限或路径错误保存到 `LastError`，关闭写入器并停止本会话后续写盘，不自动重试；控制台和事件仍继续。`LastError` 保留最近一次捕获的错误，成功输出不会清空它。
- 普通日志按当前 Culture 格式化，不额外补采调用栈；异常文本使用 `Exception.ToString()`，原异常与 Unity context 继续传给目标处理器。
- 不修改 Unity 日志开关、调用栈设置，也不按编译符号裁剪输出。Unity 没有投递到此 handler 的日志不会被补录。

## 会话与处理器所有权

- 在有效 Play 会话主线程调用 `LoggerManager.TryEnable(out session, options)`。成功时创建 DDOL 宿主并安装 handler，借用原处理器作为转发目标。运行会话不可用时返回 `false`，配置错误仍会抛出。
- `IsEnabled` / `Current` 只查询，不创建宿主。`IsEnabled` 表示仍登记会话，不保证外部代码没有替换 Unity 当前 handler；再次调用 TryEnable 不会夺回处理器位置。
- `LoggerManager.Disable(session)` 只关闭匹配的当前会话，传入 null、旧会话或独立会话返回 `false`。宿主 OnDisable/OnDestroy/OnApplicationQuit 和 Play 会话重置均释放本方会话。仅当 Unity 当前仍使用本方 handler 时恢复前一个 handler，不覆盖后来由其他代码安装的处理器。
- 对正在由 LoggerManager 管理的会话直接调用 `Dispose()` 会抛出 `InvalidOperationException`。由应用启用者使用 `LoggerManager.Disable(session)` 关闭，或让日志宿主随 Play 退出自行释放。
- 也可直接 `new LoggerSession(destination, options)` 创建独立会话：不会自动安装到 Unity，destination 由外部 owner 保活且不会被会话 Dispose。开启文件输出时必须显式提供非空白目录。
- 独立会话的 `Dispose()` 幂等，只关闭文件和事件，不修改 Unity 当前 handler。已关闭会话若仍被其他处理器串联，会透明转发调用，不重新开启文件或事件。

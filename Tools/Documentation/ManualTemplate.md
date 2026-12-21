# 用 EventBus 订阅分数变化

<!-- 复制本文件到所属包的 Documentation~/，用实际任务替换示范内容及链接，删除写作提示。 -->
<!-- 开头用一两句话帮助读者选择入口，再加同包手册首页链接。 -->

一局游戏中的多个对象需要接收分数变化时，可以给它们传入同一个 `EventBus`。每局创建独立实例，各局互不影响。只在单个对象上暴露通知时，也可以直接使用 `EventChannel<int>`。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework`，本例无需选装包。 |
| 程序集 | 业务 asmdef 直接引用 `YLFramework.Runtime`。 |
| 命名空间 | `YLFramework.Events`，示例组件另用 `UnityEngine`。 |
| 初始化 | 在组件的 `Start` 中创建独立实例，无需启动 Module。 |
| 生命周期与释放 | 订阅者调用 `Unregister()`。本例由创建者在 `Start` 结束时释放总线。 |

## 第一次运行

<!-- 写明前置配置、文件名、入口与可观察结果。纯操作工具改为实际菜单、输入、保存及核对步骤。 -->

安装主包后，新建 `ScoreEventsExample.cs`，把同名组件挂到空场景中一个启用的 GameObject 上。无需设置 Inspector 字段。

**完整示例** 进入 Play 后查看 Console。第一次发送会打印 `Score = 10`。注销后再次发送，控制台不会出现 `Score = 20`。

```csharp
using UnityEngine;
using YLFramework.Events;

public sealed class ScoreEventsExample : MonoBehaviour
{
    private void Start()
    {
        using var bus = new EventBus();
        var subscription = bus.Register<int>("score", value => Debug.Log($"Score = {value}"));
        bus.Send("score", 10);
        subscription.Unregister();
        bus.Send("score", 20);
    }
}
```

## 让多个窗口接收分数

<!-- 选择最常见的下一步。涉及资源、异步或回调时，说明谁创建、谁清理、何时失效。 -->

把总线的创建移到对局开始时，保存到对局对象上。每个窗口打开时使用同一个实例注册，保存各自的订阅句柄。窗口关闭时只注销自己的订阅。对局结束后，创建者调用 `Dispose()` 释放总线。不要把示例中方法内的 `using var` 原样用在需要跨帧存活的总线上。

## 排查收不到消息

<!-- 从现象出发，给出区分原因的检查和处理动作。 -->

- 没有日志时，先确认注册与发送使用同一实例、同一大小写的键，且发送发生在注销之前。
- 遇到 `InvalidOperationException` 时，检查 `"score"` 是否已经绑定其他参数签名。注册使用 `int`，发送也要使用 `int`。注销最后一个监听仍会保留签名。

## API 入口

<!-- 已有 API 参考页时直达相应成员。此处示范源码入口，复制后按目标手册目录重算同包相对路径。 -->

| 任务 | 入口 |
| --- | --- |
| 注册和发送 | [EventBus](../../PackageSources/com.kano.ylframework/Runtime/Foundation/Events/Subscriptions/EventBus.cs) 的 `Register<T1>` 与 `Send<T1>` |
| 注销本次订阅 | [IUnregister.Unregister](../../PackageSources/com.kano.ylframework/Runtime/Foundation/Events/Subscriptions/IUnregister.cs) |

其他场景见[事件系统手册](../../PackageSources/com.kano.ylframework/Documentation~/Modules/Events.md#实例通道与总线)。

# API 文档模板

[编写规范](README.md#api-文档) · [手册示范](ManualTemplate.md)

选择与声明相符的片段，复制 `///` 注释到源码声明上方，替换标识符并核对实际行为。前四节用真实 API 展示建议写法。正式说明只在声明或生成源维护。

## 类型和属性

[ResourceScope](../../PackageSources/com.kano.ylframework/Runtime/Systems/Resource/Lifetime/ResourceScope.cs) 的类型说明交代使用边界。属性 `IsDisposed` 则回答调用方能否继续加载。

```text
/// <summary>在同一业务生命周期内共享已加载的资产，供调用方借用。</summary>
/// <remarks>
/// 在 Unity 主线程通过 ResourceSystem 创建。由创建者在业务退出时关闭。
/// 调用 <see cref="Dispose"/> 会发起关闭，需要等待清理结果时使用 <see cref="CloseAsync"/>。
/// </remarks>
```

```text
/// <summary>是否已开始关闭。为 true 时拒绝新请求，异步清理可能仍在进行。</summary>
```

## 泛型方法和注销责任

[EventBus.Register&lt;T1&gt;(EventKey key, Action&lt;T1&gt; callback)](../../PackageSources/com.kano.ylframework/Runtime/Foundation/Events/Subscriptions/EventBus.cs) 的单参数重载配合[分数订阅示例](ManualTemplate.md#第一次运行)阅读。

```text
/// <summary>向指定键追加一个同步监听，返回仅用于本次注册的注销句柄。</summary>
/// <typeparam name="T1">消息参数的声明类型。发送时必须使用相同类型。</typeparam>
/// <param name="key">当前总线内的事件键。首次非空注册绑定参数签名。</param>
/// <param name="callback">收到消息时执行的回调。传入 null 仍校验键和已绑定的签名。</param>
/// <returns>本次订阅的句柄。订阅者退出时调用 <see cref="IUnregister.Unregister"/>。空回调返回可安全注销的空句柄。</returns>
/// <exception cref="ArgumentException">传入未初始化的事件键。</exception>
/// <exception cref="InvalidOperationException">该键已绑定其他参数签名。</exception>
/// <exception cref="ObjectDisposedException">总线已关闭。</exception>
```

## 查询和失败值

对 `EventBus.TryGetDefault(out EventBus bus)`，说明失败时的输出和查询本身的副作用。

```text
/// <summary>查询现有的全局总线，不会创建实例。</summary>
/// <param name="bus">成功时为当前全局总线，失败时为 null。</param>
/// <returns>存在可用的全局总线时返回 true，否则返回 false。</returns>
```

## 异步方法和借用期限

`ResourceScope.LoadAssetAsync<T>(string key, CancellationToken cancellation = default)` 的两个参数与其他重载分开说明。用法见[按 Scope 借读](../../PackageSources/com.kano.ylframework/Documentation~/Modules/Resource.md#默认用-scope-借读)。

```text
/// <summary>在 Unity 主线程按精确键加载资产，同一 Scope 内相同键与类型的请求共享资产。</summary>
/// <typeparam name="T">要借用的 Unity 资产类型。</typeparam>
/// <param name="key">已发布的精确地址。空值或纯空白会返回失败的请求。</param>
/// <param name="cancellation">默认不主动取消。取消只结束本次等待，不取消其他等待者。</param>
/// <returns>可等待一次的请求。成功时取得借用的资产，调用方在 Scope 关闭前停止使用它。</returns>
/// <remarks>
/// 在主线程等待结果。加载失败时 await 抛出 <see cref="ResourceException"/>，
/// 请求被取消时抛出 <see cref="OperationCanceledException"/>。资产由 Scope 统一释放。
/// </remarks>
/// <exception cref="InvalidOperationException">调用时不在 Unity 主线程。</exception>
/// <exception cref="ObjectDisposedException">调用时 Scope 已开始关闭。</exception>
/// <exception cref="ResourceException">调用时资源会话不接受新请求。</exception>
```

## 其他声明

| 要写的声明 | 可复制的起句，按实际契约改写 |
| --- | --- |
| 枚举值 | `/// <summary>缓冲区可能已满，不能据此断定没有更多命中。</summary>` |
| 配置字段 | `/// <summary>两次采样之间的秒数。为零时每帧采样。</summary>` |
| 事件 | `/// <summary>在分数提交后同步通知订阅者，参数为新总分。窗口关闭时须解除订阅。</summary>` |
| 可重写方法 | `/// <summary>每次展示前刷新标题。重写时先调用基类实现，再读取本次参数。</summary>` |
| 与基类或接口契约完全相同的实现 | `/// <inheritdoc/>`，存在多个候选时用 `cref` 指定实际目标。 |

表中句式仅示范应包含的信息。核对实现、调用点和测试后再确定单位、默认行为、时序和基类调用要求。

## 类型参考页的阅读顺序

后续生成的类型页按“类型与用途 → 所属包、程序集、命名空间及使用条件 → 关联手册与示例 → 成员分组 → 成员详情”排列。详情展示真实签名和对应的 XML 说明。同名重载集中展示，每个重载有独立定位。继承成员指向原始声明。当前只维护源码 XML 和手册中的入口，无需另建类型页。

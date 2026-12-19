# HTTP 请求

> [文档首页](../README.md) · [架构](../Architecture.md) · [资源](Resource.md)

轻量 HTTP 请求使用 UnityWebRequest 的原生完成通知，无需协程宿主。认证、重试与缓存策略由应用负责。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework`。使用主包声明的 UnityWebRequest 和 Json.NET。 |
| 程序集 | `YLFramework.Runtime` |
| 命名空间 | `YLFramework.Http` |
| 初始化 | 在有效 Play 会话的 Unity 主线程调用 `HttpManager`，请求立即尝试启动。 |
| 生命周期与释放 | 请求自动释放原生传输。提前退出时由发起方在原线程 `Abort()`，静态事件须配对退订。 |

## 入口与用法

源码见 [HttpManager](../../Runtime/Systems/Http/HttpManager.cs) 和 [SendWebRequest](../../Runtime/Systems/Http/SendWebRequest.cs)。

| 入口 | 请求内容 |
| --- | --- |
| `Get(url, param = null, headers = null, timeoutSeconds = 5)` | 追加 query，保留原 query / fragment；键值分别编码，数值使用 InvariantCulture |
| `PostForm(url, param, headers = null, timeoutSeconds = 5)` | UTF-8 URL 编码表单，null 字段值为空字符串 |
| `PostJson(url, param, headers = null, timeoutSeconds = 5)` | Json.NET 序列化字典；null 字典为 JSON null |
| `PostBody(url, jsonParam, headers = null, timeoutSeconds = 5)` | 原样提交 JSON 字符串，不验证 JSON 内容。传入 null 时请求因参数错误而失败 |
| `Put(url, param, headers = null, timeoutSeconds = 5)`、`Delete(url, param, headers = null, timeoutSeconds = 5)` | UTF-8 JSON 字典请求体 |

地址必须是绝对 HTTP / HTTPS URI。GET 可仅传地址。其他入口需显式传入请求体参数，字典可传 null。`headers` 可覆盖初始 Content-Type。入口立即尝试启动，构造、参数或配置失败通过返回请求表达。

用 `HttpManager.Get(url, timeoutSeconds: 1)` 为这一笔请求指定 1 秒超时，其他请求仍默认 5 秒。传 0 关闭原生超时，负值或超过 2,147,483 秒的值无法表示为非负 Int32 毫秒数，返回 `Failed`。单次配置先于全局 `PreWebRequest` 生效，钩子仍可覆盖它。

**完整示例** 将 `HttpGetExample.cs` 挂到场景对象上，把 `url` 设置为允许访问的测试地址。进入 Play 时发送一次 GET，停用时取消本组件未完成的请求。

```csharp
using System.Collections;
using UnityEngine;
using YLFramework.Http;

public sealed class HttpGetExample : MonoBehaviour
{
    [SerializeField] private string url;
    private SendWebRequest _pending;

    private IEnumerator Start()
    {
        var request = HttpManager.Get(url);
        if (!this || !isActiveAndEnabled)
        {
            request.Abort();
            yield break;
        }

        _pending = request;
        yield return request;
        if (!ReferenceEquals(_pending, request))
        {
            yield break;
        }

        _pending = null;
        if (request.Status == HttpRequestStatus.Succeeded)
        {
            Debug.Log($"请求成功，HTTP 状态码 {request.ResponseCode}");
        }
        else
        {
            Debug.LogWarning($"请求结束，状态为 {request.Status}");
        }
    }

    private void OnDisable()
    {
        var request = _pending;
        _pending = null;
        request?.Abort();
    }
}
```

**方法片段** 文件顶部引入 `System.Threading.Tasks` 和 `YLFramework.Http`。在 `async Task` 方法中接收发起方传入的 `SendWebRequest pending`。下例只等待已有请求，提前取消仍由发起方负责。

```csharp
var request = await pending.AsTask();
if (request.Status == HttpRequestStatus.Succeeded)
{
    UnityEngine.Debug.Log($"请求成功，HTTP 状态码 {request.ResponseCode}");
}
else
{
    UnityEngine.Debug.LogWarning($"请求结束，状态为 {request.Status}");
}
```

await 不会把发送移到后台，也不表示业务成功或自动取消；多个消费者可以等待同一个请求。不要以 `.Wait()` / `.Result` 阻塞主线程，生命周期取消仍由请求 owner 显式 Abort。

## 结果与取消

- `IsDone` 只表示等待结束。`Status` 区分 Pending、Succeeded、Failed、Canceled、Invalidated，终态不再改写。
- 完成后读取 `ResponseCode`、`ResponseHeaders`、`Text`、`Data`、`NativeResult` 和 `Error`；这些是脱离原生传输的快照，协议失败也保留可读取的响应正文。`Exception` 保存构造、配置、发送或快照处理的异常。
- `ResponseHeaders` 为独立、只读且按 OrdinalIgnoreCase 查询的快照；`Data` 已脱离 Handler，但返回数组本身允许调用者修改。轻量请求同时物化 Text/Data，不用于有界内存的大文件或资源续传。
- `NativeResult` 在尚未取得原生快照时保持默认值，不能代替 Status；`ElapsedSeconds` 为创建到提交终态的未缩放耗时，进行中不实时更新。
- `Progress` 等待中为 0，结束后为 1，不表示实时上传或下载进度。
- `Abort()` 必须在创建请求的接受线程调用，跨线程调用会抛异常；它幂等，只停止本请求拥有的传输，不撤销服务器已执行的副作用。终态后在接受线程调用不改变结果。
- 执行会话退出或启动门禁关闭时，未完成请求进入 Invalidated 并释放自有传输和 Handler；构造、配置或发送异常进入 Failed。协程宿主失活/销毁不影响 HTTP，`Module.Close` 也不等于关闭全局 HTTP。
- 普通完成通知和 Task 完成前先释放原生资源；观察或通知异常不反写 HTTP 终态，也不阻止资源收尾。Task 返回已结束请求，失败、取消或失效仍须检查 Status。

## 发送前与完成观察

`HttpManager.PreWebRequest` 和 `PostWebRequest` 是静态事件。使用 `+=` 和 `-=` 配对订阅，HTTP 会话重置后需重新注册。回调会收到不同请求，并发时请先确认目标请求再修改配置。

| 事件 | 可做的事与所有权 |
| --- | --- |
| `PreWebRequest` | 同步配置原生请求，如 timeout 或 Handler；异常使本请求失败。初始 Handler 和回调返回时附着的 Handler 由 HTTP 释放；同一回调内创建后又自行替换掉的中间 Handler 由配置者释放 |
| `PostWebRequest` | 观察原生完成，包括协议或网络错误；第二参数为未缩放耗时秒数。取消、构造/配置失败和 Invalidated 不触发；原生对象仅在回调内借读，不得持有、重发或 Dispose |

完成观察时响应快照和 `Status` 已提交，但基类 `IsDone` 与完成通知要等释放后才更新。应用完成逻辑应通过请求的完成订阅、协程或 AsTask 等待读取快照。默认 5 秒是原生 timeout，并不是应用自建的总请求预算。

## 完成订阅

请求继承 [`CustomAsyncOperation<T>`](Async.md#自定义可等待请求)，可用协程、AsTask 等待，也可用同步完成订阅。

- `AddCompleteEvent` 在请求已结束时立即同步调用新增订阅；异常会传给注册者。常规通知按注册顺序执行，不逐个隔离回调异常。需要解绑时保存同一委托并配对调用 `RemoveCompleteEvent`。
- 完成时自动断开保存的订阅，迟到订阅仅即时执行而不再保存；尚未完成时局部 owner 退出只清自己的委托，不调用 `RemoveAllCompleteEvent` 清其他消费者。移除普通订阅不会移除 Task 等待。
- HTTP 的 `Abort()` 只取消本请求拥有的传输。View、Panel、Audio 和 Resource 按各自的取消与资源归还规则处理。

HTTP 不接管文件日志；应用需要时显式启用 [Logging](Logging.md)。

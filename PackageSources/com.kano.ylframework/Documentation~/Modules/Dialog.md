# 消息框与确认框（Dialog）

> [文档首页](../README.md) · [窗口与视图](UI.md) · [随包样例](../../Samples~/Dialog/README.md)

需要玩家读完一段文字时，调用 `DialogPanel.Message`。需要玩家明确决定是否继续时，调用 `DialogPanel.Confirm`，收到 `Confirmed` 后再检查业务上下文并执行操作。只想短暂显示一条提示时，可用 [Tips](UI.md#资源tips-与控件)。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework`，使用 uGUI（`com.unity.ugui`）。直接引用模板无需资源服务或本地化包。 |
| 程序集 | 业务 asmdef 引用 `YLFramework.Runtime`，直接操作 uGUI 控件时另引 `UnityEngine.UI`。 |
| 命名空间 | 对话框使用 `YLFramework.UI`，模块、根与展示句柄使用 `YLFramework.Core`。 |
| 初始化 | 在 Unity 主线程准备 [UI 根](UI.md#根与资产)并启动业务模块。将根赋给模块的 `PanelRoot`、通过 `root` 参数指定，或沿用宿主默认根。 |
| 生命周期与释放 | 模块管理对话框。业务持有模板与图标直至展示结束，退出时由模块所有者关闭模块。外部延迟关闭只用本次 `PanelHandle`。 |

## 第一次运行

1. 从 Package Manager 的 **YLFramework → Samples** 导入 **Dialog**，打开 `Dialog.unity` 并进入 Play。场景内的 [DialogDemo](../../Samples~/Dialog/Runtime/DialogDemo.cs) 已经引用 UI 根与对话框模板。
2. 点击 **Confirm**，选择 **Stay** 应看到 `Canceled`，再打开并选择 **Depart** 应看到 `Confirmed`。点击 **Sequence**，只有确认后才会出现下一条消息。
3. 点击 **Timeout** 打开定时关闭的消息框，不按按钮。三秒后窗口关闭，结果为 `Dismissed`。再次打开并提前确认，旧计时器不会关闭后来打开的窗口。

接入自己的窗口时，在 Inspector 给 `DialogPanel` 类型的字段拖入 `Packages/com.kano.ylframework/Prefabs/Dialog.prefab`。通过所属模块打开即可。两个入口都同步展示，返回的请求用于等待玩家作答。

**方法片段**　放入业务 Panel 的异步按钮处理方法。引入 `YLFramework.UI`、`YLFramework.Core` 和 `UnityEngine`。字段 `dialogPrefab` 已引用模板，`Module` 为当前 Panel 的所属模块，`CaptureHandle()` 标识发起提问的那次展示。确认后仅在原展示仍有效时打印日志。

```csharp
var display = CaptureHandle();
var request = DialogPanel.Confirm(Module, dialogPrefab, "Leave camp?", "Spend one ration?",
    confirmText: "Depart", cancelText: "Stay");
await request.AsTask();
if (request.Result == DialogResult.Failed)
{
    Debug.LogException(request.Exception);
    return;
}
if (request.Result == DialogResult.Confirmed && display.IsValid)
{
    Debug.Log("Departure confirmed.");
}
```

同一次展示也可能切换业务数据。[背包样例](../../Samples~/UIList/Runtime/BackpackPanel.cs) 在提问前还保存原集合引用和物品 ID。确认后先检查展示句柄和集合身份，再按 ID 从原集合删除。这样重排不会改变目标，换角色后也不会误删同 ID 的物品。

## 选择等待方式

- 在 Unity 协程中使用 `yield return request;`，恢复后检查 `request.Result`。
- 异步代码可重复等待 `request.AsTask()`。任务返回同一请求，失败和取消也通过结果报告。
- 回调代码使用 `request.AddCompleteEvent(done => Debug.Log(done.Result))`。每次登记异步通知一次，迟到登记也适用。回调异常记入 Unity 日志。需要继续开窗时，先检查原模块、根和业务数据。

每次调用创建独立请求，实例模式固定为 `Multiple`。同一帧打开两个确认框时，上层接管同根输入，下层继续等待。相同模块、实际根、同一来源的活动会话或在途请求仍遵守 [Single 与 Multiple 冲突规则](UI.md#实例与请求)。需要顺序展示时，等待前一项结束后再由业务决定是否打开下一项。

## 判断结果与处理错误

| 结果 | 发生条件与处理 |
| --- | --- |
| `Pending` | 正在打开、等待作答或执行主动关闭。隐藏、暂时停用根或被覆盖时仍保持等待。 |
| `Confirmed` | 确认按钮或对应的导航提交成功关闭了本次展示。 |
| `Canceled` | 玩家在确认框选择取消，或确认框收到导航取消并成功关闭。 |
| `Dismissed` | 消息框收到导航取消，或展示后未经作答就结束。外部关闭、根或 Canvas 损坏只表现为普通移除时也归此类。 |
| `Invalidated` | 开窗请求报告失效，或移除时明确观察到模块正在退出。前者可从 `Exception` 读取开窗原因，后者的清理错误由退出调用方处理。 |
| `OpenCanceled` | 异步打开在提交前被取消，`Exception` 保留开窗取消原因。 |
| `Failed` | 异步打开失败或对话框主动关闭时抛错。检查 `Exception`，不要继续执行确认操作。 |

直引同步打开失败或异步入口拒绝受理时，异常直接抛给调用方。先核对模块状态、根、模板与字段，再检查模块规则。初始化回滚不会报告玩家取消或未作答。如果实例已经提交，按名打开却在交付前释放来源租约失败，Dialog 会尝试关闭该次展示。请求保留原始异常，撤销时的清理错误附在原异常上。

按路径加载时，先装配 [Core 资源服务](UI.md#资源tips-与控件)，使用 `MessageAsync` 或 `ConfirmAsync`。调用 `request.Abort()` 只尝试取消提交前的等待。展示成功后，外部逻辑使用 `request.Handle.TryClose()`，例如定时关闭。窗口已换代时旧句柄无法关闭它。外部发起关闭或模块退出后，即使资源归还或全局移除通知抛错，仍由发起方处理，等待者不会再得到第二个结果。

## 替换外观与焦点

通过 **Assets → Create → YLFramework → UI 布局 → 对话框…** 保存项目副本，替换业务字段中的模板引用。直接修改副本中的背景、字体、布局和按钮文案。显示中文时选用覆盖相应字符的字体。

- 将 `titleText`、`messageText` 分别绑定到标题和正文，两个节点都要放在取消按钮的子树之外。可选的 `icon` 使用独立子节点的 Image。未传图标时隐藏该节点。
- 将 `confirmButton`、`cancelButton` 分别绑定到两个 Button。`confirmText`、`cancelText` 使用各自按钮下的 Text。调用时省略或传空白的按钮文案沿用模板文字。保留交互与导航，检查按钮到对话框根之间的 CanvasGroup，避免父组禁用交互。确认后要继续开窗时，优先使用请求完成通知或等待结果，避免在按钮上额外配置关闭监听。消息框和确认框复用组件时，导航取消只处理原来那次展示。若按钮上的额外处理器能在松开、提交或点击派发期间先于确认监听重开窗口，关闭时会放弃该实例的缓存，避免旧输入确认下一次请求。
- 保持 `settings.modal` 启用。使用组件菜单应用显示预设也会保留对话框的模态要求。导航默认焦点由层级中第一个可用按钮决定。内置确认框优先选择取消，消息框隐藏取消按钮。退出后由 Core 恢复仍可用的原焦点，其他根的有效选择不受影响。详见[模态与焦点](UI.md#模态与焦点)。
- `settings.coversRoot` 用于声明完整覆盖，可以让同根下层窗口停绘。普通半透明对话框保持关闭。

## API 入口

| 任务 | 入口 |
| --- | --- |
| 直引或按路径打开 | [DialogPanel](../../Runtime/Utilities/UI/Dialog/DialogPanel.cs) 的 `Message`、`Confirm`、`MessageAsync` 和 `ConfirmAsync` |
| 观察结果、登记回调或取消开窗 | [DialogRequest 与 DialogResult](../../Runtime/Utilities/UI/Dialog/DialogRequest.cs) |
| 延迟关闭本次展示 | [PanelHandle.TryClose](../../Runtime/Core/UI/Windows/PanelHandle.cs) |

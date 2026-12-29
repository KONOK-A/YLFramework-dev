# Dialog

在 Unity Package Manager 中选择 **YLFramework → Samples → Dialog → Import**。打开导入目录中的 `Dialog.unity`，进入 Play。场景直接引用主包的 `Prefabs/Dialog.prefab` 和样例自己的 `SignalDialog.prefab`，无需启动资源服务或导入其他样例。

## 发送一条消息

点击 **Message**，选择 **Got it**，右侧 **LAST REPLY** 显示 `Confirmed`。再次打开消息框，在按钮有焦点时按导航取消键（通常是 Esc），结果为 `Dismissed`。

| 操作 | 预期结果 |
| --- | --- |
| **Confirm** | 确认框默认焦点在 **Stay**。选择 **Stay** 或按导航取消键得到 `Canceled`，选择 **Depart** 得到 `Confirmed`。 |
| **Sequence** | 选择 **Depart** 后再出现一条消息，选择 **Stay** 时流程结束。 |
| **Timeout** | 不作答，约 3 秒后由场景关闭本次展示，结果为 `Dismissed`。也可以先答复，再开其他窗口，旧计时不会关闭新窗口。 |
| **Custom skin** | 同一组确认文案显示为暖色卡片，选择结果与 **Confirm** 一致。 |

## 换外观和文案

在场景的 **Expedition → Dialog Demo** 组件上调整 `Title`、`Message`、`Confirm Label` 和 `Cancel Label`，再次打开确认框查看效果。样例默认使用 Unity 内置字体和英文文案。需要中文时，为项目副本的 Text 指定包含相应字形的字体。

修改导入目录中 `SignalDialog.prefab` 的 **Card**、**Accent**、**Title** 和 **Actions** 下的颜色即可换肤。保留根 `DialogPanel` 的按钮和文字引用、模态设置及可导航的按钮顺序。更换整个外观时，把新 Prefab 的根组件赋给 `Signal Prefab`。

[DialogDemo.cs](Runtime/DialogDemo.cs) 使用 `DialogPanel.Message` 和 `DialogPanel.Confirm` 打开窗口。协程等待每个请求，先检查异常，再处理本次结果。顺序展示由业务决定，超时只调用捕获的 `PanelHandle.TryClose()`。场景销毁时关闭自己的 Module。若直接开窗被同步拒绝，查看 Console 中的错误，并检查根、Prefab 和按钮引用。

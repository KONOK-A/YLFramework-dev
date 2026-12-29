# Panel Transitions

在 Unity Package Manager 中选择 **YLFramework → Samples → Panel Transitions → Import**。打开导入目录中的 `PanelTransitions.unity` 并进入 Play。右侧遗物卡片会淡入、放大并向上滑入，星环开始旋转。只需主包和 uGUI，无需 DOTween、资源服务或其他样例。

## 播放和中断

使用键盘或手柄时，初始焦点为 **Replay**。提交 **Fade out**、**Close now** 或 **End module**，当前按钮失效时焦点回到 **Replay**。退场期间若已选中其他可用按钮，保留该选择。

1. 点击 **Pause time**，再点击 **Replay**。游戏时间倍率为零时，卡片仍正常入场，展示序号递增。
2. 点击 **Fade out**，等约 0.7 秒，窗口关闭。点击 **Replay** 重新打开。
3. 再次点击 **Fade out**，在退场结束前立即点击 **Replay**。新展示从头播放，旧退场不会将它关闭。
4. 点击 **Resume** 恢复暂停前的时间倍率。场景只在主动暂停后负责恢复，其他逻辑已经改成非零倍率时保留该倍率。

## 遮挡和退出

- 点击 **Hide / Show**，状态切换为 **Preview suspended**。再次点击，星环恢复，展示序号不变。
- 点击 **Cover** 打开覆盖整个根的模态窗口。底层星环停止，选择 **Return** 后继续。可在 Hierarchy 展开遗物窗口，观察 `Orbit` 对象的启停。
- 在任意进退场阶段点击 **Close now**，窗口直接关闭。点击 **End module** 立即退出模块并释放样例的暂停。之后 **Replay** 可以再次启动模块。

[TransitionsDemo.cs](Runtime/TransitionsDemo.cs) 在同一个主模块内直接打开两个 Prefab。[RelicPanel.cs](Runtime/RelicPanel.cs) 只改动自己的 `Content` 与 `Orbit`，用未缩放时间驱动 `ActionKit.Lerp`。主动退场只尝试关闭捕获的展示。重开、停用或退出时主动取消并复位，取消不依赖成功回调。`Visible()` 和 `Invisible()` 控制星环，隐藏不结束窗口会话。场景销毁时关闭自己的模块。

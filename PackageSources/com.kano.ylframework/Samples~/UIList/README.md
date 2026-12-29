# UI List

在 Unity Package Manager 中选择 **YLFramework → Samples → UI List → Import**。导入后有两个独立场景。各自单独打开并进入 Play 即可，无需其他样例或资源服务。

## 任务列表

打开 `UIList.unity`。点击任意一行将 **OPEN** 切换为 **DONE**，再次点击可恢复。用 **Last** 跳到末尾，再用 **First** 返回，先前的任务状态应保留。滚轮和拖动也能浏览。

- 在 **Quest Board → Quest Board** 组件中设置 `Quest Count`，默认为 1,000。停止 Play 后，在 **Quest Board / Board / Quest list** 上把 UI List 的 `Mode` 从 `Virtual` 改成 `Normal`，重新进入 Play。两种模式共用数据、`QuestRow.prefab` 和绘制方法。
- 左下显示活跃行数和累计创建数。普通模式为所有任务创建行，虚拟模式只显示视口和缓冲范围内的行。比较时保持任务数和视口不变。尝试一万条任务前请切回 `Virtual`。
- [QuestBoard.cs](Runtime/QuestBoard.cs) 把数组交给 `Refresh`，场景只需要自己的 Canvas 与 EventSystem。每个 [QuestRow](Runtime/QuestRow.cs) 通过 `OnUnbind` 同时撤销任务通知和按钮监听，实际状态保存在任务上。

## 背包中的删除确认

使用键盘或手柄时，初次进入且场景还没有选择对象，焦点会落在 **Reset A**。移动到其他按钮再提交，确认框先选中 **Keep**。关闭确认框时优先回到原来仍可使用的按钮。

打开 `Backpack.unity`，初始显示角色 A 的背包，选中物品 **#1001**。点击格子可切换目标。点击 **Remove** 后选择 **Keep** 保留物品，选择 **Remove** 则删除对应 ID。

以下每次演示前先点 **Reset A**，重新装入角色 A 的 12 件物品。三个演示按钮都会先询问是否删除 A 的 **#1001**，并立即模拟等待期间的变化。确认框仍询问原先的角色和物品。

| 操作 | 确认选择 **Remove** 后 |
| --- | --- |
| **Reopen B** | 原窗口重新展示角色 B。B 仍有 12 件物品，包括 **#1001**。 |
| **Switch pack** | 窗口保留原展示，只换成 B 的集合。B 的 **#1001** 同样保留。 |
| **Move item** | 原集合先把 **#1001** 移到第二格。删除后剩下 11 件，第一格的 **#1002** 仍在。 |

[BackpackDemo.cs](Runtime/BackpackDemo.cs) 用一个 Module 和同一个 UI 根打开背包和主包自带的 Dialog。[BackpackPanel.cs](Runtime/BackpackPanel.cs) 每次换源创建新的 `BindableList<int>` 并通过 `Bind` 监听变化。提问前保存展示句柄、集合引用和 ID。只有取得 `Confirmed`、原展示仍有效且集合相同，才按 ID 在原集合中删除，物品已不存在时不作修改。请求异常记录在 Console。

背包退出时调用 `Clear()` 解除订阅并归还格子，场景销毁时关闭自己的 Module。数据只保存在内存中。

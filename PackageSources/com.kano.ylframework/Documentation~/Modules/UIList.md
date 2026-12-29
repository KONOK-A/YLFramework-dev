# 用 UIList 展示任务和背包

[手册首页](../README.md) · [第一次运行](#第一次运行) · [背包与选择](#绑定背包与选择) · [API 入口](#api-入口)

短列表用默认的 `Normal`，每条数据对应一个实例。长列表可以改成 `Virtual`，只创建视口和缓冲区需要的实例。两种模式使用相同的条目 Prefab、业务数据和绘制方法。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` 和 UGUI，无需选装包。 |
| 程序集 | 业务 asmdef 引用 `YLFramework.Runtime`。使用 Text、Button 等 UGUI 类型时还需 `UnityEngine.UI`。 |
| 命名空间 | `YLFramework.UI`。监听可变集合时另用 `YLFramework.Binding`。 |
| 初始化 | 使用 Canvas 上的列表实例。在主线程调用 `Refresh` 或 `Bind`。独立列表无需 Root、Module 或资源服务。 |
| 生命周期与释放 | 业务持有数据。列表管理条目实例与集合订阅。用 `OnUnbind` 撤销每次绘制取得的资源和监听。退出时调用 `Clear()`。 |

## 第一次运行

1. 新建场景，添加一个 Canvas。在 Project 中找到主包的 [UIList.prefab](../../Prefabs/UIList.prefab)，将它拖到 Canvas 下。模板已经连接 Scroll Rect、Viewport、Content 和带有 Label 的 [UIListItem.prefab](../../Prefabs/UIListItem.prefab)。
2. 创建 `TaskListExample.cs`，将下列代码放入该文件。把脚本挂到场景中的 UIList 实例上。静态展示不需要输入模块。要滚动或点击时，场景还需启用 Graphic Raycaster 和适配项目输入方式的 EventSystem。
3. 进入 Play，查看列表。停止 Play，将 UI List 的 Mode 切为 Virtual，再次进入 Play，对比 Inspector 中的在用和累计实例数。

**完整示例**　列表从 `Task 01` 开始显示，共 100 条。Normal 创建 100 个实例，模板默认视口下的 Virtual 仅创建前几行和缓冲行。

```csharp
using UnityEngine;
using UnityEngine.UI;
using YLFramework.UI;

public sealed class TaskListExample : MonoBehaviour
{
    private void Start()
    {
        var tasks = new string[100];
        for (int i = 0; i < tasks.Length; i++)
        {
            tasks[i] = $"Task {i + 1:00}";
        }
        GetComponent<UIList>().Refresh(tasks, Draw);
    }

    private static void Draw(UIListItem item, string title)
    {
        item.View.GetComponentInChildren<Text>().text = title;
    }
}
```

要保存自己的样式，选择 `Assets/Create/YLFramework/UI 布局/滚动列表…` 和 `列表条目…` 创建副本。把自己的条目拖回列表副本的 Item Prefab 字段，再修改外观。

也可以在 Package Manager 中导入 [UI List 样例](../../Samples~/UIList/README.md)。`UIList.unity` 可点击任务、跳转首尾并观察实例数。`Backpack.unity` 展示窗口换源、物品重排和删除确认。

## 绑定背包与选择

普通数组或只读列表使用 `Refresh(source, draw)`。修改数据后，单项内容变化调用 `RefreshItem(index)`，增删或排序调用无参 `Refresh()`。传入新的手动数据会解除上一次集合订阅。空集合回收所有条目，传入 null 会抛出 `ArgumentNullException`。

需要同步增删、替换、移动时使用 [BindableList](Binding.md) 和 `Bind`。[BackpackPanel.cs](../../Samples~/UIList/Runtime/BackpackPanel.cs) 在 `OnOpen` 绑定集合，换源时再次调用 `Bind`。批量修改用 `BeginBatchScope()`，结束时整体刷新。前序监听抛错会中断集合通知。排除错误后可调用 `Refresh()` 重读当前源。

Inspector 中的 Selection 默认是 None。Single 允许选中一项或取消，Multiple 可同时选择多项。由业务决定哪次操作触发选择。选中变化会重新绘制状态改变的条目。

**方法片段**　将以下代码放进有 `UIList list` 字段的窗口的 `OnOpen` 方法体。引入 `YLFramework.UI` 和 `UnityEngine.UI`，将 Item Prefab 的根设为 Button，子节点放一个 Text。将 Selection 设为 Multiple，用 `items` 传入一份 ID 唯一的 `BindableList<int>`。点击条目可切换星号。

```csharp
list.Bind(items, DrawSlot, id => id.ToString());

void DrawSlot(UIListItem item, int id)
{
    var button = item.View.GetComponent<Button>();
    var label = item.View.GetComponentInChildren<Text>();
    label.text = item.IsSelected ? $"* {id}" : id.ToString();
    button.onClick.AddListener(Toggle);
    item.OnUnbind(() =>
    {
        if (button)
        {
            button.onClick.RemoveListener(Toggle);
        }
    });

    void Toggle()
    {
        if (item.IsCurrent)
        {
            list.SetSelected(item.Index, !item.IsSelected);
        }
    }
}
```

- 不提供标识时，选择跟随位置。原集合从前面插入数据后，同一下标可能指向另一件物品。显式换源清除按位置记录的选择。
- 传入稳定标识时，重读数据会扫描整份集合并按区分大小写的字符串匹配。选择和首个可见项尽量跟随相同标识，锚点被移除时使用相邻位置或边界。标识函数应只读取数据，返回空值、空字符串或重复值会抛出 `InvalidOperationException` 并清理本轮绑定。
- 停用时也可以先选择，再用稳定标识换源，启用后仍按标识选中。不同业务会话可能复用相同 ID。需要从空选择开始时，在换源前调用 `ClearSelection()`。等待删除确认等异步操作时另外保存会话、数据源和 ID，执行前重新核对，不用旧下标操作新集合。

## 重绘与退出

同一个激活的 GameObject 可能直接从 A 画成 B。每次绘制要写齐当前状态，并在取得订阅、取消句柄或租约后立即调用 `item.OnUnbind` 登记清理。清理前旧轮次已失效，`item.View` 返回 null，因此要提前保存需要清理的组件。不能只依赖条目的 `OnDisable`。

请求图标的业务代码负责取消和释放。回到主线程并确认 `item.IsCurrent` 后才能写入结果。请求若已经过期，立即归还迟到的租约。列表不接管资源服务。绘制中换源或修改集合时，列表在当前回调结束后重读，不要在每次绘制时无条件触发下一次刷新。

临时停用保留展示和数据关系，暂停集合监听，再启用时重读。停用期间显式更换数据源会先解除旧条目的绑定。绘制或解绑中途停用会中断本轮，重新启用后按最新数据重绘。窗口隐藏时不必清空。窗口退出时在 `OnRemove` 调用 `list.Clear()`，包括使用窗口缓存时。它取消定位、解除集合订阅、清除选择并回收条目，外部集合保持原状。列表销毁时还会释放空闲实例。

绘制或解绑失败时检查首个异常。列表撤销失败的绑定并尝试清理其余条目，多个错误通过 `AggregateException` 汇总。解绑失败的实例会被淘汰。修复后重新传入数据和绘制方法。

## 配置布局和定位

布局、显示模式和选择方式在进入 Play 前配置。UIList 负责 Content 的主轴长度和条目的尺寸、位置。不要让同一个属性同时受 Layout Group、Fitter 和 UIList 控制。已禁用的布局组件或未控制相应轴的 Fitter 不会阻止列表绑定。滚动列表还需要独占 Content 的位置和两个轴的尺寸。普通列表省略 Scroll Rect 时，只接管 Content 的主轴长度。如果父布局也控制这些属性，可在 Content 上用 Layout Element 的 Ignore Layout 退出父布局。条目内部仍可用原生布局。自建列表时给 Content 赋容器，给 Item Prefab 赋独立 Prefab 根的 RectTransform。列表只回收自己创建的实例。

| Layout | 主轴与尺寸 | 其他设置 |
| --- | --- | --- |
| Vertical | 自上向下，Height 指定高度。启用 Dynamic Size 后该值作为估算高度。 | 可用宽度扣除左右 Padding 后交给条目。 |
| Horizontal | 从左向右，Width 指定宽度。启用 Dynamic Size 后该值作为估算宽度。 | 可用高度扣除上下 Padding 后交给条目。 |
| Grid | 纵向滚动，每行按 Columns 从左向右填充，末行允许不满。 | Cell Size 统一指定宽高。按可用宽度设置列数，不自动换列。 |

两种模式都使用上述三种布局。Spacing 为相邻条目间距，Padding 为四周留白，单位均为本地 UI 单位。动态尺寸通过条目根的首选尺寸测量，例如使用会换行的 Text，或由 Layout Element 提供首选尺寸。没有有效测量值时继续使用估算值。动态列表抵达目标后，会在下一帧按原生布局结果再校正一次。此后内容变高或变宽时，保持当前可见项和偏移。异步内容变化和视口缩放会触发校正。虚拟列表未展示过的条目仍按估算值参与定位，滚动范围会随测量更新。

- **Normal** 可以不设置 Scroll Rect。此时 Content 自己的宽度或高度决定交叉轴可用空间，`ScrollTo` 返回 false。
- **Virtual** 必须配置 Scroll Rect。Buffer 是可见区域前后各自额外保留的行数，横向按列计算。视口尚无有效主轴长度时等待尺寸就绪。
- **两种模式配置滚动时**，Scroll Rect 的 Viewport 必须显式指定，Content 为它的直接子节点。将 Content 的锚点和轴心均设为左上角 `(0, 1)`，保持局部缩放为 1、旋转为零。只启用对应主轴的滚动。需要裁剪时在视口加 Rect Mask 2D。
- **定位** 使用从零开始的数据下标。`list.ScrollTo(0)` 立即回到第一项，`list.ScrollTo(list.Count - 1, 0.3f)` 用未缩放时间平滑移到末项。返回 true 表示已接受请求。无滚动容器、越界或时长无效时返回 false。手动改变滚动位置、停用、换源、目标越界或清空会打断平滑定位。
- **输入** 建议把原生 Button 预先放在条目 Prefab 中。按压中替换数据时淘汰旧实例。在失焦、预置按钮的按下或松开回调里换绑时，旧命中不会触发新项的点击。键盘焦点离开已回收的条目，窗口如需指定新焦点应从当前展示重新选择。自定义输入或运行中新增的按钮由业务处理手势归属。

## API 入口

| 任务 | 入口 |
| --- | --- |
| 设置或刷新数据，退出时回收 | [UIList](../../Runtime/Utilities/UI/List/UIList.cs) 的 `Refresh`、`Bind`、`RefreshItem`、`Clear` |
| 获取条目、判断有效期和登记清理 | [UIListItem](../../Runtime/Utilities/UI/List/UIListItem.cs) 的 `View`、`Index`、`IsCurrent`、`IsSelected`、`OnUnbind` |
| 选择与取消 | [选择方法](../../Runtime/Utilities/UI/List/UIList.Selection.cs) 的 `SetSelected`、`IsSelected`、`ClearSelection` |
| 定位和设置显示方式 | [ScrollTo](../../Runtime/Utilities/UI/List/UIList.Layout.cs) 与 [Inspector 选项](../../Runtime/Utilities/UI/List/UIList.Configuration.cs) |
| 观察复用 | [UIList](../../Runtime/Utilities/UI/List/UIList.cs) 的 `Count`、`ActiveCount`、`IdleCount`、`CreatedCount`。累计创建数也包含已淘汰的实例。 |

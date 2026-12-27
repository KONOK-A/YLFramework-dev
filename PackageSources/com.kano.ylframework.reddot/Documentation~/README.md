# 红点使用手册

> [包入口](../README.md)

红点由业务来源、逐层聚合的路径树和独立 UI 订阅组成。`ReddotManager` 维护当前会话的数值，`ReddotReadState` 保存调用方自己的已读记录，`Reddot` 只控制表现，不取得来源的修改权。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | `com.kano.ylframework.reddot` 依赖主包 `com.kano.ylframework`。用 Save 持久化已读快照时另装 `com.kano.ylframework.save`。 |
| 程序集 | 运行时代码引用 `YLFramework.RedDots`，调用存档扩展时另引用 `YLFramework.RedDots.Save` 和 `YLFramework.Save`。诊断窗口所在的 `YLFramework.RedDots.Editor` 只引用 `YLFramework.RedDots` 和 `YLFramework.Editor`。 |
| 命名空间 | 红点与快照扩展使用 `YLFramework.RedDots`，`SaveStore` 使用 `YLFramework.Save`。 |
| 初始化 | 在 Unity 主线程直接调用 `ReddotManager.RegisterSource` 登记业务来源，UI 调用 `Subscribe` 或启用 `Reddot` 组件，无需创建 Root。 |
| 生命周期与释放 | 业务方释放自己的来源和已读状态，UI 释放自己的订阅。`Reddot` 组件在停用或销毁时自动退订。 |

## 前置与程序集

核心程序集引用主包的 `YLFramework.Runtime`，不依赖 Save、Gameplay、Excel，也不额外要求字体或 UI 包。

所有 Manager、来源凭据、已读状态与绑定的操作均须在 Unity 主线程串行使用。包来源与自有依赖配置见[安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)，对应资料随该包提供。

## 最小数值用法

**完整示例** 将 `ReddotExample.cs` 挂到活动物体。使用默认求和规则且 `Mail` 下没有其他来源时，进入 Play Mode 后订阅先打印 3，Batch 结束后只打印最终值 4。`Start` 返回时先退订，再释放来源。

```csharp refs=YLFramework.RedDots
using UnityEngine;
using YLFramework.RedDots;

public sealed class ReddotExample : MonoBehaviour
{
    private void Start()
    {
        using var source = ReddotManager.RegisterSource("Mail/Gift", "inbox", 3);
        using var subscription = ReddotManager.Subscribe(
            "Mail", snapshot => Debug.Log(snapshot.Value));

        using (ReddotManager.BeginBatch())
        {
            source.SetValue(5);
            source.SetValue(4);
        }
    }
}
```

需要持续观察时，把订阅和来源分别保存在各自持有者的字段中，退出时释放。`sourceId` 由业务分配，不使用 UI 实例名。规范路径与 `sourceId` 的组合必须唯一，不能让多个 UI 重复登记同一个业务来源。

## 路径与来源

路径适合稳定的菜单层级。大量短期条目共用 `Mail/Unread/` 这样的路径，用各自的邮件 ID 作为 `sourceId`。释放来源只会撤销其贡献。路径节点保留到会话结束，父路径重新聚合时会访问直接子节点。把每封邮件的 ID 拼进路径会让树随历史条目增长。

路径以 `/` 分段，忽略空段和段外空白，规范结果以 `/` 结尾。例如 ` Mail // Gift ` 规范为 `Mail/Gift/`。匹配使用 Ordinal，区分大小写且按完整段匹配，`Mail` 不会匹配 `Mailbox`。父路径能观察后代聚合，子路径不向下继承祖先值。

空路径不是隐藏总根：读取为空值，`ShouldBeDisplayed` 为 false；空路径订阅最多得到一次初始零快照，不能用来观察整棵树。

| 入口 | 来源语义与释放责任 |
| --- | --- |
| `AddPath` / `RemovePath` | 幂等集合，每个路径最多贡献 1；Remove 只移除此集合来源 |
| `RegisterPath` | 每次登记独立贡献 1，返回幂等 `IDisposable`，由登记者释放 |
| `RegisterSource` | 登记唯一数值来源，返回 `ReddotSource`；用 `SetValue` 改值、Dispose 释放 |
| `GetValue` / `GetSnapshot` | 读取当前缓存聚合值，不捕获完整诊断树 |
| `ShouldBeDisplayed` | 当前聚合值是否大于 0 |
| `ReddotPath` | 持有集合、租约或数值来源的路径去重快照，零值数值来源也保留路径 |

数值为非负 `long`。非法值、重复 sourceId 与聚合溢出在发布新值前拒绝；不能用负数抵消其他业务来源。登记时通知失败会回滚本次尚未交付的来源，错误不会被静默吞掉。

## 聚合与订阅

`SetAggregation` 只改变指定节点自己的规则，不递归修改子树。

| `ReddotAggregation` | 节点结果 |
| --- | --- |
| `Sum`，默认 | 本节点所有来源之和，加各直接子节点的聚合值 |
| `Any` | 本节点来源或任一直接子节点有正值时为 1，否则为 0 |
| `Max` | 本节点来源总和与各直接子节点聚合值中的最大值 |

`Subscribe(path, callback, emitInitial: true)` 默认补发当前快照。只在聚合值变化时通知，即使来源发生变化但聚合相同也不通知。回调内的变更或订阅进入下一轮分发，不递归构造另一套全局广播。

`BeginBatch()` 可嵌套，最外层 Scope Dispose 才刷新合并通知；初始快照补发不受 Batch 延迟。Batch 是通知合并，不是跨多次调用的事务，异常退出不会回滚此前合法写入。观察者异常在清理分发状态后向调用方传播，不使分发器永久卡住。

### 重置与 Play 会话

- `Reset()` 清空所有业务来源，使旧来源凭据和 Batch 失效，保留路径订阅与聚合规则，只通知实际变化。
- 新 Play 会话清空来源、订阅与规则，包括禁用 Domain Reload 的情况。旧凭据不能释放新一代来源，不能跨会话继续使用。
- `ReddotReadState` 是调用方自有实例，不会因 Manager Reset 自动丢失确认集合；它原有的来源绑定会失效，需要按业务生命周期重新绑定。
- 业务 owner 只释放自己登记的来源，UI owner 只退订。关闭某个 Module 不等于自动结束外部红点业务。

## 绑定指示器

在 GameObject 上添加 `YLFramework/红点/Reddot` 组件，配置「红点路径」和「显示对象」。单选时可复制规范路径，进入 Play Mode 后可展开「运行状态」查看路径聚合值和显示对象的激活状态。序列化字段为 `path` / `indicator`，运行时属性为 `Path` / `Indicator`。

组件在启用时订阅自己的路径并立即刷新，停用或销毁时精确退订，不移除业务来源，也不主动重置指示器的现有显隐。播放中通过属性或 Inspector 改路径时，组件先解除旧订阅，再按新路径刷新。多选编辑会分别更新每个正在播放的对象。`Refresh()` 可显式同步路径订阅和表现。

只控制明确指定的 Indicator，拒绝控制宿主自身或其祖先，以免关闭监听宿主；不批量启停业务子物体。更换 Indicator 会刷新新对象，不负责复位之前的对象。按钮需要确认或删除业务来源时，调用业务 owner 的方法，再由该 owner 执行 `RemovePath` 或 Dispose 自有凭据，不把组件当作业务删除器。

## 显式已读状态

`new ReddotReadState(readNamespace)` 创建纯内存实例。namespace 是明确的账号/槽位身份，切换账号或槽位时使用新的状态实例，不靠全局 Manager 猜测。

已读信息是精确 `(key, string version)` 集合，不是最大版本号；key/version 使用 Ordinal 比较，非空白字符串的大小写和空白具有意义，不套用路径规范化。

| 入口 | 当前行为 |
| --- | --- |
| `MarkRead(key, version)` / `IsRead` | 只确认/查询这一精确版本 |
| `MarkRead(IEnumerable<(string key, string version)> items)` | 先校验所有条目，合并重复项，同键可保留多个版本。只在有新确认时复制一次确认表，统一更新绑定并批量通知。枚举或校验失败时本批不提交；观察者异常发生在提交后。 |
| `BindUnreadSource(path, sourceId, key, version)` | 返回自有 `ReddotUnreadSource`，精确当前版本未读贡献 1，已读贡献 0 |
| `ReddotUnreadSource.SetVersion(version)` | 切换要观察的版本，不把该版本标为已读 |
| `Forget(key, version)` | 只忘记这一对，不删除同 key 的其他确认版本 |
| `PruneRemovedKeys(liveKeys)` | 显式清理不在有效 key 集合中的记录，不自动剪枝 |
| `Export()` | 深拷贝当前确认集合，不做 IO |
| `Import(snapshot)` | 全量验证并深拷贝同 namespace 快照后替换确认集合，不执行 IO |
| `Dispose()` | 释放本实例拥有的绑定和记录，不影响其他实例的来源 |

### 当前快照格式

`ReddotReadSnapshot` 当前只接受 schema 1：

```json
{
  "schemaVersion": 1,
  "readNamespace": "account-42/slot-0",
  "records": [
    { "key": "welcome-mail", "versions": ["v1", "v3"] }
  ]
}
```

`records: []` 表示空确认集合；缺字段、错误 schema、空 namespace、空白 key/version、重复 key 或重复版本均非法。每条记录的 versions 必须是非空集合。`Export()` 按 Ordinal 排序输出，Import 不根据版本号推导先后关系。

## 可选 Save 组合

同时安装 `com.kano.ylframework.save` 后，包版本定义启用独立条件程序集 `YLFramework.RedDots.Save`，消费者 asmdef 必须明确引用它。扩展方法仍位于 `YLFramework.RedDots` namespace，不需要手工全局宏。未安装 Save 时核心照常可用。

`ReadReddotSnapshotAsync` / `SaveReddotSnapshotAsync` 扩展现有的调用方自有 `SaveStore`，使用显式文件名 `name`，可传入 `slotId` 和取消信号。省略槽号时采用调用开始时的 `CurrentSaveId`，未选择则抛出异常。显式传入 0 只访问槽 0。使用工程先 Export，再把 DTO 交给 Save；读取成功后自己决定何时在主线程 Import。

`ReadReddotSnapshotAsync` 分两步读取，文件恢复与快照校验各有自己的失败条件。

1. `SaveStore.ReadObjectAsync<ReddotReadSnapshot>` 先查缓存，必要时读盘并按 Save 规则选择主文件或备份。`Missing` 直接返回。成功读取的对象会连同来源一起缓存。
2. 红点扩展对选中的快照调用 `Validate()`。若版本不受支持、字段缺失或记录重复，会抛出 `InvalidDataException`。再次读取仍可能命中同一份缓存。

**主文件校验失败**时，红点扩展不会再尝试 `.bak`，也不会触发 Save 的备份回退写保护。**已回退到备份后校验失败**时，Save 已设置的写保护仍然生效。`RestoreObjectBackup<ReddotReadSnapshot>` 只按目标类型复核反序列化，不能替代 `Validate()`。显式恢复前先确认备份能通过快照校验，避免将无效快照写回主文件。

遇到校验错误时先保留文件并排查原因，不要把它当作 `Missing` 补写默认值。读取不会自动导入状态、修改计数、创建 Store 或选择槽位。安装 Save 不会启用 PlayerPrefs、后台持久化或全局已读 Store。

具体 Store 生命周期与错误处理见[Save 手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.save/Documentation~/README.md)，对应资料随该包提供。

## 只读诊断

打开 `YLFramework/诊断/红点诊断`。宽窗左侧浏览红点树，右侧查看选中节点。宽度小于 640 pt 时，点节点进入详情，用「返回树」回到原来的展开和滚动位置。

「搜索路径」按规范路径做忽略大小写的子串匹配，「仅有红点」筛选聚合值大于 0 的节点，可与搜索叠加。树保留命中节点的父路径，清除筛选后恢复原展开状态。默认显示所有节点，包括零值节点。

可见行的聚合值变化时会短暂高亮。路径与「复制路径」在同一行，路径过长时悬停可查看全文。详情显示聚合值、本节点值、`Sum` / `Any` / `Max`、路径登记（`AddPath`）、有效租约（`RegisterPath`）、`sourceId` 与值，以及直接子节点的聚合值。可复制规范路径。来源行以转义形式显示反斜杠、换行和制表符，右键可复制原始 `sourceId`。「快照详情」集中显示 `Generation`、快照序号、Batch 深度与通知状态。Batch 中聚合值即时更新，「待通知」表示变更通知仍在队列中。

窗口聚焦或开启「后台刷新」时，每 0.25 秒最多自动采样一次。底栏显示自动刷新、后台刷新或等待聚焦等状态，以及最近一次采样的本地时间。点击「刷新」可立即读取快照。宽窗下拖动分隔条可调整树与详情的比例，按 Esc 取消。临时缩窄窗口或轻点分隔条会保留原比例。关闭或禁用窗口时解除 Editor 回调。

Runtime 在主线程显式调用 `ReddotManager.CaptureDiagnostics()` 取得不可变副本。`Nodes` 与各节点 `Sources` 都复制、按 Ordinal 排序并只读；订阅或规则创建的零值节点仍可见，没有合成的空路径根。捕获不会刷新 Batch 或调用观察者。

`CaptureSequence` 仅随显式捕获变化，`Generation` 是诊断数值，不是来源凭据。普通读取和更新不构造诊断树；规范路径如 `Mail/Gift/` 可避免重复路径规范化分配，但不表示全部业务操作或诊断零分配。离线逻辑、Editor 表现与实际 Player 性能须分别验证，不把不可用的分配计数器当作测得零分配。

组件 Prefab、场景、持久事件和已读快照属于使用工程。卸载本包不会删除这些内容，应先处理相应组件、API、asmdef 与数据消费引用。

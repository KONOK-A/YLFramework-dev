# 数据绑定（Binding）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

属性、列表和字典在发生变化时同步通知监听者，适合 UI 刷新和业务联动。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` |
| 程序集 | `YLFramework.Runtime` |
| 命名空间 | `YLFramework.Binding` |
| 初始化 | 直接创建属性或集合，用 `Register` 或 `RegisterWithInitValue` 订阅。 |
| 生命周期与释放 | 监听方用句柄退订，映射属性由创建者 `Dispose()`。只有池中取得的属性才归还池。 |

## 位置

- 运行时：[`Runtime/Foundation/Binding/`](../../Runtime/Foundation/Binding/)
- 通知与复用分别使用 [Events](Events.md) 与 [Pool](Pool.md)。

## 主要功能

- `BindableProperty<T>` 的 `Value` 赋值调用 `TrySetValue`。比较结果相等时跳过写入和通知。`ForceNotify()` 强制通知当前值，`SetValueWithoutCallback` 只写值，`RegisterOnce` 只监听一次。
- `BindableList<T>`：按操作提供 `OnAdd` / `OnRemove` / `OnReplace` / `OnMove` / `OnClear` / `OnCountChanged`，另有统一事件 `OnChanged`（`BindableListChange<T>`）；提供 `AddRange`、`RemoveAll`、`TryGet`。`Move` 先校验两个索引，越界抛异常且不修改列表。
- `BindableDictionary<TKey,TValue>`：按操作提供事件及统一的 `OnChanged`（`BindableDictionaryChange<TKey,TValue>`），支持 `TryAdd`、`AddOrUpdate`、`Remove(key, out value)`、`GetValueOrDefault`，实现 `IReadOnlyDictionary<TKey,TValue>`。
- `source.Map(selector)`：返回单源派生只读属性 `MappedProperty<TSource,TTarget>`，立即计算初值并订阅源；源变化后按相同值规则通知。调用方负责 `Dispose()`，也可经 `IUnregister` 释放或绑定 GameObject 销毁；释放只断开源订阅，保留最后值与已有目标监听，不回收到属性池。
- 批量通知：`BindableList` 与 `BindableDictionary` 均提供 `BeginBatch()` / `EndBatch()`。批量期间所有事件被抑制，结束时最多触发一次 `OnCountChanged`（数量确实变化时）和一次 `OnChanged(Reset)`。
- `BindPropertyWithUnityEvent<T>`：先执行代码通知，再调用 `UnityEvent<T>`，前者抛异常会阻断后者；`OnRecycle` 调用 `RemoveAllListeners()` 清理 UnityEvent 的运行时监听，不是修改资产持久绑定的入口。
- 持久化属性：`PlayerPrefsBoolProperty` / `PlayerPrefsFloatProperty` / `PlayerPrefsIntProperty` / `PlayerPrefsStringProperty`；编辑器侧 `EditorPrefsBoolProperty` / `EditorPrefsIntProperty` / `EditorPrefsFloatProperty` / `EditorPrefsStringProperty`（仅在 `UNITY_EDITOR` 下编译）。统一基类提供 `Key`、`DefaultValue`、`HasKey`、`Delete()`、`Reload()`；`Value` 变化立即写回；`Delete()` / `Reload()` 只在实际值变化时通知（与 `BindableProperty` 一致），回调里再次改值会正常写回。

## 值比较与订阅权限

基础属性写入 null 时直接判断原值是否为 null。其他值优先使用 `WithComparer` 设置的实例比较器，否则使用该类型的静态 `Comparer`。进入 Play 时框架为 `float` 注册 `Mathf.Approximately`，为 `double` 注册 `Math.Abs(a - b) < double.Epsilon`。因此重复写入 `double.NaN` 或同号无穷大仍会通知。希望这些值按 `double.Equals` 判等时，可对该属性调用 `WithComparer((a, b) => a.Equals(b))`。

`IReadOnlyBindableProperty<T>` 提供读取、强类型订阅和 `IEventSource` 观察入口。保存 `Register` 或 `RegisterWithInitValue` 返回的句柄，用 `Unregister()` 取消自己的订阅。通过 `IBindableProperty<T>` 写入。清空监听和归还池对象由具体属性的拥有者负责。

集合通过 `CollectionEvent` 视图提供 `Register`、`RegisterOnce` 和 `IEventSource` 无参观察。订阅者用返回的句柄退订，只有集合可以发布、清空、关闭或回收事件通道。

保存 `BindableDictionary` 时只保存键值数据。读取后按业务所需的比较器重建字典，再包装为绑定集合。监听和批量通知状态不参与存档。

## 快速使用

**方法片段** 在文件顶部引入 `UnityEngine`、`YLFramework.Binding` 和 `YLFramework.Events`。普通方法中依次输出 `0`、`10` 和一次 `Reset`。退出方法时先退订，再解除映射。

```csharp
var score = new BindableProperty<int>(0);
using var text = score.Map(value => value.ToString());
var items = new BindableList<int>();
using var listeners = new SubscriptionScope();
listeners.Add(text.RegisterWithInitValue(value => Debug.Log(value)));
listeners.Add(items.OnChanged.Register(change => Debug.Log(change.ChangeType)));

score.Value = 10;
using (items.BeginBatchScope())
{
    items.AddRange(new[] { 1, 2, 3 });
}
```

`RegisterWithInitValue` 先读取一次 `Value` 并同步回调，成功后才注册。对 `CustomProperty` 会调用外部 getter，无需预读。读取或初始回调抛异常都不会留下本次订阅。在这个过程中归还属性再借出同一对象，旧监听不会进入新的借用。仅调用 `UnregisterAll()` 清空已有监听时，本次订阅仍会在回调结束后生效。传入 null 回调时跳过读取并返回空句柄。

## 字典接口

泛型索引器读取缺失键会抛出 `KeyNotFoundException`。通过非泛型 `System.Collections.IDictionary` 读取缺失键或类型不兼容的键返回 null，移除这两类键不会通知。null 键以及向不可空值类型写入 null 会抛出 `ArgumentNullException`，写入不兼容的键或值会抛出 `ArgumentException`。成功写入和移除沿用泛型接口的通知与批量规则。

## 主要类型

- `IReadOnlyBindableProperty<T>` / `IBindableProperty<T>` / `BindableProperty<T>`：属性绑定接口与实现。
- `BindableList<T>` / `BindableDictionary<TKey,TValue>`：集合绑定。
- `BindableCollectionChangeType` / `BindableListChange<T>` / `BindableDictionaryChange<TKey,TValue>`：统一变化类型与数据。
- `MappedProperty<TSource,TTarget>`：单源派生只读属性。
- `PlayerPrefsProperty<T>` / `EditorPrefsProperty<T>`：持久化属性基类。
- `CustomProperty<T>` / `BindPropertyWithUnityEvent<T>`：扩展属性类型。

## 事件语义

- 单次操作按“具体事件 → `OnCountChanged` → `OnChanged`”顺序触发；`Replace` / `Move` 不触发 `OnCountChanged`。
- `Clear` 在空集合上也会触发 `OnClear` / `OnChanged(Clear)`，但不触发 `OnCountChanged`。
- 批量通知结束时 `OnChanged(Reset)` 只表示“结构已变化，需要整体刷新”，不携带具体差异；即使批量内净变化为零也会发一次 Reset（只抑制重复通知，不比对快照）。
- 回调基于 `EventChannel` 的注册快照：回调中新增监听收不到本次事件，普通注销 / `UnregisterAll` 不撤回已开始的快照；owner 的 `ResetOwner` / 回收会截断旧代次。某个监听抛异常会中断后续监听和后续通知阶段，数据修改本身已完成、不回滚。
- 回调内再次修改同一属性或集合会同步触发嵌套分发，事件可能交错；这是 `EventChannel` 的实时语义，Binding 不加重入锁、也不吞掉合法更新。`RegisterOnce` 先注销再回调，回调抛异常也已注销。
- `BindableList.RemoveAll` 在每轮开始钳制游标，可处理移除通知导致的集合收缩；`match` 谓词本身应保持只读，不保证其内部任意增删安全。
- 批量建议使用 `using (list.BeginBatchScope())` / `using (dict.BeginBatchScope())`：代码抛异常时也会 `EndBatch` 并补发合并通知。`BeginBatch` / `EndBatch` 保留，少调用一次 `EndBatch` 会保持静默直到补齐，多调用一次抛 `InvalidOperationException`（不会破坏状态）。
- 批量作用域不隔离通知异常：`OnCountChanged` 抛异常时，不再执行随后的 `OnChanged(Reset)`；`Dispose` 期间的异常也会向上传播。

## 依赖

- [Events](Events.md) 提供 `EventChannel` 和 `IUnregister`。普通属性持有私有通知通道，直接构造不创建事件池。可用 `UnregisterWhenGameObjectDestroyed` 等扩展绑定生命周期。
- [Pool](Pool.md)：`BindableProperty<T>.Allocate/Recycle` 用于显式属性复用。

## 已知限制

- `BindableList(List<T>)` / `BindableDictionary(Dictionary)` 是引用语义：直接包装传入集合，外部修改不会触发事件（`BindableList(IEnumerable<T>)` 构造会复制）。
- 持久化属性不监听外部对 PlayerPrefs / EditorPrefs 的直接修改，需要时调用 `Reload()`；`Delete()` 删除键并把内存值重置为默认值（不写回键）。
- PlayerPrefs 属性仅调用 `PlayerPrefs.SetX`，不主动调用 `PlayerPrefs.Save()`；需要确定落盘时由业务选择时机保存。`SetValueWithoutCallback` 不触发持久化写回，`ForceNotify` 则会走写回与通知流程。
- `Allocate` 得到的基础属性通过 `Recycle` / `RecycleToCache` 归还原池。原池已关闭时只清理，不创建新池。外部 `new` 出的对象不可归还。不要归还或永久关闭其他属性拥有的通知事件。
- 派生属性仅支持单源 `Map`，不支持 Where/Merge/CombineLatest/Throttle 等响应式操作符；多源组合需自行用 `Register` 组装并管理注销。
- 同一个属性在自身回调里再次赋值会导致嵌套分发，后置 listener 可能“先收到新值、再收到外层旧值”；需要严格顺序时应避免在回调里修改同一属性。
- `Map` 收到通知时读取源的当前值。对 `CustomProperty` 会复用最新采样，不会为每个映射再次调用外部 getter。嵌套写入可能使 selector 对同一值重复求值，建议保持 selector 无副作用。若 selector 或目标值比较器执行期间再次收到通知或映射被释放，旧计算不再提交。初值始终绕过相等比较，初次计算失败会解除订阅。
- `Map` 的 selector 在后续源变化时抛异常会向上传播，订阅保留，派生值保持上一次成功结果；恢复后继续更新。
- `RegisterWithInitValue` 的初始回调期间触发的变化不会交付给尚未注册的本次 listener；需要避免丢失这段变化时，应调整初始化与订阅顺序，而不是将它视作原子读取加注册。
- 非线程安全；涉及 UnityEvent / Prefs 的操作应在 Unity 主线程调用。

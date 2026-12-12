# 数据绑定（Binding）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

## 作用

提供可监听变化的属性、列表和字典，用于 UI 刷新、逻辑联动等场景；另提供对接 PlayerPrefs / EditorPrefs 的持久化属性。通知同步执行，不是调度器或完整响应式框架。

## 位置

- 运行时：[`Runtime/Foundation/Binding/`](../../Runtime/Foundation/Binding/)
- namespace 为 `YLFramework.Binding`，程序集为 `YLFramework.Runtime`。带 asmdef 的业务程序集引用 Runtime 即可，无需 Root 或 Module；通知与复用分别使用 [Events](Events.md) 与 [Pool](Pool.md)。

## 主要功能

- `BindableProperty<T>`：`Value` 赋值使用 `TrySetValue`，相同值不通知；`WithComparer` 设置实例比较器，否则使用同类型静态 `Comparer`。`ForceNotify` 强制通知当前值，`SetValueWithoutCallback` 只写值，`RegisterOnce` 只监听一次。
- `BindableList<T>`：按操作提供 `OnAdd` / `OnRemove` / `OnReplace` / `OnMove` / `OnClear` / `OnCountChanged`，另有统一事件 `OnChanged`（`BindableListChange<T>`）；提供 `AddRange`、`RemoveAll`、`TryGet`。`Move` 先校验两个索引，越界抛异常且不修改列表。
- `BindableDictionary<TKey,TValue>`：按操作提供事件及统一的 `OnChanged`（`BindableDictionaryChange<TKey,TValue>`），支持 `TryAdd`、`AddOrUpdate`、`Remove(key, out value)`、`GetValueOrDefault`，实现 `IReadOnlyDictionary<TKey,TValue>`。
- `source.Map(selector)`：返回单源派生只读属性 `MappedProperty<TSource,TTarget>`，立即计算初值并订阅源；源变化后按相同值规则通知。调用方负责 `Dispose()`，也可经 `IUnregister` 释放或绑定 GameObject 销毁；释放只断开源订阅，保留最后值与已有目标监听，不回收到属性池。
- 批量通知：`BindableList` 与 `BindableDictionary` 均提供 `BeginBatch()` / `EndBatch()`。批量期间所有事件被抑制，结束时最多触发一次 `OnCountChanged`（数量确实变化时）和一次 `OnChanged(Reset)`。
- `BindPropertyWithUnityEvent<T>`：先执行代码通知，再调用 `UnityEvent<T>`，前者抛异常会阻断后者；`OnRecycle` 调用 `RemoveAllListeners()` 清理 UnityEvent 的运行时监听，不是修改资产持久绑定的入口。
- 持久化属性：`PlayerPrefsBoolProperty` / `PlayerPrefsFloatProperty` / `PlayerPrefsIntProperty` / `PlayerPrefsStringProperty`；编辑器侧 `EditorPrefsBoolProperty` / `EditorPrefsIntProperty` / `EditorPrefsFloatProperty` / `EditorPrefsStringProperty`（仅在 `UNITY_EDITOR` 下编译）。统一基类提供 `Key`、`DefaultValue`、`HasKey`、`Delete()`、`Reload()`；`Value` 变化立即写回；`Delete()` / `Reload()` 只在实际值变化时通知（与 `BindableProperty` 一致），回调里再次改值会正常写回。

## 只读订阅与迁移

`IReadOnlyBindableProperty<T>` 只提供读取、强类型注册及 `IEventSource` 观察入口。持有 `Register` 或 `RegisterWithInitValue` 返回的句柄并调用 `Unregister()` 取消自己的订阅。通过 `IBindableProperty<T>` 写入。统一清除监听和池化归还由具体属性的拥有者执行。映射属性已移除池接口，使用 `Dispose()` 或 `IUnregister` 解除源订阅。

集合的全部事件属性现在返回只提供订阅的 `CollectionEvent` 视图。原有的 `.Register(...)` 和 `.RegisterOnce(...)` 用法不变，也可通过 `IEventSource` 注册无参回调。显式保存 `EasyEvent` 的调用方请改用 `var` 或对应的 `CollectionEvent` 类型，重新编译使用这些属性的程序集。请用返回的句柄取消本次监听，集合独占发布权，外部无法清空、关闭或回收通道。

`BindableDictionary` 移除了缺少配套反序列化构造器的 `ISerializable`、`IDeserializationCallback` 及其方法。需要存档时请保存键值数据，读取后用业务所需的比较器重建字典，再包装为绑定集合。监听和批量状态不参与存档。

## 快速使用

```csharp
using UnityEngine;
using YLFramework.Binding;

var score = new BindableProperty<int>(0);
using var text = score.Map(value => value.ToString());
var listener = text.RegisterWithInitValue(value => Debug.Log(value)); // 立即输出 "0"。
score.Value = 10; // 输出 "10"；再次写 10 不通知。
listener.Unregister();

var items = new BindableList<int>();
var changes = items.OnChanged.Register(change => Debug.Log(change.ChangeType));
using (items.BeginBatchScope())
{
    items.AddRange(new[] { 1, 2, 3 });
} // 只补发数量变化与一次 Reset，而不是逐项 Add。
changes.Unregister();
```

`RegisterWithInitValue` 先读取一次 `Value` 并同步回调，成功后才注册。对 `CustomProperty` 会调用外部 getter，无需预读。读取或初始回调抛异常都不会留下本次订阅。传入 null 回调时跳过读取并返回空句柄。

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
- 回调基于 `EasyEvent` / 共享 `EventChannel` 的注册快照：回调中新增监听收不到本次事件，普通注销 / `UnregisterAll` 不撤回已开始的快照；owner 的 `ResetOwner` / 回收会截断旧代次。某个监听抛异常会中断后续监听和后续通知阶段，数据修改本身已完成、不回滚。
- 回调内再次修改同一属性或集合会同步触发嵌套分发，事件可能交错；这是 `EasyEvent` 的实时语义，Binding 不加重入锁、也不吞掉合法更新。`RegisterOnce` 先注销再回调，回调抛异常也已注销。
- `BindableList.RemoveAll` 在每轮开始钳制游标，可处理移除通知导致的集合收缩；`match` 谓词本身应保持只读，不保证其内部任意增删安全。
- 批量建议使用 `using (list.BeginBatchScope())` / `using (dict.BeginBatchScope())`：代码抛异常时也会 `EndBatch` 并补发合并通知。`BeginBatch` / `EndBatch` 保留，少调用一次 `EndBatch` 会保持静默直到补齐，多调用一次抛 `InvalidOperationException`（不会破坏状态）。
- 批量作用域不隔离通知异常：`OnCountChanged` 抛异常时，不再执行随后的 `OnChanged(Reset)`；`Dispose` 期间的异常也会向上传播。

## 依赖

- [Events](Events.md) 提供属性使用的 `EasyEvent`、集合使用的 `EventChannel` 和共用的 `IUnregister`。可用 `UnregisterWhenGameObjectDestroyed` 等扩展绑定生命周期。
- [Pool](Pool.md)：`BindableProperty<T>.Allocate/Recycle` 与事件复用。

## 已知限制

- `BindableList(List<T>)` / `BindableDictionary(Dictionary)` 是引用语义：直接包装传入集合，外部修改不会触发事件（`BindableList(IEnumerable<T>)` 构造会复制）。
- 持久化属性不监听外部对 PlayerPrefs / EditorPrefs 的直接修改，需要时调用 `Reload()`；`Delete()` 删除键并把内存值重置为默认值（不写回键）。
- PlayerPrefs 属性仅调用 `PlayerPrefs.SetX`，不主动调用 `PlayerPrefs.Save()`；需要确定落盘时由业务选择时机保存。`SetValueWithoutCallback` 不触发持久化写回，`ForceNotify` 则会走写回与通知流程。
- `Allocate` 得到的基础属性通过 `Recycle` / `RecycleToCache` 归还；外部 `new` 出的对象、派生实例或旧池借用不被当前基础属性池接纳。不要归还或永久关闭其他属性拥有的通知事件。
- 派生属性仅支持单源 `Map`，不支持 Where/Merge/CombineLatest/Throttle 等响应式操作符；多源组合需自行用 `Register` 组装并管理注销。
- 同一个属性在自身回调里再次赋值会导致嵌套分发，后置 listener 可能“先收到新值、再收到外层旧值”；需要严格顺序时应避免在回调里修改同一属性。
- `Map` 收到通知时读取源的当前值。对 `CustomProperty` 会复用最新采样，不会为每个映射再次调用外部 getter。嵌套写入可能使 selector 对同一值重复求值，建议保持 selector 无副作用。若 selector 或目标值比较器执行期间再次收到通知或映射被释放，旧计算不再提交。初值始终绕过相等比较，初次计算失败会解除订阅。
- `Map` 的 selector 在后续源变化时抛异常会向上传播，订阅保留，派生值保持上一次成功结果；恢复后继续更新。
- `RegisterWithInitValue` 的初始回调期间触发的变化不会交付给尚未注册的本次 listener；需要避免丢失这段变化时，应调整初始化与订阅顺序，而不是将它视作原子读取加注册。
- 非线程安全；涉及 UnityEvent / Prefs 的操作应在 Unity 主线程调用。

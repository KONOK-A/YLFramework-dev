# 对象池（Pool）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

本页导航：[主要类型](#主要类型) · [基本用法](#使用) · [回收约束](#生命周期与回收约束) · [容量与会话](#容量与会话) · [领域边界](#领域边界) · [GameObject 实例池](#gameobject-实例池)

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` |
| 程序集 | `YLFramework.Runtime` |
| 命名空间 | `YLFramework.Pooling` |
| 初始化 | 使用工厂创建 `ObjectPool<T>`，或通过 `SafeObjectPool<T>.Instance` 访问共享池。 |
| 生命周期与释放 | 租约用 `using`，裸借用归还原池。独立池由创建者 `Dispose()`。 |

## 作用

需要独立控制对象创建、重置和销毁时使用 `ObjectPool<T>`。按类型共享实现了 `IOfPool` 的对象时使用 `SafeObjectPool<T>`。临时列表和字典优先使用集合池的 `Rent`。

普通引用对象不必实现池接口，也不要求公开无参构造。`IPoolType` 只表示对象提供释放入口，不能据此判断对象是否会被缓存。

## 位置

源码位于 [Foundation/Pool](../../Runtime/Foundation/Pool/)。普通对象池无需 Root 或场景组件，GameObject 池使用运行期宿主。

## 主要类型

| 类型 | 职责与主要 API |
|---|---|
| `ObjectPool<T> : IPool<T>, IDisposable`，`T : class` | 显式实例池；`Allocate`、`TryAllocate`、`Rent`、`Recycle`、`Discard`、`Prewarm`、`Clear`、`Dispose`、`CurStoreCount`、`MaxPoolSize`、`SetObjectFactory`、`SetFactoryMethod` |
| `SafeObjectPool<T>`，`T : class, IOfPool, new()` | 按类型共享的密封单例。使用 `Instance` 取得池，`Init(maxSize, initialCount)` 设置容量并预热。用 `SetObjectFactory` 或 `SetFactoryMethod` 定制创建，在 `OnAllocate` 和 `OnRecycle` 中准备、重置对象 |
| `IOfPool` | `OnAllocate`、`OnRecycle`、`IsRecycled`；可观察领域状态不等于池归属 |
| `ListPool<T>` / `DictionaryPool<TKey,TValue>` | 静态LIFO集合入口；`Allocate()` / `Allocate(capacity)`、`Rent`、void `Recycle`、`RecycleToPool`、`Clear`、`MaxPoolSize`、`MaxRetainedCapacity` |
| `IObjectFactory<T>` / Default / Custom | 纯创建策略，分别为接口、`new()` 和委托；与 reset 分离 |
| `NonPublicObjectFactory<T>` / `MultiObjectFactory` | 非公开无参构造信息缓存、动态 Type/泛型带参创建和创建后初始化；不维护对象缓存、不自动重置成员 |
| `GameObjectPool` / `GameObjectPoolData` | 按字符串键管理 GameObject，支持预热、容量限制、场景切换与永久销毁，按 FIFO 复用 |

源码入口：[`ObjectPool.cs`](../../Runtime/Foundation/Pool/Object/ObjectPool.cs)、[`SafeObjectPool.cs`](../../Runtime/Foundation/Pool/Object/SafeObjectPool.cs)、[`GameObjectPool.cs`](../../Runtime/Foundation/Pool/GameObject/GameObjectPool.cs) 与 [`GameObjectPoolData.cs`](../../Runtime/Foundation/Pool/GameObject/GameObjectPoolData.cs)。

## 使用

**方法片段** 文件顶部引入 `System.Text` 和 `YLFramework.Pooling`。在普通方法中创建独立的字符串缓冲池。借用结束后由 `finally` 归还，退出方法时关闭池。

```csharp
using var pool = new ObjectPool<StringBuilder>(
    () => new StringBuilder(),
    reset: value => value.Clear(),
    maxPoolSize: 20,
    cacheOrder: PoolCacheOrder.Lifo);
pool.Prewarm(4);
var buffer = pool.Allocate();
try
{
    buffer.Append("current lease");
    // 使用当前借用，不把引用保留到归还之后。
}
finally
{
    pool.Recycle(buffer);
}
```

工厂可以返回接口实现。运行时才知道类型时，可使用 `new ObjectPool<object>(() => MultiObjectFactory.Create(type, constructorArgs))`。使用非公开无参构造时，创建 `var factory = new NonPublicObjectFactory<MyClass>();`，再传入 `factory.Create` 或调用 `SetObjectFactory(factory)`。在 IL2CPP 或启用裁剪的环境中，请显式保留仅通过反射访问的类型和构造函数。

`ObjectPool<T>` 构造函数的第二个参数是 `onAllocate`。建议用命名参数 `reset:` 指定归还时的重置逻辑。对象拥有资源时，另用 `onDiscard:` 处理永久丢弃。

## 作用域租约

`ObjectPool<T>.Rent(out T)` 和 `SafeObjectPool<T>.Rent(out T)` 都返回 `PoolLease<T>`，借用和归还会执行池配置的生命周期钩子。

**方法片段** 文件顶部引入 `System.Collections.Generic` 和 `YLFramework.Pooling`。下例独立建池，在业务失败时丢弃本次借用并向上传播异常。

```csharp
using var pool = new ObjectPool<List<int>>(() => new List<int>(), reset: items => items.Clear());
using (var rental = pool.Rent(out var items))
{
    try
    {
        items.Add(1);
        // 在作用域内使用，不把 items 保存到字段、回调或异步任务。
    }
    catch
    {
        rental.Discard(); // 由 owner 判断是否不再适合缓存，仍执行清理。
        throw;
    }
} // 正常 Dispose 尝试缓存；已 Discard 时不重复清理。
```

- `Dispose()` 正常回收，`Discard()` 清理后永久丢弃；两者消费同一个借用代次。复制件、默认租约、重复及旧代次调用不能结束新借用，失败清理也不重放。
- 有效租约必须通过租约结束，不能用 `Recycle(item)` 或 `Discard(item)` 绕过代次。租约保留原池，原池关闭后晚结束仍清理但不缓存。
- 工厂返回 null 时输出 null 和默认租约，它可安全结束，不表示取得了有效对象。代次耗尽不回绕，会隔离该对象并报错。
- 租约是 readonly struct，不逐次创建租约类实例；转存为 `IDisposable` 会装箱，闭包/异步捕获有各自成本，实际分配以对应环境测量为准。
- 租约不阻止原始引用逃逸或结束后继续写入，也不提供线程安全，不替代 Action/Audio/Resource 的领域句柄。
- 直接丢弃框架池的 `Rent` 返回值（包括 `_ =`）会触发 [YL0011](Attributes.md#yl0011)。请用 `using`、保存租约或明确移交责任。没有警告也要确认所有退出路径都会归还。

## 生命周期与回收约束

- 工厂必须提供独占的新引用，不能反复返回同一对象或借用其他池对象。工厂返回 null 不缓存；`TryAllocate` 返回 false，但工厂/回调异常仍传播。
- 无论是新建还是从缓存取出，取得钩子成功后才会交付对象。池按引用身份判断归属，不调用业务对象的 `Equals` 或 `GetHashCode`。
- `Recycle` 的返回值**只表示是否进入空闲缓存**。满池或关闭后返回 false 也已完成归还，不得重试或继续使用。null、重复归还或同一对象在处理期间再次归还都不会重复清理。归还外来对象会抛出异常，不执行重置。
- `SafeObjectPool<T>` 在 `OnAllocate` 前将 `IsRecycled` 设为 false，在 `OnRecycle` 前设为 true。不要手动修改该标记，修改它不能改变对象的池归属。
- 取得/reset 错误保留根因，永久清理仍尽力执行；附加清理错误聚合报告。失败隔离只保证不复用污染对象，不等于领域资源必然释放成功。
- `Clear` 和缩容先摘除/退休空闲快照，再逐项尝试永久清理，最后聚合异常，不再 reset。Clear 回调中新归还的缓存保留；`Clear(callback)` 的附加快照回调也逐项尝试。
- `Dispose` 先关闭，禁止取得/预热，不主动清理借出对象。晚归还原池仍清理但不缓存；Safe 新单例拒绝旧池借用，原池 Dispose 不会关闭新单例。
- `EasyEvent`、`BindableProperty<T>` 和 `Fsm<TStateId>` 的便利归还入口记录借出时的 Safe 池。原池关闭后归还不会创建新池。通过 `Rent` 取得的对象只能用本次租约归还，直接构造的对象不可归还。
- 普通池不会自动清零字段、调用对象的 `Dispose` 或判断 Unity 对象是否已销毁。请串行使用。只有 `Rent` 的租约会检查借用代次。使用 `Allocate` 时，对象再次借出后，池无法区分新旧调用方持有的同一引用。
- 空闲缓存持有对象的强引用。池不会替调用方保活已借出的对象，遗失引用也不会自动触发归还。

## 容量与会话

- `ObjectPool<T>` 的 `MaxPoolSize` 默认值为 20，限制空闲对象数量。`-1` 表示不限，`0` 禁用缓存，小于 `-1` 抛出异常且不改变原设置。设为 `0` 会清理闲置对象，不中断借用。此时仍能取得对象，归还时执行重置和永久清理。普通池默认 FIFO，集合池使用 LIFO。
- `Prewarm(count, mode)` 把空闲数补到目标值，受数量上限限制。`count` 非正时不补齐。`Recycle` 模式执行重置，`Raw` 模式跳过取得与重置钩子，Safe 池仍会设置空闲标记。工厂返回 null 时跳过该次创建，后续失败不会回滚已缓存的对象。
- `SafeObjectPool<T>.Init(maxSize, initialCount)` 先设置上限再预热。`Init(0, 25)` 不缓存也不预热，`Init(-1, 25)` 则按不限容量把空闲数补到 25。

### 集合容量

`ListPool<T>` 和 `DictionaryPool<TKey,TValue>` 的 `Allocate`、`Rent` 保证所请求的最小容量。负容量在借用前被拒绝。只归还从本池借出的集合，不接纳外部创建的列表或字典。

- `MaxRetainedCapacity` 限制单个集合可保留的实际槽位数，按封闭泛型类型共享。列表默认 4096，字典默认 8192。`-1` 不限，`0` 只保留实际容量为零的集合，其他负值抛错。要完全禁用缓存，应设 `MaxPoolSize = 0`。
- 归还时先清空元素，再按实际容量决定是否保留。字典实际槽位数可能大于请求的元素数。降低容量阈值会清理闲置缓存，不打断在用集合。
- 作用域内可用 `using var rental = ListPool<int>.Rent(out var items, capacity: 32);`。由租约归还，需永久丢弃时调用 `rental.Discard()`。

### 会话结束

进入新 Play 会话时清空集合池的闲置缓存并关闭上一会话的 Safe 单例。上一会话借出的集合晚归还时仍会清空，但不能进入新缓存。手动调用 `Clear()` 只清闲置对象，当前借用仍能正常归还。显式创建的实例池由创建者清理。会话重置会逐项尝试清理并汇总异常，失败时不会开放新工作。

## 领域边界

- `LoadViewArgs` 由 Core 在指定读取窗口交付和归还。Module、Model、映射属性及普通计时任务不会自动进入通用池。计时任务的显式复用见 [ReusableTimer](Timing.md#显式复用与收集)。
- Action 由执行器安排回收，详情见 [动作生命周期](Action.md#生命周期与资源)。请勿把仍在执行或清理中的动作交给通用池。
- 通过 [Resource](Resource.md) 取得的实例须归还给原来的 Scope 或 Lease。普通 GameObject 池不接管 Prefab 或 Bundle 租约。

## GameObject 实例池

仅在 Unity 主线程、运行期使用。宿主路径为 `YLFramework/Pool/GameObjectPool`，宿主根会跨场景保留。用 `InitOneGoData` 预热或接纳已有实例。`Allocate(key, parent)` 在空池返回 null，不会自动加载或创建 Prefab。`GetCachedCount(key)` 查询不会创建桶。通过 `Recycle` 归还，`Clear` 或 `ClearAll` 清理缓存。归还的对象停用并挂在失活的桶根下。取得时先设置最终父节点，再激活。`parent == null` 时对象移到当前活动场景，显式指定父节点则跟随其场景。父节点未激活时仅设置 `activeSelf = true`。

**方法片段** 文件顶部引入 `System`、`UnityEngine` 和 `YLFramework.Pooling`。在主线程传入 `GameObject projectilePrefab`、`Transform projectileRoot` 和同步回调 `Action<GameObject> useProjectile`。示例独占 `Projectile` 键，回调只借用实例，方法结束时清理该桶。

```csharp
var pool = GameObjectPool.Instance;
pool.InitOneGoData("Projectile", maxCapacity: 32, prefab: projectilePrefab, defaultQuantity: 8);
try
{
    var instance = pool.Allocate("Projectile", projectileRoot);
    if (instance != null)
    {
        try
        {
            useProjectile(instance);
        }
        finally
        {
            pool.Recycle("Projectile", instance);
        }
    }
}
finally
{
    pool.Clear("Projectile");
}
```

- GameObject 池限制存活的空闲实例数量，`-1` 不限，`0` 禁用缓存，其他负数抛错。借出数量不受此限。缩容时按 FIFO 顺序移除多余的空闲实例。取得时跳过已销毁的对象，池不会定时扫描或按闲置时长淘汰。
- Prefab 初始化按目标空闲数补齐，受已校验的容量限制；在 inactive 缓存根下 Instantiate，不因预热激活对象，不保存 Prefab 引用。非法 key、负预热数、目标超容量、缺少需要的 Prefab 均在修改桶前抛错。
- 数组初始化以数组长度为目标缓存总量。null、重复引用和已空闲实例不占新增名额，也不会被误销毁。超出目标的未登记对象或本桶借出对象会被销毁。调用前先整体校验参数和归属，生命周期回调的副作用不会自动回滚。
- `Recycle(key, obj)` 可接管未登记的场景实例，拒绝 Prefab 资产、缓存根、池宿主及本桶根祖先。首次接管确定归属；跨 key/宿主抛 `InvalidOperationException` 且不修改对象。`Recycle(obj)` 对已登记对象按原 key 路由，只有首次接管使用 `name`，后续改名不改变身份。
- 同实例 Idle/Allocating/Returning/Retired 时不重复归还。激活、停用和父节点回调后复核桶生命周期、对象存活、层级及容量，不把半转换对象发布为空闲或交付到已关闭桶。任意桶的缓存根及后代不能作为 Allocate 的 parent；初始化层级回调不能重入创建同一 Data/key，Clear 可取消在建桶。
- `Clear/ClearAll` 先摘桶再销毁空闲实例及桶根，不主动销毁借出实例；同 key 重建有新生命周期，旧借出对象晚归还到原宿主/key时只销毁，不能进入新桶。内部退休先于停用/Destroy，拒绝同帧待销毁对象重入。宿主销毁和新 Play 会话关闭旧桶；Data 归还原 Safe owner，不静态转接到新池。
- GO 的 bool 同样仅表示是否缓存，满池/旧桶晚归还的 false 已消费引用。原始旧别名不区分租用代次，归还后禁止保留引用；失活缓存实例和根不得由外部激活、改层级或挂载其他对象。调用方外部 `Destroy` 的同帧排队状态无法被通用池预知，fake-null 后会剔除。
- Unity 的 OnEnable/OnDisable 等消息异常由引擎记录，通常不从 SetActive 传播；池维持自己的状态但不承诺自动修复组件业务状态。直接向池传播的 API 异常会隔离/销毁当前实例；批量清理尽力处理后聚合错误。
- `GameObjectPoolData.RootTransform` 只读。`PoolQueue` 扫描存活实例并创建快照，`Count` 扫描取得精确的存活数量，二者都是 O(n)。通过 `MaxCapacity` 调整容量。独立创建的 Data 由创建者用 `Init` 和 `OnRecycle` 管理根节点，借出的 Data 须归还原池。
- 数组入口为显式三参数 `InitOneGoData(key, capacity, gameObjects)` 或两参数 `InitOneGoData(key, gameObjects)`；容量/Prefab 入口使用前述命名参数，避免误选重载。

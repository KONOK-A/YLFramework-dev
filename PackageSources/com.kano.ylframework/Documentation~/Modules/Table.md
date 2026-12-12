# 数据表与索引（Table）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

## 作用

轻量通用数据表与多值索引基础设施：

- `Table<TDataItem>`：数据表抽象基类，统一 `Add` / `Remove` / `Clear` / `Dispose` / 枚举入口，具体存储与索引由子类钩子维护；
- `TableIndex<TKey, TDataItem>`：按键查询的索引，同一键支持多个数据项。

定位边界：不做 ORM / Database / DataFrame / SQL / LINQ Provider / 响应式表 / ECS 存储。集合过滤、投影、排序等交给 LINQ。

## 位置

- 运行时：[`Runtime/Utilities/Table/`](../../Runtime/Utilities/Table/)
- `Table.cs`：数据表基类；`TableIndex.cs`：键索引。
- namespace：`YLFramework.Tables`；程序集：`YLFramework.Runtime`。
- 按需 `new` 子类或 `TableIndex`，由调用方负责 `Clear` / `Dispose`；无需 Module、Manager、组件挂载或公共 Root。

## 用法

```csharp
using System.Collections.Generic;
using YLFramework.Tables;

using var index = new TableIndex<int, string>(text => text.Length);
index.Add("cat");
index.Add("dog");
var snapshot = index.Get(3);
var buffer = new List<string>(8);
int copied = index.CopyTo(3, buffer);
index.Remove("cat");
index.Clear(); // 清空并归还列表，index 本身仍可继续使用。
```

## 数据表基类

`Table<TDataItem>` 由子类提供存储和钩子：

| 成员 | 语义 |
|---|---|
| `Add(item)` | 转发到 `OnAdd`；基类不校验 null、不去重，是否允许重复由子类存储决定 |
| `Remove(item)` | 转发到 `OnRemove`；不存在的项如何处理由子类决定 |
| `Clear()` | 转发到 `OnClear`；只清数据，实例可以继续使用 |
| `Dispose()` | 转发到 `OnDispose`；基类不跟踪释放状态，每次调用都会触发钩子（不做幂等保护），子类钩子应自行幂等 |
| `Count` | 默认按枚举计数（O(n)），virtual，子类可用自有存储覆写 |
| `GetEnumerator()` | 枚举入口，枚举内容由子类存储决定 |

所有权：

- `Table` 基类没有自有存储，**不自动释放 `TDataItem`**；默认由创建者管理数据项。子类若在钩子中接管资源清理，应单独声明其所有权约定。
- `Clear` = 清空、可复用；`Dispose` = 由子类决定销毁语义，且可重复触发。
- Dispose 后是否还能继续使用由子类决定。独立的 `TableIndex` 在释放后拒绝继续操作；它不是 `Table` 的派生类。
- 回调异常：`OnAdd`/`OnRemove`/`OnClear`/`OnDispose` 抛出的异常原样传播给调用方；基类不捕获、不回滚，异常前已产生的子类副作用保留，写入顺序由子类负责。

## 多值索引

`TableIndex<TKey,TDataItem>` 可直接构造，不是 Table 的派生类型。

- 同 key 多值（multi-set）：同一键可关联多个数据项，**允许重复项**（同一个 item 重复 Add 会出现两次，不去重、不抛异常），保持添加顺序。
- 键由构造函数传入的选择器在 `Add`/`Remove` 时实时计算，索引不缓存键。
- **mutable key 契约**：索引期间用于生成键的值必须保持稳定；若 item 的键属性发生变化，必须先按原状态 `Remove`，再修改并重新 `Add`。否则 `Remove` 按新键查找而旧索引项残留。
- `Add(item)`：按键追加；键不存在时从 `ListPool` 租用列表。
- `Remove(item)`：返回 `bool`；键或项不存在返回 false、不抛异常；移除后列表为空会立即删除该键并把列表归还 `ListPool`。
- `Get(key)` 返回独立的浅拷贝，缺失键返回空数组。命中时按原顺序复制，保留重复项。
- `Clear()`：归还全部列表后清空字典；可重复调用、不重复回收；清空后可继续使用。
- `Dispose()`：幂等；归还全部列表与字典；释放后所有查询与修改均抛 `ObjectDisposedException`。
- null 键（引用类型 null / `Nullable` 无值）不受支持：在字典操作前抛出带明确消息的 `ArgumentNullException`；空字符串、值类型 default 键合法。
- keySelector 重入：选择器是用户委托。选择器内 `Add`/`Remove`/`Clear` 会先按调用顺序完成（外层操作随后继续）；选择器内 `Dispose` 索引会在返回后 fail-fast 抛 `ObjectDisposedException`，不会出现 NRE。

### 查询与迁移

- `TableIndex.Dictionary` 已移除。键数量使用 `KeyCount`，存在性检查使用 `ContainsKey(key)`，枚举键使用 `GetKeys()` 返回的独立数组。不同键的顺序不作保证。
- `Get(key)` 取得的集合可以跨帧保留，清空或释放索引后依然有效。集合中的引用类型元素仍是原实例。
- 高频查询用 `CopyTo(key, destination)` 覆盖调用方提供的 `List<TDataItem>`，返回复制数量。未命中时清空列表，参数校验或查找失败则保留原内容。提前预留足够容量可避免扩容。
- `Table<TDataItem>.Update()` 原本没有实现，旧调用直接移除。更新索引仍须按旧键移除再按新键添加。

## 依赖

- [Pool](Pool.md)：`ListPool<T>` 与 `DictionaryPool<TKey, TValue>` 在 Clear / Dispose 时归还，仅管理容器，不释放数据项。
- Table 提供数据项与多值索引，不替代 [SerializedDictionary](Serialization.md) 的 Unity 字段序列化，也不接管 Resource 的加载、租约或缓存策略。

## 已知限制

- `Table` 不自动维护索引，新增子类必须在 4 个钩子中同步维护，遗漏会导致索引不一致。
- 基类不提供全局重入保护/回滚：Hook 内再次操作、枚举期间修改按底层存储语义表现；异常前副作用保留，由子类负责写入顺序。
- `TableIndex` 不缓存键：数据项键属性变更后，`Remove` 无法定位旧索引项，会留下陈旧数据（契约见上）。
- 非线程安全，不支持多线程 / Job 访问。

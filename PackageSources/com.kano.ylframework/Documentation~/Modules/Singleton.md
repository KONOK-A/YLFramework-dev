# 单例（Singleton）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` |
| 程序集 | `YLFramework.Runtime` |
| 命名空间 | `YLFramework.Singletons` |
| 初始化 | 首次访问 `Instance` 时查找或创建实例。Unity 对象的加载和销毁在主线程执行。 |
| 生命周期与释放 | 由拥有者清理业务资源并按单例类型释放。Prefab 单例的 `Dispose()` 会销毁整个宿主对象。 |

## 作用

提供多种单例形态：普通 C# 单例、MonoBehaviour 单例（跨场景保留 / 可替换）、以及从 Prefab 或 ScriptableObject 资产创建的单例访问属性，覆盖纯逻辑对象与 Unity 对象两类场景。

## 位置

- 运行时：[`Runtime/Foundation/Singleton/`](../../Runtime/Foundation/Singleton/)。
- `Plain/`：普通 C# 单例与访问属性（`Singleton<T>`、`SingletonProperty<T>`）。
- `Mono/`：MonoBehaviour 单例与访问属性、路径特性（`MonoSingleton<T>`、`MonoSingletonProperty<T>`、`MonoSingletonPathAttribute`、`PersistentMonoSingleton<T>`、`ReplaceableMonoSingleton<T>`）。
- `Asset/`：Prefab / ScriptableObject 单例访问属性（`PrefabSingletonProperty<T>`、`ScriptableSingletonProperty<T>`）。
- `Internal/`：`SingletonCreator` 内部创建逻辑与 `SingletonSessionState` 会话状态重置。

Unity 对象的访问、创建、加载和销毁在主线程执行。

## 主要功能

- 普通单例 `Singleton<T>`：实现 `ISingleton` 的 C# 单例基类；`Instance` 懒创建，`OnSingletonInit` 只在新实例创建时调用一次。
- MonoBehaviour 单例 `MonoSingleton<T>`：支持 DontDestroyOnLoad 与运行时层级路径（`MonoSingletonPathAttribute`）。
- `PersistentMonoSingleton<T>`：场景中重复时保留先创建者；`ReplaceableMonoSingleton<T>`：保留后创建者。
- 懒加载访问属性：`SingletonProperty<T>`、`MonoSingletonProperty<T>`；`Singleton<T>` / `MonoSingleton<T>` 的 `Instance` 分别委托给对应访问属性，共享同一个 T 的缓存。
- `PrefabSingletonProperty<T>` 优先采用场景组件，找不到时才加载并克隆预制体。`ScriptableSingletonProperty<T>` 加载 ScriptableObject 资产。两者默认按类型名从 Resources 加载，可通过 `InstanceWithLoader` 替换加载方式。
- 生命周期回调为 `ISingleton.OnSingletonInit()`。各类单例的释放范围见[生命周期与重复实例](#生命周期与重复实例)。

## 用法

**完整示例** 保存为 `SessionCache.cs`。在没有其他使用者的环境中调用 `SessionCache.Check()`。它确认初始化和缓存身份后返回 true，退出时清除该类型的单例缓存。

```csharp
using YLFramework.Singletons;

public sealed class SessionCache : Singleton<SessionCache>
{
    private SessionCache() { }
    public bool Ready { get; private set; }

    public override void OnSingletonInit() => Ready = true;

    public static bool Check()
    {
        var cache = Instance;
        try
        {
            return cache.Ready && TryGetInstance(out var sameCache) &&
                ReferenceEquals(cache, sameCache);
        }
        finally
        {
            cache.Dispose();
        }
    }
}
```

普通单例构造期间递归访问同一类型的 `Instance` 会抛出 `InvalidOperationException`。在 `OnSingletonInit` 中，同一线程再次访问 `Instance` 会得到正在初始化的对象。`HasInstance` 和 `TryGetInstance` 只报告初始化成功的实例。初始化失败后可重试，旧实例重复调用 `Dispose()` 不会清除新实例。

普通单例需要无参构造，public / private / protected 均可；示例用 private 防止业务直接构造。资源清理、事件注销等责任应由业务显式完成，`SingletonProperty<T>.Dispose()` 不会调用实例的清理回调。

## 便利 API

- `HasInstance`：当前是否已持有实例（不会触发查找 / 创建 / 加载）。
- `TryGetInstance(out T instance)`：尝试获取已持有的实例（不会触发查找 / 创建 / 加载）。
- 上述两个 API 在 `Singleton<T>`、`MonoSingleton<T>`、`SingletonProperty<T>`、`MonoSingletonProperty<T>`、`PrefabSingletonProperty<T>`、`ScriptableSingletonProperty<T>`、`PersistentMonoSingleton<T>`、`ReplaceableMonoSingleton<T>` 上命名与语义一致。

## 生命周期与重复实例

- `MonoSingleton<T>`：重复实例不会被自动销毁。`Instance` 在查找时警告并稳定采用其中一个实例；需要保留先创建者用 `PersistentMonoSingleton`，需要后创建者替换用 `ReplaceableMonoSingleton`。`OnDestroy` 只清理自己持有的缓存，不会误清新实例；`Dispose()` 会立即清缓存并排除待销毁宿主，同帧再次访问可重建。外部直接调用 `Destroy` 则需等 Unity 实际销毁，同帧仍可能取得待销毁对象。
- `MonoSingletonProperty<T>.Dispose(false)` 只清缓存，保留场景对象。下次访问若再次采用该组件，会重新执行 `OnSingletonInit`。
- **Prefab 单例会销毁整个宿主对象。** `PrefabSingletonProperty<T>.Instance` 缓存未命中时，按 Instance ID 顺序查找活动场景对象上的 `T`，跳过已处置且待销毁的实例。找到后直接采用，连 `InstanceWithLoader` 传入的加载器也不会执行。只有加载并克隆预制体的分支会主动调用 `DontDestroyOnLoad`。
- 对 `PrefabSingletonProperty<T>` 调用 `Dispose()` 会清空缓存并销毁 `instance.gameObject`，包括同一对象上的其他组件及子物体。场景中预先放置的实例也遵循此规则，请使用可独立销毁的宿主。同一帧内多次释放再获取时，查找会跳过此前由该单例入口标记为待销毁的所有宿主。
- 退出保护：`OnApplicationQuit` 与 `Application.quitting` 会标记退出状态，退出过程中 `Instance` 不再创建新的 MonoBehaviour / Prefab 单例；标记在下一次进入 Play 时自动重置。
- `PersistentMonoSingleton<T>`：保留先创建者，后创建者在 `Awake` 中自杀；被 `Instance` 提前认领的实例在 `Awake` 时仍会 DontDestroyOnLoad。
- `ReplaceableMonoSingleton<T>`：保留后创建者；替换在 `Awake` 中同步完成，`Instance` 立即切换到新实例；同一帧内多个实例通过内部序号决胜。
- `ScriptableSingletonProperty<T>.Dispose()`：仅当资产由默认 Resources 加载方式载入时才调用 `Resources.UnloadAsset`；自定义 loader 载入的资产由调用方自行管理。

## Play 会话与 Domain Reload

- 每次进入 Play 时（`RuntimeInitializeLoadType.SubsystemRegistration`），重置各类 Singleton 缓存、Replaceable 创建序号、资产加载警告和退出标记；Prefab / Scriptable loader 恢复默认 Resources 方式。Mono 的已处置集合仅移除已销毁占位，仍存活的已退休宿主继续排除，避免重新认领。关闭 Domain Reload 时也执行这些重置。
- `InstanceWithLoader` 属于单次 Play Session 的运行期配置：每个 Play Session 需重新调用。这是与 Domain Reload enabled 行为对齐的有意设计。
- 静态重置注册表属于进程级状态，不随 Play Session 清空。清缓存不等于 Dispose 旧业务对象，不替代其资源清理。

## 依赖

- 使用 UnityEngine 与 Foundation 内的会话机制，不反向依赖 Core、Systems、Utilities 或框架根宿主；同一 Runtime 不等于取消这条源码边界。

## 备注

### 普通 Mono 单例的宿主与常驻

`MonoSingleton<T>.Instance` 默认调用 `MonoSingletonProperty<T>.GetInstance(persistent: false)`。缓存未命中时先查找场景中的可用组件，找不到时才按下表创建宿主。`MonoSingletonPathAttribute` 指定场景层级路径，例如 `YLFramework/Pool/GameObjectPool`，与 Resources 地址和 ResourceSystem 无关。

| 路径特性 | 默认访问时的行为 |
| --- | --- |
| 未声明 | 新建以类型名命名的顶层对象，默认随场景卸载。 |
| 声明了特性，路径为 null 或空字符串 | 新建名为 `<类型名> Singleton` 的顶层对象，`IsDontDestroy` 为 true 时常驻。 |
| 指定了层级路径 | 复用已有节点，按需补建缺失节点。`IsDontDestroy` 只作用于新建的路径根，不改变已有父节点。 |

特性的 `isDontDestroy` 参数默认为 `true`。若希望在 Play 时将采用或创建的顶层实例设为常驻，可在首次访问时调用 `MonoSingletonProperty<T>.GetInstance(persistent: true)`。此参数不会提升子节点，也不会改变已缓存实例的归属。

### 加载与类型限制

- `InstanceWithLoader` 替换静态 loader，只作用于后续创建；已有实例不会被替换。
- Prefab / Scriptable 加载失败（loader 返回 null 或找不到资源）返回 null 并输出一次警告；loader 抛出的异常不会被吞掉，替换 loader 后可重试；loader 内重入 `Instance` 不会递归创建。
- Prefab 缺少目标组件时会销毁已实例化的克隆，不留下半初始化对象。
- 普通单例也不保证线程安全。反射构造与资产加载不自动提供 IL2CPP 裁剪保留，使用方按实际创建路径保留必要类型与构造函数。

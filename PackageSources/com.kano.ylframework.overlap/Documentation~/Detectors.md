# 持续检测与作者工具

> [手册首页](README.md) · [Query 合同](Queries.md) · [二维几何](Geometry2D.md) · [三维几何](Geometry3D.md)

`OverlapDetector2D` / `OverlapDetector3D` 在自身所属的真实物理场景中持续观测，并只对完整快照提交接触差分。它们不是 Cast 控制器，也不会驱动物体移动。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | `com.kano.ylframework.overlap` 依赖 `com.kano.ylframework`、`com.unity.modules.physics` 和 `com.unity.modules.physics2d`，无需其他选装包。 |
| 程序集 | 业务 asmdef 直接引用 `YLFramework.Overlap`。Unity 自动加载 `YLFramework.Overlap.Editor` 中的内置 Inspector。 |
| 命名空间 | `YLFramework.Overlap` |
| 初始化 | 配置局部形状和过滤器后启用组件。默认随启用启动，手动模式须调用 `Sample()`。 |
| 生命周期与释放 | 业务方调用 `Stop()` 或禁用组件，Detector 释放接触和自有 Workspace。订阅方解除自己的事件监听。 |

## 配置局部 Union

添加对应 Detector，在 Inspector 的「几何」中展开「局部形状并集」，再到「过滤」设置接触过滤条件。也可用对应 shape 工厂构造局部数值，再赋值 `new OverlapComposite2D(localShapes)` / `new OverlapComposite3D(localShapes)` 给 `Composite`。

**完整示例** 将以下代码保存为 `CircleDetection.cs`。在主线程传入已启用的二维 Detector 和目标层，配置一次并立即手动采样。

```csharp refs=YLFramework.Overlap
using UnityEngine;
using YLFramework.Overlap;

public static class CircleDetection
{
    public static OverlapSampleResult<OverlapQueryResult2D> StartAndSample(
        OverlapDetector2D detector, LayerMask targetLayers)
    {
        if (!detector || !detector.isActiveAndEnabled)
        {
            return default;
        }

        detector.Composite = new OverlapComposite2D(
            OverlapShape2D.Circle(Vector2.zero, 1f));
        var nativeFilter = new ContactFilter2D { useTriggers = false };
        nativeFilter.SetLayerMask(targetLayers);
        detector.Filter = new OverlapFilter2D(nativeFilter);
        detector.ConfigureCapacity(32, 256, growBuffer: true);
        detector.SamplingMode = OverlapSamplingMode.Manual;
        detector.StartDetection();
        return detector.Sample();
    }
}
```

按[采样与停止](#采样与停止)核对返回值的 `Status`、`HasQuery` 和 `Query`。后续只需调用 `detector.Sample()`，结束时由调用方执行 `detector.Stop()`。Composite 中的形状使用组件所在物体的局部坐标，不能直接填世界中心。

配置复制形状值，不包含 Unity 对象引用或运行状态。共享一个配置不共享缓冲、接触或观察者；单子项也走相同 Union/diff 路径，空 Union 合法。忽略 Collider/root 属于组件及场景或 Prefab instance，不属于共享几何值。

### 变换限制

偏移与 Capsule 球帽中心使用完整 local-to-world 矩阵，包含镜像。Box 可接受非均匀缩放，但变换后各轴必须正交。圆形要求均匀 XY（二维）或 XYZ（三维）缩放，二维体积轴必须仍处于 XY 平面。

奇异变换、旋转叠加非均匀缩放产生的 shear、椭圆/椭球圆形均明确无效，不替换成近似 OBB 或保守 bounds。正交/等尺度检查使用相对 float 容差 `1e-5`。这些配置不提供 compound Cast、任意 polygon overlap 或几何布尔运算。

二维 Sector 与三维 Sector/Cone 的映射、Workspace 预算和目标范围分别见几何页。曲面配置不能绕过相应支持域。

## 采样与停止

默认 `OverlapSamplingMode.Manual`，`runOnEnable=true`。开始运行与发生采样是两件事：

| 入口 / 模式 | 行为 |
| --- | --- |
| `Sample()` | 仅在运行且组件启用时显式采样，返回本轮独立结果 |
| `StartDetection()` | 重新开始检测，要求组件已启用 |
| `Stop()` | 停止调度和显式采样，直至再次启动 |
| `Update` | 使用 scaled delta time，在 Update 回调采样 |
| `FixedUpdate` | 使用 scaled 固定步长，在 FixedUpdate 回调采样 |
| `UnscaledUpdate` | Update 中用 `Time.unscaledDeltaTime`，timeScale 为零仍可采样 |

Frequency 必须有限且大于零，每个引擎回调至多采样一次，不为漏掉的历史间隔补跑多次。FixedUpdate 不承诺暂停时引擎仍发送回调。Stop、禁用和销毁会释放检测器自有曲面 Workspace，池重启后按需重新创建。迁场时的释放取决于是否经过禁用，见[迁场与采样](#迁场与采样)。

`Sample()` 返回 `OverlapSampleResult<OverlapQueryResult2D>` 或 `OverlapSampleResult<OverlapQueryResult3D>`。若只关心完整结束，原来的布尔分支改读 `detector.Sample().IsCompleted`。自动调度可直接忽略返回值。回调抛出的异常继续向调用方传播。

| `Status` | 本轮发生了什么 |
| --- | --- |
| `Skipped` | 停用、已停止、嵌套调用或迁场清理被打断，尚未开始查询。`Query` 为默认值。 |
| `NotCommitted` | 准备失败、查询失效或缓冲截断。保留此前完整的接触基线。 |
| `Interrupted` | 已提交，但 Stop、重配或嵌套采样使通知中断。已发出的 Enter 不会自动重放。 |
| `Completed` | 完整提交并结束通知，包含零命中。 |

`IsCommitted` 对最后两种状态为 true。`HasQuery` 表示本轮是否发起过形状查询。空 Area 可以正常提交空集合而无需形状查询。准备失败时 `HasQuery` 为 false，仍可通过 `Query.InvalidationReason` 了解本次诊断。回调可能清空组件上的 `LastQuery`，要判断刚才的调用请使用返回结果的 `Query`。

## 容量与完整提交

默认初始容量 32、最大 256、自动增长关闭。`ConfigureCapacity(initialCapacity, maxCapacity, growBuffer: true)` 显式启用有界增长；增长后重跑整个 Union，不拼接不同尝试的局部结果。

每个子项以及最终唯一 Union 都必须完整放入容量。原生 raw 恰好填满、过滤或分组后变少仍不能提交。`MayBeTruncated` / `Invalidated` 保留上次完整基线，不将不完整观测变成 Exit。

`LastQuery` 报告最终尝试的唯一 Count、各子项累加 RawCount、Status 和原失效原因。无效子项的尝试也计入累计 raw，Count=0，保留原原因、旧基线，不通知接触。非法序列化配置或不支持的 owner 变换返回 Invalidated 并填写 `ConfigurationError`，不会进入原生查询；属性 setter 参数另行验证。

`LastComplete` 是借用的只读视图，不是历史副本，状态变化后应重新取得。正在分发的回调枚举在嵌套 Stop 时仍安全，但不能把保存的 view 当成永久快照。

刚体分组跨所有子项使用真实 attached body，无 body Collider 独立。不同子项命中同一身份时保留第一个子项的代表，不选择全 Union 的全局最近 Collider。接触顺序由子项顺序和各自原生查询顺序决定，不保证跨进程固定。

## 接触与通知顺序

`Entered` / `Stayed` 的载荷是 `OverlapContact<Collider2D>` 或 `OverlapContact<Collider>`；`Exited` 还携带 `OverlapExitReason`。`EnteredEvent` / `StayedEvent` / `ExitedEvent` 是同样载荷的序列化 UnityEvent，可用于 Inspector 持久绑定。

| Contact 成员 | 含义 |
| --- | --- |
| `Collider` | 本次选择的原始代表 Collider |
| `Target` | 未分组时 Collider，分组时实际 attached body |
| `Identity` / `ColliderInstanceId` | 缓存的身份与 Collider ID，供销毁后通知使用 |
| `Point` | 相对检测器世界位置取得的代表碰撞体最近点。二维 Z 为 0。三维盒、球、胶囊和凸网格使用 `Collider.ClosestPoint`，其他三维类型使用 `bounds.ClosestPoint` 近似，结果可能不在真实形状上。 |

Point 不是法线、穿透深度或连续接触解算。Enter/Stay 更新 Point，Exit 使用最后已提交 Point，即使目标已经销毁。

完整基线在通知前提交；先发旧离开，再发新 Enter，最后发已有 Stay。新接触不会在进入同一个样本中再收到 Stay。

| `OverlapExitReason` | 适用情况 |
| --- | --- |
| `TargetDestroyed` / `TargetDisabled` | 已知目标被销毁/禁用 |
| `FilterChanged` / `Reconfigured` / `Separated` | 完整观测中的其他离开，依相应变更原因区分 |
| `Stopped` | 显式 Stop |
| `Disabled` | Detector 禁用或池归还 |
| `SceneChanged` | Detector 未经过禁用，采样时发现所属 Unity Scene 的 `handle` 已改变 |

### 迁场与采样

二维和三维 Detector 都比较 `gameObject.scene.handle`。即使两个 Unity Scene 共用同一个物理场景，迁移 Detector 后也可能对同一目标先发出原因为 `SceneChanged` 的 `Exited`，再发出 `Entered`。只切换活动场景而未迁移 Detector 不会触发这一判断。

- 迁场经过 `OnDisable` 时，按 `Disabled` 释放旧接触及 Workspace，不会为同一批接触再发一次 `SceneChanged`。宿主销毁时同样不会追加第二次离开通知。
- 迁场未经过禁用时，运行中的 Detector 在下一次 `Sample()` 比较场景标识。默认 Manual 模式下，迁场本身不会刷新 `LastComplete` 或释放旧 Workspace。需要立即更新时，在迁移完成后主动采样。

检测到变化后先释放旧 Workspace 和接触，按 `SceneChanged` 通知离开。若本轮未被打断，可在同一次采样中提交新场景的接触。若退出回调内嵌套采样、重配置或停止后立即重启，外层 `Sample()` 返回 `Skipped`，旧接触仍会释放，下一次有效采样才提交新场景的接触。

### 回调内重入与异常

序列化 UnityEvent 适配先于 C# 观察者执行。一个已经开始的 UnityEvent Invoke 是原子监听批次：其中的持久与 Runtime 监听者针对同一已提交快照完成，不用私有 Unity 反射或第二套事件表模拟逐监听者取消。

Stop/禁用立即改变运行意图，但当前 UnityEvent 批次结束后才清接触并发 Exit，避免旧 Enter/Stay 晚于它自己的 Exit。批次内 stop-then-restart 保留新的运行请求，在旧接触释放后重新观测。

回调中 Stop、禁用、销毁、重配置或嵌套 Sample 会取消旧周期剩余 C# 观察者和后续接触通知，但不取消已经开始的 UnityEvent 批次。生命周期清理仍释放全部已提交接触，即使此前通知中途被打断。

观察者异常 fail-fast 向外传播；已提交状态保持一致，dispatch 标志与缓冲仍完成收尾。业务应按自己的 owner 生命周期精确解除 C# 事件和 Runtime UnityEvent 订阅。

## 二维 Area 输入

`SetAreaPositions(Vector3[])` 复制局部节点链，用完整 owner 矩阵变换；`SetAreaTransforms(Transform[])` 复制节点引用数组，借用节点的实时世界位置，不取得节点生命周期。

每个原相邻对形成世界 XY AABB，链不会自动闭合。缺失 Transform 只跳过它所在的原相邻对，不跨缺口连接；有限的零宽/零高对跳过。空链、单节点或全部退化的链提交完整空结果，并释放原接触。

存在的节点若非有限、变换结果非有限或 bounds 溢出，本轮 Invalidated，不能替换 LastComplete。Area 使用与 Union 相同的容量、分组、generation、ownerScene 和完整提交约束。重新赋值 Composite 切回 Union。

## Inspector 编辑

两个 Detector Inspector 都通过 SerializedObject 编辑配置，支持 Undo 和 Prefab instance override。默认展开「几何」「采样」「过滤」，按需展开「容量与几何预算」和「事件」。

- 二维保存原生 ContactFilter2D 的层、Trigger、深度与法线策略。三维触发器只接受 `Ignore` 和 `Collide`。若配置为 `UseGlobal` 等无效值，请按 Inspector 诊断明确选择合法值。
- 通过脚本设置 `Filter` 后，下一次 `Sample()` 使用更新后的值。
- 二维「几何输入」可选择「局部形状并集」「区域局部坐标」或「区域 Transform 节点」。Area 校验、选中 Gizmos 和相邻节点对预览复用 Runtime 世界 AABB 转换，节点从 Inspector 编辑。
- 非法序列化值保持可见并在查询前拒绝。共享 Prefab asset Inspector 只读，需要编辑时进入 Prefab Mode 或选择 instance，保存由用户明确执行，不自动保存场景。
- 多选时，先统一几何输入或子形状类型，再编辑对应尺寸和节点。二维子形状的中心以及共享同一局部位置字段的三维子形状仍可多选编辑。运行诊断、Handle 和物理预览需要单选实例。

在 Scene 视图中单选检测器实例，拖动子形状的中心手柄可修改其局部位置。与物体的移动轴重叠时，标有「形状中心」的手柄会错开显示，虚线指向实际中心。拖动该手柄只修改形状，使用 Undo 可撤销。锁定 Inspector 后再多选对象，也会暂停手柄操作和预览采样。

选中 Gizmos 复用 Composite 的真实世界转换，不用近似 Transform 数学。子项中心 Handle 使用完整父矩阵，Capsule 两端中心一起移动；不支持的 shear/椭圆有诊断，不画误导线框。

### 运行诊断

「运行状态」在 Play Mode 显示最近查询的状态与原因、`Count`、`RawCount`、已分配缓冲容量和 `LastComplete` 接触数。展开「上次完整目标」可查看借用的只读引用。首次采样前显示「尚无可靠结果」。配置问题也会在编辑模式显示。

仅当 Play Mode 中组件已在运行且当前空闲时，可点击「采样并更新接触」调用 `Sample()`，正常提交接触差分和通知。`MayBeTruncated` 和 `Invalidated` 保留上次完整基线。`RawCount - Count` 包含原始命中重复、过滤与刚体分组造成的差异。

### 显式预览

预览独立于 Runtime 采样，不持久化。选择一个 Union 子项或 Area 原相邻对，提供调用方容量和明确的世界 Cast 方向/距离。轨迹只表示该子项 Cast，不是 compound Cast。

在「编辑器预览」点击「查询预览」或「更新预览」。勾选 `Cast` 时可填写世界方向和距离，二维方向只使用 XY。主动勾选「选中时自动采样」后，可为当前选择定期更新预览。创建 Inspector、展开设置和重绘 Gizmos 都不触发查询。

预览在忽略、分组前后各作一次具有相同原生层、Trigger 和深度策略的观测。可展开「原始候选」查看只读引用。绿色表示有效，橙色可来自几何排除、忽略、刚体分组或无效结果。关闭 Inspector 即释放预览引用和 Workspace。

二维全局 Trigger 抑制会显示为 `TriggerQueriesDisabled`。二维 Sector、三维 Sector/Cone 的 Cast 显示 `UnsupportedCast`。三维曲面在编辑模式显示 `RequiresPlayMode`，仍可编辑几何。圆弧、候选、精度包络和 Workspace 生命周期见相应几何页。

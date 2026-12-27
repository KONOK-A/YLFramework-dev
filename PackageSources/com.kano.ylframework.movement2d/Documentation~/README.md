# 二维移动使用手册

> [包入口](../README.md)

本包包含独立的 Rigidbody2D 角色控制器和路径平台。它们不要求 Root、Module、输入包、Overlap 或状态机；输入读取和业务生命周期由使用工程决定。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | `com.kano.ylframework.movement2d` 依赖 `com.kano.ylframework` 和 `com.unity.modules.physics2d`，无需其他选装包。 |
| 程序集 | 业务 asmdef 按需直接引用 `YLFramework.Character2D`（角色）或 `YLFramework.Platform2D`（路径、平台与乘客），两者可同时引用。 |
| 命名空间 | 角色用 `YLFramework.Character2D`，路径与平台用 `YLFramework.Platform2D`。 |
| 初始化 | 角色启用前准备刚体和碰撞体，在 `FixedUpdate` 提交移动。平台默认在 `Awake` 启动，关闭自动运行后可配置路径再调用 `Run()`。 |
| 生命周期与释放 | 角色停用时恢复重力并清理状态。路径停用保留进度，需要重置时由调用方执行 `Stop()`。订阅方移除自己的运行时监听。 |

## 前置与程序集

自有包来源配置见[安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)，对应资料随该包提供。

两个 Runtime 各自引用主包 `YLFramework.Runtime`，不互相引用。`YLFramework.Movement2D.Editor` 依赖两个 Runtime 和主包 `YLFramework.Editor`，仅在自定义编辑器需要访问其中的类型时引用。

## 角色最小接入

1. 在自己的角色上准备 Rigidbody2D，同一刚体下至少有一个已启用的非 Trigger `BoxCollider2D`、`CircleCollider2D` 或 `CapsuleCollider2D`。允许多个附属 Collider，四向检测可复用同一个 Collider。
2. 添加 `YLFramework.Character2D.CharacterController2D`，先配置重力、地面/墙面/顶部检测和跳跃次数，再启用。
3. 在调用方 `FixedUpdate` 调用 `Move(Vector2 delta)` 或 `MoveHorizontal(float speed)`。接触检查与位移提交都由组件的 `FixedUpdate` 完成，不需要另一套更新驱动。
4. 如需跳跃，开启 `ChecksGround`，根据业务调用 `Jump`，或配对调用 `JumpStart` 与 `JumpEnd`。

**完整示例** 将以下代码保存为 `HorizontalMotion.cs`，挂到场景对象并在 Inspector 中指定角色控制器。启用后沿水平方向提交移动，不读取任何输入设备。

```csharp refs=YLFramework.Character2D
using UnityEngine;
using YLFramework.Character2D;

public sealed class HorizontalMotion : MonoBehaviour
{
    [SerializeField] private CharacterController2D motor;
    [SerializeField] private float speed = 2f;

    private void FixedUpdate()
    {
        if (!motor)
        {
            Debug.LogError("请为 HorizontalMotion 指定角色控制器。", this);
            enabled = false;
            return;
        }

        motor.MoveHorizontal(speed);
    }
}
```

脚本在每次 `FixedUpdate` 排队一次水平位移。两个组件的 `FixedUpdate` 调用顺序会影响请求在哪一步提交。以固定步长 `0.02` 秒、纯水平且无阻挡的情况为例，示例速度 `2` 每步请求 `0.04` 个世界单位。若改为 `0.4`，固定步长 `0.02` 秒和 `0.01` 秒分别请求 `0.008` 和 `0.004` 个世界单位。两种步长连续运行 `0.2` 秒的目标位移都是 `0.08`。

## 移动、跳跃与接触

| API / 数据 | 含义 |
| --- | --- |
| `Move(Vector2 delta)` | 累加本次提交前的世界坐标位移，停用或 Collider 无效时忽略。提交前按地面和墙面规则处理实际位移，两个分量都为零时才跳过 |
| `MoveHorizontal(float speed)` | 累加本步速度请求，刷新接触后乘 `Time.fixedDeltaTime`，开启地面检测且落地时沿地面切线移动 |
| `Jump(float speed)` | 设置竖直初速度并重置观测速度，保留同一步水平输入；受地面检测与 `maxJumpCount` 限制 |
| `JumpStart(speed, jumpAbortSpeedReduction)` | 发起可提前松开的跳跃，负额外减速度按零处理 |
| `JumpEnd()` | 标记松开，后续 FixedUpdate 在仍上升时施加额外减速，不直接清零竖直速度 |
| `ResetSpeedVertical()` | 只归零组件维护的竖直速度，不清空排队位移 |
| `IsGrounded` / `IsTouchingWall` / `IsTouchingCeiling` | 最近接触检测的状态 |
| `GroundInfo` / `WallInfo` / `TopInfo` | 对应检测命中信息 |
| `Velocity` | 提交移动时取可观察的刚体位置差除以固定步长，实际请求位移为零时将观测速度置零 |

组件在同一 `FixedUpdate` 中刷新接触，按地面法线自动旋转（若启用），积分竖直速度，合并水平意图与显式位移，再处理松开跳跃的额外减速。先走后跳和先跳后走都保留同一步的水平移动。

- 只有两个分量都为零才跳过 `Rigidbody2D.MovePosition` 并把观测速度置零。这样更改物理步长不会让低速移动落入固定的位移阈值。
- 非零位移按本轮累计值提交。`Velocity` 根据当前可观测的位置变化计算，碰撞或物理引擎限制仍可能改变实际位移。

`onGroundValueChange`、`onTouchWallValueChange`、`onTopValueChange`、`onVelocityValueChange` 和 `onJumpCountValueChange` 可配置 UnityEvent。值先提交再通知，回调可读取一致状态；回调中禁用等操作会使旧处理流程失效。

### Collider 与重力

运行时增加、移除或替换 Collider 后显式调用 `RefreshColliders()`。组件按世界包围盒极值选择四向检测 Collider；缺失、禁用或变成 Trigger 的结构会停止驱动、归还接管前的刚体重力，并清空旧输入、跳跃与接触。恢复合法结构后仍须显式刷新。

地面检测开启时，空中由组件积分重力并暂时将刚体 `gravityScale` 置零；已有合格下方接触且下降时不再追加下落位移。组件仅在接管时记录当时的刚体重力。落地、关闭地面检测或停用时归还这份重力，未接管时不会覆盖调用方设置。重新启用时重新获取 Collider 和位置起点。不要由另一套控制器同时接管这些值。

Box / Capsule 查询使用本地 size、绝对缩放和独立角度，不重复旋转世界 AABB。斜坡、层碰撞矩阵、负缩放、固定步长及多个物体组合仍须在实际使用场景中验证。

## 世界路径

`Moveable` 位于 `YLFramework.Platform2D`，默认直接设置 Transform 世界位置。Inspector 中先配置 `PositionType`、节点、速度、延迟和运行模式；默认 `runOnAwake=true`，因此自动运行所需数据必须在 Awake 前准备好。需要运行时组装时，先关闭自动运行，再显式配置并 `Run()`。

- `PositionType.Positions` 使用世界坐标；`PositionType.Transforms` 在初始化时读取节点的世界位置快照，不持续追随节点。
- 沿相邻节点总距离插值，支持 `MoveType.PingPong`、`Loop`、`Once`。速度必须有限且大于零，Delay 必须有限且非负。
- `UpdateMode.Normal` 使用 `Time.fixedDeltaTime`，`UnscaledTime` 使用 `Time.fixedUnscaledDeltaTime`，但两者都由 FixedUpdate 驱动。UnscaledTime 不意味着 `timeScale=0` 时引擎仍发送 FixedUpdate。
- 空路径、失效 Transform、NaN/Infinity 或总长度溢出会给出诊断；单点或全重合路径在延迟后定位并停止。
- `Positions` / `Transforms` 是可写路径源，不是运行快照。直接修改列表、节点 Transform 或 `PositionType` 不自动重建当前快照。使用 `AddPosition`、`RemovePosition`、`ClearPosition` 重建，或先 `Stop()` 再 `Run()`。
- 运行中整条换路使用 `SetPath(IReadOnlyList<Vector3> points)` 或 `SetPath(IReadOnlyList<Transform> points)`。例如 `platform.SetPath(new[] { start.position, end.position })`。先校验整条候选路径、速度和延迟，再替换当前来源并从零开始计时。空引用抛出 `ArgumentNullException`，缺失节点、非有限坐标、空列表或不合法的速度与延迟抛出 `ArgumentException`，不会中断原路径。
- `Distance` 和 `Time` 在运行与暂停时使用实际移动的快照。停止后按当前路径源估算。`Time` 不含启动延迟。

## 运行、暂停与事件

| 操作 | 结果 |
| --- | --- |
| `Run()` | 未运行时重建快照并从零计时；对暂停路径调用也会重新开始，运行中调用不重启 |
| `Pause(true)` / `Pause(false)` | 暂停/恢复已经启动的路径，保留进度和延迟；不能把 Stop 后的对象隐式启动 |
| `Stop()` | 清理运行状态和计时，不将对象移回起点；重复 Stop 不再通知 |
| 禁用组件 | 不再收到 FixedUpdate，但不自动 Stop 或重置计时；池归还若要求重新开始，应显式 Stop |

`onStartRun` 表示成功建立路径并标记运行，不表示首个位置已提交。`onMove` 参数是目标世界位置，通知在真正提交前发生；回调中停止、重建路径、禁用或销毁会阻止旧调用栈继续写位置。即使回调内立即重新启用，旧目标也不会提交，下一次推进仍沿用原进度。派生类重写 `OnDisable` 时应调用 `base.OnDisable()`。`onPause` 参数是是否暂停，`onStop` 在清理状态后通知。

## 移动平台与乘客

`MoveablePlatform2D : Moveable` 要求同物体有 `PlatformCatcher2D`。检测器的 `areas` 是局部 `from` / `to` 线段数组，各线段转换为世界坐标后执行 Linecast，不是 Overlap 的 Area 框。`Contacts` 是最近检测列表；`RefreshContacts()` 用于显式刷新。平台移动使用该列表的快照，不在每个乘客搬运时重新检测。

- 平台先提交自己的世界位置，再把本次 XY 位移直接加到乘客 `Rigidbody2D.position`。
- 排除 Trigger、平台自身及其层级内刚体；同一个刚体即使被多个 Area 或 Collider 命中，也只搬运一次。
- 无刚体的 Collider 不作为可携带乘客。平台不依赖 CharacterController2D，也不为乘客额外执行障碍 Cast。
- 如需严格控制检测与移动的先后，使用工程应明确刷新时机；最近检测快照不等于此刻重新观测的接触。
- 乘客 Linecast 使用默认 PhysicsScene2D，每条线段的缓冲上限为 10 个命中，不保证覆盖所有乘客。自动检测在 Update 中按接触变化和限频刷新执行，与平台 FixedUpdate 不保证同步；停用检测器会清空候选。

## 编辑与所有权

派生 `CharacterController2D`、`Moveable` 或 `PlatformCatcher2D` 时，默认 Inspector 保留原有控件，将派生类新增的可见序列化字段列在「扩展字段」。例如，在 `Moveable` 派生类中声明 `[UnityEngine.Header("路线")] public string routeName;`，单选挂有该组件的对象，展开「扩展字段」即可在「路线」小标题下填写名称。原有「路径来源」仍可使用。为派生组件提供自己的 `CustomEditor` 时，Unity 优先使用该编辑器。

- 角色 Inspector 的「移动与跳跃」「接触检测」默认展开，UnityEvent 归入「事件」。打开「运行时显示接触法线与角度」后，播放期间可在 Scene 视图按青绿色地面、橙色墙面、蓝色头顶识别接触。在播放模式展开「运行状态」查看接触、速度、跳跃次数和当前游戏时间窗口内的累计检测次数。
- 在 `Moveable` Inspector 选择「路径来源」并维护节点。路径有效时，列表下方显示节点数和单程距离。选择「世界坐标路径」的「编辑路径」，在 Inspector 列表或 Scene 视图选中同一个编号的节点，即可拖动该节点的位置手柄。在「Transform 路径节点」可将多个 Transform 拖入原生列表。展开列表后用「定位节点」下拉菜单在 Scene 视图查看对应节点的位置。
- 在 `PlatformCatcher2D` Inspector 的「局部检测线段」修改局部起点和终点。点「编辑线段」，在 Inspector 或 Scene 视图选中一个编号的线段，使用它的两个端点手柄。端点跟随 Unity 的移动吸附设置；对象或父级缩放导致变换不可逆时，仍可在 Inspector 输入局部坐标。播放期间展开「最近检测命中」可查看缓存的原始命中顺序和重复项。
- Scene 编辑要求只选中一个对象，同一时刻可编辑一条路径或一组检测线段。点「完成编辑」、更改选中对象、收起列表、切换路径来源或进入播放模式会退出。撤销或重做会清除当前行的选中状态。若仍单选同一个对象，可以直接继续编辑。Scene 拖动保留 Undo 与 Prefab override，可在 Prefab Stage 编辑。
- 在 Scene 视图将光标移到当前对象的标记附近，可查看最近标记的编号。选中要编辑的路径节点时显示该节点编号，选中检测线段时显示「起点」和「终点」。标签靠近视口边缘时会自动调整位置。

场景、Prefab、路径节点和持久 UnityEvent 由使用工程持有。卸载本包不会清除它们，卸载前须处理组件、API、asmdef 与持久绑定引用。框架不接管应用输入、其他移动系统或对象池的业务重置。

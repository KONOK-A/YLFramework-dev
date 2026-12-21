# 扩展工具（Extensions）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

按需使用 Unity、系统类型和数学扩展。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` |
| 程序集 | `YLFramework.Runtime`。直接使用 uGUI 控件时另引 `UnityEngine.UI`。 |
| 命名空间 | `YLFramework.Extensions`。字符串显示工具和层掩码工具分别在 `YLFramework.Utilities`、`YLFramework.Foundation`。 |
| 初始化 | 引入所需命名空间后直接调用。Unity 对象操作在主线程执行。 |
| 生命周期与释放 | 扩展不会代管返回的对象、截图纹理或文件，调用方按用途释放。 |

## 位置

- [扩展源码](../../Runtime/Utilities/Extensions/)
- `Unity/`：GameObject、Component、Transform、Camera、Animator、物理、场景、颜色与 UI 等扩展。
- `System/`：字符串、IO、集合、托管对象、反射与 Type 等扩展。
- `Math/`：`MathExtension`、`VectorExtension`。
- `Utilities/`：`RandomUtility`。
- 字节与进度显示：[`Runtime/Utilities/StringTools.cs`](../../Runtime/Utilities/StringTools.cs)，namespace `YLFramework.Utilities`，归 Runtime。
- 共用成员判断：[`Runtime/Foundation/Utilities/LayerMaskUtility.cs`](../../Runtime/Foundation/Utilities/LayerMaskUtility.cs)，namespace `YLFramework.Foundation`，供物理 Listener 与 Runtime 包装扩展使用。

## 主要功能

- Unity：显示隐藏、父子层级、位置/旋转/缩放链式设置、组件获取与自动添加、销毁、位置同步、相机截图、颜色与 UI alpha/fill。
- System：字符串解析与清洗、路径/目录/文件操作、集合遍历与字典合并、托管引用判空、反射与 Attribute 查询。
- 数学：随机取项、角度/弧度换算、三角函数、方向与距离换算。

## 用法

**方法片段** 引入 `UnityEngine` 和 `YLFramework.Extensions`，在普通方法中设置第 0 层并解析整数。

```csharp
LayerMask mask = 0;
mask.Set(0, true); // 使用层号，不要求额外的层名配置。
int count = "12".ToInt(defaultValue: 0);
```

Unity 对象操作仍遵循原生主线程与生命周期规则；扩展方法不自动接入 Module，也不为调用方管理返回的对象或贴图。

在 [GameObject](../../Runtime/Utilities/Extensions/Unity/GameObjectExtension.cs) 或 [Component](../../Runtime/Utilities/Extensions/Unity/ComponentExtension.cs) 上调用 `AddChild(child, placeLast: true)`，会把已有的 `Transform child` 挂到该对象下并排在同级末尾。传 `placeLast: false` 则排在开头。两种调用均保留子对象的世界变换，并返回调用方自身。

## 关键约定

### Unity 对象判空

- 模块内对 UnityEngine.Object 的判空统一使用 Unity 的 `== null` 语义：已被 Destroy 的对象视为空。
- `DestroySelfGracefully` / `DestroySelfWithDelayGracefully` / `DestroyGameObjGracefully` 会跳过 null 与已销毁对象；非 Gracefully 版本不做判空。
- `SystemObjectExtension.IsNull / IsNotNull` 是**托管引用判空**，不能识别 Unity fake-null；判断 Unity 对象请直接写 `obj == null`。
- `ObjectExtension.IsDestroy` 对 null / 已销毁 Unity 对象返回 true；对存活 GameObject / Component 返回 false，与托管引用判空不合并。
- `ObjectExtension.InstantiateWithParent(Component parent, ...)` 把已销毁的 parent 视为 null（挂到场景根）；`Transform` 重载本身接受 null。

### 区域格式

- `ToInt / ToLong / ToFloat / ToDateTime` 使用当前 Culture 解析，失败返回默认值；机器数据调用方需自行固定 Culture。
- `HtmlColorExtensions.HtmlStringToColor` 基于 `ColorUtility`，与 Culture 无关。
- `StringTools.FormatByte(long)` 使用当前 Culture 的人类显示、1024 进制及 b/kb/mb/gb/tb 后缀；TB 以上继续以 tb 显示，最大 long 不返回空文本。小于 1024 的值按有符号 b 显示，不作为机器解析格式。

### 文件与路径

- 路径拼接、文件名、扩展名、目录名都委托 `System.IO.Path`，遵循当前运行平台的路径规则，不跨平台自动转换路径文本。
- `CreateDirIfNotExists` 幂等；`DeleteDirIfExists` 不存在时为空操作；`EmptyDirIfExists` 会清空已有目录，目录不存在时会直接创建。
- IO 异常向上抛出，不吞掉。

### 数学与向量

- `float.Lerp(a, b)` 的 `self` 是插值系数 t，会被 clamp 到 0~1。
- [MathExtension](../../Runtime/Utilities/Extensions/Math/MathExtension.cs) 用 `RadiansToDirection2D` 把弧度转为 XY 平面单位方向，用 `ToRadians` 读取相对正 X 轴的有符号弧度（−π 到 π）。例如 `(Mathf.PI / 2f).RadiansToDirection2D()` 指向正 Y 轴。按度数计算时用 `AngleToDirection2D` 和 `ToAngle`。
- 零向量 `normalized` 返回零向量，`ToAngle` 和 `ToRadians` 对零向量返回 0。
- `Abs(int)` 的返回类型为 `float`，需要整型结果时不要假定它返回 int。

### 随机与层掩码

- `RandomUtility` 使用 `UnityEngine.Random` 全局随机状态；`Percent(p)` 中 p≤0 恒为 false、p≥1 恒为 true；`Choose` 空数组抛异常。
- `Percent` 对分数百分比向上离散；`RandomExtensions.Random` 先用 `Mathf.RoundToInt` 离散到百分比，再用 1..100 的整数判定。两者不是同一算法，端点是否推进全局 RNG 状态也不同。
- Foundation `LayerMaskUtility.Contains` 与 `IsInLayerMask` 共用严格 0..31 成员判断；非法层号及未定义层名返回 false。null 或已销毁 GameObject/Component 的包装返回 false。
- `LayerMaskExtensions.Set` / `PhysicsSetting` / `Physics2DSetting` 非法层号抛 `ArgumentOutOfRangeException`，掩码不变；未定义层名的 Set 同样拒绝。Physics 方法只读取当前矩阵，将已命名且可碰撞的层加入返回掩码，不修改全局碰撞设置。
- `GameObjectExtension.Layer` 仅改自身；`SetLayer` 改自身及默认 `GetComponentsInChildren<Transform>()` 收集的活跃子孙，不改 inactive 子孙。两者层名入口仍沿用未定义层名写入 -1 的 Unity 行为，不与严格掩码 Set 混同。

### 射线、旋转与类型工具

- Ray 的 `MinimumDistance`、两个 `GetClosestPoints` 与 `Distance(Vector3)` 保留**无限直线**用途；最近点参数可为负。距离非负、同向/反向平行均可求一组最近点，零方向视为原点。`DistanceToRay(Vector3)` 才限制射线半轴，投影在原点后方时计算到原点的距离，不能用前述方法承诺半轴最近点。
- `QuaternionExtensions.InverseLerp` 是最短角距离比，不判断 current 是否在 from/to 同一插值弧上，也不 clamp 到 0..1。有限非零四元数先归一化，q/-q 等价；同端点返回 0，角差使用双精度 atan2 差长/和长计算，不用 `Quaternion.Angle` 的小角度死区。零或非有限四元数抛 `ArgumentException`，无法表示为有限 float 的比例抛 `InvalidOperationException`。
- `ParabolicMotionVelocity` 是无阻力、无运动约束、恒定重力的连续解，不是物理运动控制器或原生离散积分的精确落点保证。3D 尊重 `useGravity` 及完整 `Physics.gravity`；2D 尊重 `Physics2D.gravity * gravityScale` 的方向，忽略目标 Z。指定 Y 初速度后选最晚的正到达时间，通常为下落段；零重力有正时间时可作直线求解，零初速度向低处自由落体仍可求解。
- 抛物线不可达、没有正到达时间、零竖直重力且零竖直初速度导致时间无法确定，或所需速度超出有限 float 时抛 `InvalidOperationException`；非有限输入抛 `ArgumentException`，null/已销毁刚体抛 `ArgumentNullException`。`ParabolicMotion` 只在计算成功后写速度，拒绝路径保留已有运动状态；不改重力、drag、constraints 或对象生命周期。
- `GetDelegateDisplayName` 保持 `Name(ArgName,...)` 风格；FullName 不可用时回退到 Name，开放/部分构造泛型也列出泛型参数，移除泛型元数但保留嵌套类型名。null Type 抛 `ArgumentNullException`，不是委托签名反射平台。

### 集合与相机

- [SystemCollectionsExtension](../../Runtime/Utilities/Extensions/System/SystemCollectionsExtension.cs) 的 `IEnumerable.ForEach` 先物化快照，数组输入直接复用原数组。字典 `ForEach<TKey, TValue>` 实时枚举并依次传入键和值，回调须遵守字典的迭代修改限制。反向 List 与带索引遍历保持各自用途。
- 字典 `AddRange<TKey, TValue>` 将条目写入接收字典，默认保留已有值。需要覆盖重复键时传 `isOverride: true`。
- `CaptureCamera` 同步借用相机，恢复原 `targetTexture` 与 `RenderTexture.active` 并销毁自身临时 RenderTexture；返回 Texture2D 由调用方销毁。rect 须落在当前屏幕像素范围。

## 主要消费者

- 业务代码可用 `InstantiateWithParent` 将克隆放到指定父节点，或用 `GetOrAddComponent` 复用已有组件，缺少时再添加。
- Foundation 的 Events / Singleton / Pool 直接使用 Unity 原生 API，不依赖本扩展；上层和通用客户端可按需使用便利方法。
- `GetFolderPath` 只处理路径字符串。需要创建目录或删除文件时，应由调用方先确认目标路径与操作权限。

## 已知限制

- `Split(this string, char)` 扩展在 .NET Standard 2.1 下会被 BCL 实例方法遮蔽，可用 `SystemStringExtension.Split(s, ',')` 静态调用；null 输入抛 `NullReferenceException`。
- `Merge` 不支持重复 Key：键同值不同的键值对会抛 `ArgumentException`。
- `ReflectionCallPrivateMethod` 支持当前类型的 private/protected 与继承的 protected 方法；不查找公共方法与基类 private 方法，不支持泛型方法定义；方法不存在返回 null，重载歧义抛 `AmbiguousMatchException`。
- `Layer(this GameObject/Component, string)` 传入未定义层名时会尝试写入 -1，应在业务侧确认层名有效。
- `CameraExtension.CaptureCamera` 的 rect 以屏幕像素为单位，返回的 Texture2D 由调用方持有并销毁。
- `GetRandomItem` / `Choose` 在空集合上抛异常，不做静默默认值。

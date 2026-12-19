# 元数据与诊断（Attributes）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework`。随主包提供 Analyzer，无需另装 IDE 插件。 |
| 程序集 | `YLFramework.Runtime` 提供特性，Editor 扩展按需引用 `YLFramework.Editor`。 |
| 命名空间 | `YLFramework.Attributes`、`YLFramework.Core.RoslynAnalyzers`。剪贴板扩展使用 `YLFramework.Editor.Common`。 |
| 初始化 | 将特性标在类型、字段或成员上。Unity 编译脚本时运行随包分析器。 |
| 生命周期与释放 | 元数据随声明生效，无需运行时释放。自定义 Editor 负责自己的订阅和编辑缓冲。 |

## 作用

提供两类互不替代的能力：Foundation 的类型显示名、自定义字段绘制/刷新配置与只读 Inspector 元数据；Core 的编译器使用诊断。前者由 Editor 消费，后者由 Roslyn Analyzer 检查，都不是运行时权限边界。

定位边界：不是 Odin-like Inspector 框架 / PropertyDrawer 框架 / Attribute Processor，不提供 Attribute 自动扫描或注册系统。

## 位置

- 元数据：[`Runtime/Foundation/Attributes/`](../../Runtime/Foundation/Attributes/)，namespace `YLFramework.Attributes`。
- 必要原生 Drawer：[`Editor/Foundation/Attributes/DisableEditDrawer.cs`](../../Editor/Foundation/Attributes/DisableEditDrawer.cs)，namespace `YLFramework.Editor.Foundation`，程序集仍为 `YLFramework.Editor`，只在 Editor 主体中消费 Runtime 元数据。

## CustomClassNameGui

- 语义：为**类型**提供编辑器中的自定义显示名称（纯元数据）。
- 目标：`AttributeTargets.Class | Struct | Interface | Enum`；`AllowMultiple = false`；`Inherited = false`（派生类型不继承显示名，需自行标注）。
- 构造：`CustomClassNameGui(string name)`，允许 `null` / 空字符串；`GetName()` 原样返回，不会 NRE。调用方遇到 `null` / 空字符串时应回退为类型名。
- 消费方式：由编辑器代码读取，框架内暂无内置消费者。

## CustomPropertyGui

- 语义：标记需要自定义 Editor 绘制的序列化字段（metadata + Editor 契约）。
- 目标：`AttributeTargets.Field`；`AllowMultiple = false`；`Inherited = false`。
- 契约：抽象特性，仅供派生；编辑器下派生类**必须实现** `OnPropertyGui(UnityEditor.SerializedProperty)`。安装 Gameplay 后，Mission / Skill / Buff Inspector 显式读取字段特性，未标注时按字段名选择领域 Drawer；Equipment Inspector 通过字段名表使用派生 Drawer。它们不是自动扫描或通用 Inspector 平台。
- 构造：无参默认不刷新；`CustomPropertyGui(bool reloadTreeViewOnValueChange)` 配置刷新意图；public 字段 `ReloadTreeViewOnValueChange` 可供命名特性参数与接入方读取/修改，Editor 与 Player 均可用。是否刷新 TreeView 由实际 Inspector 处理。

## DisableEdit

- `PropertyAttribute`，保留 `Field | Property`、单次使用、默认继承的声明；原生 Inspector 实际绘制的是序列化字段，普通 C# property 不因此变为可序列化。
- 已注册的 Drawer 禁用字段及展开子属性，使用原生 `PropertyField` 与对应子属性高度；正常或抛异常时均恢复进入前的 GUI enabled 状态，不应用或保存序列化对象。

## 运行时与编辑器边界

- 三个特性均归 `YLFramework.Runtime`，元数据源码不消费 Core / Systems / Utilities；必要 Drawer 位于 Editor 主体。源码依赖边界与整个 Runtime DLL 的依赖列表应分别看待。
- 仅 `CustomPropertyGui.OnPropertyGui` 位于 `#if UNITY_EDITOR` 内：Editor 编译时存在、Player 编译时不存在，Player 程序集不会残留 `UnityEditor` 引用。
- 使用 `CustomPropertyGui` 的业务代码需注意：Player 下没有 `OnPropertyGui`，派生类中的重写必须包在 `#if UNITY_EDITOR` 内。

## 主要类型

- `CustomClassNameGui`：类型显示名特性。
- `CustomPropertyGui`：字段自定义绘制抽象特性。
- `DisableEdit`：原生 Inspector 只读绘制特性。

## 依赖

- `System`；`CustomPropertyGui` 的绘制方法条件编译依赖 UnityEditor（`#if UNITY_EDITOR`）。

## 编辑器剪贴板

[`Editor/Common/Inspector/SerializedPropertyExtensions.cs`](../../Editor/Common/Inspector/SerializedPropertyExtensions.cs) 使用 `YLFramework.Editor.Common`，提供 `CopyToClipboard`、`IsCanPaste`、`PasteFromClipboard` 与 Unity 原生 Clipboard 格式。支持同类型、非混值的可编辑单对象和多对象，沿用 Undo/Redo 与 Prefab override。

`PasteFromClipboard` 先在独立的 `SerializedObject` 缓冲中解析和校验。拒绝粘贴时不会应用调用者的待修改数据。成功时会把目标属性复制回调用者的 `SerializedObject` 并调用 `ApplyModifiedProperties()`，**同一缓冲中其他字段的待修改值也会一起提交**。这一步不会保存场景或资产文件。

如需单独提交粘贴结果，请先处理原缓冲中尚未提交的编辑，再为同一组目标创建独立的 `SerializedObject`，从中重新取得目标属性后粘贴。避免直接刷新带有未提交修改的原缓冲，以免丢失编辑。

混值、不同类型的多对象、不可编辑目标、不兼容或损坏的数据明确拒绝；原生解析器不能可靠处理的 ManagedReference、ExposedReference、FixedBufferSize 和 double 也拒绝。`IsCanPaste` 对这些输入返回 `false`，实际复制/粘贴抛出 `InvalidOperationException` 说明原因；Unity 私有 API 缺失或签名变化时抛出包含 Unity 版本与成员信息的 `NotSupportedException`，不静默回退。空 ObjectReference/ExposedReference 的 `GetValueText` 显示 `None`。

这些编辑器功能与下述 Core 使用诊断分属不同消费链。外部框架使用自己的特性，不建立跨框架特性桥。

## Core 使用诊断

打开 `YLFramework/帮助` 并选择 Core，可阅读规则和接入摘要。Foundation / Tools 模块提供展示元数据导航。配置与接入自检位于 `Project Settings > YLFramework > 分析器规则`，文件写入必须先预览再明确应用。

六个 marker 位于 [`Runtime/Core/Attributes/`](../../Runtime/Core/Attributes/)，namespace `YLFramework.Core.RoslynAnalyzers`、程序集 `YLFramework.Runtime`，只提供编译元数据，不执行运行时权限检查。

分析器实现和 SDK 测试位于**源码仓库根**的 `Tools/YLFramework.Analyzers/`，不随 UPM 产品包分发。规则目录源文件 [`Editor/Core/Analyzers/AnalyzerRuleCatalog.cs`](../../Editor/Core/Analyzers/AnalyzerRuleCatalog.cs) 随 Editor 交付，并由 SDK 项目链接编译，供诊断实现与设置/帮助共享规则元数据。包内唯一编译器 DLL 为 [`Runtime/Core/Analyzers/YLFramework.Analyzers.dll`](../../Runtime/Core/Analyzers/YLFramework.Analyzers.dll)。十一项规则默认启用且均为 **Warning**，项目可按 ID 配置严重级别；分析器不依赖 Unity / Core / Workspaces，默认不分析生成代码，缓存仅限当前 compilation。当前不提供 CodeFix，不通过自动修改所有权、生命周期或不可变设计来消除诊断。

| ID | 契约与典型修复 |
|---|---|
| <a id="yl0001"></a>YL0001 | `MustCallBase` 的有效 override 链要求当前方法直接调用同一 base 槽；修复为 `base.Start()`，不是同名 overload 或嵌套 callback 中的调用。仅证明存在，不证明所有控制流执行；抽象层级冲突需调整标记/覆写结构。 |
| <a id="yl0002"></a>YL0002 | `RestrictedCall` 限定直接调用者；例如 `View.RegisterEvent` 在 `Awake` 方法本体调用，callback 参数声明合法，callback 内调用不借用外层身份。 |
| <a id="yl0003"></a>YL0003 | `WarnInClasses` 对当前词法类型的本身/基类/接口匹配警告；供项目自有方法声明明确的调用边界。普通 nested helper 不自动继承外层调用类型。 |
| <a id="yl0004"></a>YL0004 | `DisableNew` 检查外部普通/目标类型 new 及可确定类约束 new T；用 `LoadViewArgs.New()` 等正式工厂。标记类型自身及词法嵌套实现可构造自身，派生类/同程序集不是全免。 |
| <a id="yl0005"></a>YL0005 | `MethodLocalOnly` 检查显式 field/property 持有；将参数保持在方法借用窗口，不保存回收后的 lease 引用。数组、tuple、真实容器与自有实例值槽都可构成存储。 |
| <a id="yl0006"></a>YL0006 | `ProtectedHierarchy` 检查指定类型层级对受保护实例 field/property/indexer 的写入和可写 ref 暴露；例如 View 读取 Model 状态，修改通过 Model 的受管方法进行。 |
| <a id="yl0007"></a>YL0007 | 真实 Core View 派生声明无参、非 static、非 generic 的 `void OnEnable/OnDisable/OnDestroy` 会竞争 private 框架消息；改用 `OnViewEnabled/OnViewDisabled/OnClosed`。不要求新 marker，不禁止 Awake/其他 Unity 消息。 |
| <a id="yl0008"></a>YL0008 | 真实 `InjectAttribute`（包括派生特性）用于 static 成员、const/readonly 字段、无 setter 属性或 indexer；改用构造注入、显式 Resolve 或可写实例成员。允许 private setter，不猜容器扫描模式或注册完整性。 |
| <a id="yl0009"></a>YL0009 | 真实 `Module.LoadView<T>`、`LoadViewAsync<T>` 或 `AttachView<T>` 的 T 确定派生自 PanelBase（包括有参窗口和类约束）时，使用 `OpenPanel`、`OpenPanelAsync` 或 `AttachPanel`。覆盖可静态判定窗口类型的泛型入口，不把 Transform parent 自动替换成 UIRootContext root。 |
| <a id="yl0010"></a>YL0010 | 非泛型 `IEnumerator` 协程直接 `yield return AudioPlayRequest` 不会按 Unity 协议等待请求；显式选择等待开始或结束。普通泛型数据枚举、object 擦除不追踪；自定义调度器可局部抑制。 |
| <a id="yl0011"></a>YL0011 | 真实框架四种池的 `Rent` 返回租约被表达式语句或 `_ =` 直接丢弃；用 `using var rental = ...`，或显式保存/转移并管理 Dispose/Discard。实际名为 `_` 的变量不是 discard，不推断跨方法释放。 |

### 错误与正确示例

**API 示意** 以下是 YL0001～YL0007 的独立诊断对照。标为 Warning 或带规则编号的错误写法只用于阅读，不要将同名声明和方法体语句合并成一个脚本。

```csharp diagnostic
// YL0001：直接 base 调用必须在本方法，不用 Lambda 或方法组代替。
protected override void Start() { /* 缺少 base */ } // Warning
protected override void Start() { base.Start(); } // 正确

// YL0002：以下方法位于 View 子类中。
void Wrong() { RegisterEvent("changed", OnChanged); } // YL0002
void Awake() { RegisterEvent("changed", OnChanged); } // 正确，框架管理轮次

// YL0003：项目自有方法可声明调用方类型边界；不是额外框架 API。
static class LocalApi
{
    [YLFramework.Core.RoslynAnalyzers.WarnInClasses(typeof(View), "Use owned subscriptions")]
    public static void Observe() { }
}
class Presenter : View { void Wrong() { LocalApi.Observe(); } } // YL0003

// YL0004/5：局部工厂借用可以，直接构造和成员保存不可以。
var args = new LoadViewArgs(); // YL0004
LoadViewArgs saved; // YL0005，List<LoadViewArgs> 等真实持有同样报告
void Load() { var args = LoadViewArgs.New(); /* 交给接管参数的正式加载入口 */ }

// YL0006：以下方法位于 View 子类中。
void Wrong(Model model) { model.Id = 7; } // Warning
long Read(Model model) => model.Id; // 合法读取
// 修改应封装在 Model 自身业务方法中；不把所有 setter 访问权交给 View。

// YL0007：只比较消息声明本身，不做运行时全局扫描。
void OnEnable() { Refresh(); } // Warning
protected override void OnViewEnabled() { Refresh(); } // 正确
```

这些片段是各规则的独立对照，不是可同时声明的完整类型。`OnChanged`/`Refresh` 代表业务回调，不是额外框架 API。

### 注入、Panel 与音频示例

**API 示意** YL0008 检查成员声明。这里故意保留两个不能注入的字段，供对照可写属性。

```csharp diagnostic
using YLFramework.DependencyInjection;

class Presenter
{
    [Inject] public static object Shared;       // YL0008：实例扫描不会注入 static
    [Inject] public readonly object ReadOnly;   // YL0008：被扫描时不能成员注入
    [Inject] public object Service { get; private set; } // 合法，private setter 可写
}
```

不可变依赖应考虑构造函数注入，不要为了消警删除 readonly。非公开实例成员能否被扫描取决于 `MemberSearchModes`；只看到 private 不报告。值类型 owner、依赖注册与名称解析仍由 IOC 运行时契约处理，详见 [IOC](IOC.md#成员注入)。

**API 示意** `owner` 是已启动的 Module，`settingsPrefab` 是直接引用的 `SettingsPanel`。`LoadView` 是反例，请从后两种打开方式中选用一种。

```csharp diagnostic
// SettingsPanel 继承 Panel。对同一个窗口选择下面一种调用方式。
owner.LoadView<SettingsPanel>("ui/settings"); // 触发 YL0009
// 直接使用 Inspector 绑定的 SettingsPanel Prefab。
var settings = owner.OpenPanel(settingsPrefab);
// 若按项目内资源路径加载，则使用异步入口。
var request = owner.OpenPanelAsync<SettingsPanel>("ui/settings");
```

`where T : PanelBase` 或沿类型参数约束可证明为窗口的调用同样报告；仅有 `where T : View` 不报告。非泛型 `LoadView(string/prefab)` 无法仅靠类型判断根组件，普通 View 的挂载仍使用 `AttachView`。

**API 示意** 以下是三个协程成员。文件顶部引入 `System.Collections`、`UnityEngine` 和 `YLFramework.Audio`。`Wrong` 是反例，另两个方法分别等待开始和结束。

```csharp diagnostic
// 三个独立协程示例；没有 AudioPlayRequest.Wait() 这样的框架 API。
IEnumerator Wrong(AudioPlayRequest request)
{
    yield return request; // YL0010：普通对象，不是 Unity 等待指令
}

IEnumerator WaitForStart(AudioPlayRequest request)
{
    yield return new WaitUntil(() => request.HasStarted || request.IsDone);
}

IEnumerator WaitForEnd(AudioPlayRequest request)
{
    yield return new WaitUntil(() => request.IsDone);
}
```

等待开始也检查 IsDone，避免请求失败时一直等不到 HasStarted。循环播放可能永不自然结束；结束后还应区分 `EndReason.Completed` 与失败、取消等终态。不要把等待终结自动替代为等待启播，详见 [Audio 请求状态](Audio/Resources.md#请求状态与取消)。

**API 示意** 在引用 `YLFramework.Pooling` 的方法中对照三种写法。前两行会丢失租约，实际代码只使用第三种。

```csharp diagnostic
ListPool<int>.Rent(out var items);             // YL0011：丢失唯一租约凭证
_ = ListPool<int>.Rent(out var other);         // YL0011：显式 discard 同样丢失
using var rental = ListPool<int>.Rent(out var owned); // 正常作用域归还
```

这条诊断不强制所有租约必须使用using：显式保存并Dispose/Discard、返回给明确owner或作为参数交接都允许。它也不因变量名为`_`就判定弃值，以实际C# discard符号为准。见[对象池租约](Pool.md#作用域租约)。

### 匹配与边界

- marker/View/ObjectPool/Inject/Module/PanelBase/AudioPlayRequest 必须解析到真实 `YLFramework.Runtime` 的符号；支持主体自身 source compilation 与引用主体的 metadata consumer，短名或同 namespace 的异程序集类型不替代它们。方法 marker 只按真实 AttributeUsage 和 override 链取得，接口只在调用的静态目标本身带标记时生效，不叠加任意实现接口的契约。
- caller 选择器为 `Method`、`Type.Method`、`Namespace.Outer.Type.Method`，区分大小写并使用声明类型，泛型 arity 不写入选择器。accessor 可用 `get_P`/`set_P`、限定的 `Type.P`；构造器可显式用 `.ctor`/`.cctor`。Lambda/local 没有可冒充外层的选择器，field/property initializer 不借用外层方法。null/空调用者被忽略，空名单不允许调用；Warn 的空类型名单不匹配。
- 开放泛型类型匹配原定义，闭合类型按完整构造符号比较；只从有效类/类型参数约束确定受管类型，不因 `IEnumerable<Args>` 等接口签名钻入隐藏内容。
- 存储 profiles 包括实际 framework 的持有容器/对应只读集合、字典键和值、Tuple/ValueTuple/Rest、KeyValuePair、Task/ValueTask 结果、Memory/ReadOnlyMemory、ConcurrentQueue/Stack/Bag/Dictionary 及真实 Foundation ObjectPool；ArraySegment 和含值槽的 Nullable 结构也按真实存储识别。`IEnumerable`、`IEnumerator`、comparer/delegate 的签名本身不是实例持有证据，伪同名第三方容器不因名称进入 BCL profile。
- 自有泛型摘要只沿含参数的实例 field、auto-property backing 与构造 BaseType 证明内容位，有限定义图按固定点收敛。`Box<Box<Args>>` 有值槽则报告，phantom/static-only wrapper 不报告；互环无叶不误判，有叶正确传播，未知 metadata 不猜持有。入口不全对象图扫描无关 non-generic 成员；这不是通用泄漏/closure 逃逸检查。
- YL0005 仅对三个实际的 Core 成员作精确例外。`LoadViewArgs._pool` 是 private static readonly 的 `ObjectPool<LoadViewArgs>`，`LoadViewRequest<T>._args` 为私有实例字段，`View.LoadArgs` 为受保护、非虚且仅允许类内赋值的实例属性。业务 View 只在 `OnLoaded()` 借读，禁止另存。窗口使用自身声明的参数类型。同名伪类型、其他成员/public/static/错误嵌套或泛型形态不自动豁免。故意契约测试使用声明级局部 pragma，不排除整个 Editor/Test/Core。
- YL0006 包含 compound/coalesce/inc/dec/deconstruction 各左值叶、ref/out/ref local/ref return 的可写暴露；读取、`in`/`ref readonly`、static 成员和 event subscription 不报。结构体值链写回外层保护成员，引用对象内部 mutation 不当成外层写；保护层级自身仍可修改状态。不追任意被调副作用或 ref 别名后续写入。
- YL0007 是声明级提示，普通 MonoBehaviour、非 Core 的 View 或伪同名 View、普通 nested helper、static/有参/generic/非 void overload 不报。消息遮蔽可能破坏订阅轮次，使 OnDestroy 的及时关闭延后到兜底扫描；不等于必然永久泄漏，也不改变 Runtime 可见性。
- YL0008 不检查 init-only **属性**的构造期约束，不推断 private 扫描、容器配置或依赖是否能解析；显式 field-target 按实际字段检查，包括属性/record 参数的 readonly backing field 与 static 事件字段。`[property: Inject]` 的合法可写或 init 属性不等同于 readonly 字段。YL0009 按实际 `Module` 方法符号识别 `LoadView<T>`、`LoadViewAsync<T>` 和 `AttachView<T>`。
- YL0010 只看 yield 所直接归属方法/局部函数的非泛型 `System.Collections.IEnumerator` 返回类型和表达式原始静态类型，不把外层协程身份套给内部泛型数据迭代器。自定义调度器可自定义对象等待协议，因此这条规则按标准 Unity 协程解释，不推测调用者意图。
- YL0011只匹配真实ObjectPool/SafeObjectPool/ListPool/DictionaryPool的Rent方法符号与PoolLease返回类型，覆盖void方法/Lambda/local body和for中的直接弃值、内置转换后的discard。合法using、命名变量/成员保存、返回或作为参数传递不报；用户转换可能接管所有权，不展开。不会检查全部执行路径、tuple内弃值或租约/对象逃逸，不等于证明调用方已正确释放。故意失联测试用单ID局部pragma解释，不全局关闭。
- object/接口擦除、反射/Activator/dynamic、无约束泛型工厂、所有执行路径和跨过程所有权不保证。错误符号交给编译器，不吞异常或把 analyzer failure 当无诊断；这些 Warning 不是运行时安全边界。

### Unity 接入与配置

DLL 的 Importer 禁用 Any / Editor / 普通平台，关闭自动 Runtime 引用，仅标为 `RoslynAnalyzer`。它位于 `YLFramework.Runtime` 的 asmdef 范围内；分析范围由 Runtime 及真实引用消费者决定，Editor / Tests / 游戏 / 预定义程序集应按引用图和实际 csc 输入核对。不要复制第二套 DLL 扩大范围，不把 Analyzer 或 Roslyn 依赖添加为 Player Runtime 引用，也不要为启用自有诊断关闭其他分析器的规则。

打开 `Project Settings > YLFramework > 分析器规则`，选择业务程序集、调整单 ID、预览原文和新内容，再明确应用。选项为继承、Warning、Error、关闭（None）。**选择继承会移除本地覆盖，最终生效级别由编译配置决定。** 页面只写选中程序集的规则集。

- 业务 asmdef：使用其同目录唯一局部 ruleset；没有时建议 `<AssemblyName>.ruleset`。
- 预定义程序集：使用 `Assets/Assembly-CSharp.ruleset`、`Assembly-CSharp-firstpass.ruleset`、`Assembly-CSharp-Editor.ruleset` 或 `Assembly-CSharp-Editor-firstpass.ruleset`，只允许实际选定的原生程序集名称。
- 框架自有、Packages、工程外或不在 Runtime 引用作用域中的目标只读；不通过给它们复制额外 DLL 来扩范围。
- 新建局部文件时若有 Default，则显式 Include 根文件，保留其后续变化；已有文件只修改已知 YL ID，保留其他分析器、未知 ID、原 Include/IncludeAll、编码和 meta 身份。
- 多份局部文件、冲突 ID、损坏/未知 XML、DTD、循环/无法核实的 Include、工程外/链接/只读目标明确拒绝。根 `Name/ToolsVersion` 与 `Rules` 的 `AnalyzerId/RuleNamespace` 必须非空；`Default` 只允许用于 Include，不能用于 Rule/IncludeAll；冲突 ID 不按 analyzer 节隔离。环境变量 `%VAR%` 形式的 Include 保持只读，不能用同名字面目录替代编译器展开后的策略文件。预览后观察到目标、继承或目录集合变更时拒绝覆盖，先刷新再预览；不是对任意写者的 CAS。

应用会导入受影响文件并请求必要重编译，不保存场景或无关资产。Error 可能阻止目标编译；恢复时显式改为 Warning，或按需要恢复继承。如果根策略本来是 Error，移除本地覆盖仍可能继承 Error。UI 不可用时手动编辑显示路径的 `<Rule Id="..." Action="Warning" />` 或移除相应本地 Rule，重新导入；不要通过删除整个分析器来掩盖单条问题。

自检只读显示唯一 DLL、版本/hash、标签、平台、明确引用和当前编译图等能够取得的事实。结构检查通过、配置保存成功、编译完成或零诊断都不是“规则已实际执行”的证明；无法取得的状态显示未核实。IDE 的额外 `.editorconfig` 或 inspection 策略不会由本页接管。

支持该配置的 IDE/SDK 可以按单 ID 配置 `.editorconfig`，例如在消费者目录：

```ini
[*.cs]
dotnet_diagnostic.YL0002.severity = none
```

不要假定 Unity 的 IDE 项目一定读取该文件，或它必然覆盖 ruleset；以实际项目系统的单 ID 正反对照为准。本设置页只维护原生 ruleset，不接管 IDE 策略。Unity 2022.3 的实际 csc 不自动跟随 IDE `.editorconfig`；用 asmdef 目录中的叶子 ruleset（例如 `Game.UI.ruleset`），只配置需要的 ID：

```xml
<?xml version="1.0" encoding="utf-8"?>
<RuleSet Name="Game UI" Description="Local policy" ToolsVersion="12.0">
  <Rules AnalyzerId="YLFramework.Analyzers" RuleNamespace="YLFramework.Analyzers">
    <Rule Id="YL0002" Action="Error" />
  </Rules>
</RuleSet>
```

该最小手工例子假定没有需要继承的 Default。Unity 不会自动逐条合并根文件与局部文件；若项目已有 `Assets/Default.ruleset`，应添加正确的相对 Include，例如局部文件位于 `Assets/Game/UI` 时为 `<Include Path="../../Default.ruleset" Action="Default" />`。根文件不存在时不要加入指向不存在文件的 Include。

`Error` 会阻止该消费者编译，`None` 抑制该 ID。根 `Default.ruleset` 可影响整个工程，局部诊断请限制到具体声明或语句。

**API 示意** 仅在专门验证诊断的类中局部抑制 YL0005，并立即恢复。`HashSet` 来自 `System.Collections.Generic`，`LoadViewArgs` 来自 `YLFramework.Core`。

```csharp diagnostic
#pragma warning disable YL0005 // 仅用于验证 lease 的归还终态，不是业务保存入口。
private readonly HashSet<LoadViewArgs> borrowed = new();
#pragma warning restore YL0005
```

自定义协程调度器若确有识别 AudioPlayRequest 的协议，可用同样方式在对应迭代器声明附近局部关闭/恢复 YL0010；不要为一种非标准调度器关闭整个项目的音频检查。

### 接入与移除

通过 UPM 安装主包时 DLL、meta 和 Editor 设置入口一起接入，先用自检核对作用域与编译图，不复制第二份 DLL。业务 ruleset 属于使用项目，不由包更新或设置页重建。按上表理解每条规则的实际证明范围，不把静态提示当作完整控制流或运行时权限检查。

仅暂停某条规则优先使用单 ID 的 None 或局部 pragma，不直接删除/修改只读 Git 包或 PackageCache。若确需物理移除编译器输入，应在自维护的包源码副本中明确处理 DLL 及配套 meta，重新构建和验证包身份；marker 源码本身不提供诊断。不要留下孤儿 meta，不删除业务规则集或其他分析器。重新启用应恢复发行包的标签、禁用平台与明确引用配置后重编译核对。

### 重建与验证

以下命令仅适用于包含 `Tools/YLFramework.Analyzers/` 的**完整源码仓库**，从仓库根执行。默认分发包只有 Analyzer DLL 与导入配置，缺少 Tools 时不能在包内运行重建命令，应取得对应版本源码。

要求已安装 PowerShell 与 .NET SDK `10.0.404`；工具内 `global.json` 设置 `rollForward: disable`，脚本也核对精确 SDK 版本。Roslyn 固定 `3.8.0`，Analyzer 目标为 `netstandard2.0`，独立测试目标为 `net10.0`。脚本还要求仓库已有 `Temp/` 父目录。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File "Tools/YLFramework.Analyzers/build.ps1"
pwsh -NoLogo -NoProfile -NonInteractive -File "Tools/YLFramework.Analyzers/build.ps1" -Deploy
```

默认执行锁定依赖还原、Release 构建和诊断测试，任一步失败即停止。显式传入 `-Deploy` 才会替换源码仓库的 `PackageSources/com.kano.ylframework/Runtime/Core/Analyzers/YLFramework.Analyzers.dll`，保留原 `.meta`。脚本会核对 GUID、标签、显式引用与平台设置，元数据缺失或不匹配时拒绝部署。部署期间请勿用其他工具写入该 DLL。

构建产物、测试结果与输入指纹放在 `Temp/YLFramework.Analyzers/`。不要向 `Assets` 复制 Roslyn、Immutable 或测试宿主 DLL，也不要直接修改包缓存。部署后还要核对包内 DLL 和哈希、Unity 实际编译诊断及 Player 引用隔离。SDK 测试不能验证 PlayMode 生命周期或目标平台裁剪结果。

分析器随主包接入，无需另装 IDE 插件。仓库验证入口见[测试工具说明](https://github.com/KONOK-A/YLFramework-dev/blob/main/Tools/Testing/README.md)。

# YLFramework 使用手册

> [主包入口](../README.md)

YLFramework 为 Unity C# 项目提供按需组合的基础机制、业务与表现系统、资源服务及编辑器工具。框架仍在开发中，文档以当前源码为准。

## 从这里开始

| 目标 | 阅读路径 |
| --- | --- |
| 将框架接入自己的工程 | [安装指南](Installation.md) → [快速开始](QuickStart.md) |
| 使用事件、池、计时等轻量工具 | [基础机制](#基础机制)，无需先启动整个框架 |
| 组织业务，注册 Model 和 Controller | [Module 与 MVC](Modules/UI.md#module-与-mvc) · [Core 职责分工](Architecture.md#core-职责归口) |
| 打开第一个窗口 | [UI 快速入门](Modules/UI.md#打开第一个窗口) · [随包样例](#随包样例) |
| 用自己的 Prefab 制作窗口 | [创建 UI 脚本与绑定组件](Modules/UIAuthoring.md#第一次运行) |
| 加载资源、场景及命名音频 | [Resource](Modules/Resource.md) → [Audio 资源](Modules/Audio/Resources.md) |
| 排查运行日志、资源持有和窗口焦点 | [在 Editor 或 Development Build 中启用调试器](Modules/Debugger.md#第一次运行) |
| 选择独立能力包 | [选装能力](#选装能力)，完整手册随所属包提供 |
| 查找编辑器窗口、右键命令和项目设置 | [编辑器入口](Modules/Editor.md#编辑器入口) |
| 理解或扩展框架 | [架构](Architecture.md) · [代码规范](CodingStyle.md) · [Editor 扩展](Modules/Editor.md) |

## 随包样例

安装主包后，在 Package Manager 中选择 **YLFramework → Samples**，对所需样例点击 **Import**。各样例可单独导入。前四个 UI 样例可直接打开导入目录里的场景并进入 Play。**Resource Startup** 会在创建场景时向默认 Addressables 设置添加分组、标签和条目。

| 样例与操作说明 | 场景 | 可以验证什么 |
| --- | --- | --- |
| [Basic Panels](../Samples~/BasicPanels/README.md) | `BasicPanels.unity` | 依次点击 **Open A**、**Present B** 和 **Run A callback**，A 的旧回调不会关闭正在显示 B 的窗口。 |
| [UI List](../Samples~/UIList/README.md) | `UIList.unity` 或 `Backpack.unity` | 在任务列表中切换完成状态，滚动后检查状态保留。打开背包场景，试用物品删除确认。 |
| [Dialog](../Samples~/Dialog/README.md) | `Dialog.unity` | 发送消息、等待确认或取消，观察返回值并切换自定义外观。 |
| [Panel Transitions](../Samples~/PanelTransitions/README.md) | `PanelTransitions.unity` | 点击 **Pause time** 和 **Replay**，观察游戏暂停时的窗口过渡。 |
| [Resource Startup](Modules/Resource/Authoring.md#运行资源样例) | 保存 Addressables Settings，用 **YLFramework → 样例 → 创建资源启动示例** 生成 `Bootstrap.unity` | 进入 Play，从 [ResourceStartupExample](../Samples~/ResourceStartup/Runtime/ResourceStartupExample.cs) 组件菜单启动资源示例，在 Inspector 查看运行结果。 |

## 如何使用示例

模块页首的接入表列出包、程序集、命名空间、初始化和释放责任。先按[安装指南](Installation.md)安装包。使用自定义 asmdef 时，在引用类型的程序集里直接添加表中所需的程序集引用。`using` 只引入命名空间，不能代替程序集引用。

| 示例标记 | 使用方法 |
| --- | --- |
| **完整示例** | 按说明保存为脚本。若示例由多个文件组成，请一起加入工程。组件脚本还需挂载并设置 Inspector 引用，Editor 脚本仅放在编辑器程序集。 |
| **方法片段** | 放入指定的普通方法、协程或异步方法，按说明提供变量、资源和回调。命名空间在文件顶部引入。 |
| **API 示意** | 对照签名、调用顺序和互斥方案。业务类型、配置或上下文可能省略，带诊断标识的反例用于解释错误。 |

每个片段默认独立使用。若说明中要求沿用上例的局部变量、字段或替换某段代码，请按指定位置接入。涉及订阅、租约或异步请求时，同时核对失败、取消和退出时的清理责任。

## 主包能力

### 基础机制

| 能力 | 文档 |
| --- | --- |
| 实例事件、EventBus、订阅与 Unity 监听 | [事件](Modules/Events.md) |
| 普通对象、集合与 GameObject 池 | [对象池](Modules/Pool.md) |
| 秒、帧、日期投递与作用域 | [计时](Modules/Timing.md) |
| 三相位消息注册与注销 | [Update 桥接](Modules/Update.md) |
| 协程启动、观察与请求等待 | [Async](Modules/Async.md) |
| 构造与成员注入、容器 | [依赖注入](Modules/IOC.md) |
| C#、MonoBehaviour、Prefab 与 SO 单例 | [单例](Modules/Singleton.md) |
| 属性和集合变更绑定 | [数据绑定](Modules/Binding.md) |
| 序列化字典与 Inspector | [序列化](Modules/Serialization.md) |
| 类型元数据、Inspector 与编译器使用诊断 | [Attributes](Modules/Attributes.md) |
| 类型查找与缓存 | [AssemblyTool](Modules/AssemblyTool.md) |

### 业务与系统

| 能力 | 文档 |
| --- | --- |
| 业务模块、视图与窗口 | [Module 与 MVC](Modules/UI.md#module-与-mvc) · [View 与 Panel](Modules/UI.md#打开与配置) · [输入边界](Modules/UI.md#输入边界) |
| 制作窗口和检查 Prefab | [按需绑定、创建与检查](Modules/UIAuthoring.md) · [过渡与可见性](Modules/UI.md#窗口过渡与可见性) |
| 任务列表、背包网格、消息框与确认框 | [UIList](Modules/UIList.md) · [Dialog](Modules/Dialog.md) |
| 资产、实例、场景与图片加载 | [Resource 接入](Modules/Resource.md) |
| 配置、图集、工作台与代码生成 | [Resource 作者工具](Modules/Resource/Authoring.md) |
| 官方内容交付、启动更新与可选的远端 Bundle 加密 | [Resource 交付](Modules/Resource/Delivery.md) |
| 播放、Options、句柄与关闭 | [Audio](Modules/Audio.md) |
| 命名 Provider、素材库与资源租约 | [Audio 资源](Modules/Audio/Resources.md) |
| 淡变、Mixer、组件与播放策略 | [Audio 进阶](Modules/Audio/Advanced.md) |
| 插值、组合动作、Observable 与 DOTween 适配 | [Action](Modules/Action.md) |
| HTTP 请求、取消与响应 | [HTTP](Modules/Http.md) |
| 日志输出与会话 | [Logging](Modules/Logging.md) |
| 在开发版查看运行日志、定位资源阻塞、检查窗口与焦点、导出诊断报告 | [运行时调试](Modules/Debugger.md) |

### 通用工具与 Editor

| 能力 | 文档 |
| --- | --- |
| 代码优先轻量状态机 | [FSM](Modules/FSM.md) |
| 网格、表与索引 | [Grid](Modules/Grid.md) · [Table](Modules/Table.md) |
| JSON 树与 Unity 值转换 | [Json](Modules/Json.md) |
| 压缩与安全解压 | [ZipTool](Modules/ZipTool.md) |
| Unity / System / Math 扩展 | [Extensions](Modules/Extensions.md) |
| 取色窗口、Tips 与 UI 查询 | [UI 控件](Modules/UI.md#资源tips-与控件) |
| 资产编辑、TreeView、设置与生成 | [Editor](Modules/Editor.md) |
| 帮助提供方、窗口与 XML 索引 | [Help](Modules/Help.md) |

## 选装能力

各能力包均有随包 `README.md`。安装后从对应包的 `Documentation~` 目录打开手册。

| 能力包 | 用途与完整手册 |
| --- | --- |
| `com.kano.ylframework.data-assets` | [ScriptableObject 配置根、登记与作者工具](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.data-assets/Documentation~/README.md) |
| `com.kano.ylframework.localization` | [官方 Locale、翻译表、回退与显示绑定](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.localization/Documentation~/README.md) |
| `com.kano.ylframework.save` | [独立存档、槽位与恢复](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.save/Documentation~/README.md) |
| `com.kano.ylframework.state-machine` | [配置式状态机、图与状态脚本](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.state-machine/Documentation~/README.md) |
| `com.kano.ylframework.movement2d` | [二维角色与移动平台](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.movement2d/Documentation~/README.md) |
| `com.kano.ylframework.overlap` | [2D/3D 检测、Cast、Detector 与预览](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.overlap/Documentation~/README.md) |
| `com.kano.ylframework.gameplay` | [Skill、Buff、Mission、Equipment](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.gameplay/Documentation~/README.md) |
| `com.kano.ylframework.reddot` | [红点聚合、已读状态与诊断](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.reddot/Documentation~/README.md) |
| `com.kano.ylframework.excel` | [Excel 工作簿作者流程与 Gameplay 适配](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.excel/Documentation~/README.md) |
| `com.kano.ylframework.hybridclr` | [HybridCLR 构建、补丁与运行时](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.hybridclr/Documentation~/README.md) |
| `com.kano.ylframework.resource-encryption` | [Windows x64 Bundle 加密手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.resource-encryption/Documentation~/README.md) · [与普通内容交付的区别](Modules/Resource/Delivery.md#可选的-bundle-加密) |

包选择、依赖和条件适配见[安装指南](Installation.md#选择能力包)。轻量 FSM 属于主包，配置式 StateMachine 属于选装包，两者使用不同执行内核。

## 阅读与使用约定

- 每个模块说明自己的初始化、线程、取消和释放责任。`YLFrameworkRoot` 是常驻宿主与默认 UI 入口，不会自动启动所有系统。
- 跨包资料按包 ID 定位。需要离线跨包跳转时，请打开完整产品目录的文档中心。
- `Documentation~` 不进入 AssetDatabase，请按实际包磁盘路径打开；Editor 的 `YLFramework/帮助` 提供模块指南与可取得的 API/XML 索引，详见 [Help](Modules/Help.md)。
- 来源与许可见 [LICENSE](../LICENSE.md)。

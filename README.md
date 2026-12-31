# YLFramework

YLFramework 是一套面向独立游戏开发者的 Unity 开源框架，使用 C# 编写。它提供常用的游戏系统和编辑器工具，也提供一套组织游戏逻辑、界面和资源的方式。

[安装](#安装) · [随包样例](PackageSources/com.kano.ylframework/Documentation~/README.md#随包样例) · [使用手册](PackageSources/com.kano.ylframework/Documentation~/README.md) · [架构设计](PackageSources/com.kano.ylframework/Documentation~/Architecture.md) · [框架源码](PackageSources) · [维护工具](Tools/README.md)

> **YLFramework-dev 是框架的开发仓库，并非正式产品仓库。** 这里维护框架源码、Unity 开发工程和测试工具。YLFramework 仍在开发中，尚未正式发布。

## 设计思路

- **按需使用**　事件、对象池、计时器等基础工具可以独立使用，无需先搭建完整的应用框架。
- **按生命周期组织业务**　一个主模块就能统一管理游戏中的 Model、Controller、View 和 Panel。需要独立启动和退出的业务可以拆成单独的模块。
- **明确资源归属**　Unity Addressables 负责加载资源和管理依赖。业务通过作用域（Scope）成组释放资源，或通过租约（Lease）单独释放。

## 框架组成

框架通过 Unity Package Manager（UPM）组织为一个主包和多个选装包。

### 主包

| 领域 | 主要功能 |
| --- | --- |
| [基础工具](PackageSources/com.kano.ylframework/Documentation~/README.md#基础机制) | 事件与订阅、对象池、计时器、协程、依赖注入、数据绑定 |
| [业务与界面](PackageSources/com.kano.ylframework/Documentation~/Modules/UI.md) | Module 与 MVC、视图与窗口管理、输入协调、[列表与网格](PackageSources/com.kano.ylframework/Documentation~/Modules/UIList.md)、[对话框](PackageSources/com.kano.ylframework/Documentation~/Modules/Dialog.md) |
| [资源管理](PackageSources/com.kano.ylframework/Documentation~/Modules/Resource.md) | 资产与场景加载、实例管理、内容构建与远端更新 |
| [运行时服务](PackageSources/com.kano.ylframework/Documentation~/README.md#业务与系统) | 音频播放与混音、动作组合、HTTP 请求、日志、[运行时调试](PackageSources/com.kano.ylframework/Documentation~/Modules/Debugger.md) |
| [编辑器工具](PackageSources/com.kano.ylframework/Documentation~/Modules/Editor.md) | 资源工作台、[UI 脚本创建与组件绑定](PackageSources/com.kano.ylframework/Documentation~/Modules/UIAuthoring.md)、配置编辑、代码生成、API 帮助与使用诊断 |

### 选装包

| 方向 | 模块与手册 |
| --- | --- |
| 数据与内容 | [配置数据](PackageSources/com.kano.ylframework.data-assets/Documentation~/README.md) · [Excel](PackageSources/com.kano.ylframework.excel/Documentation~/README.md) · [本地化](PackageSources/com.kano.ylframework.localization/Documentation~/README.md) · [存档](PackageSources/com.kano.ylframework.save/Documentation~/README.md) |
| 角色与玩法 | [2D 移动](PackageSources/com.kano.ylframework.movement2d/Documentation~/README.md) · [物理检测](PackageSources/com.kano.ylframework.overlap/Documentation~/README.md) · [配置式状态机](PackageSources/com.kano.ylframework.state-machine/Documentation~/README.md) · [技能、Buff、任务与装备](PackageSources/com.kano.ylframework.gameplay/Documentation~/README.md) |
| 界面与提醒 | [红点系统](PackageSources/com.kano.ylframework.reddot/Documentation~/README.md) |
| 构建与更新 | [HybridCLR](PackageSources/com.kano.ylframework.hybridclr/Documentation~/README.md) · [远端资源加密](PackageSources/com.kano.ylframework.resource-encryption/Documentation~/README.md) |

## 安装

本仓库的 UPM 包位于 [PackageSources](PackageSources) 下，可以直接安装到自己的 Unity 工程中。包声明的 Unity 基线为 `2022.3.62f3`，开发工程使用 `6000.3.27f1`。

**Unity 6** 请先在 Package Manager 中按名称安装 `com.unity.addressables@5.0.0`。Unity 2022.3 可由主包自动引入 Addressables。

### 通过 Git URL 安装主包

1. 安装 Git 和 [Git LFS](https://git-lfs.com/)，确保 Unity 能调用它们。
2. 打开 **Package Manager**，点击 **+**，选择 **Install package from git URL**（Unity 2022.3 中为 **Add package from git URL**）。
3. 粘贴以下地址，确认安装，等待 Unity 完成依赖解析和编译。

```text
https://github.com/KONOK-A/YLFramework-dev.git?path=/PackageSources/com.kano.ylframework#main
```

`#main` 指向开发分支。Unity 会锁定本次安装的提交，需要更新时可重新添加同一地址。若要固定版本，将 `main` 替换为完整的提交 SHA。

### 从本地源码安装

克隆本仓库并在仓库根目录运行 `git lfs pull`。在 Package Manager 中选择从磁盘安装，打开 [`PackageSources/com.kano.ylframework/package.json`](PackageSources/com.kano.ylframework/package.json)。适合需要直接修改框架源码的项目。

### 安装选装包

先查阅[选装包依赖表](PackageSources/com.kano.ylframework/Documentation~/Installation.md#选择能力包)，按依赖顺序逐个安装。使用 Git 时，将上方地址中的 `com.kano.ylframework` 换成对应包的完整目录名。建议所有 YLFramework 包使用同一提交。

## 许可证

YLFramework 采用 [MIT 许可证](LICENSE)。第三方代码遵循各自的许可条款，详见各包的 `LICENSE.md`。

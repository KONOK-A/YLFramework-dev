# 类型查找（AssemblyTool）

> [文档首页](../README.md) · [架构总览](../Architecture.md)

按完整类型名在已加载的程序集中查找类型。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` |
| 程序集 | `YLFramework.Runtime` |
| 命名空间 | `YLFramework.Foundation` |
| 初始化 | 调用 `AssemblyTool.GetType(fullName)`，无需创建实例。 |
| 生命周期与释放 | 只缓存命中的类型。调用方负责加载所需程序集并保留反射访问的类型。 |

## 位置

[`AssemblyTool.cs`](../../Runtime/Foundation/Utilities/AssemblyTool.cs) 在当前 AppDomain 中查找类型，不负责加载程序集、注册插件或创建对象。

## 用法

**方法片段** 在文件顶部引入 `YLFramework.Foundation`。下面在返回 `void` 的方法中查找已加载的 `AssemblyTool` 类型，确认完整名称后再换成自己的类型名。

```csharp
var type = AssemblyTool.GetType("YLFramework.Foundation.AssemblyTool");
if (type == null)
{
    UnityEngine.Debug.LogWarning("未找到指定类型，请核对完整名称及程序集加载状态。");
    return;
}
UnityEngine.Debug.Log(type.FullName);
```

调用方应传入包含 namespace 的类型完整名（已有类型可用 `typeof(T).FullName`）。Core 的字符串 Controller 查询/创建及 ModuleManager 的字符串启动使用此入口。

## 查找规则

- `null` / 空字符串 / 仅空白：返回 `null`。
- 非空名称：遍历 `AppDomain.CurrentDomain.GetAssemblies()`，逐个执行 `assembly.GetType(classFullName)`，返回**第一个**匹配的 `Type`；多个程序集存在同名类型时不建立额外优先级。
- 未找到：返回 `null`。
- 支持嵌套类型（`Outer+Inner`）与泛型定义形式（如 `` System.Collections.Generic.List`1 ``）。
- 不保证支持程序集限定名（assembly-qualified name）；畸形名称可能由底层 `Assembly.GetType` 原样抛出异常，不做拦截。

## 缓存语义

- **只缓存成功结果**：找到的 `Type` 写入 Ordinal 字典，重复查询直接命中；缓存键不自行裁剪或转换大小写，底层类型名解析仍交由 `Assembly.GetType`；
- **失败不缓存**：不存在的类型不写缓存，运行期间新加载程序集后再次查询仍可找到，不存在永久 stale miss；
- 无 `ClearCache` 等手动失效 API；成功结果在当前静态缓存生命周期内复用，后加载的同名类型不会替换已有结果。
- 非线程安全，按 Unity 主线程 / 普通单线程使用。

## 主要类型

- `AssemblyTool`：静态工具类，唯一 public 成员为 `GetType(string)`。

## 依赖

- 无框架内模块依赖（纯 C# / `System` / `System.Reflection`）。

## 使用限制

- 类型必须已经加载。字符串查找不能加载 DLL，也不能保证 IL2CPP 裁剪后仍保留未被静态引用的类型；需要反射的消费者自行定向保留。
- 持久化类型字符串属于调用方的数据格式，应按真实 `FullName` 保存和解析；Unity `MovedFrom` 不会改变 `Assembly.GetType` / `Type.GetType` 的字符串解析规则。

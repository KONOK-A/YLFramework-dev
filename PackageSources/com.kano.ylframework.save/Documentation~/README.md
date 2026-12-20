# Save 使用手册

> [包入口](../README.md)

Save 通过 `SaveStore` 管理本地多槽存档、按显式文件名保存的对象、实现 `ISaveModel` 的主模型和独立于槽位的全局设置。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | `com.kano.ylframework.save` 可独立安装，UPM 解析必需的 `com.unity.nuget.newtonsoft-json`。使用主包的 Inspector 字典时才需另装 `com.kano.ylframework`。 |
| 程序集 | 业务 asmdef 引用 `YLFramework.Save`。启用 `overrideReferences` 时，调用签名包含 Json.NET 类型的 API 还要引用 `Newtonsoft.Json.dll`。使用主包字典另引用 `YLFramework.Runtime`。 |
| 命名空间 | 存档 API 使用 `YLFramework.Save`，可选的主包字典使用 `YLFramework.Serialization`。 |
| 初始化 | 在 Unity 主线程首次访问 `SaveManager.Store` 时创建默认实例，或用 `new SaveStore(rootPath)` 独占指定目录。读写槽对象前先登记槽位。 |
| 生命周期与释放 | 自建实例由创建者 `Dispose()`。借用默认实例的业务代码不释放它，由应用调用 `SaveManager.Close()` 或由 Unity 会话退出时关闭。 |

## 前置与依赖

本包不携带另一份 Newtonsoft DLL。`SaveStore` 构造器的签名包含 Json.NET 类型，使用默认参数也适用上表的引用要求。

对象和模型应为可序列化的普通 DTO。包内 `link.xml` 保留 `SaveIndex` 和 `SaveItem` 元数据；应用自己的 DTO、反射成员和 Converter 的 AOT / IL2CPP 保留仍由应用负责。

## 最小用法

示例在 `Application.persistentDataPath` 下使用专用子目录 `SaveExample`，会实际写入 `SaveData/SaveSystemData.json` 和 `SaveData/0/progress.json`。请为它保留独立目录，不与业务或其他测试共用。

**完整示例** 将 `SaveExample.cs` 挂到一个活动物体。首次运行创建槽 0，命名为「进度一」并写入分数 100，后续运行读取同一文件。

```csharp refs=YLFramework.Save,Newtonsoft.Json.dll
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using YLFramework.Save;

public sealed class SaveExample : MonoBehaviour
{
    private void Start()
    {
        if (string.IsNullOrEmpty(Application.persistentDataPath))
        {
            Debug.LogError("没有可用的持久化目录，停止存档。");
            return;
        }

        var root = Path.Combine(Application.persistentDataPath, "SaveExample");
        using var store = new SaveStore(root);
        if (store.IndexNeedsRecovery)
        {
            Debug.LogWarning("索引来自备份，请先核对并恢复索引。");
            return;
        }

        if (!store.HasSaveItem(0))
        {
            store.CreateSaveItem(0);
            store.RenameSaveItem(0, "进度一");
        }

        var result = store.ReadObject<Dictionary<string, int>>("progress", 0);
        if (result.Status == SaveReadStatus.Missing)
        {
            store.SaveObject(new Dictionary<string, int> { ["score"] = 100 }, "progress", 0);
            Debug.Log("已创建分数存档");
            return;
        }

        if (result.Status == SaveReadStatus.RecoveredFromBackup)
        {
            Debug.LogWarning("已读取 progress.json.bak，请核对备份后再恢复主文件。");
        }

        if (!result.Value.TryGetValue("score", out var score))
        {
            Debug.LogError("存档缺少 score，保留原文件。");
            return;
        }

        Debug.Log($"分数={score}，来源={result.Status}，缓存={result.IsCached}");
    }
}
```

`using var` 在 `Start` 正常结束、提前返回或抛错时释放自建实例和根锁。打开或读写失败时异常直接交给 Unity 报告。示例只在 `Missing` 时写入分数，读到备份只显示结果，核对文件后按[读取与显式恢复](#读取与显式恢复)处理。

对象读写、对象查询、模型读取与红点快照均优先使用显式 `slotId`，省略时在调用开始时读取一次 `CurrentSaveId`，没有当前槽则抛出 `InvalidOperationException`。槽 0 与其他槽等同。异步操作排队后切换当前槽，不改变已提交操作的目标。槽不存在时读写抛出 `KeyNotFoundException`；已登记槽中主件和备份均缺失时，读取结果为 `Missing`，`Value` 为 null。不能将权限、IO、JSON 或版本错误当成缺失继续覆盖。

## 常用任务

### 槽与元数据

`CreateSaveItem(id?)` 创建空槽，不创建主模型，也不自动设为当前槽。创建、`GetSaveItem` 和 `GetAllSaveItems()` 均返回独立的元数据快照，列表不保证排序；调用方用 `SaveId`、时间或自己的比较器排序。

`HasSaveItem/GetSaveItem` 查询索引，`DeleteSaveItem/DeleteAllSaveItems` 显式删除槽；全局设置清理另用 `DeleteAllSetting()`。`CurrentSaveId` 可为 null，设置非空时必须是已登记槽。

`SaveItem` 暴露 `SaveId/CreateTime/LastSaveTime/DisplayName/Note`。直接修改快照只编辑草稿，其他索引写入不会保存它。确认时对目标槽调用 `RenameSaveItem(slot.SaveId, slot.DisplayName)` 或 `SetSaveItemNote(slot.SaveId, slot.Note)`。每个方法单独提交，失败时保留原值。已取得的快照不会随提交更新。已打开 owner 不合并外部索引编辑。

### 对象、缓存与全局设置

对象使用 `SaveObject(value, name, slotId)` 和 `ReadObject<T>(name, slotId)`；文件名由调用方明确指定，不从类型名推断。`HasObject` 只查已登记槽的主文件是否存在，不验证备份或内容；`GetObjectNames` 按 Ordinal 排序列出主 JSON 文件基名。未知槽的这些查询返回 false / 空列表，`DeleteObject` 返回 false，不隐式创建槽。删除对象和恢复备份必须显式传入目标槽号。

缓存按槽和文件名保存对象原实例。仅文件名拼写完全一致时才会命中，命中时类型与请求类型不符会抛错。仅大小写不同的名称共用一个缓存位置，切换拼写时重新读盘，由文件系统决定能否找到对应文件。建议同一对象始终使用相同拼写。`ClearCache()` 不改盘，也不取消其他在途读取；隔离验证应先结束在途操作，再清缓存或释放并重开 owner。调用方负责缓存对象本身的并发修改。

全局设置使用 `SaveGlobalSetting`、`ReadGlobalSetting<T>`、`TryLoadGlobalSetting<T>`、`LoadGlobalSetting<T>`。只有 `LoadGlobalSetting<T>` 在主备均缺失时创建并保存 `new T()`；其他读取不创建默认值。`TryLoadGlobalSetting` 不吞损坏、权限或 IO 错误。设置不使用对象槽或对象缓存。

### 主模型

**完整示例** 将模型保存为 `ProgressModel.cs`，用可读写的 `int Id` 实现 `ISaveModel` 的槽号契约。

```csharp refs=YLFramework.Save
public sealed class ProgressModel : YLFramework.Save.ISaveModel
{
    public int Id { get; set; }
    public int Level = 1;
}
```

`CreateModel<ProgressModel>(id)` 创建新槽并写入固定文件 `ArchiveModel.json`，不能覆盖已有槽。`Id` 必须保留引擎赋予的非负槽号，否则抛 `ArgumentException`。`SaveModel(model)` 按 `model.Id` 保存；`ReadModel<T>()` 读取当前槽并验证模型身份，`ReadModel<T>(0)` 指定槽 0。两者均返回 `SaveReadResult<T>`，缓存命中时也校验模型身份。

对应 Async 方法使用相同槽、索引和对象缓存。`ReadAllModelsAsync<T>` 按槽号排序返回 `List<SaveReadResult<T>>`，跳过没有主模型的普通对象槽；失败不返回部分列表。

## 读取与显式恢复

`SaveReadResult<T>` 分别报告文件来源与缓存命中：

| `Status` | 含义与处理 |
| --- | --- |
| `Success` | 使用主文件或保留主文件来源的缓存 |
| `RecoveredFromBackup` | 使用有效备份值，主文件尚未修复；来源标记随缓存保留 |
| `Missing` | 主件与备份均不存在，可由业务决定是否新建 |

未命中缓存而需要读盘时，只有主文件缺失或内容无法按目标类型读取，才会尝试同路径的 `.bak`。处理失败前先区分以下情况。

| 读盘情况 | Save 的处理 |
| --- | --- |
| 主文件或其目录不存在 | 尝试备份。对象主备均缺失时，`ReadObject<T>` 返回 `Missing`。 |
| 主文件 UTF-8 解码失败、JSON 无效（包括重复属性或 JSON null）、反序列化抛出 `JsonException`，或结果为空或类型不匹配 | 尝试备份。备份有效时返回 `RecoveredFromBackup`。若主备都没有可用值且至少一份内容无效，读取抛出 `InvalidDataException`。 |
| 主文件被独占、权限不足或发生其他非缺失类 IO 错误 | 直接传播对应异常，即使有有效备份也不会切换。读取备份时遇到同类错误也会传播。 |
| 主索引反序列化成功，但索引版本或结构校验失败 | 构造 `SaveStore` 时直接抛错。索引校验在选定文件之后执行，不再尝试备份。 |
| 文件已成功反序列化，随后业务校验失败 | 由业务处理，Save 不会据此重新选择备份。 |

读取备份不会修复主文件，也不会解除写入保护。内部 `Failed` 不作为公开读取结果返回。

1. 读取时记录状态或异常，保全实际文件；不要把坏档当成空档，也不要自动清目录重试。
2. 索引从备份打开时 `IndexNeedsRecovery == true`。显式调用 `RestoreIndexBackup()`，成功后才进行受保护的索引 / 槽位写入。健康索引不能用该入口任意回滚。
3. 对对象或设置优先调用 `RestoreObjectBackup<T>(name, id)` / `RestoreSettingBackup<T>(name)`，使用当前 Store 的序列化配置和目标类型复核备份。发生回退后必须使用原读取类型。原有非泛型入口会沿用已记录的类型，未记录类型时只检查 JSON 结构。对象恢复会清掉对应缓存，索引恢复清空对象缓存。
4. 恢复保留 `.bak`，已有主件另存为 `.corrupt-*`，返回原件保留路径；原主件不存在时返回 null。核对恢复后的实际读取结果，再按业务继续写入。

读到备份后，当前 Store 会保护对应文件，`ClearCache()` 不解除保护。不同拼写是否指向同一份备份由文件系统决定。成功恢复或显式删除该对象、槽位或设置目录后，才允许再次写入。重开 Store 时不会持久化 CLR 类型。已有 `.bak` 时，保存会在替换前按待写对象的实际类型和当前 Converter 重新读取主件，读取失败则拒绝覆盖。相同文件应始终使用相同的业务类型。保存过程中的这次校验运行在 IO 线程，Converter 不得依赖 Unity 主线程。读取、写前校验和恢复都会拒绝 Converter 返回的空值或与目标类型不兼容的对象。

主件损坏且没有有效备份、索引版本不符，或根内已有存档却没有索引时会拒绝打开 / 操作，不自动修造空索引。版本不支持抛 `SaveVersionException`，需要先恢复的写入抛 `SaveRecoveryRequiredException`。根锁冲突时先结束原 owner，而非绕过锁并发打开。

## 存储格式与文件边界

- `SaveStore.FormatVersion == 2`；索引为 `<root>/SaveData/SaveSystemData.json`，槽对象为 `<root>/SaveData/<槽ID>/<文件名>.json`，全局设置为 `<root>/Setting/<文件名>.json`。
- 索引使用固定 `DataVersion/SaveItemDict/CurrentSaveID` JSON 键；槽元数据使用 `SaveID/CreateTime/LastSaveTime/DisplayName/Note`。C# 属性 `SaveId/CurrentSaveId` 不改变磁盘键。
- 对象和设置使用裸 JSON，索引的固定序列化配置不受用户 Converter 影响。单文件写入先 flush 临时文件，再原子替换，并保留上一份 `.bak`。
- 文件名不含扩展名，不支持子目录；拒绝路径分隔符、`..`、非法字符、末尾点 / 空格、Windows 保留设备名及超过 200 字符的名称，非法时抛 `ArgumentException`。
- 根必须是明确的非文件系统根目录，路径检查拒绝穿越已有链接。同根使用排他 `.yl-save.lock`；不要让另一个 Store、进程或默认 owner 同时使用该根。
- 删除使用 `.deleted-*` 软删除，不是安全擦除，也不自动清理。跨索引 / 目录操作不是全根多文件掉电事务；故障时保留的 staging / tomb 和原件是恢复证据，不应直接清除。

## 所有权、异步与限制

自建 `new SaveStore(rootPath)` 时由创建者 `Dispose()`，并在另一 owner 打开同根前完成释放。`SaveManager.Store` 只借用默认 owner，不能由业务消费者释放；默认 owner 由应用级 `SaveManager.Close()`、换根与 Unity 会话退出管理。

默认根是 Unity 主线程捕获的 `Application.persistentDataPath`。编辑器读取 `StorageRoot` 不创建 Store，首次读取 `Store` 才懒建并可能访问真实目录。工作线程使用前先在主线程捕获默认路径，或设置显式根；`SetStorageRoot(path)` 关闭、取消并排空原 owner，只换路径，不复制数据。

`DefaultSerializerSettings` 是默认 Store 共用的配置原实例，并发前配置；关闭 / 换根不重置它。`DefaultSerializationFormat` 只在默认 Store 创建时应用，当前排版用 `Store.SerializationFormat`，再次读取 `Store` 不覆盖实例配置。独立 Store 同样须在并发前配置其 `SerializerSettings`。

- 同槽串行、跨槽可并发。保存先在调用线程序列化 JSON 快照，再进行异步 IO；同步反序列化在调用线程，异步读取及 Converter 在线程池，不得调用 Unity API。
- Converter 必须能并发使用，不能重入同 owner 的内部操作或释放路径。禁止 `TypeNameHandling` 从 JSON 实例化 CLR 类型。
- Async 方法可接收 `CancellationToken`，取消在单文件原子提交点前有效；提交后报告成功，不把已落盘结果改报取消。取消不代表已撤销其他文件或业务副作用。
- `Dispose/Close/SetStorageRoot` 拒绝原 owner 的新操作、取消排队并等待活动操作退出；这是阻塞式排空，不能从本 owner 的 Converter 中重入。
- 本包没有内建加密、认证、密钥来源、云同步或自动格式转换，备份和路径检查不构成这些保证；不承诺解决所有文件系统或超长路径问题。平台文件系统、持久目录和 AOT 行为须由实际应用验证。

## 可选组合与相关文档

本包自带 `SerializedVector2/SerializedVector3/SerializedColor` 及转换扩展，用于保存 Unity 数值。普通 DTO 和标准字典即可独立使用 Save。

需要 Unity Inspector 中的通用字典时，可另装主包使用 `YLFramework.Serialization.SerializedDictionary<TKey,TValue>`；其运行时、Inspector 和 JSON 投影边界完整说明归[主包 Serialization](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/Serialization.md)，不是 Save 的安装依赖。

- [公共安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)
- [框架快速开始](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/QuickStart.md)

跨包资料按包 ID 和包内路径定位。

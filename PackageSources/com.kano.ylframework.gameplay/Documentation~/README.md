# Gameplay 使用手册

Gameplay 包含 Skill、Buff、Mission、Equipment 四个独立领域。ScriptableObject 资产保存共享定义，Manager 创建或登记运行实例；领域逻辑不把可变状态写回源资产，也不自动接管背包、属性、奖励发放或存档。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | `com.kano.ylframework.gameplay` 依赖 `com.kano.ylframework`、`com.unity.addressables` 和 `com.unity.nuget.newtonsoft-json`。工作簿另装 `com.kano.ylframework.excel` 及其依赖 `com.kano.ylframework.data-assets`。 |
| 程序集 | 按领域直接引用 `YLFramework.Skill`、`YLFramework.Buff`、`YLFramework.Mission`、`YLFramework.Equipment`。使用 Resource 时加 `YLFramework.Runtime`。作者工具位于仅限 Editor 的 `YLFramework.Gameplay.Editor`。 |
| 命名空间 | 各域运行时命名空间与程序集同名，资源用 `YLFramework.Resource`。作者工具分别用 `YLFramework.Editor.Skill`、`YLFramework.Editor.Buff`、`YLFramework.Editor.Mission`、`YLFramework.Editor.Equipment`。 |
| 初始化 | 在主线程用对应 Manager 的 `AddConfig` 登记已有根，或在应用启动 `ResourceStartup` 后等待 `LoadConfigAsync`，再创建实例。 |
| 生命周期与释放 | 宿主退出时对技能、Buff、装备调用 `CloseHost`。登记方用 `RemoveConfig` 移除自己的根，全域退出才用 `Shutdown`。应用最后停止资源系统。 |

## 前置与入口

| 领域 | namespace / Runtime 程序集 | 配置根与入口 |
| --- | --- | --- |
| 技能 | `YLFramework.Skill` | `SkillsConfig`、`SkillManager` |
| Buff | `YLFramework.Buff` | `BuffsConfig`、`BuffManager` |
| 任务 | `YLFramework.Mission` | `MissionsConfig`、`MissionManager` |
| 装备 | `YLFramework.Equipment` | `EquipmentsConfig`、`EquipmentManager` |

四域各有自己的 Manager，Buff 和 Mission 程序集另显式引用 Json.NET。普通作者流程不需要 Excel，四域配置也不继承 DataAssets 的根或条目。

### 根内查询

持有配置根时可直接调用 `skills.GetSkillConfigData(id)`、`buffs.GetBuffData(id)`、`missions.GetMissionConfigData(id)`、`missions.GetMissionParam(name)` 和 `equipments.GetEquipmentConfigData(id)`。这些查询借读共享定义，无需登记。列表出现重复 ID 或重复参数名称时，对应索引拒绝查询。修正条目后可直接重试。修改 ID 或替换同一位置的条目时，即使数量未变也会重新核对。

### 编辑器脚本筛选

自定义编辑器可用 `TypeCache.GetTypesDerivedFrom<BuffConfigData>()` 或 `TypeCache.GetTypesDerivedFrom<MissionConfigData>()` 枚举条目派生类。需要基类时显式加入。若要创建实例，须排除抽象类和开放泛型。

技能、Buff 和任务的运行脚本必须是可实例化的类型，具有公开无参构造函数。选择菜单和刷新绑定会排除抽象类、开放泛型和缺少此构造函数的脚本。可直接使用具体基类 `MissionBase` 和 `BuffBase`。`SkillBase` 是抽象类，需绑定具体派生类。

## 最小用法

以 Mission 为例，在 `Assets/Create/YLFramework/玩法/任务配置` 创建根。打开 `YLFramework/玩法/任务配置` 创建 ID 1 的条目，绑定 `YLFramework.Mission.MissionBase` 或其具体派生类。参数与条件按任务需要配置并保存。

**完整示例** 将 `MissionExample.cs` 挂到场景对象，把根赋给 `root`。本组件独占该根的登记责任，停用时按登记时的名称移除。

```csharp refs=YLFramework.Mission
using UnityEngine;
using YLFramework.Mission;

public sealed class MissionExample : MonoBehaviour
{
    [SerializeField] private MissionsConfig root;
    private string registeredName;

    private void OnEnable()
    {
        var nameAtRegistration = root.name;
        if (MissionManager.AddConfig(root))
        {
            registeredName = nameAtRegistration;
        }
        var mission = MissionManager.GetMission(nameAtRegistration, 1);
        if (mission == null)
        {
            Debug.LogError("未找到任务 1");
            return;
        }
        mission.State = MissionState.InProgress;
        Debug.Log($"任务状态={mission.State}，进度={mission.Progress}");
    }

    private void OnDisable()
    {
        if (registeredName != null)
        {
            var nameToRemove = registeredName;
            registeredName = null;
            MissionManager.RemoveConfig(nameToRemove);
        }
    }
}
```

任务进入执行态时会立即检查已有条件；空条件不会自动完成。此例用直接引用借用资产，应用须让源根及其条目在登记期间存活。

## 配置资源与初始化

`AddConfig` 借用已经加载的根，不取得外部资产所有权。按地址加载前由应用启动并持有 `ResourceStartup`，业务借用其 `Resources`。根与 Prefab 使用官方 Addressables 条目：`new ResourceAddress("game", "config/skills")` 对应唯一地址 `game/config/skills`，不挂载私有目录或维护另一套类型清单。

| 入口 | 行为 |
| --- | --- |
| `Manager.AddConfig(root)` | 外部负责保活。首次登记返回 `true`，同一根已登记时返回 `false`，重复调用方不负责移除 |
| `Manager.LoadConfig(resources, address)` | 同步取得已加载的 `TConfig`，首次登记增持根租约。冷资源抛 `ResourceException`，`Kind == ResourceError.InProgress` |
| `Manager.LoadConfigAsync(resources, address)` | 返回 `Task<TConfig>`。结果为实际登记的配表根，首次登记由对应 Manager 持有独立 `AssetLease` |

同步和异步加载分别返回 `TConfig` 和 `Task<TConfig>`，其中 `TConfig` 依次为 `SkillsConfig`、`BuffsConfig`、`MissionsConfig` 或 `EquipmentsConfig`。同一根再次加载时只返回借读引用，原登记方继续负责保活与移除。对通过 `AddConfig` 借入的根调用加载入口，不会将外部持有责任转给管理器。

只加载技能时，删除 Buff、Mission 和 Equipment 的调用及相应的 `using`。业务 asmdef 引用 `YLFramework.Skill` 与 `YLFramework.Runtime` 即可。

**完整示例** 引用四个领域程序集和 `YLFramework.Runtime`。由管理四域登记的应用在 Unity 主线程执行 `await GameplayConfigLoader.LoadAsync(startup.Resources)`，其中 `startup` 是已启动的 `ResourceStartup`。

```csharp refs=YLFramework.Runtime,YLFramework.Skill,YLFramework.Buff,YLFramework.Mission,YLFramework.Equipment
using System.Threading.Tasks;
using YLFramework.Buff;
using YLFramework.Equipment;
using YLFramework.Mission;
using YLFramework.Resource;
using YLFramework.Skill;

public static class GameplayConfigLoader
{
    public static async Task LoadAsync(ResourceSystem resources)
    {
        var skills = await SkillManager.LoadConfigAsync(resources, new ResourceAddress("game", "config/skills"));
        var definition = skills.GetSkillConfigData(1);
        await BuffManager.LoadConfigAsync(resources, new ResourceAddress("game", "config/buffs"));
        await MissionManager.LoadConfigAsync(resources, new ResourceAddress("game", "config/missions"));
        await EquipmentManager.LoadConfigAsync(resources, new ResourceAddress("game", "config/equipment"));
    }
}
```

这些操作各自登记，不是四域事务；后一步失败不回滚前面的成功根。应用按自身登记记录收尾，不在异常处理中无条件关闭他人共用的领域。配置根租约不是 Task 的返回值，不对 Task 使用 `using`；由登记方 `RemoveConfig` 或对应 Manager `Shutdown()` 归还。条目借读根，运行时副本与实例责任仍按各域规则管理。

每个 Manager 独立跟踪本域的在途请求。即使底层共享同一份加载，`Shutdown()` 也只取消本域等待。关闭后可以重新加载，旧请求不会把结果登记到新会话。重复登记或校验失败时，未接管的租约由本次加载归还。Mission 按本次登记记录接管租约，构造器中替换同名配表会使旧登记取消。

同步入口不会查找或阻塞加载冷资产，也不因外部 Addressables 已加载就自动命中。

**方法片段** 可替换上例 `LoadAsync` 中的技能加载语句，沿用该方法的 `using` 和 `resources`。预加载失败会向等待方抛出异常，登记成功后仍由应用负责移除配置。

```csharp
var address = new ResourceAddress("game", "config/skills");
using var warm = await resources.AcquireAssetAsync<SkillsConfig>(address);
var skills = SkillManager.LoadConfig(resources, address);
// 首次登记时 Manager 独立持有根租约。已有登记仍由原登记方保活。
```

反射创建的技能、Buff、任务、装备 CLR 类型须为具体类型、满足各域构造要求，并由应用在 IL2CPP 中保留。采用官方资源内容流程不替代业务反射 / AOT 保留。

Skill、Buff 和 Equipment 在登记时核对并记录每个 ID 的归属、槽位及运行类型。登记期间保持定义不变。要切换条目、修改 ID 或运行类型，先结束使用、移除原登记，再修改并重新登记。添加过程中撤销并替换同 ID 的根时，原请求终止，后续调用使用新登记。

Manager 不返回 DataAssets 式的每消费者登记 token。配置登记和移除应由一个明确的应用所有者管理；宿主组件不能在自己退出时随意移除其他宿主共用的根。不同域的 ID 互不混合，Skill / Buff / Equipment 各自在全部已登记根之间要求 ID 唯一；Mission 的任务 ID 属于各根，参数按根内名称查询。

## Skill 技能

从 `YLFramework/玩法/技能配置` 打开窗口。顶部可切换、定位或新建配表，当前选择按工程记住。用名称或 ID 搜索技能，点击「新建」选择配表允许的数据类型。宽窗口左侧是列表，右侧编辑详情。窄窗口可切换「技能列表」和「详情」，也可双击列表中的技能进入详情，点击「列表」返回。

新建条目时，只有一种可用数据类型的配表可直接选择运行脚本，也可以选择「空白配置」。有多种数据类型时先选择数据类型，再在详情中绑定脚本。右键「创建副本」会为副本分配新 ID、显示名和目标配表，保留源脚本绑定，保存为独立资产后选中。删除前请核对确认框中的名称和 ID。受管目录内的独占资产文件删除后无法通过 Undo 恢复，外部借用资产只解除引用。

宿主实现 `IEquippableSkill`，稳定持有已初始化的 `Dictionary<int, SkillBase> Skills`，并实现 `CanRelease()`。配置条目 `skillClassFullName` 绑定有 public 无参构造的具体 `SkillBase` 派生类。

1. `SkillManager.AddSkills(host, id)` 分配池化运行技能和独立配置副本，挂接宿主并接入更新后调用 `OnAdd`；回调中移除或关闭可使返回值为 null。
2. 调用实例 `Release()` 并检查返回的 `ReleaseSkillStatus`。每次调用只做一轮释放检查，被拒绝时直接返回本轮的限制原因。它检查挂接、宿主许可、正在释放、冷却、自身条件和并行限制。
3. `RemoveSkills` 移除指定技能，宿主结束用 `CloseHost(host)`；源配置由登记方 `RemoveConfig(root)`，全域退出用 `Shutdown()`。

释放状态在回调前更新。持续时间达到后仍须 `IsComplete()` 允许才自然结束，冷却只在非释放状态推进。`IsCooldown == true` 表示冷却已完成，可释放；`ReleasingProgress` 在结束时清零，不能据它判断技能是否已经结束。

`Cancel()` 受 `AllowCancellation` 限制，`Interrupt()` 强制中断且不发自然完成通知；两者不直接清除冷却。并行技能允许双方任一运行列表声明对方 ID。运行计时和取消设置由定义初始化，之后修改配置字段不自动同步这些运行值。

回调同步执行，异常会中断相应通知链；技能按挂接和施放轮次检查回调结果。释放中断、移除或重新施放后，旧的更新与完成判定不再作用于新一轮。批量添加 / 移除逐项执行，中途失败不承诺回滚已成功项。

Skill 和 Buff 在每次更新开始时先确定要遍历的宿主。轮到某个宿主时，才记录它当前的技能或 Buff 列表。因此，回调给尚未遍历的已有宿主添加实例，该实例可能在本轮就收到更新。嵌套更新使用独立的列表，不改写外层遍历范围。移除后的实例由对应 Manager 归还，业务侧不要手动回收。调用方持有的查询列表由调用方管理。

## Buff 与效果

宿主实现 `IAddableBuff`，持有已初始化的 `List<BuffBase> Buffs`，提供 `CanAdd`、`OnAddBuff`、`OnRemoveBuff`。`BuffManager.AddBuff(host, id, userData)` 使用默认时长，也可明确传入本次 `duration`。

- `BuffMode.Single` 先移除宿主已有同 ID 实例，再添加新的，不是在原实例上刷新时间。
- `Additive` 保留多个同 ID 实例，分别计时，不自动合并为层数计数器。持续时间小于等于 0 时不按时间自动移除。
- 添加时复制定义及每项效果，重复效果引用仍保留为重复项。列表与效果索引先提交，再调用实例 `OnAdd`；仍有效时才通知宿主 `OnAddBuff`。
- 宿主或实例拒绝、宿主失效、回调中移除时可返回 null；同宿主同 ID 的嵌套添加抛错。回调失败会清理本域挂接，不撤销外部业务副作用。
- `ContainsEffect(host, id)` 只查询效果 ID 是否存在。`EffectData` 描述效果定义，实际增益由业务实现。
- `GetEffects<T>(host, results)` 收集所有符合 `effect is T` 的效果，包括 `T` 的派生类型。带 `id` 的重载还要求 `effect.id == id`。`GetEffectsByType<T>(host, results, type)` 则同时要求 `effect.type == type`，其中 `type` 是业务分类编号。
- 这三个列表查询都先清空调用方的 `results`，再写入匹配的运行时引用。重复项保留，引用只在所属 Buff 有效期间使用。
- 用 `RemoveBuff` 或实例 `Remove()` 结束单项，宿主结束用 `CloseHost`，全域退出用 `Shutdown`。`userData` 的释放由业务自己负责。

`OnRemoveBuff` 期间实例已出列表但尚未归还，只在回调内读取本次数据，不能保留引用等待下一帧。效果与 Buff 的可变业务行为由实现方自行应用和撤销。

## Mission 任务与参数

`MissionManager.AddConfig` 复制任务定义、条件与参数配置，运行值和订阅独立于源根。根名 / 名称哈希、任务 ID、参数名称和条件引用都在登记阶段校验，失败时清理本次运行态。任务构造期间再次登记或加载同一根会抛出 `InvalidOperationException`。只有整表完成登记后，计数、查询和参数读写才会看见它，此时重复加载可借读该根。`GetConfig` 返回源根，`GetMission` 返回运行实例。

`MissionBase.State` 为 `NotStarted/InProgress/Completed`。进入 `InProgress` 绑定条件监听并立即校验；非空条件全部满足才自动完成，多条件 `Progress` 是各条件进度的乘积，不是平均值。`rewards` 仅保存奖励定义，不执行发奖。

通过 `SetBool/SetInt/SetFloat`、`AddInt/AddFloat` 更新运行参数，用对应 getter 读取。Manager 执行 `onlySetInProgress` 和 `onlySetLarger` 约束；直接写 `MissionParameter.Value` 不检查这些策略，`SetValueWithoutNotify` 更不会重算条件或通知。

`MissionCondition.Met` 和 `MissionCondition.ProgressValueChanged` 是 C# 事件。保存自己的处理器，用 `+=` 订阅并在结束监听时用 `-=` 退订。

条件驱动完成时，`resetParamOnCompleted` 控制完成后对未被其他执行中任务引用的参数归零；直接将 `State` 设为 `Completed` 不执行这段条件完成重置。状态、进度和参数通知同步执行，业务必须避免让副作用重复触发。

Mission 没有宿主 `CloseHost`。`Reset(rootName)` 保留登记和租约，但重置任务状态、参数值、业务订阅和任务自定义数据，然后重绑条件；需要业务通知时重新订阅。`RemoveConfig(name/hash)` 释放根运行态和租约，`Shutdown()` 关闭全域。

## Equipment 装备

宿主实现 `IEquippable`，持有稳定且已初始化的 `List<IEquipment> Equipments` 和 `CanEquip`；运行装备实现 `IEquipment` 的定义、穿戴者与四个生命周期回调。

`EquipmentType.Asset` 由 Resource 取得 Prefab 并通过 `Rent` 复用或新建实例，根节点必须恰有一个 `IEquipment` 组件；`Script` 使用有 public 无参构造、非抽象且不继承 `UnityEngine.Object` 的普通类。`projectName/assetName` 投影为官方 Prefab 地址 `projectName/assetName`，与图标地址独立。

1. `CreateEquipment(id)` 为自有实例赋共享 `EquipmentData`、空 `Equipper` 后调用 `OnLoaded`，不承诺早于 Prefab 的原生 `Awake/OnEnable`。
2. `Equip(host, equipment)` 返回 `EquipState`；同一实例已有挂载时返回 `AlreadyEquipped`，同 ID 的不同实例可以同时装备。`CreateAndEquip` 合并创建与尝试挂接。
3. `Unequip(equipment, false)` 卸下但保留可重装的自有实例；默认 `destroy == true` 会安排归还。最终用 `DestroyEquipment`、移除所属根或 `Shutdown` 归还保留实例。

首次加载 Asset 装备时，调用返回 `Task<IEquipment>` 的 `CreateEquipmentAsync(id)` 或 `CreateAndEquipAsync(host, id)`。入口会先异步取得 Prefab，再通过 `Rent` 复用或创建实例。

**方法片段** 在 Unity 主线程的 `async Task` 方法中使用。引入 `YLFramework.Equipment`，传入已初始化 `Equipments` 集合的 `IEquippable host`。先登记包含 ID `1001` 的装备配置，或将示例 ID 换成实际值。Asset 装备还需应用先启动当前 Resource 会话，即使配置根由 `AddConfig` 直接登记。调用方处理取消和异常，宿主退出时调用 `EquipmentManager.CloseHost(host)`。

```csharp
var equipment = await EquipmentManager.CreateAndEquipAsync(host, 1001);
if (equipment == null)
{
    UnityEngine.Debug.Log("宿主拒绝装备或挂接未成功");
    return;
}
UnityEngine.Debug.Log("已装备 1001");
```

`CreateEquipment/CreateAndEquip` 保留 Script 和已加载 Prefab 的同步热路径；Asset 未命中热资源时抛 `ResourceException`，`Kind == ResourceError.InProgress`，应改异步入口或显式先预载。冷地址错误、组件数不等于 1、配置/生命周期异常均明确失败，不静默转换为 null。

Manager 创建的 Asset / Script 实例分别持有 `InstanceLease` 或 CLR 池责任。直接 `Equip` 外部对象只借用，不转移创建、销毁或回池责任，外部 owner 保活定义和资源；自有对象归还触发 `OnUnloaded`，外部对象只解除挂载。

回调失败会撤销本域挂载并清理，不回滚任意外部属性或背包副作用。归还后的原始 `IEquipment` 引用不得继续使用，没有跨 checkout 的公开 Handle 保护。

宿主退出用 `CloseHost`，同时取消该宿主尚在等待 Prefab 的创建请求，不取消其他宿主的等待。`RemoveConfig` 取消使用该配置的在途装备创建，`Shutdown` 取消本域等待；原生加载仍按 Resource 协议排空，关闭后不发布迟到实例。等待被取消时 Task 以取消结束，其他加载或生命周期错误由 await 传播。

关闭屏障期间拒绝回调重新装备到该宿主，延迟归还在最外层操作收尾时完成；完整收尾后仍可重新使用有效宿主。临时卸装可用 `Unequip/UnequipAll` 并自行决定保留或归还实例。源定义不保存耐久、冷却等实例状态。

## 作者工具与格式

从 `YLFramework/玩法` 打开技能配置、Buff 配置、效果配置、装备配置和任务配置。技能、Buff、装备和任务的配置根也可在 `Assets/Create/YLFramework/玩法` 创建。各域工具支持列表重排、字段 Undo 和资源预览；各工具按本域所有权删除自有条目，外部引用只解除关联，冲突不覆盖。

资源地址支持手输和选择。点「Project ID」右侧的下箭头选择项目，再点「项目内路径」右侧的圆点选择该项目下的 Addressables 地址。装备的实例来源只列出 GameObject 主资产。也可以手工把 `projectId/path` 拆成两项填写。切换项目保留原路径，请核对预览。

宽窗口可拖动分隔线调整列表和详情的宽度。窄窗口双击条目进入详情，点击「列表」返回。「定位配表」指向表资产，「定位条目」指向当前选中的资产。配表窗口顶部可切换和新建配表，列表中的「新建」负责添加条目。搜索结果为空时可直接清除筛选。删除前请核对确认框中的对象与影响范围。

| 窗口 | 常用操作 |
|---|---|
| 技能配置 | 在「可同时释放的技能」中添加、替换或移除同表技能。选择时可搜索名称或 ID，按 Enter 应用高亮项，按 Esc 取消。运行脚本与配置脚本分别显示。 |
| Buff 配置 | 按顺序添加关联效果，允许重复引用。「移除」只解除这一项关联。「编辑」打开效果配置并定位对应定义。 |
| 效果配置 | 效果按脚本类型分组。同名类型会补上区分信息，悬停可看全名。可同时搜索和筛选业务分类。只读时仍可选择基础字段的文字，在列表右键选择「创建副本」后可编辑副本。窄栏在详情中查看完整描述。按列排序仅调整各组内匹配项，筛选外的槽位不动。撤销或编辑后若当前顺序不再符合排序规则，表头会清除箭头。折叠不改变排序范围，手动调整组内顺序前先清除筛选。折叠后看不到的效果不参与右键删除。删除独立效果资产不可撤销，已有 Buff 引用可能失效。 |
| 装备配置 | 「配置类型」只读。切换实例来源会保留另一种来源的设置。`Asset` 编辑 Prefab 的 Project ID 和项目内路径，`Script` 编辑运行脚本，同名类型显示区分前缀，悬停可查完整类型和脚本路径。运行期间只读。「刷新」会重新扫描当前配表目录，并刷新项目内装备脚本绑定。 |
| 任务配置 | 「任务」和「参数」分别保留搜索及选择。可从完成条件定位参数，再返回原任务。完成条件会按可见高度调整行数，长列表可在卡片内滚动。在「任务奖励」展开后，可增删和拖动奖励项。运行值来自已登记的任务配表。布尔参数的「仅允许从假变为真」限制 `SetBool`，任务完成时的重置规则不变。 |

**配置图标**　在技能、Buff、任务或装备的「基础信息」中展开「图标」，选择或输入 Project ID 和项目内路径。有效预览可点击定位主资产。装备图标与实例来源的 Prefab 地址分别保存。

**添加条目字段**　在 `SkillConfigData` 派生类中声明 `[Header("位移参数")] [UnityEngine.Range(1, 12)] public float moveDistance = 6;`，文件顶部引入 `UnityEngine`。在「技能配置」中新建该类型的条目，展开详情的「自定义属性」，应看到「位移参数」小标题和初始值为 6 的滑杆。拖窄详情栏时，普通字段随可用宽度排版。

五个配置窗口会把专用控件尚未显示的可见顶层序列化字段收进「自定义属性」。`[Header]` 只为所在字段添加小标题。列表、嵌套对象和自定义 `PropertyDrawer` 保留 Unity 的绘制方式。字段显式标注了 [主包的 `CustomPropertyGui`](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/Attributes.md#custompropertygui) 派生特性时，窗口优先调用该绘制器。

**直接在 Project 选中资产**　技能、Buff、任务和装备的派生配表根在默认 Inspector 中保留「打开配表窗口」，新增的可见字段列在「自定义属性」。技能、Buff、任务和效果条目默认只读，效果可点「编辑效果」跳转。装备条目可在编辑模式下直接修改。为派生配表根或效果提供自己的 `CustomEditor` 时，Unity 优先使用该编辑器。

在 Buff 的「关联效果」和任务的完成条件中，点击选择按钮打开搜索框。勾号表示当前绑定，Enter 提交高亮的候选，方向键移动候选。按 Esc 或点击弹窗外部取消。效果选择器只展示已登记的效果，按列排序只改变候选视图。任务参数可搜索说明，方向键会跳过重名、空名或类型无效的参数。若编辑期间原条件、来源配表或效果列表发生变化，请重新选择。粘贴任务时若任一来源已删除，或参数剪贴板内容已损坏，窗口会提示重新复制并保留当前配表。重新选择已绑定的任务参数会保留比较符和目标值。改绑另一个 Bool 参数时，目标值 1 表示 True，其余值归零。可一次撤销这次选择。

在「完成条件」里点「+ 条件」，选中参数后才会添加一行。所有条件都需满足。以 `Ammo < 5` 为例，可直接改比较符和目标值，点行尾「⋯」查看参数、移动或移除条件。用 `True` 和 `False` 选择布尔目标。取消选择不会留下空条件。

在参数详情展开「关联任务」，按名称和 ID 识别任务，点击对应条件跳转。一个任务引用同一参数多次时只计一个任务，各次引用都能定位。遇到重复 ID 或来源已变，请先核对配表并重新选择。

删除参数只会删除定义并保存配表。按原参数名搜索任务，能找出仍在引用它的条件。要恢复时，可选现有参数，或从缺失行点「新建参数」。核对名称和类型后点「新建并保存」。恢复原名可能重新启用多条任务条件，先核对影响列表，再点「确认恢复引用」。如果使用不同名称，还要明确「绑定并返回任务」。在任务配置的参数页改名时，若新名称已有缺失引用，请同时核对跟随改名的旧引用和重新启用的条件。使用自绘参数树或 Inspector 扩展时，这种改名会被拒绝，需回到任务配置窗口确认。取消绑定不会撤销已经保存的新参数。

修改任务参数的类型时，先核对受影响的任务和条件。选择只修改类型后，原比较符与目标不会被批量改写。比如 `Ammo < 5` 改成 Bool 后，原目标 5 无法与真假值匹配，请在对应任务中明确选择 True 或 False。

装备或任务参数改名、换绑或移除任务条件后，若当前条目不再匹配搜索词，窗口自动清空搜索并保留当前编辑项。手动清空搜索仍会恢复此前隐藏的选项。浏览、筛选和切换条目不会主动保存。底栏提示「未保存」时，可用 Unity 的 `File → Save Project` 保存资产，这也会保存项目中其他已修改的资产。只移除一部分重复槽位时，窗口保留尚有其他槽位引用的装备文件。

派生技能、Buff、效果或任务窗口时，若要保留默认布局，在每次 `OnGUI()` 中调用一次 `base.OnGUI()`。只接管一栏时，重写该栏的绘制方法并省略该方法的基类调用。整窗自绘时始终跳过 `base.OnGUI()`。

在配置窗口移除条目时，只有 `parent` 指向当前根，且位于根文件内或根专属目录直属独占文件中的条目才会被删除。归属不符时只解除当前列表中的引用，保留原资产。

从 Project 窗口删除技能、Buff、任务或装备配表时，Unity 确认删除后才会清理该表专属目录中直接拥有的独占条目。其他配表或项目资产仍在引用的条目、混有子资产的文件、未登记文件和子目录会保留下来。请按 Console 提示检查保留目录。删除整个目录或从文件系统移除配表时，不保证触发逐表清理。

装备条目位于 `Assets/YLFrameworkData/Equipment/<根GUID>/`，显式刷新才补入本根条目，getter 不扫描或写盘。在 `Edit > Project Settings > YLFramework > Buff` 管理效果分类。也可以在效果配置窗口点击「分类设置」打开此页。拖动分类行可调整顺序，分类 ID 和效果资产已记录的分类保持不变。已打开的设置与效果窗口共享同一份磁盘版本。外部修改后，保存分类、效果登记和重排会拒绝覆盖。可在设置页核对冲突，保存失败时在页首重试。发现外部变更时，无待保存分类可直接「重新读取磁盘设置」。若存在未保存的分类，须选择「放弃更改…」并确认，取消会保留当前更改。已打开的效果窗口会随重新读取更新，重读和筛选不会自动补回空登记表中的效果。设置文件路径为

```text
ProjectSettings/YLFramework/Core/YLFramework.Editor.Buff.BuffSystemSettings.asset
```

设置保存效果分类、资产登记和类型分组。缺失时创建当前设置，路径存在类型冲突、链接或无法唯一匹配实际类型的对象时拒绝，不覆盖未知输出。配置、效果资产、生成脚本及项目设置属于使用工程，卸载包不会代为删除；卸载前由应用清理自身类型和组件引用。

任务及参数列表的右键操作包括「创建副本」「复制」和「粘贴」。参数类型显示为 `Float`、`Int` 或 `Bool`，条件编辑时布尔目标显示为 `True` 或 `False`。在任务配置窗口新建 `Float` 条件时可选 `>`、`<`、`>=`、`<=`，已有的 `==` 和 `!=` 条件仍会执行。脚本引用沿用业务类型名。Unity 序列化字段仍采用定义声明的 camelCase，工作簿和 JSON 沿用各自的显式格式协议。

| 位置 | 当前协议 |
| --- | --- |
| 根的 Excel 列 | `startId → start_id`、`typeScriptGuid → type_script_guid` |
| Skill Excel | `skillName → skill_name`、`cooldownSeconds → cooling_time`、`simultaneousSkillIds → canbe_released_at_the_same_time`、`allowCancellation → active_cancellation` |
| Buff Excel | `id → buff_id`、`buffName → buff_name`、`buffClassFullName → buff_class_full_name`、`effectName → effect_name` |
| Mission Excel | `missionName → mission_name`、`missionTypeClassFullName → mission_type_class_fullname`、`resetParamOnCompleted → reset_param_on_completed` |
| Mission JSON / Excel | `paramName → param_name`、`onlySetInProgress → only_can_set_in_progress`、`onlySetLarger → only_can_set_larger`、`description → des`、`customData → custom_data` |
| Equipment Excel | `equipmentName → equipment_name`、`equipmentClassFullName → equipment_class_full_name` |
| Mission 剪贴板 | 条目 `YLFramework.Mission.Objects.v1:`、参数 `YLFramework.MissionSystem.CopyParamter` |

这些是当前格式，不应仅按 C# 字段名改写键或前缀。Excel 的具体表头、全量暂存校验和参数独立提交见所属包适配手册，本包不引入 MiniExcel。

## 生命周期、错误与限制

- 在 Unity 主线程访问资产、Manager 和宿主。Skill / Buff 管理器接入更新后按需收尾；宿主的集合通过 Manager 修改，不直接清列表绕过效果、回调与池责任。
- 宿主停用、销毁或场景结束时明确处理本方实例；普通 CLR 宿主必须显式调用关闭入口。`CloseHost` 不销毁宿主，完整收尾后可再次装备；Equipment 的回调屏障与延迟归还见上文。
- 关闭顺序是先停止业务借读和新建请求，再用 `CloseHost` 收尾 Skill / Buff / Equipment 宿主，登记方移除自己持有的配置；只有全域退出才调用对应 `Shutdown()`。Mission 没有 `CloseHost`，用 `RemoveConfig` 或全域 `Shutdown`。
- 各 Manager 的 `Shutdown` 仅取消自己的在途配置加载并归还本域更新、池、回调和独立根租约；不会取消另一域加载或停止共享 Resource。装备配置根保留到相关实例及收尾责任结束，不能提前释放定义。
- 关闭业务 Module 或 Resource Scope 后，配置登记方仍须调用对应的 `RemoveConfig` 或 `Shutdown`。最后由应用执行 `await startup.StopAsync()`。若其他消费者仍持有独立租约，等待会抛出 `ResourceException`。仅在 `Kind == ResourceError.Busy` 时，通知持有人归还阻塞租约，等归还完成后用原 `ResourceStartup` 重试。
- 运行实例和回调引用仅在当前挂接 / checkout 有效，结束后不得保留作后续调用。退订业务监听与释放业务 `UserData` 仍由订阅者 / 创建者负责。
- 配置类型错误、ID 冲突、缺失参数、非法宿主或关闭期间新增责任会按各 API 合同拒绝。异步登记失败只归还本次取得的根租约，不移除其他成功配置；Manager 关闭取消自己的等待，迟到结果不重新登记。清理可能在尝试其余对象后汇总异常；记录并修复原因，不通过重写源定义掩盖失败。
- 资源按官方 Addressables 内容流程与 Player 配套构建、发布和验证，不维护另一套私有 Catalog / 摘要；一次 Editor 成功不代表任意 SDK、平台或 Player 后端已验证。

## 相关文档

- [包入口](../README.md)
- [Excel Gameplay 适配](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.excel/Documentation~/Gameplay.md)
- [Resource 使用说明](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/Resource.md)
- [独立 Save 手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.save/Documentation~/README.md)：应用自行选择 DTO 和持久化时机，不自动保存领域运行实例。
- [公共安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)与[框架快速开始](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/QuickStart.md)

跨包资料按包 ID 和包内路径定位。

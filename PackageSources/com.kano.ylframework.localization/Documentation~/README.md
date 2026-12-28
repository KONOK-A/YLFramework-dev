# Localization 使用手册

> [包入口](../README.md)

官方 Localization 拥有 Locale、翻译正文、表集合、Smart Strings、fallback 和 Addressables 内容。YL 负责消费者作用域、业务变量和本组内容就绪，不维护第二份翻译数据库。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | `com.kano.ylframework.localization` 依赖 `com.kano.ylframework`、`com.unity.ugui`、`com.unity.localization`（1.5.14）。配置表校验选装 `com.kano.ylframework.data-assets`，工作簿再装 `com.kano.ylframework.excel`。 |
| 程序集 | 引用 `YLFramework.Localization`。下文的计数器还需 `YLFramework.Runtime`、`Unity.Localization`、`UnityEngine.UI`。使用 TMP 组件另引 `YLFramework.Localization.TMP`。导入 Basic UI 后，样例生成器 `YLFramework.Localization.Sample.Editor` 引用 `YLFramework.Editor`，运行时代码无需引用这两个程序集。 |
| 命名空间 | 组件与会话用 `YLFramework.Localization`，官方表项用 `UnityEngine.Localization`，UGUI 用 `UnityEngine.UI`，绑定和面板分别用 `YLFramework.Binding`、`YLFramework.Core`。 |
| 初始化 | 先配置官方 Localization Settings 和表项。在 Unity 主线程启用组件时创建 `LocalizationSession`，或在面板打开时调用 `LocalizationGroup.BeginSession`。 |
| 生命周期与释放 | 手动创建的会话由创建方在停用时 `Dispose`。独立组件和组管理各自的会话，面板移除时组结束所属轮次，保留官方全局系统。 |

## 安装与作者工作流

- 安装方式见[安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)。Addressables 等传递依赖的实际版本以 UPM lock 为准。
- 使用 TMP 时，Unity 6 采用 UGUI 内置版本，Unity 2022 需另装 `com.unity.textmeshpro`。可通过 `LocalizationTMPSupport.IsAvailable` 检查支持情况。
- 用 `Edit/Project Settings/Localization` 配置官方设置、Locale、启动选择器和回退。通过 `Window/Asset Management/Localization Tables` 维护正文、CSV/XLIFF/Sheets、属性变体和伪本地化。
- 本地化表、Locale、字体和 Sprite 走官方 Addressables。业务 DataAssets 根仍可走 YL Resource，但本地化内容不通过第二套 Provider 重复加载。

类型化组件 `LocalizeText`、`LocalizeTMPText`、`LocalizeSprite` 的「文本表项」「字体表项」和「Sprite 表项」使用 Unity Localization 原生选择器。字体表项可选，留空时沿用目标字体。点「检查表项」可核对当前引用。独立使用时组件自管作用域，停用时精确退订并恢复仍由本方持有的显示值。

## 会话与数据

**完整示例** 将 `LocalizedCountExample.cs` 挂到活动对象，指定一个不受其他本地化组件控制的 UGUI `Text`，并选择包含 `{count:N0}` 的官方 Smart String 表项。配置成功后初次显示数值 5，可用按钮调用 `AddOne()` 并观察文本更新。

```csharp refs=YLFramework.Localization,YLFramework.Runtime,Unity.Localization,UnityEngine.UI
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.UI;
using YLFramework.Binding;
using YLFramework.Localization;

public sealed class LocalizedCountExample : MonoBehaviour
{
    [SerializeField] private Text label;
    [SerializeField] private LocalizedString reference;
    private readonly BindableProperty<int> _count = new(5);
    private LocalizationSession _session;

    private void OnEnable()
    {
        var session = new LocalizationSession();
        _session = session;
        try
        {
            session.BindString(reference, text => label.text = text,
                binding => binding.BindVariable("count", _count));
        }
        catch
        {
            if (ReferenceEquals(_session, session))
            {
                _session = null;
            }
            session.Dispose();
            throw;
        }
    }

    public void AddOne() => _count.Value++;

    private void OnDisable()
    {
        var session = _session;
        _session = null;
        session?.Dispose();
    }
}
```

会话须保留到异步内容到达并完成使用；本例在组件停用时释放，不关闭官方全局系统。组件仍启用但未得到文本时，检查 `_session.Error` 和官方表配置。初始变量先配置，再订阅和格式化；数值直接交给官方文化格式和复数规则，不提前 `ToString()`。

共享引用只作为模板：表项、fallback、Arguments 和既有变量语义保留；本轮新增业务变量在私有引用中。模板及 VariablesGroupAsset 不会被写入。已有官方变量是只读借入输入，不复制成第二份全局变量库。

`BindVariable` 不覆盖模板或仍有效的本方同名变量。单独释放返回句柄会退订并冻结最后值，已释放的本方槽位可显式重新绑定。配置失败回滚本次监听；消费者交付错误通过 `Error` 暴露，不打断其他 owner。

## 面板级协调

给面板加 `LocalizationGroup`，「内容 CanvasGroup」须引用专属的**子** CanvasGroup。内容保持 active。加载与失败提示各用本组下的独立对象，两个对象互不包含，并且都与内容 CanvasGroup 互不包含。关闭 `LocalizationGroup` Inspector 中的「自动开始会话」，并使用 `OnOpen` 同步配置。点「检查配置」可在 Inspector 查看校验结果。

**方法片段** 放入 `Panel` 派生类，引入 `YLFramework.Core`、`YLFramework.Localization` 和 `YLFramework.Binding`。面板提供 `LocalizationGroup group`、已配置表项的 `LocalizeText counter` 和业务模型 `model`，其 `Count` 为 `BindableProperty<int>`。将 `counter` 放在该组内容 CanvasGroup 的子树中，确保 `group` 是它最近的本地化组，且 `OnOpen` 时两者均已激活并启用。否则本轮可能跳过该成员，无法使用它的 `StringBinding`。

```csharp member
protected override void OnOpen()
{
    group.BeginSession(this, _ =>
        counter.StringBinding.BindVariable("count", model.Count));
}
```

无参窗口在 `OnOpen()` 配置本次展示，`Panel<TArgs>` 在 `OnOpen(TArgs)` 接收数据。普通 View 在 `OnLoaded()` 中读取 `LoadArgs`，只将需要的业务值传给配置委托，不捕获借用的参数袋。普通 GameObject 可启用「自动开始会话」，或显式调用 `BeginSession`。Panel 装配见 [UI 指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/UI.md)。

- State 为 Inactive/Loading/Ready/Failed；Error 暴露失败，Retry 仅重试本轮。
- UGUI、TMP 和图片组件重复赋予同一模板实例时保留原绑定。需要更换内容时请赋予新的模板实例。在 `configure` 中多次替换同一成员的模板会合并为一次，以最后一次赋值为准，保留本轮 `StringBinding.BindVariable` 建立的变量和注销句柄。组不会为这些赋值重放 `configure`。
- 首次绑定前应准备有效模板。配置时换入空的必填引用、模板变量与本轮业务变量重名或重绑时再次更改模板，都会使 `BeginSession` 抛出异常并让组进入 `Failed`。修复模板或回调后调用 `Retry()`。
- 首次和切语言等待本组必要文本、图片、字体；先应用资产，再文本、合并布局，最后揭示内容。
- 普通 Ready 状态的数值变化只改相关文本/布局，不反复整组 loading。
- `BeginSession` 每次建立新轮次。若 `Loading` 监听器同步关闭或重开，外层调用返回自己已经释放的会话。布局回调更换轮次后，旧轮次不会再发出 `Ready`。成员恢复显示或释放绑定时重开，旧轮次只清理自己登记的成员和句柄。UGUI 与 TMP 的文本组件在恢复文本时若触发同步重绑，会保留新一轮的 `StringBinding`，最终关闭时恢复原文本与字体。替换引用触发恢复时，若回调停用组件，外层不会再创建绑定，也不会释放借用的会话。
- Single 窗口重开后，`ViewRemoved` 只结束登记它的那一轮。移除回调中重新绑定同一 View 或换到另一个 View 时，旧通知不会关闭新会话。`Hide/Show` 保持会话。临时停用会释放原会话，恢复时建立新会话并读取当前数据。
- 关闭、销毁、移出或被替换的成员不能让旧组继续等候或回写；嵌套组按最近归属独立协调。
- 不在 OnOpen 调用 Hide/Show，不重启业务 GameObject，不接管 Panel 根 CanvasGroup、焦点或全局输入。
- 独立官方 localizer 可以继续直接使用，但不自动成为 YL 屏障参与者。同一 text/font/sprite 属性不能同时由两套 localizer 写入。

## 配置表引用

使用可选 [DataAssets](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.data-assets/Documentation~/README.md) 给业务行保存官方引用；只做引用校验不需要 Excel。若要预览和导出引用工作簿，再安装 [Excel](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.excel/Documentation~/README.md)。两条链接指向其他包的对应手册。

**API 示意** 在 `YLFramework.DataAssets.ScriptableObjectData` 派生类中声明必填文本和可选图片字段。引用 `YLFramework.Runtime`、`YLFramework.Localization`、`YLFramework.DataAssets` 和 `Unity.Localization`，引入 `UnityEngine.Localization` 与 `YLFramework.Localization`。

```csharp member
[LocalizedExcelReference] public LocalizedString title;
[LocalizedExcelReference(AllowEmpty = true)] public LocalizedSprite picture;
```

右键单击配置根，选择 `YLFramework/本地化/校验数据引用` 检查当前引用。导出或预览导入时使用 `YLFramework/编辑数据工作簿`，与普通 DataAssets 配表共用一个窗口。脚本入口为 `DataAssetsExcelCommands.Export(root, path)` 和 `DataAssetsExcelCommands.PreviewImport(root, path)`，安装选装包后自动启用本地化引用校验。字段继续使用官方选择器，右键单击官方引用字段时，同一子菜单提供 `复制 Excel 稳定引用` 和 `定位本地化表`。打开 `LocalizationGroup` 组件的菜单，可在 `YLFramework/本地化/校验当前内容` 检查组件配置。

Json 列支持两种严格互斥的输入：

```json
{"table":"Items","entry":"name.sword"}
```

```json
{"tableGuid":"123456781234123412341234567890ab","entryId":"9007199254740993"}
```

- `tableGuid` 必须是官方表集合的非空 GUID，使用 `N` 格式（32 个十六进制字符、无连字符、不能全为零）。不要填写单个语言表的 AssetDatabase GUID。
- `entryId` 必须是非零 Int64 的十进制字符串，保留 JSON 双引号。业务行 ID 与翻译 Key ID 各自独立，不要让 Excel 把 Key ID 转为浮点数。
- 已用官方选择器选好表项时，在引用字段上右键选择 `YLFramework/本地化/复制 Excel 稳定引用`，将完整 JSON 粘贴到单元格。

导入先解析暂存行、规范化为 GUID/Key ID，再走既有预览事务；取消零写入，提交前复核表项身份与资产类型。允许用工作簿修复旧坏引用，但不放松业务根/行所有权。重命名保留身份；删后同名重建不会误连。默认必需引用不允许空，可选字段显式允许空单元格/JSON null。只改引用身份，保留 fallback 和局部变量。

导出时在临时副本上规范化引用，不修改源配置或保存无关改动。引用工作簿只处理直接声明的类型化字段，不处理嵌套引用。翻译正文由官方 Localization 工具维护。

## 错误与资源所有权

所有操作在 Unity 主线程。默认异步，YL 不调用 WaitForCompletion；使用方显式开启官方同步设置不受此承诺抵消。加载失败不能只等待 StringChanged/AssetChanged，绑定检查实际句柄状态并进入可观察失败。

作用域只退订自己的回调和归还自己持有的引用。关闭面板不 ReleaseAllTables、ResetState 或 Shutdown 官方全局系统；官方缓存不要求归零。禁 Domain Reload 的 Play 收尾仅清理 YL 活跃会话，不接管用户 Editor 或场景。

缺译遵循官方 fallback/缺译策略。官方把空单元格和格式化后的空值均视为缺译；若设置为只记录 warning、不显示缺译正文，得到的空输出仍可就绪，不会让本组永远 loading。

语言偏好由官方 Locale 启动选择器负责。图片绑定使用官方 Asset Table，普通 Resource 地址或网络 URL 不能作为表项资产 GUID；自管网络图片时由业务持有独立加载责任。

## 样例

在 Package Manager 显式导入所需样例：[Basic UI](../Samples~/BasicUI/README.md) 提供官方资产/场景生成器、运行控制器和 Core Panel 模板；[DataAssets Excel](../Samples~/DataAssetsExcel/README.md) 提供业务行及引用工作流。生成器拒绝覆盖已有目录或自动保存用户的场景和 Addressables 修改；字体只借用用户明确选择、许可适用的项目资产。

Player 发布必须实际构建官方 Addressables 内容。Editor 快速模式、No Unity 工具门禁、Mono 和 IL2CPP 是不同证据，不能互相冒充。

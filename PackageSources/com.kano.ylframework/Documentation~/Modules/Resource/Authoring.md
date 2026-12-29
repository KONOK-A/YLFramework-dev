# 资源制作与构建

> [资源管理](../Resource.md) · [内容交付](Delivery.md) · [文档首页](../../README.md)

资源工作台中的分组、条目和标签直接使用官方 Addressables Settings。场景和脚本通过地址或 `AssetReference` 引用。工作台也提供配置校验、常量生成和正式构建入口。这里是普通内容流程；加密另见[可选的 Bundle 加密](Delivery.md#可选的-bundle-加密)。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` 依赖 `com.unity.addressables`。Windows x64 加密构建另装 `com.kano.ylframework.resource-encryption`。 |
| 程序集 | 下文的 Editor 脚本引用 `YLFramework.Editor` 和 `Unity.Addressables.Editor`。签名版本示例还引用 `YLFramework.Runtime` 和 `Unity.Addressables`。 |
| 命名空间 | 工作台 API 用 `YLFramework.Editor.Resource`，官方设置用 `UnityEditor.AddressableAssets` 和 `UnityEditor.AddressableAssets.Settings`。 |
| 初始化 | 先创建默认 Settings，保存目标平台、Profile 和分组配置，再检查配置并构建。 |
| 生命周期与释放 | 工作台不启动资源服务。发布方保留状态归档与回执，释放自建的签名对象。运行样例时由样例组件关闭其资源服务。 |

## 第一次配置

1. 在 `Window > Asset Management > Addressables > Groups` 建立本工程的默认 Settings。在官方工具中确定目标平台，已配置的 Profile 可从工作台顶栏切换。
2. 打开 **YLFramework → 资源工作台**，在 **资源编排** 中把真实资产拖入已有分组。建议使用稳定且唯一的资源地址，如 `game/ui/inventory`。根据实际加载方式，在分组详情中启用资源目录的地址、GUID 或标签发布键。
3. 使用 Labels 表达 Runtime 集合。Group 表达编辑与分包策略，不当作可运行时查询的私有组。
4. 启用官方 Settings 中的 **Only update catalogs manually**（对应 `DisableCatalogUpdateOnStartup`），关闭自动启动更新检查。只用本地 Catalog 时，若此选项置灰，先勾选 **Build Remote Catalog** 以修改此选项，再将 **Build Remote Catalog** 关回去，之后才构建。在 Settings 中核对正式 Player 构建器，Unity 2022.3 使用 `BuildScriptPackedMode`，Unity 6 使用 `BuildScriptSchemaDriven`。已有 Settings 可能仍登记旧构建器，请在官方工具中显式选择对应脚本。编辑器运行模式可以独立选择。保存确认过的 Settings、Group、Schema 和场景。
5. 在工作台点击 **检查配置**。如果报告键冲突，可分别定位涉及的条目。浏览窗口不初始化 Runtime，也不自动切换 Profile、平台或保存场景。

## 打开资源工作台

打开 **YLFramework → 资源工作台**（Windows 快捷键 `Ctrl+Shift+R`）。在 **总览** 选择 Settings。尚未选择时，已有默认设置可点 **使用工程默认设置** 进入资源编排。没有默认设置时，可点 **打开分组** 创建。有设置后，点带箭头的 **资源编排** 或 **启动更新检查** 可进入对应页面，另外两项显示当前 Profile 和构建目标。**资源编排** 管理分组、条目和标签。**构建与交付** 在页首显示构建预检和阻断原因，页尾提供 **C# 常量生成**。**运行诊断** 提供请求事件与资源持有快照。点各区标题旁的 **?** 可就地展开或收起说明。

顶栏 **检查配置** 和构建预检中的 **资源配置检查** 共享当前 Settings 最近一次完整检查的结果。**配置通过** 只表示资源配置检查通过。点顶栏状态可展开问题、复制详情或定位资产。从问题跳到资源后，再点顶栏状态会回到刚才查看的位置。配置变化后，先重新检查 **已过期** 的结果。构建环境、保存状态和归档仍需在交付页单独核对。

在 Project 右键单选 Settings、Group 或已登记主资产，选择 **YLFramework → 在资源工作台中定位**。通过文件夹登记的成员会定位到来源登记。选中一个或多个资产后，可通过 **YLFramework → 添加到资源工作台…** 打开添加表单。Project 菜单查找主资产和添加资产时优先使用窗口当前的 Settings，否则使用工程默认设置。Editor 脚本可调用 `ResourceWorkbenchWindow.OpenWorkbench()`。使用资源地址或官方引用的 `ResourceImage` 也提供 Inspector 定位。

`ResourceImage` Inspector 按 `Location`、`Catalog`、`Atlas` 显示来源字段。`Catalog` 和 `Atlas` 会标出当前使用 `AssetReference` 还是 `Address`。在 Play Mode 中选中正在运行的对象，可查看最近请求和错误详情。「清空所有图片输入」会清空 URL／本地路径、`Address` 和 `AssetReference`，并通过 `ResourceImage.Clear()` 释放组件持有的图片。

点击顶栏 **Profile** 可切换当前 Settings 的 Active Profile。下拉菜单会勾选当前 Profile，预览和构建使用它的路径变量。切换形成一次 Undo，需另行保存资源配置才会写入项目。旧格式、只读或活动 ID 失效时，可查看原因并在官方 Profiles 工具中处理。

## 资源编排

- 点 **添加资产**，从 Project 选区带入、拖入或用对象字段补充主资产和文件夹。没有可写分组时，先在左侧点 **＋ 新建**。来源列表显示已选数量，同名文件会带上能区分它们的父目录。用 **继续添加** 补选。可以拖到左侧组名或中间列表的空白处。在“全部条目”中添加会预选已确认、可写的默认组，也可改选目标。Sprite 等子资产需要显式选用所属主资产。登记后会选中新条目。若源资产已在其他组，预览会列出原组和目标组。
- 展开 **资源设置** 可核对写入的 Settings 路径。选用非工程默认设置时，完整路径会直接展开。新登记默认使用完整资产路径。选择 **文件名** 时默认去掉最后一个扩展名，例如 `YLCoreBlankRows.json` 生成 `YLCoreBlankRows`。勾选 **保留扩展名** 即可保留后缀。文件夹名中的点会保留。
- 只添加一个未登记的主资产时，可将 **新条目地址** 切到 **自定义**，例如将 `LoginPanel.prefab` 登记为 `UI/Login`。同时添加多个资产时，可选 **文件名** 并填写 **地址前缀** `UI/`，得到 `UI/LoginPanel`、`UI/ShopPanel`。先在 **条目变化** 中核对地址，冲突时修改输入再应用。移组的已有条目保留原地址。
- 单项手填地址后临时加入第二个来源，弹窗会先使用批量规则。移除新增来源时，如果原资产仍可自定义且你没有改选其他规则，原草稿会恢复。已移除的来源、外部登记和替换后的资产不会继承旧草稿。关闭弹窗即放弃本次输入。
- **批量添加或展开收集** 时，在 **地址前缀** 中按 `Enter` 或小键盘回车只核对最新预览。成功后可直接看到条目预览，焦点移到 **应用修改**。松开所有回车键后，再按一次或点击确认。按住回车不连续提交。如果全部来源都已登记且没有改动，点 **无变化 · 查看** 可以定位到原因。若提示问题，先查看并修正。单项自定义地址仍可直接按回车应用。
- 单选或多选后，点击工具栏或右键菜单的 **编辑地址**，或在表格获焦时按 `F2`，均打开 **编辑资源地址**。在 **修改方式** 下拉中可选 **逐项编辑**、**添加前缀**、**替换文字** 或 **简化为文件名**。也可从条目右键或 **更多** 直接选 **简化地址**，对照原地址和按实际文件名生成的新地址。预览会标出冲突。点击 **应用修改** 或在输入框内按 Enter 提交可应用的修改，一次 Undo 可撤销整批。焦点在取消、下拉框或对象选择器时，Enter 操作对应控件。
- 在条目详情中，点组名返回分组设置，点 **定位** 在 Project 查看源资产。修改地址后点 **应用**，待应用的草稿不会改变已登记地址。**复制地址** 和 **复制常量名** 使用已登记的内容。点击标签会立即切换挂载，再次点击同一位置可切回，编辑当前条目时标签顺序保持不变。点 **+ 新标签**，输入名称并回车，会在同一步 Undo 中创建标签并挂到当前条目。批量编辑用复选框显示全部、部分或未分配。右键已选条目会保留当前多选，右键未选条目会改为单选该条目。多选命令标明作用数量，**定位** 只针对菜单中显示的条目。表格获焦时也可用菜单键或 `Shift+F10` 打开选中项菜单。条目菜单可编辑地址和标签、移动、复制地址或常量名、定位源资产及移除登记。未参与构建或未发布地址的条目会禁用常量复制并说明原因。点击复制时才检查全部发布键和常量名冲突，校验失败会保留原剪贴板内容。表格获焦时使用 `Ctrl+C` 复制地址、`Delete` 打开移除表单、`Ctrl+F` 聚焦搜索。移除条目只取消登记，源资产仍保存在项目中。
- 侧栏顶部的 **全部条目** 可按所属组排序，**丢失资产** 筛出源文件已丢失的登记，可与分组、搜索和标签条件叠加。下方 **分组** 和 **标签** 可分别折叠或滚动，两区展开时拖动中间的横线调整高度。名称显示不全时，悬停查看全名。筛选条中的 `#` 表示实际标签。例如 `#无标签` 是名为“无标签”的标签，**无标签** 筛出尚未挂标签的条目。点条件旁的 × 可单独清除。
- 未搜索时，点文件夹前的箭头展开或收起继承条目。在列表上方输入文件名或地址片段，也能找到折叠文件夹内的成员。来源行与只读成员一起显示。清空搜索会恢复原来的展开状态，点来源详情的 **查看全部成员** 可清除筛选并展开来源。也可粘贴完整资产路径或 GUID 精确定位。
- 点 **分组** 旁的放大镜按组名筛选左栏，当前条目范围保持不变。找不到匹配项时，点 **清空搜索** 可恢复组列表。再点一次或在输入框按 `Esc` 收起。定位、创建分组及添加或移动条目后，左栏会滚到目标组。添加和移动时，**目标分组** 超过 8 个可选组就会显示搜索框。输入组名后，按 `Enter` 选择高亮的首个匹配项。关键词为空或没有匹配项时，回车保持原选择。也可以按 `↑` 或 `↓` 进入列表，再选择分组。
- 窄窗会在表格上方保留当前分组，点组名旁的 × 可返回全部条目，搜索和标签筛选仍保留。窄窗以抽屉展示详情。列表空间不足时优先显示资源地址，类型和标签可在详情中查看。双击条目或点 **查看详情** 打开条目详情，选中分组后可点 **分组设置**。点关闭按钮、遮罩或按 `Esc` 可收起抽屉。切页后仍保留选区，可重新展开。
- 点左侧 **＋ 新建**，填写组名、路径模板和打包方式，点击 **检查**。展开文件数量摘要，可核对将写入的 Settings、Group 和两个标准 Schema 的路径。官方挂接 Schema 会全局保存。存在未保存的资产时，可在弹窗中定位资产，自行处理后点 **重新检查**，原表单会保留。
- 默认组在左栏和详情头均有徽章。通过详情中的 **设为默认分组** 核对原组、新组和 Settings 写入路径，再确认切换。删除分组需再次确认文件和登记条目数，原始项目资产保留。默认组须先切换，只读组、内建组及归属不明的 Schema 受保护。这些磁盘操作无法保证单步撤销。
- 在分组详情调整路径、打包、压缩和发布键。展开 **构建与加载路径** 可查看变量并解析当前 Profile 的实际路径。自定义组合或路径缺失时会自动展开。
- 头部徽章显示已应用的状态。有草稿时可 **应用分组策略** 或 **放弃更改**。展开 **待保存文件** 核对路径后，点 **保存资源配置** 写入对应策略文件。外部修改使草稿过期时，核对后再重新读取。
- 左侧组名的右键菜单提供添加资产、重命名、设为默认、在项目中选中及删除分组操作。通过它或标准组详情选择 **重命名分组…**，输入新名称，核对 Group 及其各个 Schema 的原路径与目标路径后确认。改名保留资产 GUID 和条目登记，后续构建的 Bundle 文件名可能变化。只读组、特殊组、共享或归属不明的 Schema 会提示阻断原因。自定义 Schema 仍通过官方 Groups 管理。
- 批量修改、撤销和重做会同步已打开的官方 Groups 树。若分组排序信息已过期，或 Addressables 1.29.0 的工程含旧式官方条目集合，工作台会保留官方树的当前显示，以免重建时保存其他脏资产。处理好待保存的资产后，可重新打开 Groups 查看最新结构。
- 窗口顶栏可切换 **Play Mode Script**。出现 **Play Mode · 未读取** 时，从下拉菜单选 **读取当前选项…**。若工作台提示可能转换或重置本机缓存，可取消读取。**Use Asset Database (fastest)** 可直接读取项目资产。选择 **Use Existing Build (requires built groups)** 前应构建与当前平台匹配的内容，远端组还须能访问对应的加载路径。该选项是本机的编辑器偏好，Player 使用正式构建。
- 工作台中的 **修改方式**、**目标分组** 等下拉菜单会勾选当前值。控件获焦时，可按 Enter、空格或 ↓ 打开。

添加或移动条目时，**目标分组** 下方显示已应用的路径模板、打包方式与压缩方式。路径实际值跟随活动 Profile。特殊策略请在官方 Inspector 核对。若提示已排除出构建、打包规则已禁用或不发布地址，登记成功也不能保证正式内容可按该地址加载。调整策略请返回分组详情。

### 从目录批量登记

以登录和商店共用一张背景图为例。两个 Prefab 上的 `RawImage` 都引用同一个普通 `Texture2D`。图片位于 `UI` 之外，未登记、未被已登记文件夹覆盖，也未打入图集。

```text
Assets/GameRes/
  UI/Login/LoginPanel.prefab
  UI/Shop/ShopPanel.prefab
  Textures/Background.png
```

在 **资源编排** 选择或新建普通可写组 `UI_Panels`，确认它参与构建并采用 **按条目单独打包**。在 Project 中只选 `Assets/GameRes/UI`，再点 **添加资产**。表单会带入当前选区，拖入文件夹会追加来源。确认来源列表里只有 `UI`。目标组下方会显示本地或远端路径模板、打包方式、压缩及配置提示。切换目标只会更新草稿。

| 收集方式 | 登记的条目 |
| --- | --- |
| 保留文件夹（默认） | 整个文件夹作为一个条目，成员沿用官方文件夹规则 |
| 直接子文件夹 | 每个直接子文件夹单独登记，忽略混选的普通文件。示例中为 Login 和 Shop |
| 指定层级文件夹 | 以每个来源为第 0 层，只登记指定层级的文件夹。没有匹配项时不会退回上一层 |
| 当前目录资产 | 仅此层符合类型的主资产，示例中没有匹配项 |
| 递归收集资产 | 各层符合类型的主资产，示例中为两个 Prefab |

要让每个界面文件夹成为一个条目，先移除 `UI` 来源，再拖入 `Assets/GameRes`，选择 **指定层级文件夹**，将 **目录层级** 设为 2。**相对目录路径** 会保留 `UI/Login` 和 `UI/Shop`。第 1 层等同于 **直接子文件夹**。两种模式都会忽略混选的普通文件，是否独立打包由目标组决定。

按文件夹登记和按 Prefab 登记任选一种。下文以 `Assets/GameRes/UI` 作为来源，直接登记两个 Prefab。

1. 选择 **递归收集资产** 和 **Prefab**。选 **相对目录路径**，在 **地址前缀** 输入 `ui/`。默认去掉文件的最后一个扩展名。若有已登记的标签，可勾选要附加的标签。
2. 在 **地址前缀** 中按回车只核对预览，即使过滤后只剩一项也一样。在 **目录层级** 中按回车只确认层级。核对预览中的 `ui/Login/LoginPanel` 和 `ui/Shop/ShopPanel`。此时预计新增两份普通资源包，`Background.png` 不在登记清单内。若项目中两个文件都叫 `Panel.prefab`，只用文件名会产生两个相同的 `Panel`，发布键冲突时先调整地址。多个来源分别计算相对路径，同一 GUID 只登记一次。如果两个来源为它生成不同相对路径，移除重叠来源再试。
3. 点 **应用修改**。一次 Undo 可撤销整批登记。按项目流程保存资源配置。目录内新增文件后再次收集，默认 **跳过已登记资源**，只补新条目。取消勾选会允许已有条目移组并附加标签，原地址保留。继承自文件夹的成员受保护，请编辑来源文件夹。
4. 可以用 **刷新收集结果** 重新扫描。确认时会再次核对候选和资源配置。结果变化后请重新检查预览。关闭弹窗后没有后台同步，源文件不会因收集而移动或删除。

单目录批量收集时，预览首行显示相对路径，悬停可查看完整路径。下一行显示登记地址或变更内容。点选预览行或用 `Tab` 进入列表后按方向键，可查看该项的完整内容。再次按 `Tab` 可进入全文，按 `Shift+Tab` 返回列表。摘要省略零值，全部为新增时可悬停查看扫描总数。没有匹配项时可据扫描结果调整收集层级或类型。

新增的发布键冲突按键汇总，每个键列出一对冲突双方。超过两个发布条目时显示同键发布总数，其中可能包含合法共享该键的条目。预览最多显示前 8 项错误，未显示的错误同样会阻止提交。点弹窗底部的问题提示可定位首项。修正后请重新检查。

选择 **Sprite 来源贴图** 会登记按 Sprite 导入的贴图主资产，多切片仍只占一个条目。批量展开会跳过 Build Settings 中已启用的场景，禁用的场景可以登记。按条目独立打包时，按需选择展开单项或保留文件夹。按标签组合打包时，附加标签也会影响分包。

### 应用前查看预计分包

添加条目或移动到其他组时，先看表单下方的摘要。默认列表显示 **条目变化**，点击 **预计分包** 可看每个条目是合入已有包、形成新包还是从原组移出。两种列表共用本次预览，切换不会重新扫描目录。如果在 Inspector 中更改了相关分组策略，工作台会收起过期的包数和明细。点击 **重新预览** 核对新结果，再点 **应用修改**。

- **合包** 将同组同类资源打在一起。已有普通资产时，再登记 30 张图通常仍合入该包。
- **按条目单独打包** 以显式登记的条目为单位。登记 Login 和 Shop 两个含普通资源的文件夹，预计各一份。已显式登记的成员不重复计入文件夹。空目录不贡献包，场景与普通资产分开计算。
- **按标签组合打包** 结合已有条目和本次追加标签。无标签也算一组。多标签的顺序和无分隔拼接可能改变分包，例如 `AB + C` 与 `A + BC` 都可能被拼成 `ABC`。有歧义时看正式构建结果。

预览不会改动分组策略，也不预测隐式依赖、压缩体积和最终文件名。若预览后调整了 Profile、路径、策略、标签或文件夹内容，首次确认会停止写入。请核对刷新后的结果再应用。

### 检查目录发布键

`ResourceAddressablesAuthoring.Validate` 只读检查启动更新前置、参与构建的 Group 中失效的条目，以及正式包单资产键冲突。一个 Label 对应多个资产本身合法，但不能与另一个普通资产的地址或 GUID 撞名：即使具体类型不同，`UnityEngine.Object` 查询也会返回多项。场景按 `SceneInstance` 单独判断；同一条目以同一个字符串发布地址和 Label 不算歧义。`FindUniqueEntry` 是作者导航，不用于证明正式 Catalog 可解析。

工作台、常量生成和构建预检共用同一检查。检查不写入持久资产、不主动改变资产脏状态，也不改变 `.meta` 文件字节；官方目录枚举可以刷新 `IsFolder`、`SubAssets` 等内存缓存，不保证这些列表或其对象实例不变。

Addressables 1.29.0 工程若使用旧 Profile 格式，请先在官方 Profiles 中核对并保存，再执行 Catalog 键检查。工作台保留原始配置并说明待确认项。

安装 Addressables 1.29.0 时，检查按官方 `PlayerDataGroupSchema` 识别启用的 Resources 资产和 Build Settings 场景。如果它们与 Bundle 实际启用的地址、GUID 或已登记 Label 共享同一字符串键，且双方都有匹配 `UnityEngine.Object` 或 `SceneInstance` 的位置，就报告冲突；双方仅共享 Label 不算冲突。内建场景的整数索引不参与比较。一个资产发布多个类型或位置本身不算冲突。Addressables 5.0.0 的默认 Schema Driven 构建不发布这些旧式位置，因此不做此项检查。

**目录格式选择**　正式签名和加密交付使用各版本默认格式。Unity 2022.3 使用 JSON，`ENABLE_BINARY_CATALOG` 为单独的普通内容选项。Unity 6 在官方 Settings 中选择二进制 Catalog。切换格式或构建工具链后重新建立内容基线。

**分组保存**　Unity 6 的参与构建状态保存在 Group，Unity 2022.3 保存在 Bundle Schema。修改策略后请按工作台的待保存提示检查实际资产。文件夹条目的发布键以官方构建出的 Catalog 为准。

官方支持的 Folder、AssetReference 子对象、共享依赖、分包和 Analyze/Build Report 按实际安装版本使用。通过官方 AssetReference 选择子对象，遇到名称冲突时修正资产引用。

## 常量与图集

只为参与内容构建且启用 Bundle Schema 的普通分组 生成实际启用的地址、已登记且被使用的 Label。`IncludeInBuild` 关闭、无 Bundle schema、关闭对应 Catalog 键输出的条目不提供这些常量；关闭 `IncludeGUIDInCatalog` 会影响通过 GUID 加载的 `AssetReference`。工作台说明开关的影响，不会自动打开。内建键仅用于冲突检查，不生成常量；不支持推断自定义 schema 发布的键。

修改上述设置后重新生成并检查消费者编译：不再发布的常量会被移除，未变化的键保留原字面值与排序。生成与校验不能替代从实际生成的 Catalog 反查，尤其是自定义 Builder、导入器或复杂子对象。

在 **构建与交付** 页尾展开 **C# 常量生成**，输入或浏览输出目录。点 **预览代码** 会只读检查文件变化，成功后自动展开带语法颜色的源码。核对地址和标签数量后，可选择片段或复制原文。收起后点 **查看代码** 可再次展开。要生成时可直接点 **生成并写入代码**。若此前看过同一目标目录的预览，随后发布键或生成物被外部修改，工作台会展示最新预览，待再次确认后写入。默认输出是 `Assets/YLFrameworkData/Generated/ResourceReferences/YLResourceReferences.cs`，消费方 asmdef 引用 `YLFramework.Generated.ResourceNames`。未知文件、被手写修改的生成物或其他位置的同名 asmdef 会阻断生成。先保留文件及 `.meta`，核对消费者和程序集归属后再处理冲突。

在 **资源编排** 的工具栏打开 **创建图集…**，工具栏较窄时可在 **更多** 中找到。向导自动带入 Project 选区中的 Sprite、Texture2D 和文件夹。也可把来源拖到提示区域，或用 **导入 Project 选区**、**添加来源** 补充。向导优先选择当前可写分组，其次选择已确认的可写默认分组。保存路径按首个来源建议，登记地址默认取图集文件名并去掉扩展名。手动编辑路径或地址后，自动建议会保留对应字段的输入。

批量添加、创建图集和提取共享资源的目标分组选项超过 8 个时，可以直接搜索。若多个名称相同或与提示文字重复，请核对带标识的分组名。清空搜索可以恢复全部候选，按 Esc 取消选择。

向导会随来源、目标组、保存路径和登记地址的改动自动校验。若未启用 Sprite Atlas V2，可点 **打开设置** 进入 Project Settings 的 Editor 页面。工作台不会代改设置，返回后会保留输入并重新检查。若有 Sprite 重名、地址冲突或输出占用，先按提示处理，检查通过后才能点 **创建图集**。点 **查看问题** 可回到出错位置。创建前请在操作区核对撤销范围。目标分组若未参与内容构建或关闭地址键发布，向导会另行提示。运行时要按登记地址加载图集，需让该组参与内容构建并发布地址键。创建成功后会定位新条目，可点 **编辑图集来源** 打开官方 Inspector。撤销会取消登记，图集文件及 GUID 保留。运行时读取具体 Sprite 时持有 Atlas Lease，销毁得到的 Sprite 克隆后再归还 Atlas。

共享对象和 SpriteAtlas 原资产不因预览、显示或 Runtime 消费被修改。Player 中图集像素、裁剪、依赖和释放必须实测；Editor 构建或 AssetDatabase 预览不是目标平台运行证明。

## 正式内容构建

工作台先检查当前设置并显示确认信息。请在确认框底部核对写入影响。这里最多固定两条短警告，优先保留框架包的交付提醒并兼顾不同来源。其余信息可在确认框正文中滚动查看。执行前工作台还会重新检查。配置变更通知会使原确认失效。即使名称和槽位未变，换用其他 Player Builder 也要重新确认。内容更新还会比对确认时的输入归档内容。调用官方构建器前后都会复核远端 Catalog 开关。若构建回调改变开关，本轮不会发布新归档或成功回执。仅切换工作台页面不会撤销已确认的构建，返回交付页可查看结果。

**构建与交付** 中的状态来自当前 Settings，显示启动 Catalog 检查方式和远端 Catalog 开关。已安装资源加密选装包时，存在保护组或 Provider 配对问题才显示加密概览与定位入口，普通全量和更新构建的卡片与确认页会同时提示应使用正式加密导出入口。概览检查只读取配置，普通构建继续使用既有预检门禁。签名前置、验签边界与加密手册入口见[内容交付](Delivery.md#启动更新窗口)及[可选的 Bundle 加密](Delivery.md#可选的-bundle-加密)。

进入 **构建与交付**，在 **构建前检查** 核对当前目标平台、Profile、Player Builder、配置与打开场景的保存状态。处理阻断项后点 **重新检查**。在 **全量构建** 的 **新归档 (.bin)** 选择未占用的文件路径，点 **构建并归档**，或调用 `ResourceEditorOperations.BuildContent(settings, contentStateArchivePath, cancellation)`。它使用官方 `AddressableAssetSettings.BuildPlayerContent`。传入当前默认 Settings 和新的归档 `.bin` 路径，父目录须已存在，输出不能覆盖旧文件。

**方法片段** 在 Editor 方法内调用，文件导入 `UnityEditor.AddressableAssets` 和 `YLFramework.Editor.Resource`。先在工程根准备 `Build/ContentStates` 目录。若抛出异常，终止本次发布。

```csharp
var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
var report = ResourceEditorOperations.BuildContent(settings,
    "Build/ContentStates/windows-release.bin");
UnityEngine.Debug.Log(report.Summary);
```

归档的是该次官方输出的 `addressables_content_state.bin`。同一窗口为各份 Settings 分别保留归档输入和最近成功回执。回执显示构建类型、完成时间、平台、Profile 以及本次归档的用途。悬停在路径框上可核对完整路径。展开 **构建详情** 可核对 Profile ID、设置资产 GUID、输出文件和归档路径。**复制摘要** 会包含折叠的明细。取消或失败后仍可查看上次成功记录，需结合本次结果判断当前磁盘输出。文件选择器会记住本工程上次选用的目录，每次构建仍需确认具体文件。上传、部署和 Player 验证分别在交付流程中执行。见[首次交付](Delivery.md#内置与远端内容)。

预检会指出运行或编译中、并发构建、脏配置或场景、无效 Profile 及错误的 Builder。在配置保存行，可显式点击 **保存资源配置** 保存列出的 Addressables 资产；归属不明、同一文件含无关脏对象或不可写时会提示处理。脏场景由作者自行保存。若提示 **内容更新不可用**，点 **定位设置** 可在 Project 中选中当前 Settings。按需启用并保存远端 Catalog，再在 **历史归档 (.bin)** 选择与目标 Player 配套的可信归档，点击 **构建更新**。仅关闭远端 Catalog 不会阻止全量构建。

### 打开本次构建报告

在 Unity **Preferences → Addressables** 勾选 **Debug Build Layout**，再从工作台构建。报告关闭时，构建确认框提供 **打开设置**，勾选后回来重新确认。无需分析时可继续普通构建。工作台不会自动修改偏好。成功后从本次回执点 **查看构建分析**，首次启用只影响后续构建。

若报告未生成、损坏或无法唯一对应这次构建，已成功的内容构建和归档仍然有效。可用 **打开已有报告…** 选择官方的 `buildlayout_*.json`。手动打开仅供查看，报告中的 Profile、资源和路径来自当次构建。需要用于提取时，回到当前工程重新构建并从该次回执打开。两版官方 JSON 都可能把更新标为全量。关联回执会核对本次构建操作和官方构建结果，手动打开仅展示报告自身的标记，需要另行核实构建类型。

默认按大小从大到小显示 **资源包**。用 `Ctrl+F` 聚焦搜索，按包名、资产名或路径查找，也可按分组和位置筛选。点列头可按大小、**包内资产** 或 **依赖包** 排序。包内资产含显式登记和隐式打包的资产，依赖包只统计该包的直接依赖。遇到同名资产，列表会补上能区分它们的父目录，例如 `Login/Icons/Background.png` 和 `Shop/Icons/Background.png`。筛选后仍保留这些简称，重名包会显示所属组。选中一行后，在详情里查看显式条目、隐式依赖、直接依赖和反向依赖，点击相关包可继续查看，按 **返回** 回到原选区。展开 **包名与加载路径** 可复制完整包名和安全显示的路径。窄窗可用 **详情** 打开抽屉。按 `Esc` 可从关联包逐层返回，或关闭当前抽屉。点 **返回构建与交付** 可回到原来的构建表单。

右击资源包或重复资源行，可选择 **查看详情**、**复制完整包名** 或 **复制资产路径**。可复制的内容取决于当前行，复制保留原选区。列表获焦时也可以用菜单键或 `Shift+F10` 打开选中行的菜单，按 `Esc` 关闭菜单。

未核实的零值列为未知，合计只累加已知大小并列出未知包数。远端大小依据报告中的加载路径判断。内容更新报告反映本次构建布局，不能用总大小推断某个 Player 的补丁下载量。

重复按报告中同一个资产 GUID、同一个对象本地标识出现在不同资源包内计算。同包多次引用、不同子对象、两个包共同依赖一个公共包，都不会因此报重复。大小按对象的序列化数据加流数据，再乘以多余副本数估算。缺少明细或副本大小不一致时保留未知项，估算不能当作压缩后节省的磁盘或网络字节。如果重复对象的文件引用不完整，工作台会提示「待核对」，仅列出能确认的跨包重复项。请重新构建后再判断是否已消除重复。

### 查找重复资源

切到 **重复资源**，按资源名、路径、类型或涉及分组缩小范围。选中行查看引用来源，点包名查看内容，再点 **返回**。当包内唯一的显式条目正是引用方，可在包名旁 **复制路径**。悬停 **估算重复量** 列头或展开 **资产路径与对象明细** 可查看估算依据。路径和资产身份仍相符时，点 **定位** 可在 Project 中查看资产。无法定位的条目仍能查看报告中记录的路径。点击行只查看详情，勾选框决定提取集合。尚未勾选时，底栏显示当前筛选下可提取的数量。**全选当前** 按最新搜索文字和筛选条件，只勾选可提取的项，底栏会列出筛选外仍被勾选的数量。可选 **清空选择** 重新勾选。手动打开的报告不提供提取权限。若来源在 `Packages/` 下，可核对引用和定位，转回原包处理交付策略。

### 把共享资源登记到公共组

沿用[批量登记](#从目录批量登记)的两个 Prefab。先按[正式内容构建](#正式内容构建)生成一份带报告的全量构建。打开成功回执中的 **查看构建分析**，在 **重复资源** 搜索 `Background.png`。在 **资源包** 详情里核对两个入口包的依赖。只有它们依赖的同一个包确实包含这张图片，且图片没有跨包重复，才说明它已共享。仅共用「脚本引用」包无法说明背景图已共享。只有报告确认同一对象被分别放进两个包时，才会列为重复。

1. 查看图片涉及的包和引用来源。确认是想共享的主资产后勾选它，点击 **提取到分组…**。
2. 选择普通公共组，例如 `UI_Shared`。工作台优先选择可写的本地组，请按项目实际用途核对。也可点 **新建…**，核对路径模板和打包方式，点 **检查** 后单独确认创建。创建会立即写入磁盘。回到提取页后核对新目标和保留的地址，再单独确认提取。中途取消提取仍保留新建的组。如果同时发生其他策略变更，需重新构建后再提取。
3. 核对完整的登记清单。新地址默认使用完整资产路径，可逐行调整。批量提取时，可用 `Tab` 进入列表，按上下方向键选中资源，再按 `Tab` 编辑它的地址。弹窗标题旁显示批量范围，包括筛选外的勾选。出现地址问题时，点底部的 **查看** 或 **下一项** 逐行核对。未指向单项的错误请按整批提示处理。若本地包需要从远端获得这张图片，先确认是否接受新增的网络依赖。修改目标组或新地址会重置联网确认。提示已滚出视野时，点底部的 **查看联网风险** 返回确认处，需自行勾选。要支持离线使用就选本地组。
4. 点 **确认提取**。这一步只增加 Addressables 条目，不会移动图片或改写 Prefab。一次 Undo 可以撤销整批登记，Redo 恢复。点 **返回并检查配置**，核对待保存资产后再点 **保存资源配置**。
5. 若上次全量构建的归档仍占用输入路径，工作台会提示更换。选择新路径重新构建，检查两个入口包都依赖同一个共享包，且图片不再出现在重复列表中。原报告保留构建时的结果。共享包本身有开销。比较整体大小时，也要单独比较首次打开 Login 所需的入口包和依赖包。即使总量变小，单个入口也可能变大。

已登记条目、继承自文件夹的成员、模型子对象、切片、图集或无法核实来源与保护级别的对象需要回到原管理入口处理。已排除、打包规则禁用、只读、保护或交付规则不明的分组不能作为目标。如果 Shop 已移除图片引用，即使地址和文件名没有变化，旧报告也不能再用于这次提取。关联资产存在未保存的修改时，先自行处理修改，再按提示重新构建。工作台不会替你保存 Prefab 或场景。仅改了目标组或地址时，核对刷新后的预览再确认。关闭窗口后可手动打开旧报告只读查看。

## 内容更新构建

在 **构建与交付** 的 **内容更新** 中选择与目标 Player 配套的历史归档，点 **构建更新**，核对文件路径后确认，或调用 `BuildContentUpdate(settings, previousContentStatePath, cancellation)`。请使用目标 Player 的可信 `.bin` 归档，避免误选当前活跃构建输出。保持同一 Unity 版本、匹配的 Addressables 版本、平台、Profile 与远端 Catalog LoadPath。该入口在显式构建时使用工作副本读取官方状态，检查其中的 Editor 版本与 Catalog 地址。回执中的输入归档路径指向所选原件。

先在官方工具检查并处理内容更新限制；YL 工具不会移动 Entry/Group 来掩盖冲突。Bundle 身份、缓存复用与 Catalog 变化仍由官方决定，Unity 2022.3 请查阅已安装的 Addressables 1.29 包内 `Documentation~/ContentUpdateWorkflow.md`，Unity 6 参见 [Addressables 5 内容更新指南](https://docs.unity3d.com/Packages/com.unity.addressables@5.0/manual/ContentUpdateWorkflow.html)。运行时接入见[启动更新窗口](Delivery.md#启动更新窗口)。

### 签名版本发布

签名基线及配套的内容更新以 `StandaloneWindows64` 为构建目标。更换随 Player 安装的签名基线时，还需在构建中固定新的兼容标识和存储目录，见[签名内容更新与重启回滚](Delivery.md#签名内容更新与重启回滚)。

使用事务启动的普通交付分两步构建。先构建安装基线 A 和一次 Player，后续版本 B 只构建官方内容更新。加密交付由选装包构建器封装制品并沿用同一份清单协议。

1. 在 A 的官方 Settings 开启 **Build Remote Catalog**，填好远端 Catalog 的构建及加载路径。保留 **Only update catalogs manually**，把 **Build Addressables on Player Build** 设为 **Do not Build Addressables content on Player Build**。以已保存的目标平台和 Profile 构建 A。为官方内容状态和封存文件准备独立的归档目录。
2. 调用 `BuildBaseline`。它保留官方内容状态的原样字节和随包 Catalog，原位改写 Player 将复制的构建输出 `settings.json`。结果只有一个本地 Catalog 入口，且该入口没有远端、持久缓存或本地 hash 依赖。归档记录包含启动配置摘要、Catalog 摘要、官方状态摘要及构建身份。使用默认 Catalog 格式，Unity 2022.3 / Addressables 1.29.0 为 JSON，Unity 6.3 / Addressables 5.0.0 为二进制。
3. 把 A 的所有 Bundle 放入约定的安装源根。可用 `InspectCatalog(baseline.CatalogPath, Addressables.RuntimePath)` 获取准确的 Bundle 路由和依赖，再用 `DescribeInstalledArtifacts` 对照实际待安装的目录及相对路径生成 A 的制品表。以 `ResourceContentManifestWriter.Serialize` 生成 A 的清单，为需要离线启动的 Bundle 填写启动根，签名验证会展开这些根的依赖。A 的清单和分离签名随 Player 安装。核对实际安装的 `settings.json`、Catalog 和 Bundle 与封存值一致。
4. 保存 A 的归档、已签清单、实际包解析、BuildReport、Build Layout 及安装文件清点，再制作 B 的资源。保持 A 的 Editor、Addressables、平台、Settings、Profile、官方 Player 内容版本及逻辑远端 Catalog 加载路径。将 B 的 Catalog 构建路径设置为新建的私有空目录。Bundle 构建路径使用该目录或官方本地构建临时目录。

若分两步调用 `BuildContent` 和 `PrepareBaseline(settings, report)`，须在下一次内容构建前封存。封存会核对报告记录的启动设置、Catalog 和内容状态摘要。输出已经变化时，请使用新构建的配套报告和独立归档目录。

内容状态归档的 `.bin` 扩展名不区分大小写，直接按路径调用 `PrepareBaseline` 也遵循此规则。回执保留实际文件名，重新读取时请保持原名和目录结构。

**完整示例** 将 `SignedContentBuild.cs` 放入上述 Editor 程序集。基线任务调用 `BuildBaseline`，按第 3 步制作随包清单和 Player，保存返回值的 `ReceiptPath`。更新任务在保存 B 的内容和 Profile 后，传入该路径、A 的清单与签名、信任配置和 B 的发布参数，调用 `BuildUpdate`。目录由发布任务预先创建。任务负责释放传入的 `RSA`，任一步失败都应停止发布。

```csharp
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine.AddressableAssets;
using YLFramework.Editor.Resource;
using YLFramework.Resource;

public static class SignedContentBuild
{
    public static ResourceContentBaseline BuildBaseline(
        AddressableAssetSettings settings, string archivedStatePath)
    {
        return ResourceContentUpdateAuthoring.BuildBaseline(settings, archivedStatePath);
    }

    public static (byte[] payload, byte[] signature) BuildUpdate(
        AddressableAssetSettings settings, string archiveReceipt,
        byte[] aPayload, byte[] aSignature, ResourceContentManifestTrust installedTrust,
        string privateRemoteBuildRoot, string privateStagingRoot, Uri immutableDownloadRoot,
        string releaseId, long sequence, DateTimeOffset expiresAtUtc,
        IEnumerable<string> startupBundleRoutes, string keyId, RSA signingKey,
        IEnumerable<Type> additionalAssetTypes = null)
    {
        var baseline = ResourceContentUpdateAuthoring.ReadBaseline(archiveReceipt);
        var original = ResourceContentManifest.Verify(aPayload, aSignature, installedTrust);
        var update = ResourceContentUpdateAuthoring.BuildContentUpdate(
            settings, baseline, privateRemoteBuildRoot);
        var artifacts = ResourceContentUpdateAuthoring.StageUpdateArtifacts(
            update, original, Addressables.RuntimePath, releaseId, privateStagingRoot,
            immutableDownloadRoot, additionalAssetTypes);
        var payload = ResourceContentManifestWriter.Serialize(
            original.Application, original.Channel, update.Baseline.Target.ToString(),
            original.Compatibility, releaseId, sequence, expiresAtUtc, update.Baseline.StartupSettingsSha256,
            update.Baseline.CatalogRoute, descriptionRoute: null, artifacts: artifacts, startupRoutes: startupBundleRoutes);
        var signature = ResourceContentManifestWriter.Sign(payload, keyId, signingKey);
        ResourceContentManifest.Verify(payload, signature, installedTrust, DateTimeOffset.UtcNow);
        return (payload, signature);
    }
}
```

`StageUpdateArtifacts` 核对 B 的 Catalog 依赖、Provider 与资产类型，并按 `objects/<releaseId>/<sha256>.<ext>` 暂存新对象。继续引用未变化的 A Bundle 时，制品项保留原发布身份、来源和摘要。对启用了 **Strip Bundle Download Options** 的普通本地 Bundle，构建工具按实际 SBP 制品的长度和 SHA-256 判断同名文件能否复用。已随 Player 安装的内建场景仍须存在于该 Player 的 Build Settings。若 B 引入 A 的 Catalog 中未出现的资产类型，须确认已安装的 Player 在启动策略中显式支持这些类型，并将相同列表传给 `BuildUpdate` 的 `additionalAssetTypes`。

B 清单的启动配置摘要仍引用 A。示例用已安装 Player 的信任配置验证 B 的签名和清单并检查公告有效期，`startupBundleRoutes` 中的路由必须存在于 B 的制品表中。验签通过后仍须核对实际发布对象。

安装源相对路径、Catalog 制品路由和下载对象 URL 使用 `/` 分隔。路径段使用 ASCII 字母、数字、点、下划线和连字符。带空格的 `Chapter One/` 等目录在创建制品表或序列化清单时会被拒绝。下载根使用带结尾 `/` 的规范 HTTPS URI。

使用独立的发布签名私钥签署清单，Player 只预置对应的受信公钥。加密交付的内容钥另行提供。先写入并核对清单指向的全部不可变对象，再更新应用配置的受信公告入口。补丁发布目录以签名清单列明的 Catalog、Bundle 和选装扩展制品为准。归档中的官方构建状态及 A 的启动配置保留在构建端。应用装配与恢复流程见[内容交付](Delivery.md)。

## 运行资源样例

1. 在 Package Manager 的 Samples 中导入 **Resource Startup**。准备并保存官方 Settings 后，执行 `YLFramework/样例/创建资源启动示例`。生成器只保存本次创建的样例资产和场景，不保存或关闭用户已有场景。
2. 打开生成的 `Bootstrap.unity`，进入 Play Mode。在 `ResourceStartupExample` 组件上下文菜单选择 **YLFramework → 样例 → 启动资源示例（仅运行模式）**，查看 Inspector 的「运行结果」。展开「原始结果（Result）」可核对脚本返回的诊断信息。
3. 用 **YLFramework → 样例 → 停止示例或重试关闭** 等待正常关闭；Player 验证则先按上述流程构建正式内容。源码见[样例运行组件](../../../Samples~/ResourceStartup/Runtime/ResourceStartupExample.cs)。

### 可选的资源准备示例

在上述样例的 `Resource Startup Owner` 上添加 [ResourcePreparationExample](../../../Samples~/ResourceStartup/Runtime/ResourcePreparationExample.cs)，原场景无需重新生成。它借用已启动的服务，不创建新的启动者。

1. 按前面的步骤启动示例。Game 视图的 **地址或 Label** 填 `ResourceStartupExample` 上的 `contentProjectId` 加 `/message`。也可填该组件的 `audioPreloadLabel`，并将第二栏设为上面的消息地址。两个输入的依赖会一起准备。文本地址留空时使用第一栏本身，读取要求唯一的 TextAsset。
2. 点 **查询大小** 看预计字节，点 **准备并读取** 查看字节、阶段和本轮平均速度。默认素材在本地，无需联网。成功后显示文本字符数，文本副本保存在 `PreparedText`，原资产租约已经归还。需要观察真实传输时用当前 Catalog 中已发布且未缓存的远端内容。
3. 准备期间可点 **取消**。将第一栏换成不存在的键并点 **准备并读取**，预期显示 `AddressNotFound`。改回原键，点 **重试准备**。若只是查询失败，点 **重试查询** 即可重新估算，不会开始准备。停用组件会取消当前等待，待 `IsRunning` 为 false 后再停止原启动者。详细规则见[观察进度与取消](Delivery.md#观察进度与取消)。

### 查看运行诊断

若需复查进入 Play 时很快结束的请求，在 **工作台 → 运行诊断 → 请求事件** 点 **下次运行时录制**。进入运行模式后，工作台会显示等待资源服务或等待请求的状态。录制后可按状态或关键词筛选。选中一行查看请求编号、结果和耗时，点 **原文** 展开脱敏记录。**复制筛选结果** 复制所有命中事件。

要查看资源持有和归还状态，在 **资源持有快照** 中点 **采集快照**。先看状态、租约和停止阻塞。展开 **快照详情** 查看其他统计，点带箭头的数字定位对应记录，展开一行查看完整键和持有者。只有可切换时才显示 **快照历史**。若停止返回 `Busy`，请重新采集，勾选 **仅看停止阻塞**，清空关键词后点 **定位首个匹配**。宽窗中筛选和计数与搜索框同排，缩窄后移到下一行。顶部保留所选快照的总量，分区标题另列命中数。看到“尚未判定”时，先核对采集时间和服务状态，等停止冻结完成后再采集。

停服后仍可浏览已采集的记录。**复制当前快照摘要** 只分享采集时间、状态和计数，原始详情分享前请自行脱敏。录制周期与历史规则见[停止与诊断](../Resource.md#停止与诊断)。在 Development Build 内查看快照参照[运行时调试器](../Debugger.md#定位资源停止阻塞)。

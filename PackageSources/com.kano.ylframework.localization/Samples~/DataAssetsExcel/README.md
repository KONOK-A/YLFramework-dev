# DataAssets / Excel 引用

安装主包、YLFramework Localization、`com.kano.ylframework.data-assets` 和 `com.kano.ylframework.excel`。在 Package Manager 的 **YLFramework Localization → Samples** 中导入 **DataAssets Excel**，等待编译完成。样例提供 `LocalizedItemData` 行类型，翻译表由使用工程创建。无需导入 Basic UI。

## 准备翻译表

1. 打开 `Edit/Project Settings/Localization`，创建或选用 Localization Settings，确保 Available Locales 中至少有一个 Locale，例如英语 `en`。
2. 打开 `Window/Asset Management/Localization Tables`，为该 Locale 创建名为 `Items` 的 String Table Collection。
3. 添加 `name.sword` 和 `name.shield` 两个 Key，分别填入 `Sword` 和 `Shield`，保存表。第一个表项用于初始绑定，第二个用于验证导入差异。若项目已有同名集合和表项，直接选用即可，无需覆盖已有译文。

## 创建配置并验证导入

1. 在 Project 中选择 `Create/YLFramework/通用数据配置`，将配置根保存在 `Assets/` 下。打开 `YLFramework/数据/通用数据配置`，选中该根，在「配表设置 → 基类脚本」中绑定 `LocalizedItemData`。
2. 点击「新建条目」，填写根内唯一的 `id` 和 `configName`。在 `title` 的官方选择器中选择 `Items` 集合的 `name.sword`。`picture` 可以留空。点击「保存」。
3. 在 Project 中右键单击配置根，选择 `YLFramework/本地化/校验数据引用`。校验通过后，右键单击根，选择 `YLFramework/编辑数据工作簿`，点击「导出工作簿…」。导出器只规范化临时克隆里的引用。
4. 在工作簿中将该行 `title` 的 Json 单元格改为 `{"table":"Items","entry":"name.shield"}`，保存工作簿。也可从已指向目标表项的字段上选择「复制 Excel 稳定引用」，使用包含 `tableGuid` 和 `entryId` 的 JSON。
5. 在同一数据工作簿窗口选中刚才的文件，点击「预览导入」。确认预览中该行的 `title` 发生变化，再应用并检查选择器已指向 `name.shield`。取消时仍指向 `name.sword`。若表项在提交前被删除或替换，提交会被阻止。

业务行 id 与翻译 Key ID 是两个身份。Key ID 用十进制文本，不让 Excel 浮点数损坏 64 位精度。`picture` 允许空单元格或 JSON null，`title` 不允许空。导入只改表项身份，保留已有 fallback 和局部变量配置。

运行时把 `item.title` 直接交给 `LocalizationSession.BindString` 或 `LocalizeText.StringReference`。业务配置可由 YL Resource 加载，翻译表/本地化图片仍由官方 Localization/Addressables 管理，二者不互相接管租约。

翻译正文仍用官方 Tables、CSV/XLIFF 或 Google Sheets；该工作簿不维护另一份正文。

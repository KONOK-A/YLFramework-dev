# DataAssets / Excel 引用

本扩展示例需要额外安装 `com.kano.ylframework.data-assets`、`com.kano.ylframework.excel`。基础 UI Sample 不依赖它们；这里不包含依赖缺席就产生 Missing Script 的场景或 Prefab。

1. 用现有 DataAssets 作者工具创建根，将条目类型绑定到 `LocalizedItemData` 脚本。
2. 创建一行业务数据，直接在 `title` / `picture` 官方选择器选择表项。
3. 右键单击配置根，选择 `YLFramework/本地化/校验数据引用`。
4. 在同一子菜单选择 `导出引用工作簿`。导出器只规范化临时克隆里的引用。
5. 在工作簿 Json 列中填写 `{"table":"Items","entry":"name.sword"}`，或使用复制出的稳定引用 `{"tableGuid":"集合GUID","entryId":"KeyID文本"}`。
6. 选择 `预览引用工作簿`，检查差异后确认提交。取消时保留原数据。若表项在提交前被删除或替换，提交会被阻止，确保引用仍指向同一表项。

业务行 id 与翻译 Key ID 是两个身份。Key ID 用十进制文本，不让 Excel 浮点数损坏 64 位精度。`picture` 明确允许空单元格/JSON null；`title` 不允许空。导入只改表项身份，保留已有 fallback 和局部变量配置。

运行时把 `item.title` 直接交给 `LocalizationSession.BindString` 或 `LocalizeText.StringReference`。业务配置可由 YL Resource 加载，翻译表/本地化图片仍由官方 Localization/Addressables 管理，二者不互相接管租约。

翻译正文仍用官方 Tables、CSV/XLIFF 或 Google Sheets；该工作簿不维护另一份正文。

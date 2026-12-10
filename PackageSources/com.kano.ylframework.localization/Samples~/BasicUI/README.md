# Basic UI

导入样例后，打开 `YLFramework/样例/创建本地化 UI 示例`。填写「输出目录」，按需展开「字体（可选）」并同时选择英语和法语的 Font 资产。核对预览后点击「创建示例…」并确认。默认输出目录为 `Assets/YLLocalizationDemo_<时间>/`，包含场景、Core Panel 模板、String Table、Asset Table 和两张纯色 Sprite。已有的 `en` / `fr` Locale 会被复用，缺少时再创建。完成后可点击「定位场景」在 Project 中查看生成的场景。

先显式保存或关闭未命名场景，处理已有 Addressables 的脏修改。生成器不覆盖目录、不保存已有场景；已有 Localization Settings 不会被替换。未配置时会在样例目录创建官方 Settings 并将其设为当前设置。

打开生成的 `LocalizationDemo.unity` 进入 Play：

- `English` / `Francais` 使用官方 Locale 切换。
- `+1 item` 改变 BindableProperty，Smart String 自动刷新。
- `Rebind view` 开始新的展示轮次，旧结果不能回写。
- 文本和图片由专属内容 CanvasGroup 门控，加载/错误节点在门外。

生成器 API `LocalizationSampleBuilder.Create(folder, englishFont, frenchFont)` 可借用两份已导入、许可适用的项目 Font，自动创建官方字体表项及绑定。不复制或发行操作系统字体；不指定时使用 Unity 自带 UGUI 字体，用户可在生成资产的官方表中配置自己的字体。

`LocalizedCounterPanel.prefab` 是实际 Core Panel 模板：由应用通过已启动的 Module 调用 `owner.OpenPanel(prefab, root: uiRoot)` 打开，`prefab` 为序列化绑定的 `LocalizedCounterPanel` 组件。每次 `OnOpen()` 调用 `BeginSession(this, configure)` 装配本轮绑定。应用仍负责正常启动 Module 与准备 UIRootContext，样例不自动接管业务启动。

Player 前按官方 Addressables 工作流构建内容。编辑器 AssetDatabase 快速模式不是 Player 内容可用的证明。

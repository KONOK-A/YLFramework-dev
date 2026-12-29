using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Events;
using UnityEngine.UI;
using YLFramework.Core;
using YLFramework.Pooling;

namespace YLFramework.UI
{
    /// <summary>从所属模块打开独立的消息框或确认框。模板默认焦点由层级中第一个可导航按钮决定。</summary>
    /// <remarks>
    /// 在 Unity 主线程调用 Message 或 Confirm 直引模板，也可用异步入口按资源路径打开。
    /// 每次请求固定使用 Multiple，其余显示规则沿用所属模块和模板设置。按钮监听随表现启停。
    /// 开窗后由模块管理窗口。关闭时只解除本次监听，图标由调用方保持到展示结束。
    /// 按钮上有可能在原生点击前重入开窗的额外事件处理器时，本实例退出后不再缓存。
    /// </remarks>
    [AddComponentMenu("YLFramework/UI/Dialog Panel")]
    public sealed class DialogPanel : Panel<DialogPanel.Content>
    {
        /// <summary>仅由对话框入口创建并传给本次展示的内容。默认值不能用于打开窗口。</summary>
        public readonly struct Content
        {
            internal readonly DialogRequest Request;
            internal readonly string Title;
            internal readonly string Message;
            internal readonly string ConfirmText;
            internal readonly string CancelText;
            internal readonly Sprite Icon;
            internal readonly bool IsConfirmation;

            internal Content(string title, string message, string confirmText, string cancelText, Sprite icon,
                bool isConfirmation)
            {
                Request = new DialogRequest();
                Title = title;
                Message = message;
                ConfirmText = confirmText;
                CancelText = cancelText;
                Icon = icon;
                IsConfirmation = isConfirmation;
            }
        }

        [SerializeField] private Text titleText;
        [SerializeField] private Text messageText;
        [SerializeField] private Image icon;
        [SerializeField] private Button confirmButton;
        [SerializeField] private Text confirmText;
        [SerializeField] private Button cancelButton;
        [SerializeField] private Text cancelText;

        private DialogRequest _request;
        private string _defaultConfirmText;
        private string _defaultCancelText;
        private UnityAction _confirmClick;
        private UnityAction _cancelClick;
        private Action _cancelNavigation;
        private DialogCancelHandler _confirmHandler;
        private DialogCancelHandler _cancelHandler;

        private static PanelOverrides Multiple => new PanelOverrides { InstanceMode = PanelInstanceMode.Multiple };

        /// <summary>直引模板同步展示消息框。确认按钮返回 Confirmed，导航取消返回 Dismissed。</summary>
        /// <param name="module">已启动且负责关闭窗口的模块。</param>
        /// <param name="prefab">存活的根组件引用，展示期间保持有效。无需资源服务。</param>
        /// <param name="title">本次标题。null 按空白显示。</param>
        /// <param name="message">本次正文。null 按空白显示。</param>
        /// <param name="confirmText">确认按钮文字。null 或空白沿用模板文字。</param>
        /// <param name="icon">可选的借用图标。未提供时隐藏图标节点。</param>
        /// <param name="root">指定显示根。省略时使用模块绑定或宿主默认根。</param>
        /// <returns>可通过协程、任务或回调等待的本次请求。</returns>
        /// <exception cref="ArgumentNullException">未提供模块。</exception>
        /// <exception cref="ArgumentException">模板引用或层配置无效。</exception>
        /// <exception cref="InvalidOperationException">模块、根、实例模式或对话框绑定不可用。</exception>
        public static DialogRequest Message(Module module, DialogPanel prefab, string title, string message,
            string confirmText = null, Sprite icon = null, UIRootContext root = null)
        {
            var content = new Content(title, message, confirmText, null, icon, isConfirmation: false);
            return ShowDialog(module, prefab, content, root);
        }

        /// <summary>直引模板同步展示确认框。用户确认返回 Confirmed，取消按钮及导航取消返回 Canceled。</summary>
        /// <param name="module">已启动且负责关闭窗口的模块。</param>
        /// <param name="prefab">存活的根组件引用，展示期间保持有效。无需资源服务。</param>
        /// <param name="title">本次标题。null 按空白显示。</param>
        /// <param name="message">本次正文。null 按空白显示。</param>
        /// <param name="confirmText">确认按钮文字。null 或空白沿用模板文字。</param>
        /// <param name="cancelText">取消按钮文字。null 或空白沿用模板文字。</param>
        /// <param name="icon">可选的借用图标。未提供时隐藏图标节点。</param>
        /// <param name="root">指定显示根。省略时使用模块绑定或宿主默认根。</param>
        /// <returns>可通过协程、任务或回调等待的本次请求。</returns>
        /// <exception cref="ArgumentNullException">未提供模块。</exception>
        /// <exception cref="ArgumentException">模板引用或层配置无效。</exception>
        /// <exception cref="InvalidOperationException">模块、根、实例模式或对话框绑定不可用。</exception>
        public static DialogRequest Confirm(Module module, DialogPanel prefab, string title, string message,
            string confirmText = null, string cancelText = null, Sprite icon = null, UIRootContext root = null)
        {
            var content = new Content(title, message, confirmText, cancelText, icon, isConfirmation: true);
            return ShowDialog(module, prefab, content, root);
        }

        /// <summary>通过模块资源服务异步打开消息框。提交前可用 <see cref="DialogRequest.Abort"/> 尝试取消。</summary>
        /// <param name="module">已启动且负责关闭窗口的模块，使用其项目和备用项目。</param>
        /// <param name="assetPath">项目内非空白的对话框模板地址。</param>
        /// <param name="title">本次标题。null 按空白显示。</param>
        /// <param name="message">本次正文。null 按空白显示。</param>
        /// <param name="confirmText">确认按钮文字。null 或空白沿用模板文字。</param>
        /// <param name="icon">可选的借用图标。未提供时隐藏图标节点。</param>
        /// <param name="root">指定显示根。省略时使用模块绑定或宿主默认根。</param>
        /// <returns>覆盖加载与作答的请求。受理后的失败、取消与失效通过请求交付。</returns>
        /// <exception cref="ArgumentNullException">未提供模块。</exception>
        /// <exception cref="ArgumentException">地址为空或空白。</exception>
        /// <exception cref="InvalidOperationException">模块、资源项目或根不可用。</exception>
        public static DialogRequest MessageAsync(Module module, string assetPath, string title, string message,
            string confirmText = null, Sprite icon = null, UIRootContext root = null)
        {
            var content = new Content(title, message, confirmText, null, icon, isConfirmation: false);
            return ShowDialogAsync(module, assetPath, content, root);
        }

        /// <summary>通过模块资源服务异步打开确认框。提交前可用 <see cref="DialogRequest.Abort"/> 尝试取消。</summary>
        /// <param name="module">已启动且负责关闭窗口的模块，使用其项目和备用项目。</param>
        /// <param name="assetPath">项目内非空白的对话框模板地址。</param>
        /// <param name="title">本次标题。null 按空白显示。</param>
        /// <param name="message">本次正文。null 按空白显示。</param>
        /// <param name="confirmText">确认按钮文字。null 或空白沿用模板文字。</param>
        /// <param name="cancelText">取消按钮文字。null 或空白沿用模板文字。</param>
        /// <param name="icon">可选的借用图标。未提供时隐藏图标节点。</param>
        /// <param name="root">指定显示根。省略时使用模块绑定或宿主默认根。</param>
        /// <returns>覆盖加载与作答的请求。受理后的失败、取消与失效通过请求交付。</returns>
        /// <exception cref="ArgumentNullException">未提供模块。</exception>
        /// <exception cref="ArgumentException">地址为空或空白。</exception>
        /// <exception cref="InvalidOperationException">模块、资源项目或根不可用。</exception>
        public static DialogRequest ConfirmAsync(Module module, string assetPath, string title, string message,
            string confirmText = null, string cancelText = null, Sprite icon = null, UIRootContext root = null)
        {
            var content = new Content(title, message, confirmText, cancelText, icon, isConfirmation: true);
            return ShowDialogAsync(module, assetPath, content, root);
        }

        private static DialogRequest ShowDialog(Module module, DialogPanel prefab, Content content, UIRootContext root)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            module.OpenPanel(prefab, content, root, Multiple);
            content.Request.Commit();
            return content.Request;
        }

        private static DialogRequest ShowDialogAsync(Module module, string assetPath, Content content, UIRootContext root)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            var opening = module.OpenPanelAsync<DialogPanel, Content>(assetPath, content, root, Multiple);
            content.Request.Observe(opening);
            return content.Request;
        }

        internal override void BeforeOnLoaded()
        {
            // Panel 准备阶段会给按钮加临时输入门禁。先检查模板自有的 CanvasGroup。
            string error = GetButtonGroupError();
            if (error != null)
            {
                throw new InvalidOperationException(error);
            }
            base.BeforeOnLoaded();
        }

        /// <summary>在提交展示前应用文案、图标和按钮。此时不触发结果回调。</summary>
        /// <param name="args">由本次消息或确认入口提供的展示内容。</param>
        /// <exception cref="InvalidOperationException">缺少本次请求、必要组件或有效的模态与焦点配置。</exception>
        protected override void OnOpen(Content args)
        {
            string error = GetConfigurationError(OpeningSettings);
            if (error != null || args.Request == null)
            {
                throw new InvalidOperationException(error ?? "请通过 DialogPanel 的消息或确认入口打开窗口。");
            }

            _request = args.Request;
            _request.Prepare(CaptureHandle());
            _defaultConfirmText = confirmText.text;
            _defaultCancelText = cancelText.text;
            titleText.text = args.Title ?? string.Empty;
            messageText.text = args.Message ?? string.Empty;
            confirmText.text = string.IsNullOrWhiteSpace(args.ConfirmText) ? _defaultConfirmText : args.ConfirmText;
            cancelText.text = string.IsNullOrWhiteSpace(args.CancelText) ? _defaultCancelText : args.CancelText;
            cancelButton.gameObject.SetActive(args.IsConfirmation);
            if (icon)
            {
                icon.sprite = args.Icon;
                icon.gameObject.SetActive(args.Icon);
            }

            // UnityEvent 调用期间可发生池复用。旧快照只允许操作创建监听时的请求。
            var request = args.Request;
            _confirmClick = () => Answer(request, DialogResult.Confirmed);
            _cancelClick = () => Answer(request, DialogResult.Canceled);
            var cancelResult = args.IsConfirmation ? DialogResult.Canceled : DialogResult.Dismissed;
            _cancelNavigation = () => Answer(request, cancelResult);
        }

        private void Answer(DialogRequest request, DialogResult result)
        {
            if (ReferenceEquals(_request, request) && IsLoaded && !IsInputBlocked)
            {
                request.Answer(result);
            }
        }

        /// <summary>订阅本次展示的按钮和导航取消事件。停用后重新启用时恢复同一请求。</summary>
        protected override void OnViewEnabled()
        {
            confirmButton.onClick.AddListener(_confirmClick);
            BindCancel(confirmButton, ref _confirmHandler);
            if (cancelButton.gameObject.activeSelf)
            {
                cancelButton.onClick.AddListener(_cancelClick);
                BindCancel(cancelButton, ref _cancelHandler);
            }
        }

        private void BindCancel(Button button, ref DialogCancelHandler handler)
        {
            if (!handler)
            {
                handler = button.gameObject.AddComponent<DialogCancelHandler>();
            }
            handler.Cancel = _cancelNavigation;
        }

        /// <summary>只撤销本轮订阅，保留请求和展示身份。</summary>
        protected override void OnViewDisabled()
        {
            if (confirmButton)
            {
                confirmButton.onClick.RemoveListener(_confirmClick);
            }
            if (cancelButton)
            {
                cancelButton.onClick.RemoveListener(_cancelClick);
            }
            if (_confirmHandler)
            {
                _confirmHandler.Cancel = null;
            }
            if (_cancelHandler)
            {
                _cancelHandler.Cancel = null;
            }
        }

        /// <summary>在模块解绑前记录本次移除并还原文案，初始化回滚仍由打开入口报告。</summary>
        protected override void OnRemove()
        {
            var request = _request;
            if (request == null)
            {
                return;
            }

            _request = null;
            _confirmClick = null;
            _cancelClick = null;
            _cancelNavigation = null;
            request.Removed(Module?.State == ModuleState.Closing);
            if (_confirmHandler)
            {
                _confirmHandler.Retire();
            }
            if (_cancelHandler)
            {
                _cancelHandler.Retire();
            }
            _confirmHandler = null;
            _cancelHandler = null;
            if (!DiscardOnExit && EffectiveSettings.cacheOnClose)
            {
                using var lease = ListPool<MonoBehaviour>.Rent(out var handlers);
                DiscardOnExit = CanReopenBeforeClick(confirmButton, handlers) ||
                    CanReopenBeforeClick(cancelButton, handlers);
            }
            if (confirmText)
            {
                confirmText.text = _defaultConfirmText;
            }
            if (cancelText)
            {
                cancelText.text = _defaultCancelText;
            }
            if (icon)
            {
                icon.sprite = null;
            }
        }

        // PointerUp 结束后仍可能收到原来的点击。Submit 和 PointerClick 则按组件快照顺序派发，
        // 排在 Button 前的回调可在 Button 读取 onClick 前关闭旧展示并立即重开。
        private static bool CanReopenBeforeClick(Button button, List<MonoBehaviour> handlers)
        {
            if (!button)
            {
                return false;
            }

            button.GetComponents(handlers);
            bool beforeButton = true;
            foreach (var handler in handlers)
            {
                if (handler == button)
                {
                    beforeButton = false;
                    continue;
                }
                if (!handler || !handler.enabled || handler is PanelInputCapture)
                {
                    continue;
                }
                if (handler is EventTrigger trigger && trigger.GetType() == typeof(EventTrigger))
                {
                    // 原生 EventTrigger 实现全部事件接口，实际只执行已登记的条目。
                    foreach (var entry in trigger.triggers)
                    {
                        if (entry?.callback != null && (entry.eventID == EventTriggerType.PointerUp ||
                            beforeButton && entry.eventID is EventTriggerType.Submit or EventTriggerType.PointerClick))
                        {
                            return true;
                        }
                    }
                }
                else if (handler is IPointerUpHandler ||
                    beforeButton && handler is ISubmitHandler or IPointerClickHandler)
                {
                    return true;
                }
            }
            return false;
        }

        // 已加载的窗口可能正被另一个模态窗口临时阻挡，不能将输入门禁当作模板错误。
        internal string GetConfigurationError() => GetConfigurationError(Defaults) ?? (IsLoaded ? null : GetButtonGroupError());

        private string GetConfigurationError(PanelConfig config)
        {
            if (!config.modal)
            {
                return "DialogPanel 需要启用 settings.modal，是否完整覆盖根由 settings.coversRoot 单独决定。";
            }
            if (!Owns(titleText) || !Owns(messageText) || titleText == messageText)
            {
                return "titleText 和 messageText 需要分别指向当前 DialogPanel 内的标题和正文。";
            }
            if (!Owns(confirmButton) || !Owns(cancelButton) || confirmButton == cancelButton ||
                confirmButton.transform.IsChildOf(cancelButton.transform) ||
                cancelButton.transform.IsChildOf(confirmButton.transform))
            {
                return "confirmButton 和 cancelButton 需要分别指向当前 DialogPanel 内的两个按钮。";
            }
            if (titleText.transform.IsChildOf(cancelButton.transform) || messageText.transform.IsChildOf(cancelButton.transform))
            {
                return "消息框会隐藏取消按钮，titleText 和 messageText 不能位于 cancelButton 子树中。";
            }
            if (!CanNavigate(confirmButton) || !CanNavigate(cancelButton))
            {
                return "confirmButton 和 cancelButton 均需启用、可交互并允许导航，以便恢复焦点。";
            }
            if (!Owns(confirmText) || !Owns(cancelText) ||
                confirmText.GetComponentInParent<Button>(true) != confirmButton ||
                cancelText.GetComponentInParent<Button>(true) != cancelButton ||
                confirmText == messageText || confirmText == titleText || cancelText == messageText || cancelText == titleText)
            {
                return "confirmText 和 cancelText 需要分别指向对应按钮内的独立文字。";
            }
            if (icon && (!Owns(icon) || icon.GetComponentInParent<Button>(true) ||
                confirmButton.transform.IsChildOf(icon.transform) || cancelButton.transform.IsChildOf(icon.transform) ||
                titleText.transform.IsChildOf(icon.transform) || messageText.transform.IsChildOf(icon.transform)))
            {
                return "icon 需要指向当前 DialogPanel 下独立的图标节点，留空表示不显示图标。";
            }
            return null;
        }

        private bool Owns(Component component) => component && component.GetComponentInParent<PanelBase>(true) == this;

        private string GetButtonGroupError()
        {
            if ((Owns(confirmButton) && !AllowsInteraction(confirmButton)) ||
                (Owns(cancelButton) && !AllowsInteraction(cancelButton)))
            {
                return "confirmButton 和 cancelButton 不能被对话框内的 CanvasGroup 禁用交互。";
            }
            return null;
        }

        private bool AllowsInteraction(Button button)
        {
            // 遵循 Selectable 的组优先级。对话框之外的根可能只是暂时停用。
            for (var node = button.transform; node; node = node.parent)
            {
                foreach (var group in node.GetComponents<CanvasGroup>())
                {
                    if (group.enabled && !group.interactable)
                    {
                        return false;
                    }
                    if (group.ignoreParentGroups)
                    {
                        return true;
                    }
                }
                if (node == transform)
                {
                    break;
                }
            }
            return true;
        }

        private bool CanNavigate(Button button)
        {
            // 池中的消息框会隐藏取消按钮。下一次打开可恢复该节点，但不会启用业务自己隐藏的容器。
            var node = button == cancelButton ? button.transform.parent : button.transform;
            for (; node != transform; node = node.parent)
            {
                if (!node.gameObject.activeSelf)
                {
                    return false;
                }
            }
            return button.enabled && button.interactable && button.navigation.mode != Navigation.Mode.None;
        }
    }
}

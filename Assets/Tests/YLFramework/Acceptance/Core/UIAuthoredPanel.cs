namespace YLFramework.Core.Tests
{
    /// <summary>由创建工具生成，手写补充列表访问、展示轮次和关闭逻辑。</summary>
    public sealed class UIAuthoredPanel : global::YLFramework.Core.Panel<global::System.Int32>
    {
        [global::UnityEngine.SerializeField] private global::YLFramework.UI.UIList normal;
        [global::UnityEngine.SerializeField] private global::YLFramework.UI.UIList virtualList;
        [global::UnityEngine.SerializeField] private global::UnityEngine.UI.Button closeButton;

        internal global::YLFramework.UI.UIList Normal => normal;
        internal global::YLFramework.UI.UIList Virtual => virtualList;
        internal int Round
        {
            get; private set;
        }

        /// <summary>首次打开及每次重开时刷新展示。请勿在此钩子中重入开窗或关闭当前窗口。</summary>
        /// <param name="args">本次展示轮次。</param>
        protected override void OnOpen(int args) => Round = args;

        /// <summary>缓存窗口移除时立即解除两个列表的业务绑定。</summary>
        protected override void OnRemove()
        {
            normal.Clear();
            virtualList.Clear();
        }

        /// <summary>会话加载并启用后注册当前控件的监听。基类实现为空。</summary>
        protected override void OnViewEnabled()
        {
            if (closeButton)
            {
                closeButton.onClick.AddListener(HandleCloseButton);
            }
        }

        /// <summary>会话停用时仅移除本视图添加的监听。基类实现为空。</summary>
        protected override void OnViewDisabled()
        {
            if (closeButton)
            {
                closeButton.onClick.RemoveListener(HandleCloseButton);
            }
        }

        private void HandleCloseButton() => Close();
    }
}

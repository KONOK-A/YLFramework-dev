namespace YLFramework.Core.Tests
{
    /// <summary>由创建工具生成，手写补充本轮显示与点击行为。</summary>
    public sealed class UIAuthoredItem : global::UnityEngine.MonoBehaviour
    {
        [global::UnityEngine.SerializeField] private global::UnityEngine.UI.Text label;
        [global::UnityEngine.SerializeField] private global::UnityEngine.UI.Button button;

        internal System.Action Clicked
        {
            get; set;
        }

        internal void Draw(int value) => label.text = value.ToString();

        private void OnEnable()
        {
            if (button)
            {
                button.onClick.AddListener(HandleButton);
            }
        }

        private void OnDisable()
        {
            if (button)
            {
                button.onClick.RemoveListener(HandleButton);
            }
        }

        private void HandleButton() => Clicked?.Invoke();
    }
}

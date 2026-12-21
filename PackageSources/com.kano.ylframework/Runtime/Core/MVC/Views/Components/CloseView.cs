using UnityEngine;

namespace YLFramework.Core
{
    /// <summary>
    /// 从每次启用开始计时，到期请求关闭同对象的 View 会话，不直接销毁对象或移除 Model。
    /// </summary>
    [RequireComponent(typeof(View))]
    public class CloseView : MonoBehaviour
    {
        /// <summary>每轮启用后等待的秒数。非正值在首次 Update 时即请求关闭，仍启用时会重新计时。</summary>
        [Header("持续时间")]
        [Tooltip("持续时间")]
        public float duration = 1;

        /// <summary>为 true 时使用 unscaledDeltaTime，否则使用受 timeScale 影响的 deltaTime。</summary>
        [Header("忽略时间缩放")]
        [Tooltip("忽略时间缩放")]
        public bool ingoreTimeScale;

        private float _timer = 0;


        private View _view;

        private void Awake()
        {
            _view = GetComponent<View>();
        }

        private void OnEnable()
        {
            _timer = 0;
        }

        private void Update()
        {
            _timer += ingoreTimeScale ? Time.unscaledDeltaTime : Time.deltaTime;

            if (_timer >= duration)
            {
                _view.Close();
                _timer = 0;
            }
        }
    }
}

using System;
using UnityEngine;

namespace YLFramework.RedDots
{
    /// <summary>按路径聚合值控制显式指定的指示器，不持有业务来源。</summary>
    /// <remarks>启用时订阅并刷新，停用或销毁时退订。停用本身保留原显隐，停用后显式刷新会隐藏有效指示器。</remarks>
    [AddComponentMenu("YLFramework/红点/Reddot")]
    public sealed class Reddot : MonoBehaviour
    {
        [SerializeField, Tooltip("按段匹配，例如 Mail/Gift；空路径不显示。")]
        private string path;
        [SerializeField, Tooltip("只控制此指示器。不能是本物体或其祖先，避免关闭监听宿主。")]
        private GameObject indicator;
        private IDisposable _subscription;
        private string _subscribedPath;

        /// <summary>用于查询自身或后代状态的业务路径；设置后立即刷新，空路径不显示。</summary>
        public string Path
        {
            get => path;
            set
            {
                path = value;
                Refresh();
            }
        }
        /// <summary>唯一受控的指示器；设置后刷新新对象，不负责复位之前绑定的对象。</summary>
        public GameObject Indicator
        {
            get => indicator;
            set
            {
                indicator = value;
                Refresh();
            }
        }

        /// <summary>重新绑定路径变化通知并立即刷新，补上停用期间发生的状态变化。</summary>
        private void OnEnable() => Refresh();

#if UNITY_EDITOR
        // Undo 和直接序列化修改会绕过属性和 Inspector。播放帧不保证执行 Editor 的 delayCall，
        // 因此在下一次主线程 Update 对照实际订阅，Player 中不编译这段检查。
        private void Update()
        {
            if (_subscribedPath != path)
            {
                Refresh();
            }
        }
#endif

        /// <summary>解除路径变化订阅，不主动改变指示器当前显隐状态。</summary>
        private void OnDisable()
        {
            _subscription?.Dispose();
            _subscription = null;
            _subscribedPath = null;
        }

        /// <summary>销毁时补做订阅清理，不释放业务登记的红点来源。</summary>
        private void OnDestroy() => OnDisable();

        /// <summary>按组件启用状态与路径聚合结果更新指示器，拒绝控制本物体或其祖先以免关闭监听宿主。</summary>
        public void Refresh()
        {
            if (isActiveAndEnabled && (_subscription == null || _subscribedPath != path))
            {
                _subscription?.Dispose();
                _subscription = ReddotManager.Subscribe(path, _ => Refresh(), false);
                _subscribedPath = path;
            }
            if (!indicator || indicator == gameObject || transform.IsChildOf(indicator.transform))
            {
                return;
            }

            var active = isActiveAndEnabled && ReddotManager.ShouldBeDisplayed(path);
            if (indicator.activeSelf != active)
            {
                indicator.SetActive(active);
            }
        }

    }
}

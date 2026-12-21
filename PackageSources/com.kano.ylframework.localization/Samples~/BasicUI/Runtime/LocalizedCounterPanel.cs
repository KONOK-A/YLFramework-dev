using UnityEngine;
using YLFramework.Binding;
using YLFramework.Core;

namespace YLFramework.Localization.Samples
{
    /// <summary>供已启动的模块通过预制体打开的本地化计数器，每个窗口实例持有自己的计数。</summary>
    public sealed class LocalizedCounterPanel : Panel
    {
        [SerializeField] private LocalizationGroup _group;
        [SerializeField] private LocalizeText _counter;
        private readonly BindableProperty<int> _count = new BindableProperty<int>(1);

        /// <summary>每次展示都将当前窗口作为会话所有者，重新绑定 count。窗口移除时组会结束本轮会话。</summary>
        protected override void OnOpen()
        {
            _group.BeginSession(this, _ => _counter.StringBinding.BindVariable("count", _count));
        }

        /// <summary>将当前窗口的计数加一，由本轮绑定刷新 Smart String。</summary>
        public void Increase() => _count.Value++;
    }
}

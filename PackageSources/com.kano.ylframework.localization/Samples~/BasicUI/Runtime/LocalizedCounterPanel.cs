using UnityEngine;
using YLFramework.Binding;
using YLFramework.Core;

namespace YLFramework.Localization.Samples
{
    /// <summary>由应用通过 Module.OpenPanel 打开的计数器窗口。</summary>
    public sealed class LocalizedCounterPanel : Panel
    {
        [SerializeField] private LocalizationGroup _group;
        [SerializeField] private LocalizeText _counter;
        private readonly BindableProperty<int> _count = new BindableProperty<int>(1);

        /// <inheritdoc/>
        protected override void OnOpen()
        {
            _group.BeginSession(this, _ => _counter.StringBinding.BindVariable("count", _count));
        }

        /// <summary>更新本实例业务数据，不调用显示命令或操作翻译资产。</summary>
        public void Increase() => _count.Value++;
    }
}

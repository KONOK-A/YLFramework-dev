using System;

namespace YLFramework.Core
{
    /// <summary>打开时无需调用方数据的 Panel。</summary>
    public abstract class Panel : PanelBase
    {
        internal sealed override Type OpenArgsType => null;

        /// <summary>每次有效打开时执行，用于更新本次展示。</summary>
        protected virtual void OnOpen()
        {
        }

        internal sealed override void InvokeOpen(PanelOpenData data) => OnOpen();
    }

    /// <summary>每次打开时接收强类型调用方数据的 Panel。</summary>
    public abstract class Panel<TArgs> : PanelBase
    {
        internal sealed override Type OpenArgsType => typeof(TArgs);

        /// <summary>每次有效打开时执行，用于应用本次调用的数据。</summary>
        protected abstract void OnOpen(TArgs args);

        internal sealed override void InvokeOpen(PanelOpenData data) => OnOpen(((PanelOpenData<TArgs>)data).Args);
    }
}

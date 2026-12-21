using System;

namespace YLFramework.Core
{
    /// <summary>打开时无需调用方数据的 Panel。</summary>
    public abstract class Panel : PanelBase
    {
        internal sealed override Type OpenArgsType => null;

        /// <summary>首次加载后及每次 Single 重开时刷新展示。基类实现为空。</summary>
        /// <remarks>钩子中不能关闭或修改当前窗口的显示，也不能重入本模块的开窗操作。需要延迟关闭时可捕获本次句柄。</remarks>
        protected virtual void OnOpen()
        {
        }

        internal sealed override void InvokeOpen(PanelOpenData data) => OnOpen();
    }

    /// <summary>每次打开时接收强类型调用方数据的 Panel。</summary>
    /// <typeparam name="TArgs">每次展示的数据类型。框架按声明类型匹配，允许显式传入该类型支持的 null。</typeparam>
    public abstract class Panel<TArgs> : PanelBase
    {
        internal sealed override Type OpenArgsType => typeof(TArgs);

        /// <summary>首次加载后及每次 Single 重开时应用本次数据，应先解除上次展示建立的业务监听。</summary>
        /// <param name="args">本次打开或首次挂载传入的数据。框架不复制引用对象。</param>
        /// <remarks>钩子中不能关闭或修改当前窗口的显示，也不能重入本模块的开窗操作。钩子抛错会使本次打开失败。</remarks>
        protected abstract void OnOpen(TArgs args);

        internal sealed override void InvokeOpen(PanelOpenData data) => OnOpen(((PanelOpenData<TArgs>)data).Args);
    }
}

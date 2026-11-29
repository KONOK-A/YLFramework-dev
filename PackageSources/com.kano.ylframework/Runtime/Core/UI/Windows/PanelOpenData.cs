using System;

namespace YLFramework.Core
{
    /// <summary>请求保存的打开数据，用声明类型区分无参和显式传入的 null。</summary>
    internal class PanelOpenData
    {
        internal static readonly PanelOpenData None = new PanelOpenData(null);

        internal Type ArgsType
        {
            get;
        }

        protected PanelOpenData(Type argsType)
        {
            ArgsType = argsType;
        }
    }

    internal sealed class PanelOpenData<TArgs> : PanelOpenData
    {
        internal TArgs Args
        {
            get;
        }

        internal PanelOpenData(TArgs args) : base(typeof(TArgs))
        {
            Args = args;
        }
    }
}

using System;

namespace YLFramework.Resource
{
    /// <summary>资源域可区分的失败原因，用于请求终态与异常诊断。</summary>
    public enum ResourceError
    {
        /// <summary>显式配置或请求选项不满足约束。</summary>
        InvalidConfiguration,
        /// <summary>启动所有者、已安装的提供者或当前进程选定的配置与本次请求冲突。</summary>
        ConfigurationConflict,
        /// <summary>地址格式无效，或本应唯一的位置有多个候选。</summary>
        InvalidAddress,
        /// <summary>指定地址或键未找到与请求匹配的资源位置。</summary>
        AddressNotFound,
        /// <summary>请求类型、目录声明类型或实际来源结果不兼容。</summary>
        TypeMismatch,
        /// <summary>请求依赖的资源来源当前不可用。</summary>
        SourceUnavailable,
        /// <summary>来源、平台或资源种类不支持所请求的操作。</summary>
        Unsupported,
        /// <summary>相关加载或清理尚未完成，当前调用无法同步交付结果。</summary>
        InProgress,
        /// <summary>加载、结果交割或资源清理失败，详细原因保留在异常链中。</summary>
        LoadFailed,
        /// <summary>资源请求或其内部操作已取消。</summary>
        Canceled,
        /// <summary>资源系统未就绪或所属资源会话已经失效。</summary>
        SessionUnavailable,
        /// <summary>所有权、版本操作或生命周期屏障暂时阻止本次操作。</summary>
        Busy,
        /// <summary>同一路径存在并发加载，无法唯一确定本次操作加载的是哪个场景实例。</summary>
        SceneIdentityAmbiguous,
        /// <summary>目标场景已失效或卸载，无法继续使用原场景实例。</summary>
        SceneUnloaded,
        /// <summary>场景激活门控超过期限，失败后仍须放行原生队列。</summary>
        ActivationTimedOut,
        /// <summary>版本操作依赖的源目录或持久化基线已经变化。</summary>
        StaleBase,
        /// <summary>资源版本准备、提交或恢复失败。</summary>
        UpdateFailed,
        /// <summary>应用未提供选定的内容密钥，不能据此隐式重下载或切换版本。</summary>
        ContentKeyUnavailable,
        /// <summary>当前密文认证失败，拒绝交付未经认证的字节。</summary>
        ContentAuthenticationFailed,
        /// <summary>内容编码或封装不受支持，不回退为明文输入。</summary>
        ContentFormatUnsupported,
        /// <summary>内容处理所需的缓冲区不可用。</summary>
        ContentBufferUnavailable,
        /// <summary>签名补丁仓库所在卷缺少完成准备所需的可用空间。</summary>
        InsufficientStorage
    }

    /// <summary>通过 <see cref="Kind"/> 区分资源失败原因，可附带原始异常、地址和来源。</summary>
    public sealed class ResourceException : Exception
    {
        /// <summary>供调用方区分失败原因的资源错误类别。</summary>
        public ResourceError Kind
        {
            get;
        }
        /// <summary>发生失败的调用地址；不涉及具体资产或无法确定时为 null。</summary>
        public ResourceAddress? Address
        {
            get;
        }
        /// <summary>发生失败的资源来源标识；未提供时为 null。基类 Source 仍是异常诊断来源。</summary>
        public ResourceSourceId? SourceId
        {
            get;
        }
        /// <summary>创建保留资源域上下文和原始异常链的错误。</summary>
        /// <param name="kind">资源域失败类别。</param>
        /// <param name="message">面向诊断的错误说明。</param>
        /// <param name="cause">原始原因，可为 null。</param>
        /// <param name="address">相关资源地址，可为 null。</param>
        /// <param name="sourceId">相关来源标识，可为 null。</param>
        public ResourceException(ResourceError kind, string message, Exception cause = null,
            ResourceAddress? address = null, ResourceSourceId? sourceId = null) : base(message, cause)
        {
            Kind = kind;
            Address = address;
            SourceId = sourceId;
        }
    }
}

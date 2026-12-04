using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("YLFramework.ResourceUpdates.Fixture")]

#if YL_RESOURCE_PUBLIC_DELIVERY_PROBE
namespace YLFramework.Resource
{
    // 仅公网验收 Player 需要模拟发布端不可达。普通构建不编入代理入口。
    internal static class ResourceContentAcceptanceAccess
    {
        internal static System.Net.IWebProxy Proxy { get; set; }
    }
}
#endif

using System;

namespace YLFramework.Resource
{
    /// <summary>为 ResourceStartup 保存图片加载、诊断历史和启动时的目录更新策略。</summary>
    public sealed class ResourceConfiguration
    {
        /// <summary>动态图片的有界输入和闲置策略。</summary>
        public ResourceImageOptions Images
        {
            get;
        }

        /// <summary>调用 ResourceSystem.GetDiagnostics 时保留的历史快照数上限。零表示不留历史，仍会跟踪当前资源使用情况。</summary>
        public int DiagnosticHistoryCapacity
        {
            get;
        }
        /// <summary>是否允许在业务加载前手动应用目录更新。自动检查与应用还需在 ResourceStartup 指定 Catalog ID。</summary>
        /// <remarks>启用时应用须保证由本服务首先初始化 Addressables，且外部不会并发初始化、检查或更新目录。</remarks>
        public bool EnableStartupCatalogUpdates
        {
            get;
        }

        /// <summary>仅冻结行为选项，不初始化 Addressables 或创建宿主。</summary>
        /// <param name="images">动态图片限制与缓存策略。null 使用 ResourceImageOptions 的默认值。</param>
        /// <param name="diagnosticHistoryCapacity">手动查询产生的诊断快照保留上限，范围为 0 到 65536，默认不记录。</param>
        /// <param name="enableStartupCatalogUpdates">是否允许在受控的首次启动中应用官方目录更新，默认关闭。</param>
        /// <exception cref="ArgumentOutOfRangeException">历史容量超出允许范围。</exception>
        public ResourceConfiguration(ResourceImageOptions images = null, int diagnosticHistoryCapacity = 0, bool enableStartupCatalogUpdates = false)
        {
            if (diagnosticHistoryCapacity < 0 || diagnosticHistoryCapacity > 65536)
            {
                throw new ArgumentOutOfRangeException(nameof(diagnosticHistoryCapacity));
            }
            Images = images ?? ResourceImageOptions.Default;
            DiagnosticHistoryCapacity = diagnosticHistoryCapacity;
            EnableStartupCatalogUpdates = enableStartupCatalogUpdates;
        }
    }
}

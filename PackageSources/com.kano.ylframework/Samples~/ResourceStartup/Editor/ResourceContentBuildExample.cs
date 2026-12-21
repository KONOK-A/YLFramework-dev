using System.Threading;
using UnityEditor.AddressableAssets.Settings;
using YLFramework.Editor.Resource;

namespace YLFramework.Samples.Resource.Editor
{
    /// <summary>演示如何用已有的 Addressables 设置分别执行全量构建和内容更新。这里只生成本地输出，不启动资源服务。</summary>
    public static class ResourceContentBuildExample
    {
        /// <summary>为即将构建的 Player 生成内容，并把配套的内容状态另存到新位置。</summary>
        /// <param name="settings">已保存并通过预检的工程默认设置。</param>
        /// <param name="contentStateArchivePath">构建输出之外的新本地 .bin 路径，父目录须已存在。</param>
        /// <param name="cancellation">默认不取消。只在检查点响应，不能撤销已经生成的官方输出。</param>
        /// <returns>构建报告，保留其中的归档供 <see cref="BuildUpdate"/> 使用。</returns>
        /// <remarks>归档要求和失败处理与主包的 ResourceEditorOperations.BuildContent 一致。</remarks>
        public static ResourceEditorBuildReport Build(AddressableAssetSettings settings, string contentStateArchivePath,
            CancellationToken cancellation = default) => ResourceEditorOperations.BuildContent(settings, contentStateArchivePath, cancellation);

        /// <summary>从目标 Player 的归档构建内容更新，官方工具读取临时副本。</summary>
        /// <param name="settings">沿用目标 Player 的远端目录加载路径，须通过当前构建预检。</param>
        /// <param name="previousContentStatePath">全量构建后保留的本地 .bin 状态文件，不使用活动构建目录中的工作文件。</param>
        /// <param name="cancellation">默认不取消。只在检查点响应，不会中断官方构建器。</param>
        /// <returns>本次更新的构建报告，状态路径仍指向输入归档。</returns>
        /// <remarks>更新限制冲突需先在 Addressables 工具中解决，再重新构建。</remarks>
        public static ResourceEditorBuildReport BuildUpdate(AddressableAssetSettings settings, string previousContentStatePath,
            CancellationToken cancellation = default) => ResourceEditorOperations.BuildContentUpdate(settings, previousContentStatePath, cancellation);
    }
}

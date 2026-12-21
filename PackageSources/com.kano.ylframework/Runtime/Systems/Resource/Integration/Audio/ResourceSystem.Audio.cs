using System;
using System.Collections.Generic;

namespace YLFramework.Resource
{
    public sealed partial class ResourceSystem
    {
        private Dictionary<string, Audio.ResourceAudioClipProvider> _audioProviders;
        internal int AudioProviderCount => _audioProviders?.Count ?? 0;

        /// <summary>按项目取得当前服务的音频适配器，不触发初始化或创建额外资产缓存。</summary>
        /// <param name="projectId">区分大小写的项目标识，遵循 ResourceAddress 的项目命名规则。</param>
        /// <returns>同一服务内相同项目标识复用同一个适配器。</returns>
        /// <exception cref="ArgumentException">项目标识无效。</exception>
        /// <exception cref="ResourceException">服务不可用。</exception>
        public Audio.ResourceAudioClipProvider GetAudioClipProvider(string projectId)
        {
            CheckThread();
            if (!IsAvailable)
            {
                throw new ResourceException(ResourceError.SessionUnavailable, "ResourceSystem is not available.");
            }

            ResourceAddress.ValidateId(projectId, nameof(projectId));
            _audioProviders ??= new Dictionary<string, Audio.ResourceAudioClipProvider>(StringComparer.Ordinal);
            if (!_audioProviders.TryGetValue(projectId, out var provider))
            {
                _audioProviders.Add(projectId, provider = new Audio.ResourceAudioClipProvider(this, projectId));
            }

            return provider;
        }
    }
}

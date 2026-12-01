using System.Collections.Generic;

namespace YLFramework.Editor.Resource
{
    internal enum ResourceAuthoringIssueCode
    {
        MissingSettings,
        AutomaticCatalogUpdates,
        GroupExcludedFromBuild,
        UnsupportedGroupSchema,
        CatalogKeysDisabled,
        MissingAsset,
        UnsupportedAssetType,
        EmptyAddress,
        AmbiguousKey,
        AmbiguousBuiltInKey,
        InvalidGroupOwner,
        UnsupportedProfileFormat
    }

    /// <summary>校验发生在作者配置中，定位时以官方分组及条目身份为准。</summary>
    internal readonly struct ResourceAuthoringTarget
    {
        internal string GroupGuid
        {
            get;
        }
        internal string AssetGuid
        {
            get;
        }
        internal string SourceAssetGuid
        {
            get;
        }
        internal string Label
        {
            get;
        }
        internal string Field
        {
            get;
        }
        internal bool IsBuiltIn
        {
            get;
        }

        internal ResourceAuthoringTarget(string label, string groupGuid = null, string assetGuid = null,
            string sourceAssetGuid = null, string field = null, bool isBuiltIn = false)
        {
            Label = label;
            GroupGuid = groupGuid;
            AssetGuid = assetGuid;
            SourceAssetGuid = sourceAssetGuid;
            Field = field;
            IsBuiltIn = isBuiltIn;
        }
    }

    /// <summary>同一校验结果兼供中文工作台定位和既有脚本的原始文本输出。</summary>
    internal sealed class ResourceAuthoringIssue
    {
        internal ResourceAuthoringIssueCode Code
        {
            get;
        }
        internal bool IsError
        {
            get;
        }
        internal string Title
        {
            get;
        }
        internal string Detail
        {
            get;
        }
        internal IReadOnlyList<ResourceAuthoringTarget> Targets
        {
            get;
        }

        internal ResourceAuthoringIssue(ResourceAuthoringIssueCode code, bool isError, string title, string detail,
            ResourceAuthoringTarget[] targets)
        {
            Code = code;
            IsError = isError;
            Title = title;
            Detail = detail;
            Targets = targets;
        }
    }
}

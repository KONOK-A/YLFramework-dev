using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAuthoringView
    {
        private void BeginSelectedEdit(ResourceEntryEditView.Operation operation)
        {
            var selected = SelectedRows();
            string blocked = EntryEditBlocked(selected, requiresAsset: operation != ResourceEntryEditView.Operation.Remove);
            if (blocked != null)
            {
                RefreshDetails();
                _showError(blocked);
                return;
            }
            BeginEdit(operation, selected.Select(row => row.AssetGuid));
        }

        private void AddSelectedAssets() => BeginAddProjectAssets(Selection.objects);

        internal void BeginAddProjectAssets(Object[] assets) =>
            BeginEdit(ResourceEntryEditView.Operation.Add, target: ResolveAddTarget(), sources: assets);

        private AddressableAssetGroup ResolveAddTarget()
        {
            var target = _activeGroup;
            if (!target)
            {
                var (defaultGroup, isFallback) = ResourceGroupLifecycleEdits.GetDefault(_settings);
                // 官方工具返回的后备组只用于展示，不能据此替用户决定新条目的写入位置。
                if (isFallback)
                {
                    return null;
                }
                target = defaultGroup;
            }
            return _query.Groups.Any(group => group.Asset == target && IsWritableTarget(group)) ? target : null;
        }

        private bool IsWritableTarget(ResourceWorkbenchQuery.Group group) => group.CanEdit && CanWriteGroup(group.Asset);

        private bool CanWriteGroup(AddressableAssetGroup group) =>
            _settings && ResourceEntryEdits.IsWritableGroup(_settings, group);

        private void BeginEdit(ResourceEntryEditView.Operation operation, IEnumerable<string> guids = null,
            AddressableAssetGroup target = null, IEnumerable<Object> sources = null, IReadOnlyList<string> skipped = null)
        {
            if (!CanAuthor)
            {
                _showError(AuthoringBusy);
                return;
            }

            try
            {
                var targets = _query.Groups.Where(IsWritableTarget).ToArray();
                var dialog = ResourceEntryEditView.Create(_settings, operation, guids, targets, _query.Labels, target,
                    sources, (changedGuids, destination) => CompleteEntryEdit(operation, changedGuids, destination),
                    CloseEditor, skipped);
                ShowEditor(dialog, focusDialog: operation == ResourceEntryEditView.Operation.SimplifyAddress);
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
            {
                _showError(error.Message);
            }
        }

        private void OnGroupPolicyApplied()
        {
            _constantLookup = null;
            _changed(false);
        }

        private void BeginGroupLifecycle(ResourceGroupLifecycleEdits.Operation operation, AddressableAssetGroup group = null)
        {
            if (!_settings)
            {
                return;
            }

            ShowEditor(ResourceGroupLifecycleView.Create(_settings, group, operation, result =>
            {
                CloseEditor();
                Refresh();
                if (operation is ResourceGroupLifecycleEdits.Operation.Create or ResourceGroupLifecycleEdits.Operation.Delete)
                {
                    FocusGroup(result);
                }
                _changed(true);

                var message = operation switch
                {
                    ResourceGroupLifecycleEdits.Operation.Create => "已创建标准分组。",
                    ResourceGroupLifecycleEdits.Operation.Delete => "已删除分组并取消登记，原文件已保留。",
                    ResourceGroupLifecycleEdits.Operation.Rename => "已重命名分组。",
                    _ => "已切换默认分组并保存资源设置。"
                };
                if (operation != ResourceGroupLifecycleEdits.Operation.SetDefault && ResourceGroupLifecycleEdits.HasOpenGroupsWindow)
                {
                    message += " 若 Groups 仍显示旧分组，请重新打开该窗口。";
                }
                _showStatus?.Invoke(message);
            }, CloseEditor));
        }

        private void BeginCreateAtlas()
        {
            if (!_settings || !CanAuthor)
            {
                return;
            }

            ShowEditor(ResourceAtlasCreateView.Create(_settings, _activeGroup, (group, guid) =>
            {
                CloseEditor();
                Refresh();
                FocusEntry(ResourceAddressablesAuthoring.ReadGroupIdentity(group).Guid, guid);
                _changed(true);
                _showStatus?.Invoke("图集已创建并登记。撤销仅取消登记，保留 .spriteatlasv2 文件。");
            }, CloseEditor));
        }

        private const string EntryDragKey = "YLFramework.Resource.Workbench.Entries";

        private sealed class EntryDrag
        {
            internal readonly AddressableAssetSettings Settings;
            internal readonly string[] Guids;

            internal EntryDrag(AddressableAssetSettings settings, string[] guids)
            {
                Settings = settings;
                Guids = guids;
            }
        }
    }
}

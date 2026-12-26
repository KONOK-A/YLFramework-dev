using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
#if YL_ADDRESSABLES_5
using System.Reflection;
#endif
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
#if YL_ADDRESSABLES_5
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.ResourceManagement.Util;
#endif

using Object = UnityEngine.Object;

namespace YLFramework.Editor.Resource
{
    /// <summary>为显式条目编排提供只读预览和一次可撤销的提交。</summary>
    internal static partial class ResourceEntryEdits
    {
        private const string UndoName = "编辑资源条目";
        private const string StalePreviewMessage = "预览结果已变化，请核对更新后的预览再确认。";
        private const string UndoOwnerKey = "YLFramework.Resource.EntryEdit.Undo.";
        private static bool _isCommitting;
        private static readonly HashSet<string> _editorExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".asmdef", ".asmref", ".boo", ".cs", ".dll", ".exe", ".js", ".meta", ".preset"
        };

        internal sealed class Edit
        {
            internal AddressableAssetGroup TargetGroup
            {
                get; set;
            }
            internal bool Remove
            {
                get; set;
            }
            internal bool RequiresExistingEntry
            {
                get; set;
            }
            internal bool PreviewPacking
            {
                get; set;
            }
            internal bool SkipRegistered
            {
                get; set;
            }
            internal bool UseFilenameForNewEntries
            {
                get; set;
            }
            internal string NewAddressPrefix
            {
                get; set;
            }
            internal bool SimplifyAddresses
            {
                get; set;
            }
            internal bool KeepExtension
            {
                get; set;
            }
            internal IReadOnlyDictionary<string, string> Addresses
            {
                get; set;
            }
            internal IReadOnlyCollection<string> AddLabels
            {
                get; set;
            }
            internal IReadOnlyCollection<string> RemoveLabels
            {
                get; set;
            }
            internal string NewLabel
            {
                get; set;
            }
        }

        internal sealed class Row
        {
            internal Row(EntryState before, EntryState after)
            {
                Before = before;
                After = after;
            }

            internal EntryState Before
            {
                get;
            }
            internal EntryState After
            {
                get;
            }
            internal string Guid => Before.Guid;
            internal string Path => Before.Path;
            internal string OldAddress => Before.Address;
            internal string NewAddress => After?.Address;
            internal AddressableAssetGroup OldGroup => Before.Group;
            internal AddressableAssetGroup NewGroup => After?.Group;
            internal IReadOnlyList<string> OldLabels => Before.Labels;
            internal IReadOnlyList<string> NewLabels => After?.Labels ?? Array.Empty<string>();
            internal bool Changed => After == null
                ? Before.Group != null
                : !Before.Matches(After);

            internal bool Matches(Row other) => Guid == other.Guid && Before.Matches(other.Before) &&
                (After == null ? other.After == null : other.After != null && After.Matches(other.After));
        }

        internal sealed class Preview
        {
            private static readonly IReadOnlyDictionary<string, KeyConflict> NoConflicts =
                new Dictionary<string, KeyConflict>(StringComparer.Ordinal);
            private readonly Dictionary<AddressableAssetGroup, string> _groupNames;
            private readonly HashSet<string> _conflictGuids;
            private readonly Dictionary<string, (string Message, bool InvalidAddress)> _rowErrors;

            internal Preview(List<Row> rows, List<string> errors, string newLabel, bool isStale = false,
                PackingPreview packing = null, ConflictIndex conflicts = null,
                Dictionary<string, (string Message, bool InvalidAddress)> rowErrors = null)
            {
                Rows = rows;
                Errors = errors;
                NewLabel = newLabel;
                IsStale = isStale;
                Packing = packing;
                Conflicts = conflicts?.ByError ?? NoConflicts;
                _conflictGuids = conflicts?.Guids;
                _rowErrors = rowErrors;
                _groupNames = rows.Where(row => row.OldGroup != row.NewGroup)
                    .SelectMany(row => new[] { row.OldGroup, row.NewGroup }).Where(group => group).Distinct()
                    .ToDictionary(group => group, group => ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name);
            }

            internal IReadOnlyList<Row> Rows
            {
                get;
            }
            internal IReadOnlyList<string> Errors
            {
                get;
            }
            internal IReadOnlyDictionary<string, KeyConflict> Conflicts
            {
                get;
            }
            internal bool IsInConflict(string guid) => _conflictGuids?.Contains(guid) == true;
            internal (string Message, bool InvalidAddress) RowError(string guid) =>
                _rowErrors != null && _rowErrors.TryGetValue(guid, out var error) ? error : default;

            internal string NewLabel
            {
                get;
            }
            internal bool IsStale
            {
                get;
            }
            internal PackingPreview Packing
            {
                get;
            }
            internal bool HasChanges => NewLabel != null || Rows.Any(row => row.Changed);

            internal string GroupName(AddressableAssetGroup group) =>
                group && _groupNames.TryGetValue(group, out var name) ? name : "未登记";

            internal bool Matches(Preview current)
            {
                if (NewLabel != current.NewLabel || Rows.Count != current.Rows.Count ||
                    (Packing == null ? current.Packing != null : !Packing.Matches(current.Packing)) ||
                    _groupNames.Count != current._groupNames.Count ||
                    _groupNames.Any(pair => !current._groupNames.TryGetValue(pair.Key, out var name) || name != pair.Value))
                {
                    return false;
                }

                for (var i = 0; i < Rows.Count; i++)
                {
                    if (!Rows[i].Matches(current.Rows[i]))
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        internal sealed class Draft
        {
            private readonly AddressableAssetSettings _settings;
            private readonly EntryState[] _selection;

            internal Draft(AddressableAssetSettings settings, EntryState[] selection)
            {
                _settings = settings;
                _selection = selection;
            }

            internal IReadOnlyList<EntryState> Selection => _selection;

            internal Preview Preview(Edit edit)
            {
                if (edit == null)
                {
                    throw new ArgumentNullException(nameof(edit));
                }

                var errors = new List<string>();
                var rows = new List<Row>(_selection.Length);
                if (!_settings)
                {
                    errors.Add("官方资源设置已失效，请重新选择设置。");
                    return new Preview(rows, errors, null);
                }

                var catalog = new EntryCatalog(_settings);
                if (catalog.DuplicateGuid != null)
                {
                    errors.Add($"资源 {catalog.DuplicateGuid} 在多个分组登记，请先修正分组归属。");
                }

                var adds = edit.AddLabels ?? Array.Empty<string>();
                var removes = edit.RemoveLabels ?? Array.Empty<string>();
                var selectedGuids = new HashSet<string>(_selection.Select(row => row.Guid), StringComparer.Ordinal);
                var writableGroups = new Dictionary<AddressableAssetGroup, bool>();
                // 区分未指定目标与指定后被 Unity 销毁的目标。后者必须报错，不能静默沿用原组。
                var selectedTargetGroup = !ReferenceEquals(edit.TargetGroup, null);
                if (selectedTargetGroup && !CanWrite(edit.TargetGroup))
                {
                    errors.Add("请指定当前官方设置中的可写目标分组。");
                }
                if (edit.Addresses != null && edit.Addresses.Keys.Any(guid => !selectedGuids.Contains(guid)))
                {
                    errors.Add("待修改地址中包含未选中的资源，请重开编辑预览。");
                }
                if (edit.Remove && (selectedTargetGroup || edit.Addresses?.Count > 0 || adds.Count != 0 || removes.Count != 0))
                {
                    errors.Add("从分组移除时请单独提交，避免丢弃其他条目修改。");
                }

                var registeredLabels = new HashSet<string>(_settings.GetLabels(), StringComparer.Ordinal);
                var finalLabels = new HashSet<string>(registeredLabels, StringComparer.Ordinal);
                string newLabel = null;
                if (edit.NewLabel != null)
                {
                    if (!IsKey(edit.NewLabel))
                    {
                        errors.Add("标签不能为空，也不能包含控制字符或成对的方括号。");
                    }
                    else if (finalLabels.Add(edit.NewLabel))
                    {
                        newLabel = edit.NewLabel;
                        if (EditorUtility.IsPersistent(_settings) && !AssetDatabase.IsOpenForEdit(_settings))
                        {
                            errors.Add("官方资源设置不可写，无法新建标签。");
                        }
                    }
                }
                foreach (var label in adds)
                {
                    if (!finalLabels.Contains(label) || !IsKey(label))
                    {
                        errors.Add($"标签“{label}”不可用，请先创建或选择已登记的标签。");
                    }
                    if (removes.Contains(label))
                    {
                        errors.Add($"标签“{label}”同时被选中添加和移除。");
                    }
                }

                bool isStale = false;
                Dictionary<string, (string Message, bool InvalidAddress)> rowErrors = null;
                var settingsFolder = ReadDefaultSettingsFolder();
                foreach (var captured in _selection)
                {
                    var current = catalog.Get(captured.Guid);
                    if (!captured.Matches(current))
                    {
                        isStale = true;
                        AddRowError(captured.Guid, $"条目“{captured.DisplayPath}”已变化，请核对更新后的预览。");
                        continue;
                    }
                    if (edit.SkipRegistered && (current.Group || current.ImplicitSource != null))
                    {
                        continue;
                    }
                    if (current.ImplicitSource != null)
                    {
                        AddRowError(current.Guid, $"“{current.DisplayPath}”继承自文件夹“{current.ImplicitSource}”，请编辑文件夹条目。");
                        continue;
                    }
                    if (current.Group && (!CanWrite(current.Group) || current.ReadOnly))
                    {
                        AddRowError(current.Guid, $"条目“{current.DisplayPath}”或所属分组为只读。");
                        continue;
                    }
                    if (edit.Remove)
                    {
                        if (!current.Group)
                        {
                            AddRowError(current.Guid, $"“{current.DisplayPath}”没有显式条目可移除。");
                            continue;
                        }
                        rows.Add(new Row(current, null));
                        continue;
                    }

                    if (edit.RequiresExistingEntry && !current.Group)
                    {
                        AddRowError(current.Guid, $"“{current.DisplayPath}”没有可编辑的显式条目。");
                        continue;
                    }
                    var group = edit.TargetGroup ?? current.Group;
                    if (!group)
                    {
                        AddRowError(current.Guid, $"请为“{current.DisplayPath}”选择目标分组。");
                        continue;
                    }
                    if (string.IsNullOrEmpty(current.Path) || (!current.Group && !CanRegister(current.Path, null, settingsFolder)))
                    {
                        AddRowError(current.Guid, $"“{current.DisplayPath}”无法登记为可编辑的资源条目。");
                        continue;
                    }
                    var address = current.Group ? current.Address : current.Path;
                    if (edit.Addresses != null && edit.Addresses.TryGetValue(current.Guid, out var editedAddress))
                    {
                        address = editedAddress;
                    }
                    else if (edit.SimplifyAddresses || (!current.Group && edit.UseFilenameForNewEntries))
                    {
                        address = FilenameAddress(current.Path, current.IsFolder, edit.KeepExtension);
                    }
                    if (!current.Group && !string.IsNullOrEmpty(edit.NewAddressPrefix))
                    {
                        address = edit.NewAddressPrefix + address;
                    }
                    if (address != current.Address && !IsKey(address))
                    {
                        AddRowError(current.Guid, $"“{current.DisplayPath}”的新地址不能为空，也不能包含控制字符或成对的方括号。",
                            invalidAddress: true);
                    }
                    var labels = new HashSet<string>(current.Labels, StringComparer.Ordinal);
                    labels.ExceptWith(removes);
                    labels.UnionWith(adds);
#if YL_ADDRESSABLES_5
                    if (adds.Count != 0 && FindEquivalentLabels(labels) is { } conflict)
                    {
                        AddRowError(current.Guid, $"“{current.DisplayPath}”上的标签“{conflict.First}”和“{conflict.Second}”" +
                            "在当前 Addressables 版本中不能同时分配给同一个条目。");
                    }
#endif
                    rows.Add(new Row(current, current.With(group, address, labels)));
                }

#if YL_ADDRESSABLES_5
                var linkedFolders = catalog.Entries.Values.Where(entry => entry.HomeFolderGuid != null)
                    .Select(entry => entry.HomeFolderGuid).ToHashSet(StringComparer.Ordinal);
                foreach (var row in rows.Where(row => row.Changed))
                {
                    if (row.Before.HomeFolderGuid != null || linkedFolders.Contains(row.Guid))
                    {
                        // SDK 的移动、移除、改地址及改标签可能隐式重写其他组中的文件夹成员。
                        AddRowError(row.Guid, $"“{row.Path}”涉及跨分组文件夹成员，请在官方 Groups 中管理该关系。");
                    }
                }
#endif
                PackingPreview packing = null;
                ConflictIndex conflicts = null;
                if (errors.Count == 0 && (newLabel != null || rows.Any(row => row.Changed)))
                {
                    // 先在副本中应用整批变动再检查发布键，允许两个条目交换地址而不被中间状态误判。
                    var future = new Dictionary<string, EntryState>(catalog.Entries, StringComparer.Ordinal);
                    foreach (var row in rows)
                    {
                        if (row.After == null)
                        {
                            future.Remove(row.Guid);
                        }
                        else
                        {
                            future[row.Guid] = row.After;
                        }
                    }
                    if (edit.PreviewPacking && edit.TargetGroup)
                    {
                        packing = new PackingPreview(edit.TargetGroup, rows);
                    }
                    conflicts = CheckNewConflicts(_settings, catalog.Entries, future, registeredLabels, finalLabels, errors,
                        packing: packing);
                    if (errors.Count == 0)
                    {
                        packing?.Describe(catalog.Entries, future, rows, _selection.Length - rows.Count);
                    }
                }
                return new Preview(rows, errors, newLabel, isStale, errors.Count == 0 ? packing : null, conflicts, rowErrors);

                void AddRowError(string guid, string error, bool invalidAddress = false)
                {
                    // 不合格的来源可能没有预览行。保留第一条原因供定位，全部问题仍按原顺序阻断提交。
                    errors.Add(error);
                    rowErrors ??= new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
                    rowErrors.TryAdd(guid, (error, invalidAddress));
                }

                bool CanWrite(AddressableAssetGroup group)
                {
                    if (!group)
                    {
                        return false;
                    }
                    if (!writableGroups.TryGetValue(group, out var writable))
                    {
                        writable = IsWritableGroup(_settings, group);
                        writableGroups.Add(group, writable);
                    }
                    return writable;
                }
            }

            internal int Apply(Edit edit, Preview confirmed = null)
            {
                if (_isCommitting)
                {
                    throw new InvalidOperationException("请等待当前条目修改与通知完成。");
                }
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                    EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer)
                {
                    throw new InvalidOperationException("请在编辑器空闲且退出运行模式后再应用修改。");
                }

                // 重新读取选中项和整份目录。即使原条目没变，其他分组也可能已占用预览中的发布键。
                var preview = Preview(edit);
                if (preview.Errors.Count != 0)
                {
                    // 先前可提交的预览已失效。详情由表单刷新后统一列出，避免在错误横幅重复拼接。
                    throw new InvalidOperationException(confirmed?.Errors.Count == 0
                        ? StalePreviewMessage : string.Join("\n", preview.Errors));
                }
                if (confirmed != null && !confirmed.Matches(preview))
                {
                    throw new InvalidOperationException(confirmed.Packing == null ? StalePreviewMessage :
                        "条目、分组策略、路径或打包成员已变化，请核对更新后的预览再确认。");
                }
                var changed = preview.Rows.Where(row => row.Changed).ToArray();
                if (changed.Length == 0 && preview.NewLabel == null)
                {
                    return 0;
                }

                var owners = changed.SelectMany(row => new[] { row.OldGroup, row.NewGroup })
                    .Where(group => group).Cast<Object>().Distinct().ToList();
                if (preview.NewLabel != null)
                {
                    owners.Add(_settings);
                }
                // Addressables 5 在撤销其他资产时可能通过 ResetHashes 将 Settings 标脏。
                var originalDirty = owners.Append(_settings).Distinct()
                    .ToDictionary(owner => owner, EditorUtility.IsDirty);
                var providers = preview.NewLabel != null ? CaptureProviderState(_settings) : null;
                var changedGuids = changed.Select(row => row.Guid).ToArray();
                using var groupsProtection = ResourceGroupsWindowRefresh.Protect(_settings);
                ResourceGroupsWindowRefresh.ClearLookup(_settings, resetLabels: preview.NewLabel != null);
                Undo.IncrementCurrentGroup();
                var undoGroup = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName(UndoName);
                var changedGroups = owners.OfType<AddressableAssetGroup>().Cast<Object>().ToArray();
                if (changedGroups.Length != 0)
                {
                    Undo.RegisterCompleteObjectUndo(changedGroups, UndoName);
                }
                if (preview.NewLabel != null)
                {
                    // 这里只改标签表。若记录整个 Settings，撤销时 SDK 会对无关的 Provider 字段也执行反序列化。
                    Undo.RecordObject(_settings, UndoName);
                }
                _isCommitting = true;
                try
                {
                    if (preview.NewLabel != null)
                    {
                        _settings.AddLabel(preview.NewLabel, postEvent: false);
                        if (!_settings.GetLabels().Contains(preview.NewLabel))
                        {
                            throw new InvalidOperationException("Addressables 未登记新标签。");
                        }
                    }
                    foreach (var row in changed)
                    {
                        CommitRow(row);
                    }

                    // 先让旧查询缓存失效，再统一通知，否则监听者按 GUID 查找移动后的条目时仍可能读到旧组。
                    InvalidateLookups(_settings, owners);
                    if (preview.NewLabel != null)
                    {
                        Undo.FlushUndoRecordObjects();
                    }
                    ResourceGroupsWindowRefresh.Notify(_settings, changedGuids);
                    Undo.CollapseUndoOperations(undoGroup);
                    RememberUndo(undoGroup, _settings, owners, providers);
                }
                catch (Exception editError)
                {
                    try
                    {
                        if (preview.NewLabel != null)
                        {
                            Undo.FlushUndoRecordObjects();
                        }
                        Undo.RevertAllDownToGroup(undoGroup);
                        SessionState.EraseIntArray(UndoOwnerKey + undoGroup);
                        SessionState.EraseString(UndoOwnerKey + undoGroup + ".Providers");
                        RestoreProviderState(_settings, providers);
                        InvalidateLookups(_settings, owners);
                        foreach (var (owner, wasDirty) in originalDirty)
                        {
                            if (!owner || EditorUtility.IsDirty(owner) == wasDirty)
                            {
                                continue;
                            }
                            if (wasDirty)
                            {
                                EditorUtility.SetDirty(owner);
                            }
                            else
                            {
                                EditorUtility.ClearDirty(owner);
                            }
                        }
                    }
                    catch (Exception rollbackError)
                    {
                        throw new InvalidOperationException("资源条目回滚未完成，请核对参与修改的分组。", new AggregateException(editError, rollbackError));
                    }
                    throw;
                }
                finally
                {
                    _isCommitting = false;
                    Undo.IncrementCurrentGroup();
                    ResourceGroupsWindowRefresh.Refresh(_settings);
                }
                return changed.Length;
            }

            private void CommitRow(Row row)
            {
                var entry = row.OldGroup ? row.OldGroup.GetAssetEntry(row.Guid) : null;
                if (row.After == null)
                {
                    row.OldGroup.RemoveAssetEntry(entry, postEvent: false);
                    return;
                }
                if (entry == null)
                {
                    entry = _settings.CreateOrMoveEntry(row.Guid, row.NewGroup, postEvent: false);
                }
                else if (row.OldGroup != row.NewGroup)
                {
                    _settings.MoveEntry(entry, row.NewGroup, postEvent: false);
                }
                if (entry == null || entry.ReadOnly || entry.IsSubAsset || entry.parentGroup != row.NewGroup)
                {
                    throw new InvalidOperationException($"Addressables 未按预览登记“{row.Path}”。");
                }
                if (entry.address != row.NewAddress)
                {
                    entry.SetAddress(row.NewAddress, postEvent: false);
                }
                foreach (var label in row.OldLabels.Except(row.NewLabels, StringComparer.Ordinal))
                {
                    if (!entry.SetLabel(label, false, postEvent: false))
                    {
                        throw new InvalidOperationException($"Addressables 无法从“{row.Path}”移除标签“{label}”。");
                    }
                }
                foreach (var label in row.NewLabels.Except(row.OldLabels, StringComparer.Ordinal))
                {
                    if (!entry.SetLabel(label, true, postEvent: false))
                    {
                        throw new InvalidOperationException($"Addressables 无法为“{row.Path}”添加标签“{label}”。");
                    }
                }
                if (!new HashSet<string>(entry.labels, StringComparer.Ordinal).SetEquals(row.NewLabels))
                {
                    throw new InvalidOperationException($"Addressables 未按预览更新“{row.Path}”的标签。");
                }
            }
        }

#if YL_ADDRESSABLES_5
        private static (string First, string Second)? FindEquivalentLabels(IEnumerable<string> labels)
        {
            // Addressables 5 的条目用默认排序集合保存标签，Settings 却按序号比较，需防止不同名称合并。
            var stored = new SortedSet<string>();
            foreach (var label in labels)
            {
                if (stored.TryGetValue(label, out var previous))
                {
                    return (previous, label);
                }
                stored.Add(label);
            }
            return null;
        }
#endif

        internal static Draft Capture(AddressableAssetSettings settings, IEnumerable<string> assetGuids)
        {
            if (!settings)
            {
                throw new ArgumentNullException(nameof(settings));
            }
            if (assetGuids == null)
            {
                throw new ArgumentNullException(nameof(assetGuids));
            }
            var guids = assetGuids.Where(guid => !string.IsNullOrEmpty(guid))
                .Distinct(StringComparer.Ordinal).ToArray();
            if (guids.Length == 0)
            {
                return new Draft(settings, Array.Empty<EntryState>());
            }

            var catalog = new EntryCatalog(settings);
            return new Draft(settings, guids.Select(catalog.Get).ToArray());
        }

        private static void InvalidateLookups(AddressableAssetSettings settings, IEnumerable<Object> owners)
        {
            const AddressableAssetSettings.ModificationEvent Change =
                AddressableAssetSettings.ModificationEvent.BatchModification;
            bool labelsChanged = false;
            foreach (var owner in owners)
            {
                if (owner == settings)
                {
                    labelsChanged = true;
                }
                else if (owner is AddressableAssetGroup group && group && ResourceGroupPolicyEdits.ReadGroupSettings(group) == settings)
                {
                    group.SetDirty(Change, null, postEvent: false, groupModified: false);
                }
            }
            // 撤销后新反序列化的条目可能与已脱离分组的缓存对象哈希相同，必须显式清除旧引用。
            ResourceGroupsWindowRefresh.ClearLookup(settings, resetLabels: labelsChanged);
            settings.SetDirty(Change, null, postEvent: false, settingsModified: labelsChanged);
        }

        private static void RememberUndo(int undoGroup, AddressableAssetSettings settings, List<Object> owners, string providers)
        {
            // Undo 和 SessionState 都能跨域重载保留到编辑器退出。只记录 Settings 和参与撤销的对象 ID，避免持有资产引用。
            var ids = new int[owners.Count + 1];
            ids[0] = settings.GetInstanceID();
            for (int i = 0; i < owners.Count; i++)
            {
                ids[i + 1] = owners[i].GetInstanceID();
            }
            SessionState.SetIntArray(UndoOwnerKey + undoGroup, ids);
            if (providers != null)
            {
                SessionState.SetString(UndoOwnerKey + undoGroup + ".Providers", providers);
            }
            else
            {
                SessionState.EraseString(UndoOwnerKey + undoGroup + ".Providers");
            }
        }

        [InitializeOnLoadMethod]
        private static void ListenForEntryUndo()
        {
            Undo.undoRedoEvent -= RefreshUndoOwners;
            Undo.undoRedoEvent += RefreshUndoOwners;
        }

        private static void RefreshUndoOwners(in UndoRedoInfo info)
        {
            if (_isCommitting || info.undoName != UndoName)
            {
                return;
            }
            var ids = SessionState.GetIntArray(UndoOwnerKey + info.undoGroup, Array.Empty<int>());
            if (ids.Length == 0 || ResolveUndoOwner(ids[0]) is not AddressableAssetSettings settings || !settings)
            {
                return;
            }

            using var groupsProtection = ResourceGroupsWindowRefresh.Protect(settings);
            _isCommitting = true;
            try
            {
                RestoreProviderState(settings, SessionState.GetString(UndoOwnerKey + info.undoGroup + ".Providers", ""));
                var owners = ids.Skip(1).Select(ResolveUndoOwner).ToArray();
                foreach (var group in owners.OfType<AddressableAssetGroup>())
                {
                    ResourceGroupLifecycleEdits.KeepRenamedGroupNameAfterEntryUndo(settings, group);
                }
                InvalidateLookups(settings, owners);
                ResourceGroupsWindowRefresh.Notify(settings, Array.Empty<string>());
            }
            catch (Exception error)
            {
                // Unity 已经完成撤销或重做。这里失败的是编辑器同步，不能据此再次撤销。
                Debug.LogWarning("条目已撤销或重做，部分资源编辑器未能同步更新。\n" + error.Message);
            }
            finally
            {
                _isCommitting = false;
                ResourceGroupsWindowRefresh.Refresh(settings);
            }
        }

        // 撤销后官方反序列化可能自动填充 Provider。保留编辑前未设置的两个字段，避免无关改动。
        internal static string CaptureProviderState(AddressableAssetSettings settings)
        {
#if YL_ADDRESSABLES_5
            var state = new ProviderState(settings);
            if (state.NeedsRestore)
            {
                return JsonUtility.ToJson(state);
            }
#endif
            return null;
        }

        internal static void RestoreProviderState(AddressableAssetSettings settings, string serialized)
        {
#if YL_ADDRESSABLES_5
            if (!string.IsNullOrEmpty(serialized))
            {
                JsonUtility.FromJson<ProviderState>(serialized).Restore(settings);
            }
#endif
        }

#if YL_ADDRESSABLES_5
        [Serializable]
        private sealed class ProviderState
        {
            private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
            private static readonly FieldInfo _bundleField = typeof(AddressableAssetSettings).GetField("m_AssetBundleProviderType", Fields);
            private static readonly FieldInfo _assetField = typeof(AddressableAssetSettings).GetField("m_BundledAssetProviderType", Fields);
            [SerializeField] private SerializedType bundle;
            [SerializeField] private SerializedType asset;
            [SerializeField] private bool restoreBundle;
            [SerializeField] private bool restoreAsset;

            internal ProviderState(AddressableAssetSettings settings)
            {
                bundle = settings.AssetBundleProviderType;
                asset = settings.BundledAssetProviderType;
                restoreBundle = bundle.Value == null;
                restoreAsset = asset.Value == null;
                if ((restoreBundle && _bundleField?.FieldType != typeof(SerializedType)) ||
                    (restoreAsset && _assetField?.FieldType != typeof(SerializedType)))
                {
                    throw new NotSupportedException("当前 Addressables 版本无法保留未配置的 Provider 字段。");
                }
            }

            internal bool NeedsRestore => restoreBundle || restoreAsset;

            internal void Restore(AddressableAssetSettings settings)
            {
                // 公开 setter 会联动全部分组，这里仅恢复 Settings 被自动填充的字段。
                if (restoreBundle && IsDefault(settings.AssetBundleProviderType, typeof(AssetBundleProvider)))
                {
                    _bundleField.SetValue(settings, bundle);
                }
                if (restoreAsset && IsDefault(settings.BundledAssetProviderType, typeof(BundledAssetProvider)))
                {
                    _assetField.SetValue(settings, asset);
                }
            }

            private static bool IsDefault(SerializedType value, Type type)
            {
                // 按当前 SDK 的字段编码比较，Addressables 5 使用程序集短名。
                var normalized = new SerializedType { Value = type };
                return value.ClassName == normalized.ClassName && value.AssemblyName == normalized.AssemblyName;
            }
        }
#endif

        private static Object ResolveUndoOwner(int instanceId)
        {
#if UNITY_6000_3_OR_NEWER
            return EditorUtility.EntityIdToObject(instanceId);
#else
            return EditorUtility.InstanceIDToObject(instanceId);
#endif
        }

        internal static bool IsAtlasTarget(AddressableAssetSettings settings, AddressableAssetGroup group) =>
            settings && IsWritableGroup(settings, group) && EditorUtility.IsPersistent(group) &&
            (group.hideFlags & HideFlags.NotEditable) == 0;

        internal static void ValidateNewAtlasEntry(AddressableAssetSettings settings, AddressableAssetGroup group,
            string path, string address, string assetGuid = null)
        {
            if (!IsAtlasTarget(settings, group))
            {
                throw new InvalidOperationException("请选择当前官方设置中的可写目标分组。");
            }
            if (!IsKey(address))
            {
                throw new ArgumentException("资源地址不能为空，也不能包含控制字符或成对的方括号。", nameof(address));
            }
            if (!CanRegister(path, typeof(UnityEngine.U2D.SpriteAtlas)))
            {
                throw new InvalidOperationException("请选择可登记为 Addressables 条目的图集路径：" + path);
            }

            var catalog = new EntryCatalog(settings);
            if (catalog.DuplicateGuid != null)
            {
                throw new InvalidOperationException("同一个资源已登记到多个分组，请先修正分组归属：" + catalog.DuplicateGuid);
            }
            var source = catalog.FindSourceFolder(path);
            if (source != null)
            {
                throw new InvalidOperationException($"图集将继承文件夹“{source.Path}”的登记，请选择其他输出目录。");
            }
            if (!string.IsNullOrEmpty(assetGuid) && catalog.Entries.ContainsKey(assetGuid))
            {
                throw new InvalidOperationException("图集已被其他操作登记，请核对当前条目：" + path);
            }
            if (catalog.Entries.ContainsKey(address) || catalog.Entries.Values.Any(entry => entry.Address == address))
            {
                throw new InvalidOperationException("资源地址已被占用：" + address);
            }

            var labels = new HashSet<string>(settings.GetLabels(), StringComparer.Ordinal);
            var errors = new List<string>();
            CheckNewConflicts(settings, catalog.Entries, catalog.Entries, labels, labels, errors, address);
            if (errors.Count != 0)
            {
                throw new InvalidOperationException(string.Join("\n", errors));
            }
        }

        private static bool IsKey(string value) => !string.IsNullOrWhiteSpace(value) &&
            !(value.Contains("[") && value.Contains("]")) && !value.Any(char.IsControl);

        internal static bool IsWritableGroup(AddressableAssetSettings settings, AddressableAssetGroup group)
        {
            if (!group || !settings.groups.Contains(group) || group.ReadOnly || (group.hideFlags & HideFlags.NotEditable) != 0 ||
                (EditorUtility.IsPersistent(group) && !AssetDatabase.IsOpenForEdit(group)))
            {
                return false;
            }

            return ResourceGroupPolicyEdits.ReadGroupSettings(group) == settings;
        }

        internal static bool TryGetRegistrationSource(Object source, out string guid, out string skipped, out Object mainAsset)
        {
            guid = null;
            mainAsset = null;
            if (!source)
            {
                skipped = "跳过已失效的资源。";
                return false;
            }

            var path = EditorUtility.IsPersistent(source) ? AssetDatabase.GetAssetPath(source) : null;
            if (string.IsNullOrEmpty(path) || !CanRegister(path))
            {
                skipped = $"跳过“{source.name}”。请选择 Assets 中可登记的主资产或文件夹。";
                return false;
            }
            var assetGuid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
            if (string.IsNullOrEmpty(assetGuid))
            {
                skipped = $"跳过“{path}”。找不到对应资产。";
                return false;
            }
            if (!AssetDatabase.IsMainAsset(source))
            {
                // Prefab 的子对象也属于同一个资产路径，仍需明确选用主资产。
                mainAsset = AssetDatabase.LoadMainAssetAtPath(path);
                skipped = $"跳过子资产“{source.name}”。";
                return false;
            }

            guid = assetGuid;
            skipped = null;
            return true;
        }

        internal static string FilenameAddress(string path, bool isFolder, bool keepExtension) =>
            isFolder || keepExtension ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);

        private static bool CanRegister(string path, Type assetType = null) =>
            CanRegister(path, assetType, ReadDefaultSettingsFolder());

        internal static bool CanRegister(string path, Type assetType, string settingsFolder)
        {
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) || IsEditorPath(path) ||
                HasSegment(path, "Resources") || HasSegment(path, "StreamingAssets"))
            {
                return false;
            }
            if (IsInFolder(path, settingsFolder))
            {
                return false;
            }

            return AssetDatabase.IsValidFolder(path) ||
                ResourceAddressablesAuthoring.IsRuntimeAsset(assetType ?? AssetDatabase.GetMainAssetTypeAtPath(path));
        }

        private static bool HasSegment(string path, string name) =>
            path.Split('/').Any(segment => string.Equals(segment, name, StringComparison.OrdinalIgnoreCase));

        internal static bool IsEditorPath(string path) =>
            HasSegment(path, "Editor") || _editorExtensions.Contains(Path.GetExtension(path));

        internal static string ReadDefaultSettingsFolder()
        {
            var guid = ResourcePlayModeScripts.ReadProjectDefaultGuid();
            var path = string.IsNullOrEmpty(guid) ? null : AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path);
        }

        internal static bool IsInFolder(string path, string folder)
        {
            if (string.IsNullOrEmpty(folder))
            {
                return false;
            }

            var normalized = folder.Replace('\\', '/').TrimEnd('/');
            return string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(normalized + "/", StringComparison.OrdinalIgnoreCase);
        }

        internal sealed class EntryState
        {
            internal EntryState(string guid, string path, AddressableAssetGroup group = null,
                string address = null, IEnumerable<string> labels = null, bool readOnly = false,
                string implicitSource = null, string homeFolderGuid = null)
            {
                Guid = guid;
                Path = path ?? string.Empty;
                Group = group;
                Address = address;
                Labels = labels?.OrderBy(label => label, StringComparer.Ordinal).ToArray() ?? Array.Empty<string>();
                ReadOnly = readOnly;
                ImplicitSource = implicitSource;
                HomeFolderGuid = homeFolderGuid;
            }

            internal string Guid
            {
                get;
            }
            internal string Path
            {
                get;
            }
            internal AddressableAssetGroup Group
            {
                get;
            }
            internal string Address
            {
                get;
            }
            internal string[] Labels
            {
                get;
            }
            internal bool ReadOnly
            {
                get;
            }
            internal string ImplicitSource
            {
                get;
            }
            internal string HomeFolderGuid
            {
                get;
            }
            internal string DisplayPath => string.IsNullOrEmpty(Path) ? Guid : Path;
            internal bool IsFolder => !string.IsNullOrEmpty(Path) && AssetDatabase.IsValidFolder(Path);
            internal bool IsScene => Path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);

            internal EntryState With(AddressableAssetGroup group, string address, IEnumerable<string> labels) =>
                new(Guid, Path, group, address, labels, ReadOnly, ImplicitSource, HomeFolderGuid);

            internal bool Matches(EntryState value) =>
                Group == value.Group && string.Equals(Path, value.Path, StringComparison.Ordinal) &&
                Address == value.Address && ReadOnly == value.ReadOnly && ImplicitSource == value.ImplicitSource &&
                HomeFolderGuid == value.HomeFolderGuid && Labels.SequenceEqual(value.Labels, StringComparer.Ordinal);
        }

        private sealed class EntryCatalog
        {
            private readonly Dictionary<string, EntryState> _folders = new(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, EntryState> Entries = new(StringComparer.Ordinal);

            internal EntryCatalog(AddressableAssetSettings settings)
            {
                foreach (var group in settings.groups)
                {
                    if (!group)
                    {
                        continue;
                    }
                    foreach (var entry in group.entries)
                    {
                        if (entry == null || string.IsNullOrEmpty(entry.guid))
                        {
                            continue;
                        }
                        string homeFolderGuid = null;
#if YL_ADDRESSABLES_5
                        homeFolderGuid = ResourceAddressablesAuthoring.ReadHomeFolderGuid(entry);
#endif
                        var state = new EntryState(entry.guid, AssetDatabase.GUIDToAssetPath(entry.guid), group,
                            entry.address, entry.labels, entry.ReadOnly, homeFolderGuid: homeFolderGuid);
                        if (!Entries.TryAdd(state.Guid, state))
                        {
                            DuplicateGuid ??= state.Guid;
                        }
                        if (state.IsFolder)
                        {
                            _folders.TryAdd(state.Path, state);
                        }
                    }
                }
            }

            internal string DuplicateGuid
            {
                get;
            }

            internal EntryState FindSourceFolder(string path) => FindFolder(path, _folders);

            internal EntryState Get(string guid)
            {
                if (Entries.TryGetValue(guid, out var entry))
                {
                    return entry;
                }
                var path = AssetDatabase.GUIDToAssetPath(guid) ?? string.Empty;
                var source = FindSourceFolder(path);
                return new EntryState(guid, path, implicitSource: source?.Path);
            }
        }

        private static EntryState FindFolder(string path, Dictionary<string, EntryState> folders)
        {
            for (int position = path.LastIndexOf('/'); position >= 0; position = path.LastIndexOf('/', position - 1))
            {
                if (folders.TryGetValue(path.Substring(0, position), out var folder))
                {
                    return folder;
                }
                if (position == 0)
                {
                    break;
                }
            }
            return null;
        }
    }
}

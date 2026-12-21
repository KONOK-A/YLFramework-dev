using System;
using System.Collections.Generic;
using System.IO;

namespace YLFramework.RedDots
{
    /// <summary>为一个账号或槽位维护独立的已读记录，按内容键和版本精确匹配。</summary>
    /// <remarks>在主线程串行使用，结束时由创建者释放。标识区分大小写，保留首尾空白。
    /// <para>不自动读写存档。重置红点树或进入新会话会使旧绑定失效，已读记录仍保留，业务需要重新绑定。</para>
    /// <para>涉及数值的更新先检查聚合溢出，确认记录和来源值均提交后才通知观察者。观察者抛错不会撤销已提交的确认。
    /// 释放后再查询或更新会抛出 <see cref="ObjectDisposedException"/>。</para></remarks>
    public sealed class ReddotReadState : IDisposable
    {
        private Dictionary<string, HashSet<string>> _confirmed = new(StringComparer.Ordinal);
        private readonly List<ReddotUnreadSource> _bindings = new();
        private bool _isDisposed;

        /// <summary>此实例固定的命名空间。切换账号或槽位时应另建实例。</summary>
        public string Namespace
        {
            get;
        }

        /// <summary>创建空的已读集合，不读取存档或登记红点来源。</summary>
        /// <param name="readNamespace">区分不同账号或槽位的稳定标识。</param>
        /// <exception cref="ArgumentException">命名空间为 null、空串或纯空白。</exception>
        public ReddotReadState(string readNamespace)
        {
            RequireText(readNamespace, nameof(readNamespace));
            Namespace = readNamespace;
        }

        /// <summary>查询指定键的这个版本是否已确认。</summary>
        /// <param name="key">内容的稳定标识，不按红点路径规范化。</param>
        /// <param name="version">要查询的精确版本。</param>
        /// <returns>键和版本均匹配时为 true，同一键的其他版本不影响结果。</returns>
        /// <exception cref="ArgumentException">键或版本为空白。</exception>
        public bool IsRead(string key, string version)
        {
            RequireActive();
            RequireText(key, nameof(key));
            RequireText(version, nameof(version));
            return Contains(_confirmed, key, version);
        }

        /// <summary>确认一个版本并同步更新绑定。重复确认不会产生新通知。</summary>
        /// <param name="key">内容的稳定标识。</param>
        /// <param name="version">本次确认的版本，不覆盖同一键的其他版本。</param>
        /// <exception cref="ArgumentException">键或版本为空白。</exception>
        public void MarkRead(string key, string version)
        {
            if (IsRead(key, version))
            {
                return;
            }
            var next = CopyConfirmed();
            AddConfirmation(next, key, version);
            ReplaceConfirmed(next);
        }

        /// <summary>先验证整批输入，再一次提交新增的确认并合并绑定通知。</summary>
        /// <param name="items">非空引用的键和版本序列。允许空序列、重复项和同键多版本。</param>
        /// <remarks>枚举或验证失败不提交本批记录。回调能看到全部已提交版本。</remarks>
        /// <exception cref="ArgumentNullException">序列为 null。</exception>
        /// <exception cref="ArgumentException">任一键或版本为空白。</exception>
        public void MarkRead(IEnumerable<(string key, string version)> items)
        {
            RequireActive();
            if (items == null)
            {
                throw new ArgumentNullException(nameof(items));
            }

            // 枚举器可能执行调用方代码。枚举结束后再复制当前状态，避免覆盖枚举期间的合法修改。
            var validated = new List<(string key, string version)>();
            foreach (var item in items)
            {
                RequireText(item.key, nameof(items));
                RequireText(item.version, nameof(items));
                validated.Add(item);
            }
            RequireActive();
            Dictionary<string, HashSet<string>> next = null;
            foreach (var item in validated)
            {
                if (!Contains(_confirmed, item.key, item.version))
                {
                    next ??= CopyConfirmed();
                    AddConfirmation(next, item.key, item.version);
                }
            }
            if (next != null)
            {
                ReplaceConfirmed(next);
            }
        }

        private static void AddConfirmation(Dictionary<string, HashSet<string>> records, string key, string version)
        {
            if (!records.TryGetValue(key, out var versions))
            {
                versions = new HashSet<string>(StringComparer.Ordinal);
                records.Add(key, versions);
            }
            versions.Add(version);
        }
        /// <summary>仅撤销指定键与版本的确认，使对应的有效绑定恢复未读贡献。</summary>
        /// <param name="key">要撤销的内容键。</param>
        /// <param name="version">精确版本，其他版本保留。</param>
        /// <returns>原来已确认且本次成功撤销时为 true，未找到时为 false。</returns>
        /// <exception cref="ArgumentException">键或版本为空白。</exception>
        /// <exception cref="OverflowException">恢复未读贡献会使聚合溢出，原记录和数值保留。</exception>
        public bool Forget(string key, string version)
        {
            if (!IsRead(key, version))
            {
                return false;
            }
            var next = CopyConfirmed();
            var versions = next[key];
            versions.Remove(version);
            if (versions.Count == 0)
            {
                next.Remove(key);
            }
            ReplaceConfirmed(next);
            return true;
        }

        /// <summary>移除不在有效键集合中的全部已读版本，不解除已有绑定。</summary>
        /// <param name="liveKeys">要保留的内容键，空序列表示移除全部记录。完整枚举和校验后才变更。</param>
        /// <returns>移除的不同键的数量，不按版本计数。</returns>
        /// <exception cref="ArgumentNullException">序列为 null。</exception>
        /// <exception cref="ArgumentException">序列含空白键。</exception>
        /// <exception cref="OverflowException">恢复未读贡献会使聚合溢出。</exception>
        public int PruneRemovedKeys(IEnumerable<string> liveKeys)
        {
            RequireActive();
            if (liveKeys == null)
            {
                throw new ArgumentNullException(nameof(liveKeys));
            }
            var live = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in liveKeys)
            {
                RequireText(key, nameof(liveKeys));
                live.Add(key);
            }
            var next = CopyConfirmed();
            foreach (var key in _confirmed.Keys)
            {
                if (!live.Contains(key))
                {
                    next.Remove(key);
                }
            }
            var removed = _confirmed.Count - next.Count;
            if (removed != 0)
            {
                ReplaceConfirmed(next);
            }
            return removed;
        }

        /// <summary>深复制当前命名空间及确认记录，不导出绑定或写入存档。</summary>
        /// <returns>版本 1 的独立快照，键和各自的版本均按 Ordinal 排序。</returns>
        public ReddotReadSnapshot Export()
        {
            RequireActive();
            var keys = new List<string>(_confirmed.Keys);
            keys.Sort(StringComparer.Ordinal);
            var records = new ReddotReadRecord[keys.Count];
            for (var index = 0; index < keys.Count; index++)
            {
                var key = keys[index];
                var versions = new List<string>(_confirmed[key]);
                versions.Sort(StringComparer.Ordinal);
                records[index] = new ReddotReadRecord { key = key, versions = versions.ToArray() };
            }
            return new ReddotReadSnapshot { schemaVersion = 1, readNamespace = Namespace, records = records };
        }

        /// <summary>完整验证并复制同一命名空间的快照，替换全部确认记录并更新绑定。</summary>
        /// <param name="snapshot">要导入的快照，记录数组为空时清空确认集合。</param>
        /// <exception cref="ArgumentNullException">快照为 null。</exception>
        /// <exception cref="InvalidDataException">快照校验失败或命名空间不一致。</exception>
        /// <exception cref="OverflowException">更新绑定将导致聚合溢出，旧记录和绑定数值保留。</exception>
        public void Import(ReddotReadSnapshot snapshot)
        {
            RequireActive();
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }
            var next = snapshot.CopyRecords();
            if (!string.Equals(Namespace, snapshot.readNamespace, StringComparison.Ordinal))
            {
                throw new InvalidDataException("Reddot read snapshot namespace does not match this state.");
            }
            ReplaceConfirmed(next);
        }

        /// <summary>为指定内容版本登记一个业务来源，未读时贡献 1，已读时贡献 0。</summary>
        /// <param name="path">至少包含一个非空段的红点路径。</param>
        /// <param name="sourceId">规范路径内唯一且区分大小写的来源标识。</param>
        /// <param name="key">内容键，与路径独立。</param>
        /// <param name="version">当前要观察的精确版本。</param>
        /// <returns>由业务方释放的绑定，释放本状态也会解除它。界面只需订阅对应路径。</returns>
        /// <exception cref="ArgumentException">路径无有效段、标识或版本为空白，或同路径的来源标识重复。</exception>
        /// <exception cref="OverflowException">新增贡献会使聚合值溢出。</exception>
        public ReddotUnreadSource BindUnreadSource(string path, string sourceId, string key, string version)
        {
            var value = IsRead(key, version) ? 0 : 1;
            RequireText(sourceId, nameof(sourceId));
            path = ReddotManager.NormalizePath(path);
            RequireText(path, nameof(path));
            ReddotUnreadSource binding = null;
            try
            {
                using var batch = ReddotManager.BeginBatch();
                var source = ReddotManager.RegisterSource(path, sourceId, value);
                binding = new ReddotUnreadSource(this, source, key, version);
                _bindings.Add(binding);
            }
            catch (Exception error) when (binding != null)
            {
                // 批次结束才执行观察者。若通知抛错，调用方拿不到绑定，必须在这里把来源一并撤销。
                try
                {
                    binding.Dispose();
                }
                catch (Exception correction)
                {
                    throw new AggregateException("Reddot unread registration and rollback notifications failed.", error, correction);
                }
                throw;
            }
            return binding;
        }

        /// <summary>清空本实例的确认记录，合并释放所持绑定产生的通知。可重复调用，不影响其他实例的来源。</summary>
        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }
            _isDisposed = true;
            _confirmed.Clear();
            if (_bindings.Count == 0)
            {
                return;
            }
            using var batch = ReddotManager.BeginBatch();
            while (_bindings.Count != 0)
            {
                _bindings[_bindings.Count - 1].Dispose();
            }
        }

        internal void Unbind(ReddotUnreadSource binding) => _bindings.Remove(binding);

        internal static void RequireText(string value, string parameterName)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("Reddot identity/version must be nonblank.", parameterName);
            }
        }

        private void RequireActive()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(ReddotReadState));
            }
        }

        private static bool Contains(Dictionary<string, HashSet<string>> records, string key, string version)
            => records.TryGetValue(key, out var versions) && versions.Contains(version);

        private Dictionary<string, HashSet<string>> CopyConfirmed()
        {
            var next = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var pair in _confirmed)
            {
                next.Add(pair.Key, new HashSet<string>(pair.Value, StringComparer.Ordinal));
            }
            return next;
        }

        private void ReplaceConfirmed(Dictionary<string, HashSet<string>> next)
        {
            var changes = new List<SourceChange>();
            foreach (var binding in _bindings)
            {
                var source = binding.Source;
                if (!source.IsCurrent)
                {
                    continue;
                }
                var value = Contains(next, binding.Key, binding.Version) ? 0 : 1;
                if (source.Value != value)
                {
                    changes.Add(new SourceChange(source, value));
                }
            }
            if (changes.Count == 0)
            {
                _confirmed = next;
                return;
            }
            // 先降低已读项的贡献，再恢复未读项。接近数值上限时，先加后减会让原本合法的总量临时溢出。
            changes.Sort((first, second) => first.NextValue.CompareTo(second.NextValue));
            using var batch = ReddotManager.BeginBatch();
            var applied = 0;
            try
            {
                for (; applied < changes.Count; applied++)
                {
                    var change = changes[applied];
                    change.Source.SetValue(change.NextValue);
                }
            }
            catch (OverflowException error)
            {
                // 批次尚未通知观察者。逆序还原已经成功的修改，使失败的调整不会留下部分绑定值。
                for (var index = applied - 1; index >= 0; index--)
                {
                    var change = changes[index];
                    change.Source.SetValue(change.PreviousValue);
                }
                try
                {
                    batch.Dispose();
                }
                catch (Exception notification)
                {
                    throw new AggregateException("Reddot read update and rollback notification failed.", error, notification);
                }
                throw;
            }
            _confirmed = next;
        }

        private readonly struct SourceChange
        {
            internal readonly ReddotSource Source;
            internal readonly long PreviousValue;
            internal readonly long NextValue;

            internal SourceChange(ReddotSource source, long nextValue)
            {
                Source = source;
                PreviousValue = source.Value;
                NextValue = nextValue;
            }
        }
    }
}

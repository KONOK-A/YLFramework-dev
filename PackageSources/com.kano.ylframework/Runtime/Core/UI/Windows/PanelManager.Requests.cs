using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Core
{
    public partial class PanelManager
    {
        private sealed class PanelOpenDeferredException : Exception
        {
        }

        /// <summary>检查实例租约、会话额外保留的来源租约和原 Prefab 引用。</summary>
        private static bool AreResourcesValid(PanelState state)
        {
            if (state.Panel.BackendLease != null && !state.Panel.BackendLease.IsValid)
            {
                return false;
            }
            foreach (var pin in state.SourcePins)
            {
                if (!pin.IsValid)
                {
                    return false;
                }
            }
            return ReferenceEquals(state.Source, null) || state.Source;
        }

        internal static bool IsPreparedValid(PanelBase panel) =>
            _instance != null && _instance._states.TryGetValue(panel, out var state) && _instance.IsPreparedValid(state);

        private bool IsPreparedValid(PanelState state) => IsCurrent(state) && AreResourcesValid(state) &&
            IsCurrent(state) && state.Root && state.Root.HasValidStructure && state.Root.gameObject.scene.isLoaded &&
            state.Panel.Canvas && state.Panel.Root == state.Root && state.Panel.GetComponentInParent<UIRootContext>(true) == state.Root;

        /// <summary>已证明同源的别名必须只命中同一条规则。</summary>
        private static void ValidateRules(PanelOperation operation, HashSet<string> aliases)
        {
            int matched = operation.Rules.Match(operation.Name, operation.Prefab);
            void Check(string name)
            {
                int other = operation.Rules.Match(name, operation.Prefab);
                if (matched >= 0 && other >= 0 && matched != other)
                {
                    throw new ArgumentException("不同地址已证明指向同一 Prefab，但命中多条 Panel 规则。");
                }
                if (other >= 0)
                {
                    matched = other;
                }
            }
            foreach (var alias in aliases)
            {
                Check(alias);
            }
        }

        private HashSet<string> SnapshotRuleAliases(PanelOperation origin, List<PanelOperation> candidates)
        {
            var aliases = new HashSet<string>(StringComparer.Ordinal);
            foreach (var state in _states.Values)
            {
                if (IsCurrent(state) && state.Panel.Module == origin.Owner && state.Root == origin.Root && ReferenceEquals(state.Source, origin.Prefab))
                {
                    aliases.UnionWith(state.SourceNames);
                }
            }
            foreach (var candidate in candidates)
            {
                if (candidate.IsPending && origin.KnownSame(candidate))
                {
                    aliases.Add(candidate.Name);
                }
            }
            return aliases;
        }

        private List<PanelOperation> ValidateCandidates(PanelOperation origin, List<PanelOperation> examined,
            List<PanelOperation> batch, PanelState existing)
        {
            var checks = new List<(PanelOperation Operation, Exception Error)>(examined.Count);
            foreach (var candidate in examined)
            {
                Exception error = null;
                try
                {
                    candidate.Prepare(origin.Prefab);
                    ValidateOpen(candidate.Root, candidate.Settings, existing != null && candidate.Settings.instanceMode == PanelInstanceMode.Single
                        ? existing.Panel : null);
                }
                catch (Exception failure)
                {
                    candidate.MarkFailing(failure);
                    error = failure;
                }
                checks.Add((candidate, error));
            }

            // 预检回调取消的请求不参与规则冲突。其余已证明同源的别名使用同一快照再发布失败。
            var aliases = SnapshotRuleAliases(origin, batch);
            var eligible = new List<PanelOperation>();
            var rejected = new List<(PanelOperation Operation, Exception Error)>();
            foreach (var check in checks)
            {
                if (check.Error != null)
                {
                    rejected.Add(check);
                    continue;
                }
                if (!check.Operation.IsPending)
                {
                    continue;
                }
                try
                {
                    ValidateRules(check.Operation, aliases);
                    eligible.Add(check.Operation);
                }
                catch (Exception error)
                {
                    rejected.Add((check.Operation, error));
                }
            }
            foreach (var rejectedCandidate in rejected)
            {
                rejectedCandidate.Operation.Fail(rejectedCandidate.Error);
            }
            return eligible;
        }

        private void Execute(PanelOperation origin)
        {
            // 这里只合并已能证明同源的请求。按接受顺序锁定本批，回调重入时不能再次提交同一消费者。
            var candidates = new List<PanelOperation> { origin };
            foreach (var pending in origin.Owner.PendingViews)
            {
                if (pending is PanelOperation candidate && !ReferenceEquals(candidate, origin) &&
                    candidate.IsPending && !candidate.IsBatching && origin.KnownSame(candidate))
                {
                    candidates.Add(candidate);
                }
            }
            candidates.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
            foreach (var candidate in candidates)
            {
                candidate.IsBatching = true;
            }

            try
            {
                ExecuteBatch(origin, candidates);
            }
            catch (Exception error)
            {
                origin.Fail(error);
            }
            finally
            {
                PanelOperation.Settle(candidates);
            }
        }

        private void ExecuteBatch(PanelOperation origin, List<PanelOperation> candidates)
        {
            var existing = FindSourceSession(origin);
            if (!origin.IsAsync && existing == null && candidates.Count > 1 && origin.Settings.instanceMode == PanelInstanceMode.Single)
            {
                throw new InvalidOperationException("同范围 Single 异步首开仍在途，同步 OpenPanel 不接管其生产或意图。");
            }

            var eligible = ValidateCandidates(origin, examined: candidates, batch: candidates, existing);
            if (!eligible.Contains(origin))
            {
                return;
            }

            // 已有会话决定实例模式。首次打开以最早通过校验的请求为准，确定模式后再选择本次展示数据。
            var mode = existing != null ? existing.Panel.EffectiveSettings.instanceMode : eligible[0].Settings.instanceMode;
            for (int i = eligible.Count - 1; i >= 0; i--)
            {
                var candidate = eligible[i];
                if (candidate.Settings.instanceMode != mode)
                {
                    candidate.Fail(new InvalidOperationException("同范围活动会话或在途请求不能混用 Single/Multiple。"));
                    eligible.RemoveAt(i);
                }
            }
            if (!eligible.Contains(origin))
            {
                return;
            }
            if (mode == PanelInstanceMode.Multiple)
            {
                eligible.Clear();
                eligible.Add(origin);
                existing = null;
            }
            if (existing != null && (!existing.Panel.IsLoaded || existing.Panel.IsInitializing || existing.Panel.IsAttaching))
            {
                throw new InvalidOperationException("Single Panel 仍在首开初始化，不能打开未提交的会话。");
            }

            // Rent 可以取消当前赢家。View 清除未提交实例后，再尝试较早的有效消费者。
            while (FindWinner(eligible) is PanelOperation winner)
            {
                if (!winner.CanCommitThisFrame)
                {
                    return;
                }
                if (existing != null && winner.Sequence <= existing.IntentSequence)
                {
                    SupersedePending(eligible);
                    return;
                }
                if (TryCommit(winner, eligible, candidates, existing))
                {
                    if (winner.Status == PanelOpenStatus.Succeeded || winner.Status == PanelOpenStatus.Superseded)
                    {
                        SupersedePending(eligible);
                    }
                    return;
                }
            }
        }

        /// <summary>在生产和准备回调之后吸收新接受的同源消费者；其业务回调须等待接受帧结束。</summary>
        private void CheckNewerConsumers(PanelOperation winner, List<PanelOperation> batch, PanelState existing, ref long checkedSequence)
        {
            if (_sequence == checkedSequence)
            {
                return;
            }

            checkedSequence = _sequence;
            var arrivals = new List<PanelOperation>();
            foreach (var pending in winner.Owner.PendingViews)
            {
                if (pending is PanelOperation candidate && candidate.Sequence > winner.Sequence && candidate.IsPending &&
                    !candidate.IsBatching && winner.KnownSame(candidate))
                {
                    candidate.IsBatching = true;
                    batch.Add(candidate);
                    arrivals.Add(candidate);
                }
            }

            if (arrivals.Count == 0)
            {
                return;
            }
            var eligible = ValidateCandidates(winner, arrivals, batch, existing ?? FindSourceSession(winner));
            foreach (var candidate in eligible)
            {
                if (candidate.IsPending && candidate.Settings.instanceMode == PanelInstanceMode.Single)
                {
                    throw new PanelOpenDeferredException();
                }
            }
        }

        private PanelState FindSourceSession(PanelOperation operation)
        {
            foreach (var state in _states.Values)
            {
                if (IsCurrent(state) && state.Panel.Module == operation.Owner && state.Root == operation.Root &&
                    ReferenceEquals(state.Source, operation.Prefab))
                {
                    return state;
                }
            }
            return null;
        }

        private static PanelOperation FindWinner(List<PanelOperation> eligible)
        {
            for (int i = eligible.Count - 1; i >= 0; i--)
            {
                var operation = eligible[i];
                if (!operation.IsPending)
                {
                    continue;
                }
                try
                {
                    operation.Validate();
                    return operation;
                }
                catch (Exception error)
                {
                    operation.Fail(error);
                }
            }
            return null;
        }

        private static void SupersedePending(List<PanelOperation> eligible)
        {
            foreach (var operation in eligible)
            {
                if (operation.IsPending)
                {
                    operation.Supersede();
                }
            }
        }

        /// <summary>返回 false 表示本次在业务打开前取消，其他待提交消费者可以继续仲裁。</summary>
        private bool TryCommit(PanelOperation winner, List<PanelOperation> eligible, List<PanelOperation> batch, PanelState existing)
        {
            PanelBase result = existing?.Panel;
            object session = existing?.Session;
            var state = existing;
            bool rollbackExisting = false;
            long generation = 0;
            try
            {
                if (winner.IsAsync && winner.Settings.instanceMode == PanelInstanceMode.Single)
                {
                    long checkedSequence = batch[batch.Count - 1].Sequence;
                    winner.BeforeCommit = () => CheckNewerConsumers(winner, batch, existing, ref checkedSequence);
                }

                // 同源 Single 的最新展示可能还在等资源。首开和重开都只借用已取得的租约。
                var producer = winner.Lease != null ? winner : null;
                if (producer == null && (existing == null || winner.Name != null))
                {
                    foreach (var candidate in eligible)
                    {
                        if (candidate.IsPending && candidate.Lease != null)
                        {
                            producer = candidate;
                            break;
                        }
                    }
                    if (winner.Name != null && producer == null)
                    {
                        // 同源请求在预检中取消，等待赢家自己的解析，不把命名加载降为直引。
                        return true;
                    }
                }

                void ValidateSource()
                {
                    if (producer != null && !ReferenceEquals(producer, winner) && producer.Lease?.IsValid != true)
                    {
                        throw new InvalidOperationException("Panel 生产使用的来源租约已失效。");
                    }
                    winner.Validate();
                }

                PanelHandle handle;
                if (existing == null)
                {
                    void ValidateProduction()
                    {
                        ValidateSource();
                        winner.BeforeCommit?.Invoke();
                    }

                    result = ViewManager.CompleteAsync<PanelBase>(winner.Owner, winner.Prefab, winner.Name ?? winner.Prefab.name,
                        winner.Root.GetLayer(winner.Settings.layer), winner.Root.gameObject.scene, null,
                        ValidateProduction, producer?.Source, winner);
                    session = result.Session;
                    _states.TryGetValue(result, out state);
                    handle = result.CaptureHandle();
                }
                else
                {
                    ValidateSource();
                    handle = Reopen(winner, existing, ref rollbackExisting, ref generation);
                    if (winner.Status == PanelOpenStatus.Superseded)
                    {
                        return true;
                    }
                }

                ValidateSource();
                if (state == null || !IsPreparedValid(state) || state.IntentSequence != winner.Sequence || !handle.IsValid)
                {
                    winner.Invalidate("Panel 实际展示、原 Session 或资源责任在交付前已失效。");
                }
                winner.Validate();

                foreach (var candidate in eligible)
                {
                    if (candidate.IsPending && candidate.Name != null)
                    {
                        state.SourceNames.Add(candidate.Name);
                    }
                }
                if (producer != null && ViewManager.IsDirectLease(result.BackendLease))
                {
                    state.SourcePins.Add(producer.TakeLease());
                    result.DiscardOnExit = true;
                }
                winner.Succeed(result, handle);
                return true;
            }
            catch (PanelOpenDeferredException deferred) when (deferred.Data.Count == 0)
            {
                return true;
            }
            catch (Exception error)
            {
                winner.Fail(error);
                if (winner.Status == PanelOpenStatus.Canceled)
                {
                    return false;
                }

                // 失败只撤销本次打开取得或仍持有的原会话，保留重入提交的更新展示。
                if ((existing == null || rollbackExisting) && result && ReferenceEquals(result.Session, session) &&
                    (state == null || state.IntentSequence <= winner.Sequence))
                {
                    result.DiscardOnExit = true;
                    try
                    {
                        result.Close();
                    }
                    catch (Exception cleanup)
                    {
                        winner.Fail(cleanup);
                    }
                }
                foreach (var candidate in eligible)
                {
                    if (candidate.IsPending)
                    {
                        candidate.Fail(error);
                    }
                }
                return true;
            }
            finally
            {
                winner.BeforeCommit = null;
                existing?.Panel.CancelOpen(generation);
            }
        }

        private PanelHandle Reopen(PanelOperation winner, PanelState existing, ref bool rollbackExisting, ref long generation)
        {
            var result = existing.Panel;
            if (!IsPreparedValid(existing) || !result.IsLoaded)
            {
                rollbackExisting = true;
                winner.Invalidate("Single 原会话、根或资源已失效，不能重开。");
                winner.Validate();
            }

            winner.Owner.ViewTransactions++;
            try
            {
                winner.BeginCommit();
                if (existing.IntentSequence >= winner.Sequence)
                {
                    winner.Supersede();
                    return default;
                }
                rollbackExisting = true;
                result.Open(winner.OpenData, winner.Settings, out generation);
                winner.Validate();
                if (!IsPreparedValid(existing) || !result.IsLoaded)
                {
                    winner.Invalidate("Panel 重开期间原会话、根或资源已失效。");
                    winner.Validate();
                }

                if (existing.IntentSequence >= winner.Sequence)
                {
                    winner.Supersede();
                    return default;
                }
                existing.IntentSequence = winner.Sequence;
                if (!CommitDisplay(existing, winner.Settings, visible: true, sequence: winner.Sequence))
                {
                    winner.Invalidate("切层回调结束了原 Panel 会话。");
                    winner.Validate();
                }
                Reconcile();
                winner.Validate();
                if (!IsPreparedValid(existing) || !result.IsLoaded)
                {
                    winner.Invalidate("Panel 显示协调结束了原会话或资源责任。");
                    winner.Validate();
                }
                if (existing.IntentSequence != winner.Sequence)
                {
                    winner.Supersede();
                    return default;
                }
                winner.Validate();
                result.CommitOpen(generation);
                return result.CaptureHandle();
            }
            finally
            {
                winner.Owner.EndViewTransaction();
            }
        }
    }
}

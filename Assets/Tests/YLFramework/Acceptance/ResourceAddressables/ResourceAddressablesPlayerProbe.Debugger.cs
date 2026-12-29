#if YL_RESOURCE_ADDRESSABLES_ACCEPTANCE && !UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using YLFramework.Diagnostics;
using YLFramework.Logging;
using YLFramework.Resource;

namespace YLFramework.Acceptance
{
    public sealed partial class ResourceAddressablesPlayerProbe
    {
        // 普通功能回合借用探针已加载的本地资源。关闭基准和测量回合不创建额外持有者。
        private sealed class DebuggerRun : IDisposable
        {
            private const string Marker = "yl-dbg-private";
            private readonly ResourceAddressablesPlayerProbe _probe;
            private readonly ILogHandler _originalHandler = Debug.unityLogger.logHandler;
            private LoggerSession _logger;
            private RuntimeDebugger _debugger;
            private AssetLease<TextAsset> _additional;
            private ResourceRequest<AssetLease<TextAsset>> _unclaimed;
            private int _retainedId;
            private int _additionalId;
            private int _unclaimedId;
            private int _observed;

            internal DebuggerRun(ResourceAddressablesPlayerProbe probe) => _probe = probe;

            internal IEnumerator Prepare(AssetLease<TextAsset> retained)
            {
                Require(!RuntimeDebugger.IsEnabled && !RuntimeDebugger.IsVisible && LoggerManager.Current == null,
                    "Diagnostics must remain passive before explicit startup.");
                Require(LoggerManager.TryEnable(out _logger), "The application must own the new log session.");
                _logger.OnLogEvent += Observe;
#if DEVELOPMENT_BUILD
                Require(RuntimeDebugger.TryEnable(out _debugger) && RuntimeDebugger.IsEnabled && !RuntimeDebugger.IsVisible &&
                    !RuntimeDebugger.TryEnable(out var duplicate) && duplicate == null, "Expected one hidden debugger.");
#else
                Require(!RuntimeDebugger.TryEnable(out _debugger) && _debugger == null &&
                    !RuntimeDebugger.IsEnabled && !RuntimeDebugger.IsVisible &&
                    !GameObject.Find("YLFramework.Diagnostics.RuntimeDebugger"), "Release enabled diagnostics.");
                var assembly = typeof(RuntimeDebugger).Assembly;
                Require(assembly.GetType("YLFramework.Diagnostics.DebuggerWindow") == null &&
                    assembly.GetType("YLFramework.Diagnostics.DebuggerInput") == null &&
                    assembly.GetType("YLFramework.Diagnostics.DebuggerSystemView") == null &&
                    assembly.GetType("YLFramework.Diagnostics.DebuggerUIView") == null &&
                    assembly.GetType("YLFramework.Logging.LogHistory") == null, "Release retained development-only types.");
#endif
                Debug.Log(Marker);
                Require(_observed == 1 && _logger.LastError == null, "Logging failed or duplicated the marker.");
#if DEVELOPMENT_BUILD
                Require(_debugger.Window.History.Read().Entries.Count(entry => entry.Message == Marker) == 1,
                    "The hidden debugger must capture the application log exactly once.");
                _debugger.Show();
                Require(RuntimeDebugger.IsVisible, "The explicit show command was ignored.");
                _debugger.Hide();
                Require(!RuntimeDebugger.IsVisible && _debugger.Window.ResourceView.Selected == null,
                    "Visibility commands must not capture resource snapshots.");
#endif

                _additional = retained.Retain(Marker);
                _unclaimed = _probe._system.AcquireAssetAsync<TextAsset>(TextKey);
                yield return Wait(_unclaimed);
                Require(_unclaimed.Status == ResourceRequestStatus.Succeeded, "Unclaimed local request did not succeed.");
                var ready = Capture();
                Require(ready.State == ResourceSystemState.Ready && !ready.HasShutdownAssessment &&
                    !ready.Leases.Any(lease => lease.BlocksShutdown) && ready.Leases.Any(lease => lease.HasScope),
                    "Ready must distinguish scope ownership and must not predict shutdown.");
                _retainedId = ready.Leases.Single(lease => lease.Owner == retained.OwnerLabel).Id;
                _additionalId = ready.Leases.Single(lease => lease.Owner == Marker).Id;
                _unclaimedId = ready.Leases.Single(lease => lease.IsRequestHeld && lease.Key == TextKey).Id;
                Require(_unclaimedId != _retainedId && _unclaimedId != _additionalId && _retainedId != _additionalId,
                    "Duplicate keys must not alias three separate leases.");
            }

            private void Observe(LogType type, string message)
            {
                if (type == LogType.Log && message == Marker)
                {
                    _observed++;
                }
            }

            private ResourceDiagnosticsReport Capture()
            {
#if DEVELOPMENT_BUILD
                var view = _debugger.Window.ResourceView;
                Require(view.Capture() && view.IsFromCurrent, "The debugger could not borrow the current service.");
                return view.Selected;
#else
                return _probe._system.GetDiagnostics();
#endif
            }

            internal IEnumerator VerifyRetry(ResourceException firstError)
            {
                var busy = Capture();
                Require(_unclaimed.IsDisposed && !busy.Leases.Any(lease => lease.Id == _unclaimedId),
                    "Stopping must return the unclaimed result before checking ownership.");
                _probe._report.debuggerBlockerIds = CheckBusy(busy, firstError, _retainedId, _additionalId);
#if DEVELOPMENT_BUILD
                var window = _debugger.Window;
                var view = window.ResourceView;
                view.Filter("", onlyBlockers: true);
                Require(ReferenceEquals(view.Selected, busy) && view.Matches == 2 &&
                    _probe._report.debuggerBlockerIds.All(id =>
                        view.Sections.Single().Rows.Any(row => row.StartsWith($"#{id} ", StringComparison.Ordinal))),
                    "Filtering must identify exactly the two Busy owners without sampling again.");
                string text = DebuggerReport.Summary(window.SystemView, window.History.Read(), busy);
                Require(!text.Contains(Marker) && !text.Contains(TextKey) && !text.Contains("player independent retained lease"),
                    "The summary exposed log, key or owner text.");
                string directory = Path.Combine(_probe._build.playerRoot, $"debugger-{_probe._report.round}");
                RejectLinks(directory);
                Require(!Directory.Exists(directory) && !File.Exists(directory), "Unknown debugger output directory.");
                Require(DebuggerReport.TrySave(directory, text, DateTime.UtcNow, out string file) &&
                    File.ReadAllBytes(file).SequenceEqual(new UTF8Encoding(false).GetBytes(text)),
                    "The persisted UTF-8 summary differs from the captured snapshot.");
                _probe._report.debuggerSummaryName = Path.GetFileName(file);
#endif
                _additional.Dispose();
                using var retry = _probe._startup.StopAsync();
                yield return Wait(retry);
                var one = CheckBusy(Capture(), retry.Error, _retainedId);
                _probe._report.debuggerRemainingId = one.Single();
                Require(busy.ShutdownBlockerCount == 2, "A later stop changed the original snapshot.");
            }

            private static int[] CheckBusy(ResourceDiagnosticsReport report, ResourceException error, params int[] expected)
            {
                Require(report.State == ResourceSystemState.ShuttingDown && report.HasShutdownAssessment &&
                    error?.Kind == ResourceError.Busy, "A completed freeze must report Busy.");
                var ids = report.Leases.Where(lease => lease.BlocksShutdown).Select(lease => lease.Id).OrderBy(id => id).ToArray();
                // 仅验收时从实际 Busy 错误交叉核对编号。产品筛选始终读取结构化标志。
                var actual = Regex.Matches(error.Message, @"#(\d+) key=").Cast<Match>().Select(match => int.Parse(match.Groups[1].Value));
                Require(ids.SequenceEqual(expected.OrderBy(id => id)) && ids.SequenceEqual(actual) &&
                    report.ShutdownBlockerCount == ids.Length, "Busy IDs differ from the independent holders or the snapshot.");
                return ids;
            }

            internal void VerifyReturned()
            {
                var report = Capture();
                Require(report.HasShutdownAssessment && report.ShutdownBlockerCount == 0 &&
                    !report.Leases.Any(lease => lease.BlocksShutdown), "Returned leases still block shutdown.");
                _probe._report.debuggerAfterReturn = report.ShutdownBlockerCount;
                _probe._checks.Add("DebuggerStopBlockers");
            }

            internal void VerifyClosed()
            {
#if DEVELOPMENT_BUILD
                var view = _debugger.Window.ResourceView;
                var prior = view.Selected;
                Require(!view.Capture() && ReferenceEquals(view.Selected, prior), "The last detached snapshot must survive shutdown.");
                _debugger.Disable();
#endif
                Require(!RuntimeDebugger.IsEnabled && !RuntimeDebugger.IsVisible && ReferenceEquals(LoggerManager.Current, _logger),
                    "The debugger must leave the application's session intact.");
                Debug.Log(Marker);
                Require(_observed == 2 && _logger.LastError == null && LoggerManager.Disable(_logger) &&
                    ReferenceEquals(Debug.unityLogger.logHandler, _originalHandler), "The application did not recover its original handler.");
#if DEVELOPMENT_BUILD
                _probe._checks.Add("DebuggerDevelopment");
#else
                _probe._checks.Add("DebuggerRelease");
#endif
            }

            public void Dispose()
            {
                _unclaimed?.Dispose();
                _additional?.Dispose();
                _debugger?.Disable();
                LoggerManager.Disable(_logger);
            }
        }
    }
}
#endif

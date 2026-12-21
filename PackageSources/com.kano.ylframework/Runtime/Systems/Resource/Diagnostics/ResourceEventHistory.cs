using System.Diagnostics;
#if UNITY_EDITOR
using System;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
#endif

namespace YLFramework.Resource
{
    internal enum ResourceEventSource
    {
        Acquire, ScopeLoad, ScopeAcquire, Image, Batch, Instantiate, Rent, ScopeInstantiate, ScopeRent,
        Scene, ScopeScene, SceneActivate, DownloadSize, Download, CatalogCheck, CatalogApply
    }

    internal enum ResourceEventPhase
    {
        Request, Locate, Provide, Delivery, SceneLocate, SceneLoad, SceneUnload, SceneCleanup
    }
    internal enum ResourceEventRole
    {
        None, Caller, ScopeClose, Session
    }
    internal enum ResourceEventKind
    {
        Terminal, ClaimInvalidated, Work, Release
    }

    internal struct ResourceEventTrace
    {
#if UNITY_EDITOR
        internal long SessionId;
        internal long Generation;
        internal long Id;
        internal long LoadId;
        internal long WorkId;
        internal long Started;
        internal int DiagnosticId;
        internal ResourceEventSource Source;
        internal ResourceEventPhase Phase;
        internal ResourceEventRole Role;
        internal ulong KeyFingerprint;
        internal ulong OwnerFingerprint;
#else
        internal long Id => 0;
        internal long LoadId => 0;
#endif

        internal ResourceEventTrace WithRole(ResourceEventRole role)
        {
            var trace = this;
#if UNITY_EDITOR
            trace.Role = role;
#endif
            return trace;
        }

        internal ResourceEventTrace WithLoad(long loadId)
        {
            var trace = this;
#if UNITY_EDITOR
            trace.LoadId = loadId;
#endif
            return trace;
        }

        internal ResourceEventTrace WithKeys(string[] frozen)
        {
            var trace = this;
#if UNITY_EDITOR
            if (ResourceEventHistory.Accepts(this))
            {
                trace.KeyFingerprint = ResourceEventHistory.FingerprintKeys(frozen);
            }
#endif
            return trace;
        }

        internal ResourceEventTrace StartWork(ResourceEventPhase phase)
        {
#if UNITY_EDITOR
            if (ResourceEventHistory.Accepts(this))
            {
                var trace = this;
                trace.WorkId = ResourceEventHistory.NextId();
                trace.Started = Stopwatch.GetTimestamp();
                trace.Phase = phase;
                return trace;
            }
#endif
            return default;
        }

        [Conditional("UNITY_EDITOR")]
        internal void Record(ResourceEventKind kind, ResourceRequestStatus status, ResourceError? error = null, bool late = false)
        {
#if UNITY_EDITOR
            ResourceEventHistory.Record(this, kind, status, error, late);
#endif
        }
    }

    public sealed partial class ResourceSystem
    {
#if UNITY_EDITOR
        private long _eventSession;
#endif
        partial void StartEventSession()
        {
#if UNITY_EDITOR
            _eventSession = ResourceEventHistory.StartSession();
#endif
        }

        internal ResourceEventTrace BeginEvent(ResourceEventSource source, string key = null, string owner = null)
        {
#if UNITY_EDITOR
            return ResourceEventHistory.Begin(_eventSession, source, key, owner);
#else
            return default;
#endif
        }
    }

#if UNITY_EDITOR
    internal readonly struct ResourceEventRow
    {
        internal readonly long Sequence;
        internal readonly long SessionId;
        internal readonly long RequestId;
        internal readonly long LoadId;
        internal readonly long WorkId;
        internal readonly int DiagnosticId;
        internal readonly ResourceEventSource Source;
        internal readonly ResourceEventPhase Phase;
        internal readonly ResourceEventKind Kind;
        internal readonly ResourceRequestStatus Status;
        internal readonly ResourceError? Error;
        internal readonly bool Late;
        internal readonly double ElapsedMilliseconds;
        internal readonly ResourceEventRole Role;
        internal readonly ulong KeyFingerprint;
        internal readonly ulong OwnerFingerprint;

        internal ResourceEventRow(long sequence, ResourceEventTrace trace, ResourceEventKind kind,
            ResourceRequestStatus status, ResourceError? error, bool late)
        {
            Sequence = sequence;
            SessionId = trace.SessionId;
            RequestId = trace.Id;
            DiagnosticId = trace.DiagnosticId;
            LoadId = trace.LoadId;
            WorkId = trace.WorkId;
            Source = trace.Source;
            Phase = trace.Phase;
            Kind = kind;
            Role = trace.Role;
            Status = status;
            Error = error;
            Late = late;
            ElapsedMilliseconds = (Stopwatch.GetTimestamp() - trace.Started) * 1000d / Stopwatch.Frequency;
            KeyFingerprint = trace.KeyFingerprint;
            OwnerFingerprint = trace.OwnerFingerprint;
        }
    }

    [InitializeOnLoad]
    internal static class ResourceEventHistory
    {
        internal const string NextPlayFlag = "YLFramework.Resource.RecordNextPlay";
        private const int Capacity = 256;
        private static long _session;
        private static long _generation;
        private static long _nextId;
        private static long _sequence;
        private static bool _isArmed;
        private static bool _hasSession;
        private static HMACSHA256 _hmac;
        private static ResourceEventRow[] _rows;
        private static int _first;
        private static int _count;
        internal static bool IsRecording { get; private set; }
        internal static long Dropped { get; private set; }
        internal static int Count => _count;
        internal static long Revision { get; private set; }
        internal static bool IsNextPlayArmed => SessionState.GetBool(NextPlayFlag, false);
        internal static bool IsWaitingForSession => _isArmed && !_hasSession;

        internal static void SetNextPlayRecording(bool isArmed)
        {
            if (isArmed)
            {
                SessionState.SetBool(NextPlayFlag, true);
            }
            else
            {
                SessionState.EraseBool(NextPlayFlag);
            }
        }

        static ResourceEventHistory()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode)
                {
                    SetNextPlayRecording(false);
                    _isArmed = false;
                    _hasSession = false;
                    SetRecording(false);
                    ResetSession();
                }
            };
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void EnterPlay()
        {
            _isArmed = IsNextPlayArmed;
            SetNextPlayRecording(false);
            _hasSession = false;
            IsRecording = false;
            ResetSession();
        }

        internal static long StartSession()
        {
            _hasSession = true;
            ResetSession();
            _session++;
            IsRecording = _isArmed;
            return _session;
        }

        internal static void SetRecording(bool enabled)
        {
            _isArmed = enabled;
            if (enabled == IsRecording)
            {
                return;
            }
            Revision++;
            _generation++;
            IsRecording = enabled;
        }

        internal static void Clear()
        {
            Revision++;
            _generation++;
            _count = 0;
            _first = 0;
            Dropped = 0;
            _sequence = 0;
            _rows = null;
        }

        private static void ResetSession()
        {
            Clear();
            _hmac?.Dispose();
            _hmac = null;
        }

        internal static long NextId() => ++_nextId;

        internal static ResourceEventTrace Begin(long session, ResourceEventSource source, string key, string owner)
        {
            if (!IsRecording || !_hasSession || session != _session)
            {
                return default;
            }
            return new ResourceEventTrace
            {
                SessionId = session,
                Generation = _generation,
                Id = NextId(),
                Source = source,
                Started = Stopwatch.GetTimestamp(),
                KeyFingerprint = Fingerprint(key),
                OwnerFingerprint = Fingerprint(owner)
            };
        }

        // 旧会话可能跨 Play 排空，同一会话也可暂停录制或清空记录。两层身份都匹配才允许迟到的回调写入。
        internal static bool Accepts(ResourceEventTrace trace) =>
            IsRecording && trace.Id != 0 && trace.Generation == _generation && trace.SessionId == _session;

        private static ulong Fingerprint(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return 0;
            }
            _hmac ??= new HMACSHA256();
            var digest = _hmac.ComputeHash(Encoding.UTF8.GetBytes(value));
            var fingerprint = BitConverter.ToUInt64(digest, 0);
            return fingerprint == 0 ? 1UL : fingerprint;
        }

        internal static ulong FingerprintKeys(string[] keys)
        {
            if (keys == null || keys.Length == 0)
            {
                return 0;
            }
            var joined = new StringBuilder();
            foreach (var key in keys)
            {
                joined.Append(key?.Length ?? -1).Append(':').Append(key);
            }
            return Fingerprint(joined.ToString());
        }

        internal static void Record(ResourceEventTrace trace, ResourceEventKind kind, ResourceRequestStatus status,
            ResourceError? error, bool late)
        {
            if (!Accepts(trace))
            {
                return;
            }
            Revision++;
            _rows ??= new ResourceEventRow[Capacity];
            _rows[(_first + _count) % Capacity] = new ResourceEventRow(++_sequence, trace, kind, status, error, late);
            if (_count < Capacity)
            {
                _count++;
            }
            else
            {
                _first = (_first + 1) % Capacity;
                Dropped++;
            }
        }

        internal static ResourceEventRow[] Read()
        {
            if (_count == 0)
            {
                return Array.Empty<ResourceEventRow>();
            }
            var copy = new ResourceEventRow[_count];
            int countBeforeWrap = Math.Min(_count, Capacity - _first);
            Array.Copy(_rows, _first, copy, 0, countBeforeWrap);
            Array.Copy(_rows, 0, copy, countBeforeWrap, _count - countBeforeWrap);
            return copy;
        }
    }
#endif
}

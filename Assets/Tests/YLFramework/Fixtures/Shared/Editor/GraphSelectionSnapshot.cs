using UnityEditor;

namespace YLFramework.Testing.EditorFixtures
{
    /// <summary>隔离图窗口与原生输入用例共用的会话选区，按原值及键是否存在恢复。</summary>
    public sealed class GraphSelectionSnapshot
    {
        public const string HostKey = "YL.AssetFSMControllerInstanceID";
        public const string LayerKey = "FSMControllerIndex";
        private const string GuidKey = "YL.AssetFSMRuntimeFSMControllerGUID";
        private readonly int? _host = ReadInt(HostKey);
        private readonly int? _layer = ReadInt(LayerKey);
        private readonly string _guid = ReadGuid();

        public static void SetHost(int instanceId, int layer)
        {
            SessionState.SetInt(HostKey, instanceId);
            SessionState.SetInt(LayerKey, layer);
        }

        public void Restore()
        {
            RestoreInt(HostKey, _host);
            RestoreInt(LayerKey, _layer);
            if (_guid == null)
            {
                SessionState.EraseString(GuidKey);
            }
            else
            {
                SessionState.SetString(GuidKey, _guid);
            }
        }

        // SessionState 没有 HasKey。两次读取使用不同的缺省值，以区分缺失和实际存入的零值。
        private static int? ReadInt(string key)
        {
            int value = SessionState.GetInt(key, 0);
            return value == SessionState.GetInt(key, 1) ? value : null;
        }

        private static string ReadGuid()
        {
            string guid = SessionState.GetString(GuidKey, string.Empty);
            return guid == SessionState.GetString(GuidKey, "?") ? guid : null;
        }

        private static void RestoreInt(string key, int? value)
        {
            if (value.HasValue)
            {
                SessionState.SetInt(key, value.Value);
            }
            else
            {
                SessionState.EraseInt(key);
            }
        }
    }
}

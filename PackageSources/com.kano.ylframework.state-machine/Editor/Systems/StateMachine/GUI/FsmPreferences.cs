using System;
using UnityEditor;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>普通编辑器沿用已保存的图选择。隔离宿主只在本次会话内跨脚本重载恢复。</summary>
    internal static class FsmPreferences
    {
        private const string GuidKey = "YL.AssetFSMRuntimeFSMControllerGUID";

        internal static bool SessionOnly
        {
            get;
        } =
            Array.IndexOf(Environment.GetCommandLineArgs(), "-ylSessionPreferences") >= 0;

        internal static string ControllerGuid
        {
            get => SessionOnly ? SessionState.GetString(GuidKey, string.Empty) : EditorPrefs.GetString(GuidKey, string.Empty);
            set
            {
                if (SessionOnly)
                {
                    SessionState.SetString(GuidKey, value);
                }
                else
                {
                    EditorPrefs.SetString(GuidKey, value);
                }
            }
        }

        internal static int GetInt(string key) =>
            SessionOnly ? SessionState.GetInt(key, 0) : EditorPrefs.GetInt(key, 0);

        internal static void SetInt(string key, int value)
        {
            if (SessionOnly)
            {
                SessionState.SetInt(key, value);
            }
            else
            {
                EditorPrefs.SetInt(key, value);
            }
        }

        internal static void SelectOnce(string key)
        {
            if (SessionOnly)
            {
                SessionState.SetBool(key, true);
            }
            else
            {
                EditorPrefs.SetBool(key, true);
            }
        }

        internal static bool ConsumeSelection(string key)
        {
            bool selected = SessionOnly ? SessionState.GetBool(key, false) : EditorPrefs.GetBool(key, false);
            if (selected)
            {
                if (SessionOnly)
                {
                    SessionState.EraseBool(key);
                }
                else
                {
                    EditorPrefs.DeleteKey(key);
                }
            }
            return selected;
        }
    }
}

using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Tools
{
    /// <summary>在系统文件浏览器中定位应用数据。</summary>
    public static class OpenFolder
    {
        /// <summary>打开当前应用的 persistentDataPath，由系统处理该目录的显示。</summary>
        [MenuItem("YLFramework/维护/打开持久化数据目录", false, 67)]
        public static void OpenPersistentFolder()
        {
            Application.OpenURL("file:///" + Application.persistentDataPath);
        }
    }
}

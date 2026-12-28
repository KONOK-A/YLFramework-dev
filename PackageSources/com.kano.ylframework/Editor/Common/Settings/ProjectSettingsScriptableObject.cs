using System;
using System.IO;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace YLFramework.Editor.Common
{
    // 仅有多个作者入口共享同一缓存的设置需要核对磁盘版本。
    internal interface IProjectSettingsFileGuard
    {
        void RecordFileVersion(byte[] contents);
        void VerifyFileVersion();
    }

    /// <summary>
    /// 项目全局设置，按类型全名保存到 ProjectSettings/YLFramework/Core，而非 Assets 资产数据库。
    /// </summary>
    /// <typeparam name="T">实际加载和保存的 ScriptableObject 设置类型。</typeparam>
    public class ProjectSettingsScriptableObject<T> : ScriptableObject where T : ScriptableObject
    {
        private static T _instance;

        /// <summary>取得本类型的缓存设置。首次加载时若文件不存在，会创建并保存默认实例。</summary>
        /// <remarks>只访问当前类型的精确路径，不扫描、迁移或删除其他设置文件。</remarks>
        /// <exception cref="InvalidOperationException">类型全名不能安全用作文件名。</exception>
        /// <exception cref="IOException">配置内容不兼容，或配置路径包含链接或文件与目录冲突。</exception>
        public static T Instance
        {
            get
            {
                if (!_instance)
                {
                    LoadOrCreate();
                }
                return _instance;
            }
        }
        /// <summary>重新读取配置或创建并保存默认值，替换缓存引用，不会销毁原有的缓存实例。</summary>
        /// <exception cref="InvalidOperationException">类型全名不能安全用作文件名。</exception>
        /// <exception cref="IOException">文件不兼容、启用版本核对的设置在读取中发生变化，或配置路径不安全。</exception>
        public static void LoadOrCreate()
        {
            string filePath = GetFilePath();

            if (File.Exists(filePath))
            {
                byte[] source = typeof(IProjectSettingsFileGuard).IsAssignableFrom(typeof(T))
                    ? File.ReadAllBytes(filePath) : null;
                var loaded = LoadExisting(filePath);
                if (loaded is IProjectSettingsFileGuard guard)
                {
                    try
                    {
                        guard.RecordFileVersion(source);
                        guard.VerifyFileVersion();
                    }
                    catch
                    {
                        DestroyImmediate(loaded);
                        throw;
                    }
                }
                _instance = loaded;
            }
            else
            {
                _instance = CreateInstance<T>();
                Save();
            }

        }

        /// <summary>将已加载的缓存实例写入本类型配置文件；不注册 Undo，也不提供原子替换或失败回滚。</summary>
        /// <param name="saveAsText">默认为 true，使用 Unity 文本格式。传入 false 则使用二进制格式。</param>
        /// <exception cref="InvalidOperationException">未加载有效实例，或类型全名不能安全用作文件名。</exception>
        /// <exception cref="IOException">既有文件类型不兼容、启用版本核对的设置已在磁盘变更，或目标路径不安全。</exception>
        public static void Save(bool saveAsText = true)
        {
            if (!_instance)
            {
                throw new InvalidOperationException("保存前请先加载框架设置。");
            }

            string filePath = GetFilePath();
            if (!string.IsNullOrEmpty(filePath))
            {
                // 仅允许更新唯一且类型完全一致的配置；校验读出的临时对象不作为缓存，检查后立即销毁。
                if (File.Exists(filePath))
                {
                    var existing = InternalEditorUtility.LoadSerializedFileAndForget(filePath);
                    bool compatible = existing.Length == 1 && existing[0] != null && existing[0].GetType() == typeof(T);
                    foreach (var loadedObject in existing)
                    {
                        if (loadedObject)
                        {
                            DestroyImmediate(loadedObject);
                        }
                    }
                    if (!compatible)
                    {
                        throw new IOException("现有设置格式不兼容，已保留原文件。路径为 " + filePath);
                    }
                }

                string directoryName = Path.GetDirectoryName(filePath);
                if (!Directory.Exists(directoryName))
                {
                    Directory.CreateDirectory(directoryName);
                }
                UnityEngine.Object[] obj = new T[1] { _instance };
                filePath = GetFilePath();
                var guard = _instance as IProjectSettingsFileGuard;
                guard?.VerifyFileVersion();
                InternalEditorUtility.SaveToSerializedFileAndForget(obj, filePath, saveAsText);
                if (guard != null)
                {
                    try
                    {
                        guard.RecordFileVersion(File.ReadAllBytes(filePath));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // 写入已完成。读回失败不能把已生效的操作作为失败回滚，下一次写入前要重新读取配置。
                        guard.RecordFileVersion(null);
                    }
                }
            }
        }

        /// <summary>从文件取得唯一且类型匹配的设置对象；不兼容时销毁本次加载的全部临时对象并拒绝使用。</summary>
        private static T LoadExisting(string filePath)
        {
            if (!File.Exists(filePath))
            {
                throw new IOException("找不到要重新加载的设置文件，路径为 " + filePath);
            }

            var objects = InternalEditorUtility.LoadSerializedFileAndForget(filePath);
            if (objects.Length == 1 && objects[0] && objects[0].GetType() == typeof(T))
            {
                return (T)objects[0];
            }

            foreach (var loadedObject in objects)
            {
                if (loadedObject)
                {
                    DestroyImmediate(loadedObject);
                }
            }
            throw new IOException("现有设置格式不兼容，已保留原文件。路径为 " + filePath);
        }

        /// <summary>按类型全名计算项目设置路径，检查现有路径各层的链接和文件类型冲突。</summary>
        /// <returns>ProjectSettings/YLFramework/Core 下的项目相对路径。查询本身不创建目录或文件。</returns>
        /// <exception cref="InvalidOperationException">类型全名不能安全用作文件名。</exception>
        /// <exception cref="IOException">路径包含链接或文件与目录冲突。</exception>
        protected static string GetFilePath()
        {
            return BuildFilePath(typeof(T).FullName);
        }

        /// <summary>将安全的类型全名映射到专用设置文件，并拒绝链接及文件/目录类型冲突。</summary>
        private static string BuildFilePath(string fullName)
        {
            if (string.IsNullOrEmpty(fullName) || fullName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                fullName.IndexOf('/') >= 0 || fullName.IndexOf('\\') >= 0)
            {
                throw new InvalidOperationException("设置类型的完整名称（FullName）必须唯一，且能安全用作文件名。");
            }

            string filePath = string.Format("ProjectSettings/YLFramework/Core/{0}.asset", fullName);
            string fullPath = Path.GetFullPath(filePath);
            for (string parent = fullPath; !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(parent);
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("设置路径包含链接，请改用实际目录。路径为 " + parent);
                }

                bool directory = (attributes & FileAttributes.Directory) != 0;
                if (parent == fullPath ? directory : !directory)
                {
                    throw new IOException("请检查设置文件的上级目录，路径为 " + parent);
                }
            }
            return filePath;
        }


        /// <summary>定位 Unity 项目设置页面，不触发本类型设置的加载或保存。</summary>
        /// <param name="path">SettingsProvider 注册的项目设置页面路径。</param>
        public void OpenProjectSettings(string path)
        {
            ProjectSettingTools.OpenProjectSettings(path);
        }

    }
}

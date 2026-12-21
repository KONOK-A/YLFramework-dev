using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;

namespace YLFramework.Resource
{
    /// <summary>在主包的已签名事务中验证并装配可选的内容 Provider。</summary>
    public interface IResourceContentExtension
    {
        /// <summary>校验所选清单的描述、目录和必需内容，直到验证结束都不能提供业务资源。</summary>
        /// <param name="manifest">本轮已验签、待预检的候选清单。</param>
        /// <param name="files">借用的文件视图。只使用已经验证的文件，不接管主包持有的句柄。</param>
        /// <param name="locator">从候选目录创建的本地定位器，尚未用于正式初始化。</param>
        /// <param name="cancellation">启动取消信号，取消或失败时实现方清理尚未交付的资源。</param>
        /// <returns>交由主包管理的非空扩展会话。失败应通过任务报告，不能提前开放业务访问。</returns>
        Task<IResourceContentExtensionSession> VerifyStartupAsync(ResourceContentManifest manifest,
            ResourceContentFiles files, IResourceLocator locator, CancellationToken cancellation);
    }

    /// <summary>一次通过预检的扩展会话，接入主包的唯一 Catalog 与路由。</summary>
    /// <remarks>提交版本前放弃候选或启动失败时，主包释放本次会话。版本提交后，会话随当前进程保留，停止资源服务也不会卸载它。</remarks>
    public interface IResourceContentExtensionSession : IDisposable
    {
        /// <summary>返回扩展节点对应的已签密文传输路由。普通节点返回 null。</summary>
        /// <param name="location">目录中待核对的资源位置。</param>
        /// <returns>对应的签名密文制品路由，非扩展节点为 null。</returns>
        string GetCiphertextRoute(IResourceLocation location);
        /// <summary>在 Addressables 初始化完成、版本提交前核对 Provider，并将扩展接到实际使用的目录。</summary>
        /// <param name="officialLocator">官方实际初始化后、已经与预检结果核对的定位器。</param>
        /// <param name="checkUnchanged">由主包提供，供扩展核对固定路由和官方配置是否仍然有效。</param>
        void Attach(IResourceLocator officialLocator, Action checkUnchanged);
        /// <summary>只转换当前扩展拥有的 Catalog 节点。</summary>
        /// <param name="location">官方请求解析的资源位置。</param>
        /// <param name="internalId">成功时为扩展提供的内部标识。返回 false 时主包忽略此值并继续解析。</param>
        /// <returns>已提供该节点的转换结果时为 true，普通节点返回 false。</returns>
        bool TryTransform(IResourceLocation location, out string internalId);
    }

    /// <summary>所选版本的只读文件视图。主包持有验证时的文件及目录句柄。</summary>
    public sealed class ResourceContentFiles
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, (string Path, FileStream Pin)> _files = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IDisposable> _directories = new(StringComparer.OrdinalIgnoreCase);
        private bool _isClosed;

        internal ResourceContentFiles(string settingsPath)
        {
            SettingsPath = settingsPath;
        }

        /// <summary>当前安装内已绑定的 Addressables 启动配置。</summary>
        public string SettingsPath
        {
            get;
        }

        /// <summary>取得本次会话已验证且在本地可读的制品路径。</summary>
        /// <param name="route">签名清单中的精确逻辑路由。</param>
        /// <returns>本轮文件视图持有的本地路径，不会触发下载。</returns>
        /// <exception cref="ResourceException">文件尚未准备、路由不存在或视图已关闭。</exception>
        /// <exception cref="ArgumentNullException">视图打开时传入 null 路由。</exception>
        public string GetPath(string route)
        {
            if (!TryGetPath(route, out var path))
            {
                throw new ResourceException(ResourceError.SourceUnavailable, "The signed route has no verified local file: " + route);
            }
            return path;
        }

        /// <summary>判断当前会话是否已经准备并锁定这个签名制品。</summary>
        /// <param name="route">签名清单中的精确逻辑路由。</param>
        /// <param name="path">成功时为本地文件路径，失败时为 null。</param>
        /// <returns>当前视图持有该文件时为 true，视图已关闭或文件未准备时为 false。</returns>
        /// <exception cref="ArgumentNullException">视图打开时传入 null 路由。</exception>
        public bool TryGetPath(string route, out string path)
        {
            lock (_gate)
            {
                if (!_isClosed && _files.TryGetValue(route, out var entry))
                {
                    path = entry.Path;
                    return true;
                }
                path = null;
                return false;
            }
        }

        internal HashSet<string> SnapshotVerifiedPaths()
        {
            lock (_gate)
            {
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in _files.Values)
                {
                    paths.Add(entry.Path);
                }
                return paths;
            }
        }

        /// <summary>取得独立的只读流，由调用方关闭。</summary>
        /// <param name="route">已验证并准备好的制品路由。</param>
        /// <returns>调用方负责释放的只读流，关闭它不影响会话自身持有的文件。</returns>
        /// <exception cref="ResourceException">无法从当前文件视图取得对应路径。</exception>
        /// <exception cref="ArgumentNullException">视图打开时传入 null 路由。</exception>
        public FileStream OpenRead(string route)
        {
            lock (_gate)
            {
                return ResourceContentFileIO.OpenRead(GetPath(route));
            }
        }

        internal void Pin(ResourceContentArtifact artifact, string path, CancellationToken cancellation)
        {
            lock (_gate)
            {
                if (_isClosed)
                {
                    throw new ObjectDisposedException(nameof(ResourceContentFiles));
                }
                if (_files.ContainsKey(artifact.Route))
                {
                    return;
                }
                string directory = Path.GetDirectoryName(path);
                if (!_directories.ContainsKey(directory))
                {
                    _directories.Add(directory, ResourceContentFileIO.PinDirectory(directory, false));
                }
            }

            var stream = ResourceContentFileIO.OpenRead(path);
            try
            {
                ResourceContentFileIO.RequireIdentity(stream, artifact.Length, artifact.Sha256, cancellation);
                lock (_gate)
                {
                    if (_isClosed)
                    {
                        throw new ObjectDisposedException(nameof(ResourceContentFiles));
                    }
                    if (_files.ContainsKey(artifact.Route))
                    {
                        return;
                    }
                    _files.Add(artifact.Route, (path, stream));
                    stream = null;
                }
            }
            finally
            {
                stream?.Dispose();
            }
        }

        internal void Close()
        {
            lock (_gate)
            {
                if (_isClosed)
                {
                    return;
                }
                _isClosed = true;
                foreach (var file in _files.Values)
                {
                    file.Pin.Dispose();
                }
                _files.Clear();
                foreach (var directory in _directories.Values)
                {
                    directory.Dispose();
                }
                _directories.Clear();
            }
        }
    }

    internal static class ResourceContentFileIO
    {
        private const int BufferBytes = 64 * 1024;
        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint ReadAttributes = 0x80;
        private const uint DeleteAccess = 0x00010000;
        private const uint ShareRead = 1;
        private const uint ShareWrite = 2;
        private const uint ShareDelete = 4;
        private const uint OpenExisting = 3;
        private const uint OpenReparsePoint = 0x00200000;
        private const uint BackupSemantics = 0x02000000;
        private const uint DirectoryFlag = 0x10;
        private const uint ReparsePoint = 0x400;
        private const int FileRenameInfo = 3;
        private const int FileDispositionInfo = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInformation
        {
            internal uint Attributes;
            internal uint CreationLow;
            internal uint CreationHigh;
            internal uint AccessLow;
            internal uint AccessHigh;
            internal uint WriteLow;
            internal uint WriteHigh;
            internal uint VolumeSerial;
            internal uint SizeHigh;
            internal uint SizeLow;
            internal uint Links;
            internal uint FileIndexHigh;
            internal uint FileIndexLow;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref byte deleteFile, uint size);

        [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileRenameInformation(SafeFileHandle file, int informationClass, [In] byte[] information, uint size);

        internal static IDisposable PinDirectory(string path, bool create)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || IntPtr.Size != 8)
            {
                throw new PlatformNotSupportedException("Resource content updates require local Win64 file storage.");
            }
            var full = Path.GetFullPath(path);
            var volume = Path.GetPathRoot(full);
            if (volume.Length != 3 || volume[1] != ':')
            {
                throw new InvalidDataException("Resource content storage must use a local drive.");
            }

            var pins = new DirectoryPins();
            try
            {
                string current = volume;
                pins.Handles.Add(OpenChecked(current, true));
                foreach (string part in full.Substring(volume.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    current = Path.Combine(current, part);
                    if (create && !Directory.Exists(current))
                    {
                        Directory.CreateDirectory(current);
                    }
                    pins.Handles.Add(OpenChecked(current, true));
                }
                return pins;
            }
            catch
            {
                pins.Dispose();
                throw;
            }
        }

        internal static FileStream OpenRead(string path, bool exclusive = false)
        {
            return AsStream(OpenChecked(path, false, GenericRead, exclusive ? 0 : ShareRead), FileAccess.Read);
        }

        internal static FileStream OpenReadWriteStage(string path) =>
            AsStream(OpenChecked(path, false, GenericRead | GenericWrite, 0), FileAccess.ReadWrite);

        internal static FileStream OpenCheckpointRecord(string path, bool writing = false) => writing
            ? AsStream(OpenChecked(path, false, GenericRead | GenericWrite, ShareRead), FileAccess.ReadWrite)
            : AsStream(OpenChecked(path, false, GenericRead, ShareRead | ShareWrite | ShareDelete), FileAccess.Read);

        internal static FileStream OpenReadControlRecord(string path) =>
            AsStream(OpenChecked(path, false, GenericRead, ShareRead | ShareDelete), FileAccess.Read);

        internal static void VerifyAndPublishStage(string stage, string destination, long length, string sha256,
            CancellationToken cancellation, (ulong File, uint Volume, ulong Created)? expectedStage = null)
        {
            using var file = AsStream(OpenChecked(stage, false, GenericRead | DeleteAccess, 0), FileAccess.Read);
            if (expectedStage.HasValue && ReadFileIdentity(file) != expectedStage.Value)
            {
                throw new InvalidDataException("The identity of the staged content changed before publication.");
            }
            RequireIdentity(file, length, sha256, cancellation);
            cancellation.ThrowIfCancellationRequested();
            RenameOpenedStage(file, destination, replace: true);
        }

        internal static (long Length, ulong File, uint Volume, ulong Created, ulong Written) PublishNewStage(
            string stage, string destination, (ulong File, uint Volume, ulong Created) expectedStage)
        {
            using var file = AsStream(OpenChecked(stage, false, GenericRead | DeleteAccess, 0), FileAccess.Read);
            if (ReadFileIdentity(file) != expectedStage)
            {
                throw new InvalidDataException("The identity of the staged record changed before publication.");
            }
            RenameOpenedStage(file, destination, replace: false);
            return ReadFileStamp(file);
        }

        private static void RenameOpenedStage(FileStream file, string destination, bool replace)
        {
            // FILE_RENAME_INFO (Win64)。同一已打开的句柄完成发布。
            byte[] name = Encoding.Unicode.GetBytes(destination);
            var information = new byte[24 + name.Length];
            information[0] = replace ? (byte)1 : (byte)0;
            Buffer.BlockCopy(BitConverter.GetBytes(name.Length), 0, information, 16, sizeof(int));
            Buffer.BlockCopy(name, 0, information, 20, name.Length);

            if (!SetFileRenameInformation(file.SafeFileHandle, FileRenameInfo, information, (uint)information.Length))
            {
                throw new IOException("Could not publish the verified staged file.", new Win32Exception(Marshal.GetLastWin32Error()));
            }
        }

        private static FileStream AsStream(SafeFileHandle file, FileAccess access)
        {
            try
            {
                return new PinnedFile(file, access);
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        internal static (long Length, ulong File, uint Volume, ulong Created, ulong Written) ReadFileStamp(string path)
        {
            // 只读元数据，不请求文件内容访问权，这样在所有者独占文件时也能观察其状态。
            using var file = OpenChecked(path, false, 0, ShareRead | ShareWrite | ShareDelete);
            return ReadFileStamp(file);
        }

        internal static (long Length, ulong File, uint Volume, ulong Created, ulong Written) ReadFileStamp(FileStream file) =>
            ReadFileStamp(file.SafeFileHandle);

        internal static (ulong File, uint Volume, ulong Created) ReadFileIdentity(FileStream file)
        {
            var stamp = ReadFileStamp(file);
            return (stamp.File, stamp.Volume, stamp.Created);
        }

        internal static (ulong File, uint Volume, ulong Created) ReadFileIdentity(string path)
        {
            var stamp = ReadFileStamp(path);
            return (stamp.File, stamp.Volume, stamp.Created);
        }

        private static (long Length, ulong File, uint Volume, ulong Created, ulong Written) ReadFileStamp(SafeFileHandle file)
        {
            if (!GetFileInformationByHandle(file, out var info) || !HasSafeIdentity(info, false))
            {
                throw new IOException("A content file changed identity during inspection.");
            }
            return (checked((long)Combine(info.SizeHigh, info.SizeLow)), Combine(info.FileIndexHigh, info.FileIndexLow),
                info.VolumeSerial, Combine(info.CreationHigh, info.CreationLow), Combine(info.WriteHigh, info.WriteLow));
        }

        private static ulong Combine(uint high, uint low) => ((ulong)high << 32) | low;

        internal static bool IsSharingConflict(IOException error) => (error.HResult & 0xffff) is 32 or 33 ||
            (error.InnerException as Win32Exception)?.NativeErrorCode is 32 or 33;

        internal static bool TryRemoveOwnedFile(string path, Func<FileStream, bool> ownsFile, CancellationToken cancellation)
        {
            try
            {
                using var file = AsStream(OpenChecked(path, false, GenericRead | DeleteAccess, 0), FileAccess.Read);
                if (!ownsFile(file))
                {
                    return false;
                }
                cancellation.ThrowIfCancellationRequested();
                byte delete = 1;
                return SetFileInformationByHandle(file.SafeFileHandle, FileDispositionInfo, ref delete, sizeof(byte)) ||
                    HandleTemporaryRemovalFailure(Marshal.GetLastWin32Error());
            }
            catch (IOException error) when (error is FileNotFoundException or UnsafeContentPathException || IsSharingConflict(error))
            {
                return false;
            }
        }

        private static bool HandleTemporaryRemovalFailure(int code)
        {
            if (code == 2 || code == 3 || code == 32 || code == 33)
            {
                return false;
            }

            throw new IOException("Could not remove a temporary resource content record.", new Win32Exception(code));
        }

        private static SafeFileHandle OpenChecked(string path, bool directory) =>
            OpenChecked(path, directory, directory ? ReadAttributes : GenericRead, directory ? ShareRead | ShareWrite : ShareRead);

        private static SafeFileHandle OpenChecked(string path, bool directory, uint access, uint share)
        {
            var file = CreateFile(path, access, share, IntPtr.Zero, OpenExisting,
                OpenReparsePoint | (directory ? BackupSemantics : 0), IntPtr.Zero);
            if (file.IsInvalid)
            {
                var code = Marshal.GetLastWin32Error();
                file.Dispose();
                if (code == 2 || code == 3)
                {
                    throw new FileNotFoundException("A required content path is missing.", path);
                }
                throw new IOException("Could not lock a resource content path.", new Win32Exception(code));
            }
            if (!GetFileInformationByHandle(file, out var information) || !HasSafeIdentity(information, directory))
            {
                file.Dispose();
                throw new UnsafeContentPathException();
            }
            return file;
        }

        private static bool HasSafeIdentity(FileInformation information, bool directory) =>
            (information.Attributes & ReparsePoint) == 0 &&
            ((information.Attributes & DirectoryFlag) != 0) == directory && (directory || information.Links == 1);

        private sealed class UnsafeContentPathException : IOException
        {
            internal UnsafeContentPathException() : base("A content path has an unsafe file identity.") { }
        }

        internal static void RequireIdentity(FileStream stream, long length, string sha256, CancellationToken cancellation)
        {
            if (stream.Length != length || Hash(stream, cancellation) != sha256)
            {
                throw new InvalidDataException("A content file differs from its signed length or SHA-256.");
            }
            stream.Position = 0;
        }

        internal static string Hash(Stream stream, CancellationToken cancellation = default)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(BufferBytes);
            try
            {
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, count);
                }
                cancellation.ThrowIfCancellationRequested();
                return Hex(hash.GetHashAndReset());
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        internal static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

        private sealed class PinnedFile : FileStream
        {
            private readonly SafeFileHandle _owned;

            internal PinnedFile(SafeFileHandle handle, FileAccess access) : base(handle, access, BufferBytes, false)
            {
                _owned = handle;
            }

            protected override void Dispose(bool disposing)
            {
                try
                {
                    base.Dispose(disposing);
                }
                finally
                {
                    if (disposing)
                    {
                        _owned.Dispose();
                    }
                }
            }
        }

        private sealed class DirectoryPins : IDisposable
        {
            internal List<SafeFileHandle> Handles { get; } = new();

            public void Dispose()
            {
                for (var index = Handles.Count - 1; index >= 0; index--)
                {
                    Handles[index].Dispose();
                }
                Handles.Clear();
            }
        }
    }
}

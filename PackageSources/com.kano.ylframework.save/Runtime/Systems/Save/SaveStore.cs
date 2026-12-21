using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace YLFramework.Save
{
    /// <summary>在显式根目录中独占管理存档槽、对象、主模型和全局设置。自建实例由创建者释放。</summary>
    /// <remarks>
    /// 同一槽的对象读写在队列中串行执行，不同槽可并发，全局设置单独排队。保存对象和全局设置时，调用线程先将数据序列化为快照再排队。
    /// 异步读取和排队后的文件写入在线程池执行。同步读取、修改索引和首次创建默认设置在调用线程执行。
    /// 请使用普通数据对象，转换器须支持并发，不能依赖 Unity API 或重入同一存储实例。
    /// <para>对象和设置保存为裸 JSON，文件名传不带扩展名的基名，最长 200 字符，不能包含路径或非法字符，不能以点或空白结尾。
    /// 索引固定使用版本 2。对象缓存返回原实例，修改和并发访问由调用方负责。</para>
    /// <para>读到备份不会修复主件。覆盖前请显式恢复，清空缓存不会解除写保护。非缺失类 IO 和权限错误直接传播。
    /// 只保证单文件的原子提交，提交后不再将成功改报为取消。备份与路径检查不提供加密或认证。</para>
    /// <para>关闭时拒绝新操作，取消排队并等待已登记的操作退出。关闭后再读写会抛出 <see cref="ObjectDisposedException"/>。</para></remarks>
    public sealed class SaveStore : IDisposable
    {
        /// <summary>唯一受支持的索引格式版本；历史与未来版本均拒绝自动转换。</summary>
        public const int FormatVersion = 2;
        /// <summary>每槽主模型使用的固定文件基名，不包含 JSON 扩展名。</summary>
        public const string ModelFileName = "ArchiveModel";

        // 合法槽号从 0 开始。全局设置和存储维护各用独立队列，不占用任何存档槽。
        private const int GlobalSettingsScope = -1;
        private const int StoreMaintenanceScope = -2;

        private readonly object _lifecycle = new object();
        private readonly object _metadata = new object();
        private readonly object _cacheLock = new object();
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly ConcurrentDictionary<int, SemaphoreSlim> _gates = new ConcurrentDictionary<int, SemaphoreSlim>();
        /// <summary>保存对象原实例及其读取来源，使备份来源在缓存命中后仍可观察。</summary>
        private sealed class CachedObject
        {
            internal string FileName;
            internal object Value;
            internal SaveReadStatus Status;
        }
        private readonly Dictionary<int, Dictionary<string, CachedObject>> _cache = new Dictionary<int, Dictionary<string, CachedObject>>();
        // 按文件保留首次回退使用的类型。对象缓存失效和全局设置读取都不能解除写保护。
        private readonly ConcurrentDictionary<string, Type> _pendingRecoveries = new(StringComparer.Ordinal);
        private readonly FileStream _rootLock;
        private SaveIndex _index;
        private bool _requiresIndexRecovery;
        private bool _hasStartedDisposal;
        private bool _hasFinishedDisposal;
        private int _activeOperationCount;
        /// <summary>经规范化的绝对根目录；索引与对象在 SaveData 下，全局设置在 Setting 下。</summary>
        public string StorageRoot
        {
            get;
        }
        /// <summary>对象与设置共用的序列化配置原引用，不用于索引。并发前完成配置，TypeNameHandling 必须为 None。</summary>
        public JsonSerializerSettings SerializerSettings
        {
            get;
        }
        /// <summary>后续对象与设置写入的 JSON 排版；索引固定缩进，不受此属性影响。</summary>
        public Formatting SerializationFormat
        {
            get; set;
        }
        private string SaveDirectory => Path.Combine(StorageRoot, "SaveData");
        private string SettingDirectory => Path.Combine(StorageRoot, "Setting");
        private string IndexPath => Path.Combine(SaveDirectory, "SaveSystemData.json");

        /// <summary>独占根目录锁文件并加载索引；孤立存档、索引损坏无有效备份或版本不符时拒绝打开。</summary>
        /// <param name="rootPath">显式存储根目录，不能为文件系统根或穿越已有链接。</param>
        /// <param name="settings">对象与设置使用的配置；null 创建独立默认配置。</param>
        /// <param name="formatting">对象与设置写入时的 JSON 排版。</param>
        /// <remarks>主件缺失或无法反序列化时尝试备份。读到备份后需显式恢复再修改索引或保存槽对象。
        /// 选定文件后才校验版本、槽号与当前选择，校验失败不再切换文件。构造失败会释放已取得的根锁。</remarks>
        /// <exception cref="ArgumentException">路径为空白或指向文件系统根目录。</exception>
        /// <exception cref="IOException">路径经过链接、根锁已被占用或发生其他文件访问错误。</exception>
        /// <exception cref="InvalidDataException">没有有效索引却存在存档内容，或索引结构不合法。</exception>
        /// <exception cref="SaveVersionException">索引版本与 <see cref="FormatVersion"/> 不一致。</exception>
        public SaveStore(string rootPath, JsonSerializerSettings settings = null, Formatting formatting = Formatting.Indented)
        {
            StorageRoot = SaveFileIO.NormalizeRoot(rootPath);
            SerializerSettings = settings ?? new JsonSerializerSettings();
            SerializationFormat = formatting;
            Directory.CreateDirectory(StorageRoot);
            var lockPath = SafePath(Path.Combine(StorageRoot, ".yl-save.lock"));
            _rootLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            try
            {
                var status = SaveFileIO.ReadJson<SaveIndex>(SafePath(IndexPath), null, out _index, out var error);
                if (status == SaveReadStatus.Failed)
                {
                    throw new InvalidDataException("Cannot read save index: " + error);
                }

                if (status == SaveReadStatus.Missing)
                {
                    if (Directory.Exists(SaveDirectory) && Directory.EnumerateFileSystemEntries(SaveDirectory).Any())
                    {
                        throw new InvalidDataException("Save files exist without an index; refusing to create an empty index.");
                    }

                    _index = new SaveIndex();
                }
                _index.Validate();
                _requiresIndexRecovery = status == SaveReadStatus.RecoveredFromBackup;
                foreach (var item in _index.SaveItemDict.Values)
                {
                    RefreshSaveTime(item);
                }
            }
            catch
            {
                _rootLock.Dispose();
                _shutdown.Dispose();
                throw;
            }
        }

        /// <summary>索引持久化的当前槽号；null 表示未选择，设置不存在的槽号会抛出异常。</summary>
        /// <exception cref="KeyNotFoundException">指定槽号未登记。</exception>
        /// <exception cref="SaveRecoveryRequiredException">须先显式恢复索引。</exception>
        public int? CurrentSaveId
        {
            get => ReadIndex(index => index.CurrentSaveId);
            set => Execute(StoreMaintenanceScope, token =>
            {
                lock (_metadata)
                {
                    if (value.HasValue && !_index.SaveItemDict.ContainsKey(value.Value))
                    {
                        throw new KeyNotFoundException("Unknown save slot: " + value);
                    }

                    var next = _index.Copy();
                    next.CurrentSaveId = value;
                    WriteIndex(next, token);
                }
                return true;
            });
        }

        /// <summary>取得各槽元数据的独立快照，未规定排序。</summary>
        /// <returns>每个已登记槽的元数据副本组成的新列表。没有槽时返回空列表。</returns>
        public List<SaveItem> GetAllSaveItems() =>
            ReadIndex(index => index.SaveItemDict.Values.Select(item => item.Copy()).ToList());
        /// <summary>仅查询索引是否包含槽号，不检查槽目录或对象文件是否存在。</summary>
        /// <param name="id">待查询的槽号。</param>
        /// <returns>索引中登记过该槽号时返回 true。</returns>
        public bool HasSaveItem(int id) => ReadIndex(index => index.SaveItemDict.ContainsKey(id));
        /// <summary>取得槽元数据的独立快照，不存在时返回 null。</summary>
        /// <param name="id">待查询的槽号。</param>
        /// <returns>仅供读取或编辑草稿的副本，未登记时返回 null。</returns>
        public SaveItem GetSaveItem(int id) =>
            ReadIndex(index => index.SaveItemDict.TryGetValue(id, out var item) ? item.Copy() : null);
        /// <summary>当前索引是否来自备份，必须先显式恢复才能继续修改索引或保存对象。</summary>
        public bool IndexNeedsRecovery => ReadIndex(_ => _requiresIndexRecovery);
        /// <summary>阻塞等待新建空槽及索引提交，不创建主模型或自动选中该槽。</summary>
        /// <param name="id">指定的非负槽号；null 从 0 起选择索引与磁盘上都未占用的槽号。</param>
        /// <returns>新槽元数据的独立副本。</returns>
        /// <exception cref="ArgumentOutOfRangeException">指定槽号为负。</exception>
        /// <exception cref="SaveRecoveryRequiredException">须先显式恢复索引。</exception>
        /// <exception cref="IOException">槽号已登记，或磁盘上的同号路径已被占用。</exception>
        public SaveItem CreateSaveItem(int? id = null) => CreateSaveItemAsync(id).GetAwaiter().GetResult();
        /// <summary>串行提交新空槽元数据，拒绝覆盖已登记或磁盘上已有的同号路径。</summary>
        /// <param name="id">指定的非负槽号；null 自动选择未占用槽号。</param>
        /// <param name="cancellationToken">调用方取消信号，与引擎关闭信号共同限制提交前操作。</param>
        /// <returns>完成后得到新槽元数据副本，不选中该槽，也不创建主模型。</returns>
        /// <exception cref="ArgumentOutOfRangeException">指定槽号为负。</exception>
        /// <exception cref="SaveRecoveryRequiredException">须先显式恢复索引。</exception>
        /// <exception cref="IOException">槽号已登记，或磁盘上的同号路径已被占用。</exception>
        /// <exception cref="OperationCanceledException">调用时已请求取消，或排队、提交前观察到取消。</exception>
        public Task<SaveItem> CreateSaveItemAsync(int? id = null, CancellationToken cancellationToken = default)
            => ExecuteAsync(StoreMaintenanceScope, token => CreateSlot(id, null, null, token), cancellationToken);

        /// <summary>分配槽号并提交索引，可先落地模型目录；索引失败时将已移动的模型目录移回暂存位置。</summary>
        private SaveItem CreateSlot(int? requestedId, object model, string json, CancellationToken token)
        {
            lock (_metadata)
            {
                EnsureIndexWritable();
                var id = requestedId ?? 0;
                if (id < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(requestedId));
                }

                if (!requestedId.HasValue)
                {
                    while (_index.SaveItemDict.ContainsKey(id) || Directory.Exists(SlotPath(id)) || File.Exists(SlotPath(id)))
                    {
                        id = checked(id + 1);
                    }
                }

                if (_index.SaveItemDict.ContainsKey(id) || Directory.Exists(SlotPath(id)) || File.Exists(SlotPath(id)))
                {
                    throw new IOException("Save slot already exists; no overwrite is allowed: " + id);
                }

                var item = new SaveItem(id, DateTime.Now);
                var next = _index.Copy();
                next.SaveItemDict.Add(id, item);
                string staging = null;
                var moved = false;
                try
                {
                    if (json != null)
                    {
                        staging = SafePath(Path.Combine(SaveDirectory, ".creating-" + Guid.NewGuid().ToString("N")));
                        SaveFileIO.WriteTextAtomic(Path.Combine(staging, ModelFileName + ".json"), json, token,
                            overwrite: false);
                        token.ThrowIfCancellationRequested();
                        Directory.Move(staging, SlotPath(id));
                        moved = true;
                    }
                    WriteIndex(next, token);
                }
                catch
                {
                    // 失败模型文件保留在独立 staging，既不占用正式槽，也不销毁诊断样本。
                    if (moved)
                    {
                        Directory.Move(SlotPath(id), staging);
                    }

                    throw;
                }
                if (model != null)
                {
                    SetCache(id, ModelFileName, model);
                }

                return item.Copy();
            }
        }

        /// <summary>持久化槽显示名称，不存在时返回 false；写入失败向外抛出且不先改内存。</summary>
        /// <param name="id">待修改的槽号。</param>
        /// <param name="name">新的显示名称，允许为 null。</param>
        /// <returns>索引已提交时为 true，未登记时为 false。先前取得的快照不会更新。</returns>
        /// <exception cref="SaveRecoveryRequiredException">须先显式恢复索引。</exception>
        public bool RenameSaveItem(int id, string name) => ChangeItem(id, item => item.Rename(name));
        /// <summary>持久化槽备注，不存在时返回 false；写入失败向外抛出。</summary>
        /// <param name="id">待修改的槽号。</param>
        /// <param name="note">新的备注，允许为 null。</param>
        /// <returns>备注已提交时为 true，未登记时为 false。先前取得的快照不会更新。</returns>
        /// <exception cref="SaveRecoveryRequiredException">须先显式恢复索引。</exception>
        public bool SetSaveItemNote(int id, string note) => ChangeItem(id, item => item.SetNote(note));
        /// <summary>只替换目标条目的副本，索引成功写入后才发布。</summary>
        private bool ChangeItem(int id, Action<SaveItem> change)
        {
            return Execute(id, token =>
            {
                lock (_metadata)
                {
                    if (!_index.SaveItemDict.TryGetValue(id, out var original))
                    {
                        return false;
                    }

                    var modified = original.Copy();
                    change(modified);
                    var next = _index.Copy();
                    next.SaveItemDict[id] = modified;
                    WriteIndex(next, token);
                    return true;
                }
            });
        }

        /// <summary>删除是显式软删除，目录留在 SaveData/.deleted-*；索引失败时回滚目录，不递归销毁未知内容。</summary>
        /// <param name="id">待删除的槽号；索引中不存在时不执行删除。</param>
        /// <exception cref="SaveRecoveryRequiredException">须先显式恢复索引。</exception>
        public void DeleteSaveItem(int id) => DeleteSaveItemAsync(id).GetAwaiter().GetResult();
        /// <summary>先隔离槽目录再提交索引删除，成功后清除该槽缓存和匹配的当前选择。</summary>
        /// <param name="id">待删除的槽号；不存在时正常结束。</param>
        /// <param name="cancellationToken">提交索引前可请求取消；失败时尝试将目录移回原位置。</param>
        /// <returns>已完成软删除或发现槽未登记时结束的任务。不会擦除被隔离的目录。</returns>
        /// <exception cref="SaveRecoveryRequiredException">须先显式恢复索引。</exception>
        /// <exception cref="OperationCanceledException">调用时已请求取消，或排队、提交前观察到取消。</exception>
        public Task DeleteSaveItemAsync(int id, CancellationToken cancellationToken = default)
        {
            return ExecuteAsync(id, token =>
            {
                lock (_metadata)
                {
                    if (!_index.SaveItemDict.ContainsKey(id))
                    {
                        return false;
                    }

                    EnsureIndexWritable();
                    var path = SlotPath(id);
                    var tomb = SafePath(Path.Combine(SaveDirectory, ".deleted-" + id + "-" + Guid.NewGuid().ToString("N")));
                    var moved = Directory.Exists(path);
                    if (moved)
                    {
                        Directory.Move(path, tomb);
                    }

                    var next = _index.Copy();
                    next.SaveItemDict.Remove(id);
                    if (next.CurrentSaveId == id)
                    {
                        next.CurrentSaveId = null;
                    }

                    try
                    {
                        WriteIndex(next, token);
                    }
                    catch
                    {
                        if (moved)
                        {
                            Directory.Move(tomb, path);
                        }
                        throw;
                    }
                    ForgetRecoveryDirectory(path);
                    lock (_cacheLock)
                    {
                        _cache.Remove(id);
                    }

                    return true;
                }
            }, cancellationToken);
        }

        /// <summary>逐槽执行软删除；不是整批事务，中途失败时保留此前已完成的删除。</summary>
        public void DeleteAllSaveItems()
        {
            foreach (var item in GetAllSaveItems())
            {
                DeleteSaveItem(item.SaveId);
            }
        }

        /// <summary>阻塞等待对象 JSON 提交，成功后将传入原实例放入该槽缓存。</summary>
        /// <param name="value">要保存的非 null 对象。</param>
        /// <param name="name">不含扩展名的合法文件名。</param>
        /// <param name="slotId">已登记的槽号；省略时使用当前槽，未选择则抛出异常。</param>
        /// <exception cref="ArgumentNullException">保存对象为 null。</exception>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="InvalidOperationException">没有指定槽号，也没有选中当前槽。</exception>
        /// <exception cref="KeyNotFoundException">指定槽号未登记。</exception>
        /// <exception cref="SaveRecoveryRequiredException">索引或目标对象需要显式恢复。</exception>
        public void SaveObject(object value, string name, int? slotId = null) =>
            SaveObjectAsync(value, name, slotId).GetAwaiter().GetResult();
        /// <summary>调用线程序列化后排入同槽 IO，拒绝覆盖需要恢复的主件，提交后才更新缓存与内存保存时间。</summary>
        /// <param name="value">要保存的非 null 对象；缓存保留此原实例，而非 JSON 反序列化副本。</param>
        /// <param name="name">不含扩展名的合法文件名。</param>
        /// <param name="slotId">已登记且允许写入的槽号；省略时在序列化和排队前确定当前槽。</param>
        /// <param name="cancellationToken">提交前取消信号，提交成功后不再改报取消。</param>
        /// <returns>表示文件已提交且缓存已更新的任务。名称、预取消、选择和快照序列化错误会在返回任务前抛出，槽登记和写入失败通过任务报告。</returns>
        /// <exception cref="ArgumentNullException">保存对象为 null。</exception>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="InvalidOperationException">没有指定槽号，也没有选中当前槽。</exception>
        /// <exception cref="KeyNotFoundException">指定槽号未登记。</exception>
        /// <exception cref="SaveRecoveryRequiredException">索引或目标对象需要显式恢复。</exception>
        /// <exception cref="OperationCanceledException">调用时已请求取消，或排队、提交前观察到取消。</exception>
        public Task SaveObjectAsync(object value, string name, int? slotId = null, CancellationToken cancellationToken = default)
        {
            ValidateName(name);
            cancellationToken.ThrowIfCancellationRequested();
            int id = ResolveSlot(slotId);
            var json = Serialize(value);
            return ExecuteAsync(id, token =>
            {
                RequireSlot(id, writing: true);
                var path = ObjectPath(id, name);
                RequireWritableData(path, value.GetType());
                var savedAt = DateTime.Now;
                SaveFileIO.WriteTextAtomic(path, json, token);
                SetCache(id, name, value);
                lock (_metadata)
                {
                    _index.SaveItemDict[id].UpdateSaveTime(savedAt);
                }

                return true;
            }, cancellationToken);
        }

        /// <summary>在调用线程读取对象，连同来源和缓存命中标记返回，不自动修复备份读取的主件。</summary>
        /// <typeparam name="T">目标引用类型。</typeparam>
        /// <param name="name">不含扩展名的合法文件名。</param>
        /// <param name="slotId">已登记的槽号；省略时使用当前槽，未选择则抛出异常。</param>
        /// <returns>同名缓存中的原实例或读盘结果，保留备份来源。主备均缺失时状态为 Missing，值为 null。</returns>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="KeyNotFoundException">指定槽号未登记。</exception>
        /// <exception cref="InvalidOperationException">未指定槽号且没有当前槽，或缓存对象类型不匹配。</exception>
        /// <exception cref="InvalidDataException">没有可用的主文件或备份，且至少一份内容无效。</exception>
        public SaveReadResult<T> ReadObject<T>(string name, int? slotId = null) where T : class
        {
            ValidateName(name);
            int id = ResolveSlot(slotId);
            return Execute(id, token => ReadObjectCore<T>(name, id, token));
        }
        /// <summary>按槽串行读取对象与来源信息；未命中缓存时在工作线程执行反序列化。</summary>
        /// <typeparam name="T">目标引用类型。</typeparam>
        /// <param name="name">不含扩展名的合法文件名。</param>
        /// <param name="slotId">已登记的槽号；省略时使用当前槽，未选择则抛出异常。</param>
        /// <param name="cancellationToken">排队及读取前后检查的取消信号，不中断已进入的同步文件读取。</param>
        /// <returns>完成后得到对象及来源，主备均缺失时值为 null。文件名及当前槽选择在返回任务前检查，未登记和读盘错误通过任务报告。</returns>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="KeyNotFoundException">指定槽号未登记。</exception>
        /// <exception cref="InvalidOperationException">未指定槽号且没有当前槽，或缓存对象类型不匹配。</exception>
        /// <exception cref="InvalidDataException">没有可用的主文件或备份，且至少一份内容无效。</exception>
        /// <exception cref="OperationCanceledException">等待或读取期间观察到取消。</exception>
        public Task<SaveReadResult<T>> ReadObjectAsync<T>(string name, int? slotId = null,
            CancellationToken cancellationToken = default) where T : class
        {
            ValidateName(name);
            int id = ResolveSlot(slotId);
            return ExecuteAsync(id, token => ReadObjectCore<T>(name, id, token), cancellationToken);
        }
        /// <summary>优先检查同槽同名缓存及类型，磁盘读取完成且未取消后才发布新缓存。</summary>
        private SaveReadResult<T> ReadObjectCore<T>(string name, int id, CancellationToken token) where T : class
        {
            RequireSlot(id);
            token.ThrowIfCancellationRequested();
            lock (_cacheLock)
            {
                // 写入、删除和恢复仍在同一个忽略大小写的缓存槽中失效。拼写不同时让文件系统决定是否为同一文件。
                if (_cache.TryGetValue(id, out var objects) && objects.TryGetValue(name, out var cached) &&
                    string.Equals(cached.FileName, name, StringComparison.Ordinal))
                {
                    if (cached.Value is T typed)
                    {
                        return new SaveReadResult<T>(typed, cached.Status, isCached: true);
                    }

                    throw new InvalidOperationException("Cached save type does not match requested type: " + name);
                }
            }
            var result = ReadFile<T>(ObjectPath(id, name));
            token.ThrowIfCancellationRequested();
            if (result.Value != null)
            {
                SetCache(id, name, result.Value, result.Status);
            }

            return result;
        }

        /// <summary>查询已登记槽中的主文件是否存在，不查缓存、备份或内容有效性。</summary>
        /// <param name="name">不含扩展名的合法文件名。</param>
        /// <param name="slotId">显式槽号或当前槽；未登记时返回 false。</param>
        /// <returns>已登记且主文件存在时为 true。只有备份时也返回 false。</returns>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="InvalidOperationException">没有指定槽号，也没有选中当前槽。</exception>
        public bool HasObject(string name, int? slotId = null)
        {
            ValidateName(name);
            int id = ResolveSlot(slotId);
            return Execute(id, _ => HasSaveItem(id) && File.Exists(ObjectPath(id, name)));
        }
        /// <summary>按 Ordinal 排序列出槽目录下的 JSON 主文件基名，不包含备份与软删除文件。</summary>
        /// <param name="slotId">显式槽号或当前槽；槽或目录不存在时返回空列表。</param>
        /// <returns>按名称排序的新列表。未登记或没有主文件时返回空列表。</returns>
        /// <exception cref="InvalidOperationException">没有指定槽号，也没有选中当前槽。</exception>
        public List<string> GetObjectNames(int? slotId = null)
        {
            int id = ResolveSlot(slotId);
            return Execute(id, _ =>
            {
                if (!HasSaveItem(id) || !Directory.Exists(SlotPath(id)))
                {
                    return new List<string>();
                }

                return Directory.GetFiles(SlotPath(id), "*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n, StringComparer.Ordinal).ToList();
            });
        }

        /// <summary>软删除对象主件与备份并清除缓存，返回删除前主件是否存在；移动失败时尝试回滚已移动文件。</summary>
        /// <param name="name">不含扩展名的合法文件名。</param>
        /// <param name="id">所属槽号；未登记时返回 false。</param>
        /// <returns>删除前主文件存在才返回 true。即使只有备份也会将其移走并返回 false。</returns>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        public bool DeleteObject(string name, int id)
        {
            ValidateName(name);
            return Execute(id, token =>
            {
                if (!HasSaveItem(id))
                {
                    return false;
                }

                var path = ObjectPath(id, name);
                var existed = File.Exists(path);
                string recoveryKey = _pendingRecoveries.IsEmpty ? null : RecoveryKey(path);
                // 备份先移走；失败不能让后续读取复活已删除对象。所有原件仍可在 tomb 中找回。
                var suffix = ".deleted-" + Guid.NewGuid().ToString("N");
                var files = new[] { path + ".bak", path };
                var moved = new List<string>();
                try
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var file in files)
                    {
                        if (File.Exists(SafePath(file)))
                        {
                            File.Move(file, file + suffix);
                            moved.Add(file);
                        }
                    }
                }
                catch
                {
                    foreach (var file in moved.AsEnumerable().Reverse())
                    {
                        File.Move(file + suffix, file);
                    }
                    throw;
                }
                lock (_cacheLock)
                {
                    if (_cache.TryGetValue(id, out var objects))
                    {
                        objects.Remove(name);
                    }
                }

                if (recoveryKey != null)
                {
                    _pendingRecoveries.TryRemove(recoveryKey, out _);
                }
                return existed;
            });
        }

        /// <summary>阻塞等待全局设置 JSON 提交，不使用对象槽或对象缓存。</summary>
        /// <param name="value">要保存的非 null 设置对象。</param>
        /// <param name="name">不含扩展名的合法设置文件名。</param>
        /// <exception cref="ArgumentNullException">设置对象为 null。</exception>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="SaveRecoveryRequiredException">设置文件需要显式恢复。</exception>
        public void SaveGlobalSetting(object value, string name) => SaveGlobalSettingAsync(value, name).GetAwaiter().GetResult();
        /// <summary>在调用线程捕获设置 JSON 后串行写入设置目录，拒绝覆盖需要恢复的内容。</summary>
        /// <param name="value">要保存的非 null 设置对象。</param>
        /// <param name="name">不含扩展名的合法设置文件名。</param>
        /// <param name="cancellationToken">排队与提交前取消信号。</param>
        /// <returns>表示设置文件提交完成的任务。名称、预取消和序列化错误在返回任务前抛出，磁盘写入失败通过任务报告。</returns>
        /// <exception cref="ArgumentNullException">设置对象为 null。</exception>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="SaveRecoveryRequiredException">设置文件需要显式恢复。</exception>
        /// <exception cref="OperationCanceledException">调用时已请求取消，或排队、提交前观察到取消。</exception>
        public Task SaveGlobalSettingAsync(object value, string name, CancellationToken cancellationToken = default)
        {
            ValidateName(name);
            cancellationToken.ThrowIfCancellationRequested();
            var json = Serialize(value);
            return ExecuteAsync(GlobalSettingsScope, token =>
            {
                var path = SettingPath(name);
                RequireWritableData(path, value.GetType());
                SaveFileIO.WriteTextAtomic(path, json, token);
                return true;
            }, cancellationToken);
        }

        /// <summary>同步读取设置，仅主备均缺失时创建并保存默认实例；损坏或 IO 失败不覆盖为默认值。</summary>
        /// <typeparam name="T">可无参创建的设置引用类型。</typeparam>
        /// <param name="name">不含扩展名的合法设置文件名。</param>
        /// <returns>主文件或备份中的设置，或成功保存的新默认实例。需要区分来源时使用 <see cref="ReadGlobalSetting{T}"/>。</returns>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="InvalidDataException">没有可用的主文件或备份，且至少一份内容无效。</exception>
        /// <exception cref="SaveRecoveryRequiredException">生成默认值前发现此设置仍受恢复保护。</exception>
        public T LoadGlobalSetting<T>(string name) where T : class, new()
        {
            ValidateName(name);
            return Execute(GlobalSettingsScope, token =>
            {
                var path = SettingPath(name);
                var value = ReadValue<T>(path);
                if (value != null)
                {
                    return value;
                }

                RequireWritableData(path, typeof(T));
                value = new T();
                SaveFileIO.WriteTextAtomic(path, Serialize(value), token, overwrite: false);
                return value;
            });
        }
        /// <summary>读取已有设置，主备均缺失时返回 false，不创建默认值；内容或 IO 失败仍抛出。</summary>
        /// <typeparam name="T">目标设置引用类型。</typeparam>
        /// <param name="value">读取结果；缺失时为 null。</param>
        /// <param name="name">不含扩展名的合法设置文件名。</param>
        /// <returns>成功读取主件或备份时为 true，仅在主备都缺失时为 false。</returns>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="InvalidDataException">没有可用的主文件或备份，且至少一份内容无效。</exception>
        public bool TryLoadGlobalSetting<T>(out T value, string name) where T : class
        {
            ValidateName(name);
            value = Execute(GlobalSettingsScope, _ => ReadValue<T>(SettingPath(name)));
            return value != null;
        }
        /// <summary>同步读取设置及主件或备份来源，不使用缓存，不创建默认值或自动修盘。</summary>
        /// <typeparam name="T">目标设置引用类型。</typeparam>
        /// <param name="name">不含扩展名的合法设置文件名。</param>
        /// <returns>包含主件或备份来源的读盘结果。主备均缺失时状态为 Missing，值为 null。</returns>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="InvalidDataException">没有可用的主文件或备份，且至少一份内容无效。</exception>
        public SaveReadResult<T> ReadGlobalSetting<T>(string name) where T : class
        {
            ValidateName(name);
            return Execute(GlobalSettingsScope, _ => ReadFile<T>(SettingPath(name)));
        }

        /// <summary>将整个设置目录移到根目录下的独立软删除位置，不递归清理其中内容。</summary>
        public void DeleteAllSetting()
        {
            Execute(GlobalSettingsScope, token =>
            {
                token.ThrowIfCancellationRequested();
                if (Directory.Exists(SafePath(SettingDirectory)))
                {
                    Directory.Move(SettingDirectory, SafePath(Path.Combine(StorageRoot, ".deleted-settings-" + Guid.NewGuid().ToString("N"))));
                }
                ForgetRecoveryDirectory(SettingDirectory);

                return true;
            });
        }

        /// <summary>显式恢复对象备份并移除该对象缓存；原 .bak 保持不变，已有主件另存后返回其路径。</summary>
        /// <param name="name">不含扩展名的合法对象文件名。</param>
        /// <param name="id">必须已登记的槽号。</param>
        /// <returns>原主件保留路径；主件原本不存在时为 null。</returns>
        /// <remarks>本实例曾回退到备份时沿用首次回退的读取类型，否则只校验 JSON 结构。要验证业务类型请用泛型重载。</remarks>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="KeyNotFoundException">指定槽号未登记。</exception>
        /// <exception cref="InvalidDataException">备份缺失或未通过读取校验。</exception>
        public string RestoreObjectBackup(string name, int id) => RestoreObject(name, id, null);

        /// <summary>使用当前 Store 的序列化配置校验指定类型，成功后才恢复对象备份。</summary>
        /// <typeparam name="T">期望反序列化的对象类型，须与本实例记录的首次回退类型相同。</typeparam>
        /// <param name="name">不含扩展名的对象文件名。</param>
        /// <param name="id">已登记的目标槽号。</param>
        /// <returns>另存原主件的路径，原主件不存在时为 null。成功后清除该对象缓存并保留备份。</returns>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="KeyNotFoundException">指定槽号未登记。</exception>
        /// <exception cref="InvalidDataException">备份缺失或未通过读取校验。</exception>
        /// <exception cref="InvalidOperationException">指定类型与首次回退类型不同。</exception>
        public string RestoreObjectBackup<T>(string name, int id) where T : class =>
            RestoreObject(name, id, typeof(T));

        private string RestoreObject(string name, int id, Type type)
        {
            ValidateName(name);
            return Execute(id, token =>
            {
                RequireSlot(id);
                var preserved = RestoreData(ObjectPath(id, name), type, token);
                lock (_cacheLock)
                {
                    if (_cache.TryGetValue(id, out var objects))
                    {
                        objects.Remove(name);
                    }
                }

                return preserved;
            });
        }
        /// <summary>显式用有效备份替换设置主件，保留原备份及已有主件。</summary>
        /// <param name="name">不含扩展名的合法设置文件名。</param>
        /// <returns>原主件保留路径；主件原本不存在时为 null。</returns>
        /// <remarks>存在回退记录时按首次回退的读取类型验证，否则只校验 JSON 结构。</remarks>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="InvalidDataException">备份缺失或未通过读取校验。</exception>
        public string RestoreSettingBackup(string name) => RestoreSetting(name, null);

        /// <summary>使用当前 Store 的序列化配置校验指定类型，成功后才恢复全局设置备份。</summary>
        /// <typeparam name="T">用于验证备份的设置类型，须与本实例记录的首次回退类型相同。</typeparam>
        /// <param name="name">不含扩展名的设置文件名。</param>
        /// <returns>另存原主件的路径，主件不存在时为 null。原备份不变。</returns>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="InvalidDataException">备份缺失或未通过读取校验。</exception>
        /// <exception cref="InvalidOperationException">指定类型与首次回退类型不同。</exception>
        public string RestoreSettingBackup<T>(string name) where T : class => RestoreSetting(name, typeof(T));

        private string RestoreSetting(string name, Type type)
        {
            ValidateName(name);
            return Execute(GlobalSettingsScope, token => RestoreData(SettingPath(name), type, token));
        }

        /// <summary>仅在备份索引读取模式下恢复索引，提交后替换内存索引、解除恢复限制并清空对象缓存。</summary>
        /// <returns>原索引主件保留路径；主件原本不存在时为 null。</returns>
        /// <exception cref="InvalidOperationException">当前索引未从备份读取，不能借此回滚健康索引。</exception>
        /// <exception cref="InvalidDataException">备份缺失或未通过读取校验。</exception>
        /// <exception cref="SaveVersionException">备份索引版本不受支持。</exception>
        public string RestoreIndexBackup()
        {
            return Execute(StoreMaintenanceScope, token =>
            {
                lock (_metadata)
                {
                    if (!_requiresIndexRecovery)
                    {
                        throw new InvalidOperationException("Reopen a damaged index in backup-read mode before restoring it; an active healthy index cannot be rolled back.");
                    }

                    SaveIndex restored = null;
                    var preserved = SaveFileIO.RestoreBackup(SafePath(IndexPath), typeof(SaveIndex), null, token, value =>
                    {
                        var index = (SaveIndex)value;
                        index.Validate();
                        foreach (var item in index.SaveItemDict.Values)
                        {
                            RefreshSaveTime(item);
                        }

                        restored = index;
                    });
                    _index = restored;
                    _requiresIndexRecovery = false;
                    lock (_cacheLock)
                    {
                        _cache.Clear();
                    }

                    return preserved;
                }
            });
        }

        /// <summary>阻塞等待创建主模型及其新槽，拒绝覆盖已有槽，返回缓存持有的模型原实例。</summary>
        /// <typeparam name="T">可无参创建并能保留所赋 Id 的普通主模型类型。</typeparam>
        /// <param name="id">新模型与新槽共同使用的非负槽号。</param>
        /// <returns>缓存持有的新模型实例，不自动改变当前槽。</returns>
        /// <exception cref="ArgumentException">槽号为负，或模型未保留指定的 Id。</exception>
        /// <exception cref="SaveRecoveryRequiredException">须先显式恢复索引。</exception>
        /// <exception cref="IOException">槽号已登记，或磁盘上的同号路径已被占用。</exception>
        public T CreateModel<T>(int id) where T : class, ISaveModel, new() => CreateModelAsync<T>(id).GetAwaiter().GetResult();
        /// <summary>在调用线程创建并序列化主模型，再异步提交模型目录及新槽索引。</summary>
        /// <typeparam name="T">可无参创建并能保留所赋 Id 的普通主模型类型。</typeparam>
        /// <param name="id">新模型与新槽共同使用的非负槽号。</param>
        /// <param name="cancellationToken">创建前及提交前检查的取消信号。</param>
        /// <returns>提交完成后得到缓存持有的新模型。构造、Id 检查及序列化在返回任务前执行，槽冲突和磁盘错误通过任务报告。</returns>
        /// <exception cref="ArgumentException">槽号为负，或模型未保留指定的 Id。</exception>
        /// <exception cref="SaveRecoveryRequiredException">须先显式恢复索引。</exception>
        /// <exception cref="IOException">槽号已登记，或磁盘上的同号路径已被占用。</exception>
        /// <exception cref="OperationCanceledException">调用时已请求取消，或排队、提交前观察到取消。</exception>
        public Task<T> CreateModelAsync<T>(int id, CancellationToken cancellationToken = default) where T : class, ISaveModel, new()
        {
            cancellationToken.ThrowIfCancellationRequested();
            var model = new T { Id = id };
            if (id < 0 || model.Id != id)
            {
                throw new ArgumentException("Model Id must match a non-negative slot id.");
            }

            var json = Serialize(model);
            return ExecuteAsync(id, cancellation =>
            {
                CreateSlot(id, model, json, cancellation);
                return model;
            }, cancellationToken);
        }
        /// <summary>按模型 Id 保存到既有槽的固定主模型文件，不隐式新建槽。</summary>
        /// <typeparam name="T">实现槽身份契约的主模型类型。</typeparam>
        /// <param name="model">待保存的非 null 主模型。</param>
        /// <exception cref="ArgumentNullException">模型为 null。</exception>
        /// <exception cref="KeyNotFoundException">模型 Id 对应的槽尚未登记。</exception>
        /// <exception cref="SaveRecoveryRequiredException">索引或主模型文件需要显式恢复。</exception>
        public void SaveModel<T>(T model) where T : class, ISaveModel
        {
            if (model == null)
            {
                throw new ArgumentNullException(nameof(model));
            }
            SaveObject(model, ModelFileName, model.Id);
        }
        /// <summary>捕获模型 JSON 后异步保存到其 Id 对应的既有槽，复用对象写入与缓存契约。</summary>
        /// <typeparam name="T">实现槽身份契约的主模型类型。</typeparam>
        /// <param name="model">待保存的非 null 主模型。</param>
        /// <param name="cancellationToken">排队与提交前取消信号。</param>
        /// <returns>主模型文件及同槽缓存更新完成的任务。空模型、预取消与快照序列化错误在返回任务前抛出。</returns>
        /// <exception cref="ArgumentNullException">模型为 null。</exception>
        /// <exception cref="KeyNotFoundException">模型 Id 对应的槽尚未登记。</exception>
        /// <exception cref="SaveRecoveryRequiredException">索引或主模型文件需要显式恢复。</exception>
        /// <exception cref="OperationCanceledException">调用时已请求取消，或排队、提交前观察到取消。</exception>
        public Task SaveModelAsync<T>(T model, CancellationToken cancellationToken = default) where T : class, ISaveModel
        {
            if (model == null)
            {
                throw new ArgumentNullException(nameof(model));
            }
            return SaveObjectAsync(model, ModelFileName, model.Id, cancellationToken);
        }
        /// <summary>读取主模型并校验槽号，保留对象读取的来源、缓存标记和缺失状态。</summary>
        /// <typeparam name="T">实现槽身份契约的主模型类型。</typeparam>
        /// <param name="slotId">显式槽号，省略时使用当前槽。</param>
        /// <returns>模型与来源信息。已登记槽没有主模型和备份时为 Missing，缓存命中时也会校验 Id。</returns>
        /// <exception cref="InvalidOperationException">未指定也未选中槽，或缓存实例的类型不匹配。</exception>
        /// <exception cref="KeyNotFoundException">指定槽号未登记。</exception>
        /// <exception cref="InvalidDataException">模型文件和备份均不可用且并非都缺失，或模型 Id 与槽号不同。</exception>
        public SaveReadResult<T> ReadModel<T>(int? slotId = null) where T : class, ISaveModel
        {
            int id = ResolveSlot(slotId);
            return ValidateModel(ReadObject<T>(ModelFileName, id), id);
        }

        /// <summary>在排队前确定存档槽号，异步读取主模型并校验其 Id 是否与槽号一致。</summary>
        /// <typeparam name="T">实现槽身份契约的主模型类型。</typeparam>
        /// <param name="slotId">目标槽号，省略时在调用开始时确定当前槽。</param>
        /// <param name="cancellationToken">排队和读盘期间的取消信号，不强行中断已开始的文件读取。</param>
        /// <returns>等待后得到主模型及读取来源。已登记的槽内同时缺少主文件和备份时为 Missing。</returns>
        /// <exception cref="InvalidOperationException">未指定也未选中槽，或缓存实例的类型不匹配。</exception>
        /// <exception cref="KeyNotFoundException">指定槽号未登记。</exception>
        /// <exception cref="InvalidDataException">模型文件和备份均不可用且并非都缺失，或模型 Id 与槽号不同。</exception>
        /// <exception cref="OperationCanceledException">等待或读取期间观察到取消。</exception>
        public async Task<SaveReadResult<T>> ReadModelAsync<T>(int? slotId = null,
            CancellationToken cancellationToken = default) where T : class, ISaveModel
        {
            int id = ResolveSlot(slotId);
            var result = await ReadObjectAsync<T>(ModelFileName, id, cancellationToken).ConfigureAwait(false);
            return ValidateModel(result, id);
        }

        private int ResolveSlot(int? slotId) =>
            slotId ?? CurrentSaveId ?? throw new InvalidOperationException("No current save slot is selected.");

        private static SaveReadResult<T> ValidateModel<T>(SaveReadResult<T> result, int id) where T : class, ISaveModel
        {
            if (result.Value != null && result.Value.Id != id)
            {
                throw new InvalidDataException("Model Id does not match its slot: " + id);
            }
            return result;
        }

        /// <summary>按槽号排序返回主模型读取结果。跳过未保存主模型的槽，读取失败不返回部分列表。</summary>
        /// <typeparam name="T">所有已保存主模型共同使用的读取类型。</typeparam>
        /// <param name="cancellationToken">遍历前、逐槽读取时检查的取消信号。</param>
        /// <returns>按槽号升序排列的非缺失结果，保留读取来源。没有主模型时为空列表。</returns>
        /// <remarks>先取得槽列表，再逐个读取。中途失败不返回部分列表，但已读取的模型可能已进入缓存。</remarks>
        /// <exception cref="KeyNotFoundException">取得列表后，待读取的槽已被删除。</exception>
        /// <exception cref="InvalidOperationException">某个缓存对象类型不匹配。</exception>
        /// <exception cref="InvalidDataException">某个模型无法读取且并非缺失，或 Id 不匹配。</exception>
        /// <exception cref="OperationCanceledException">遍历或读取期间观察到取消。</exception>
        public async Task<List<SaveReadResult<T>>> ReadAllModelsAsync<T>(
            CancellationToken cancellationToken = default) where T : class, ISaveModel
        {
            cancellationToken.ThrowIfCancellationRequested();
            var models = new List<SaveReadResult<T>>();
            foreach (var item in GetAllSaveItems().OrderBy(item => item.SaveId))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await ReadModelAsync<T>(item.SaveId, cancellationToken).ConfigureAwait(false);
                if (result.Status != SaveReadStatus.Missing)
                {
                    models.Add(result);
                }
            }
            return models;
        }
        /// <summary>清除对象缓存，不改盘或解除备份恢复限制。其他槽的在途操作随后仍可重新填充缓存。</summary>
        public void ClearCache()
        {
            Execute(StoreMaintenanceScope, _ =>
            {
                lock (_cacheLock)
                {
                    _cache.Clear();
                }
                return true;
            });
        }
        /// <summary>按槽和忽略大小写的文件名保存对象原实例及来源，不复制或持久化对象。</summary>
        private void SetCache(int id, string name, object value, SaveReadStatus status = SaveReadStatus.Success)
        {
            lock (_cacheLock)
            {
                if (!_cache.TryGetValue(id, out var objects))
                {
                    _cache.Add(id, objects = new Dictionary<string, CachedObject>(StringComparer.OrdinalIgnoreCase));
                }

                objects[name] = new CachedObject { FileName = name, Value = value, Status = status };
            }
        }

        /// <summary>读取文件结果中的对象值，缺失为 null，沿用底层失败异常。</summary>
        private T ReadValue<T>(string path) where T : class => ReadFile<T>(path).Value;
        /// <summary>校验序列化策略后读取主件或备份，主备均缺失返回空值，内容失败转为异常。</summary>
        private SaveReadResult<T> ReadFile<T>(string path) where T : class
        {
            ValidateSerializer();
            var status = SaveFileIO.ReadJson<T>(path, SerializerSettings, out var value, out var error);
            if (status == SaveReadStatus.RecoveredFromBackup)
            {
                _pendingRecoveries.TryAdd(RecoveryKey(path), typeof(T));
            }
            if (status == SaveReadStatus.Failed)
            {
                throw new InvalidDataException("Cannot read save data: " + path + " | " + error);
            }

            return new SaveReadResult<T>(value, status);
        }

        // 同名异写是否指向同一份备份由文件系统决定。优先精确拼写，避免合并能共存的文件。
        private static string RecoveryKey(string path)
        {
            string backup = path + SaveFileIO.BackupSuffix;
            if (!File.Exists(backup))
            {
                return backup;
            }

            string alias = null;
            foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(path), Path.GetFileName(backup)))
            {
                if (file == backup)
                {
                    return backup;
                }
                alias = file;
            }
            return alias ?? backup;
        }

        private void RequireWritableData(string path, Type type)
        {
            if (!_pendingRecoveries.IsEmpty && _pendingRecoveries.ContainsKey(RecoveryKey(path)))
            {
                throw new SaveRecoveryRequiredException(path);
            }
            ValidateSerializer();
            SaveFileIO.ValidateWritableJson(path, type, SerializerSettings);
        }

        private string RestoreData(string path, Type type, CancellationToken token)
        {
            string recoveryKey = RecoveryKey(path);
            if (_pendingRecoveries.TryGetValue(recoveryKey, out var expected))
            {
                if (type != null && type != expected)
                {
                    throw new InvalidOperationException("Backup recovery must use the original read type: " + expected);
                }
                type = expected;
            }

            if (type != null)
            {
                ValidateSerializer();
            }
            // 没有读取记录且调用方未指定类型时，沿用原来的 JSON 结构校验。
            var preserved = SaveFileIO.RestoreBackup(path, type ?? typeof(JToken),
                type == null ? null : SerializerSettings, token);
            _pendingRecoveries.TryRemove(recoveryKey, out _);
            return preserved;
        }

        private void ForgetRecoveryDirectory(string directory)
        {
            foreach (string path in _pendingRecoveries.Keys)
            {
                if (string.Equals(Path.GetDirectoryName(path), directory, StringComparison.Ordinal))
                {
                    _pendingRecoveries.TryRemove(path, out _);
                }
            }
        }

        /// <summary>在调用线程检查对象与引擎存活状态，使用当前显式配置生成待提交 JSON 快照。</summary>
        private string Serialize(object value)
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            lock (_lifecycle)
            {
                if (_hasStartedDisposal)
                {
                    throw new ObjectDisposedException(nameof(SaveStore));
                }
            }

            ValidateSerializer();
            return SaveFileIO.Serialize(value, SerializerSettings, SerializationFormat);
        }
        /// <summary>拒绝 TypeNameHandling，避免存档中的类型元数据决定 CLR 类型实例化。</summary>
        private void ValidateSerializer()
        {
            if (SerializerSettings.TypeNameHandling != TypeNameHandling.None)
            {
                throw new NotSupportedException("Save data must not instantiate CLR types from JSON ($type).");
            }
        }
        /// <summary>计入引擎活动操作后在元数据锁内读取索引，使释放过程等待本次读取退出。</summary>
        private T ReadIndex<T>(Func<SaveIndex, T> read)
        {
            using (var operation = BeginOperation(CancellationToken.None))
            {
                try
                {
                    lock (_metadata)
                    {
                        return read(_index);
                    }
                }
                finally
                {
                    EndOperation();
                }
            }
        }
        /// <summary>确认槽已登记，写入调用额外要求索引不处于待恢复状态。</summary>
        private void RequireSlot(int id, bool writing = false)
        {
            lock (_metadata)
            {
                if (writing)
                {
                    EnsureIndexWritable();
                }
                if (!_index.SaveItemDict.ContainsKey(id))
                {
                    throw new KeyNotFoundException("Unknown save slot: " + id);
                }
            }
        }
        /// <summary>索引仅来自备份时拒绝修改，要求先显式恢复，避免覆盖原损坏证据。</summary>
        private void EnsureIndexWritable()
        {
            if (_requiresIndexRecovery)
            {
                throw new SaveRecoveryRequiredException(IndexPath);
            }
        }
        /// <summary>验证主件可写及候选索引合法，提交成功后才发布新的内存索引。</summary>
        private void WriteIndex(SaveIndex next, CancellationToken token)
        {
            EnsureIndexWritable();
            SaveFileIO.ValidateWritableJson(SafePath(IndexPath));
            next.Validate();
            SaveFileIO.WriteTextAtomic(IndexPath, SaveFileIO.Serialize(next, null, Formatting.Indented), token);
            _index = next;
        }
        /// <summary>用槽内 JSON 主文件的最新本地修改时间向后校准条目保存时间，不改写索引。</summary>
        private void RefreshSaveTime(SaveItem item)
        {
            var directory = SlotPath(item.SaveId);
            if (!Directory.Exists(directory))
            {
                return;
            }

            foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
            {
                var time = File.GetLastWriteTime(SafePath(path));
                if (time > item.LastSaveTime)
                {
                    item.UpdateSaveTime(time);
                }
            }
        }
        /// <summary>以固定区域格式构造槽目录路径，并检查主路径及备份路径不存在已有链接。</summary>
        private string SlotPath(int id) => SafePath(Path.Combine(SaveDirectory, id.ToString(CultureInfo.InvariantCulture)));
        /// <summary>为已校验名称构造槽内 JSON 主文件路径。</summary>
        private string ObjectPath(int id, string name) => SafePath(Path.Combine(SlotPath(id), name + ".json"));
        /// <summary>为已校验名称构造全局设置 JSON 主文件路径。</summary>
        private string SettingPath(string name) => SafePath(Path.Combine(SettingDirectory, name + ".json"));
        /// <summary>在操作前检查目标与备份路径的已有链接，校验通过后返回原路径。</summary>
        private string SafePath(string path)
        {
            SaveFileIO.EnsureNoLinks(path);
            SaveFileIO.EnsureNoLinks(path + ".bak");
            return path;
        }
        /// <summary>统一验证对象和设置名称，禁止名称改变既定目录层级。</summary>
        private static void ValidateName(string name)
            => SaveFileIO.ValidateFileName(name);

        /// <summary>同步进入作用域串行闸门，在调用线程执行业务，并在所有退出路径归还闸门和活动计数。</summary>
        private T Execute<T>(int scope, Func<CancellationToken, T> action)
        {
            using (var operation = BeginOperation(CancellationToken.None))
            {
                var gate = _gates.GetOrAdd(scope, _ => new SemaphoreSlim(1, 1));
                var entered = false;
                try
                {
                    gate.Wait(operation.Token);
                    entered = true;
                    operation.Token.ThrowIfCancellationRequested();
                    return action(operation.Token);
                }
                finally
                {
                    if (entered)
                    {
                        gate.Release();
                    }
                    EndOperation();
                }
            }
        }
        /// <summary>异步等待作用域闸门，再在线程池执行同步 IO，活动计数覆盖排队至业务退出的整个阶段。</summary>
        private async Task<T> ExecuteAsync<T>(int scope, Func<CancellationToken, T> action, CancellationToken cancellationToken)
        {
            using (var operation = BeginOperation(cancellationToken))
            {
                var gate = _gates.GetOrAdd(scope, _ => new SemaphoreSlim(1, 1));
                var entered = false;
                try
                {
                    await gate.WaitAsync(operation.Token).ConfigureAwait(false);
                    entered = true;
                    return await Task.Run(() =>
                    {
                        operation.Token.ThrowIfCancellationRequested();
                        return action(operation.Token);
                    }).ConfigureAwait(false);
                }
                finally
                {
                    if (entered)
                    {
                        gate.Release();
                    }
                    EndOperation();
                }
            }
        }
        /// <summary>拒绝关闭后的新操作，将调用方取消与引擎关闭信号链接并登记活动操作。</summary>
        private CancellationTokenSource BeginOperation(CancellationToken token)
        {
            lock (_lifecycle)
            {
                if (_hasStartedDisposal)
                {
                    throw new ObjectDisposedException(nameof(SaveStore));
                }

                token.ThrowIfCancellationRequested();
                var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _shutdown.Token);
                _activeOperationCount++;
                return linked;
            }
        }
        /// <summary>减少活动操作计数并唤醒正在等待排空的释放调用。</summary>
        private void EndOperation()
        {
            lock (_lifecycle)
            {
                _activeOperationCount--;
                Monitor.PulseAll(_lifecycle);
            }
        }
        /// <summary>拒绝新操作，发出取消信号并阻塞等待已登记操作退出，再清空缓存并释放根目录锁。</summary>
        /// <remarks>重复或并发调用会等待同一轮释放。写入前在调用线程捕获快照的阶段尚未登记，不在等待范围内。
        /// 释放不保存缓存修改。不得从本实例的转换器或内部操作重入释放，以免等待自身结束。</remarks>
        public void Dispose()
        {
            lock (_lifecycle)
            {
                if (_hasStartedDisposal)
                {
                    while (!_hasFinishedDisposal)
                    {
                        Monitor.Wait(_lifecycle);
                    }
                    return;
                }
                _hasStartedDisposal = true;
            }
            try
            {
                _shutdown.Cancel();
                lock (_lifecycle)
                {
                    while (_activeOperationCount != 0)
                    {
                        Monitor.Wait(_lifecycle);
                    }
                }

                lock (_cacheLock)
                {
                    _cache.Clear();
                }

                _rootLock.Dispose();
                _shutdown.Dispose();
                foreach (var gate in _gates.Values)
                {
                    gate.Dispose();
                }
            }
            finally
            {
                lock (_lifecycle)
                {
                    _hasFinishedDisposal = true;
                    Monitor.PulseAll(_lifecycle);
                }
            }
        }
    }
}

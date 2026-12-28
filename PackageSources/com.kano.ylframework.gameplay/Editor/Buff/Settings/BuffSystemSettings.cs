#if UNITY_EDITOR

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Buff;
using YLFramework.Editor.Common;
using YLFramework.Foundation;


namespace YLFramework.Editor.Buff
{
    /// <summary>为业务效果分类编号提供作者工具中的显示名称。</summary>
    [Serializable]
    public class EffectType
    {
        /// <summary>与 EffectData.type 对应的业务分类编号。</summary>
        public int type;
        /// <summary>该分类的显示名称。</summary>
        public string name;
    }

    /// <summary>把相同 C# 数据类型的效果资产归组，供效果树展示与组内排序。</summary>
    [Serializable]
    public class GroupEffectData
    {
        /// <summary>本分组的效果定义引用，顺序用于树形列表展示。</summary>
        public List<EffectData> effectDatas = new List<EffectData>();

        /// <summary>首个有效效果类型的 EffectName 或类型全名；没有有效项时返回空字符串。</summary>
        public string GroupName
        {
            get
            {
                foreach (var item in effectDatas)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    string groupName = string.Empty;

                    EffectName effectName = item.GetType().GetCustomAttribute<EffectName>();
                    if (effectName != null)
                    {
                        groupName = effectName.Name;
                    }
                    else
                    {
                        groupName = item.GetType().FullName;
                    }

                    return groupName;
                }

                return string.Empty;
            }
        }

        /// <summary>清空本分组的引用列表，不删除效果资产。</summary>
        public void Clear()
        {
            effectDatas.Clear();
        }


        /// <summary>把效果引用追加到分组，不检查重复项或类型一致性。</summary>
        /// <param name="data">加入组尾的效果资产引用。调用方负责保证与组内脚本类型一致。</param>
        public void Add(EffectData data)
        {
            effectDatas.Add(data);
        }


        /// <summary>判断分组内是否没有任何有效的效果资产。</summary>
        /// <returns>列表为空或仅包含失效引用时为 true。</returns>
        public bool IsEmpty()
        {
            foreach (var item in effectDatas)
            {
                if (item != null)
                {
                    return false;
                }
            }

            return true;
        }

    }

    /// <summary>保存 Editor 的效果分类、资产登记与 C# 类型分组，并提供 ID 查询缓存。</summary>
    public class BuffSystemSettings : ProjectSettingsScriptableObject<BuffSystemSettings>, IProjectSettingsFileGuard
    {
        internal const string SortEffectUndoName = "排序 Buff 效果";
        internal const string MoveEffectUndoName = "调整 Buff 效果顺序";

        private static readonly HashSet<int> _effectOrderUndoGroups = new HashSet<int>();
        private static WeakReference<BuffSystemSettings> _effectOrderUndoOwner;

        // 缓存身份与其读取或最后一次写入的版本同寿命，不能被设置页切换、序列化或 Undo 替换。
        [NonSerialized] private byte[] _savedContents;
        [field: NonSerialized] internal bool HasFileConflict { get; private set; }

        internal const string FileConflictMessage = "磁盘上的 Buff 设置已变化。请在项目设置的 YLFramework / Buff 中核对后重新读取。";

        void IProjectSettingsFileGuard.RecordFileVersion(byte[] contents)
        {
            _savedContents = contents;
            HasFileConflict = contents == null;
        }

        void IProjectSettingsFileGuard.VerifyFileVersion() => VerifyFileVersion();

        internal void VerifyFileVersion()
        {
            string path = GetFilePath();
            byte[] current;
            try
            {
                current = File.ReadAllBytes(path);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                current = null;
            }
            HasFileConflict = current == null ? _savedContents != null :
                _savedContents == null || !current.SequenceEqual(_savedContents);
            if (HasFileConflict)
            {
                throw new IOException(FileConflictMessage);
            }
        }

        private void SaveAfterRefresh()
        {
            if (HasFileConflict)
            {
                return;
            }
            try
            {
                Save();
            }
            catch (IOException error) when (HasFileConflict)
            {
                // 自动重扫只报告一次。设置页会展示冲突及恢复操作。
                Debug.LogWarning(error.Message);
            }
        }

        #region 字段

        [Tooltip("效果的业务分类。")]
        [Header("效果分类")]
        [SerializeField]
        private List<EffectType> allEffectTypes;

        [Tooltip("效果配置")]
        [SerializeField]
        private List<EffectData> allEffectDatas;

        [SerializeField]
        private List<GroupEffectData> allEffectDataWithType;

        private float _lastUpdateTime;

        private float _lastUpdateTypeTime;

        private Dictionary<Type, GroupEffectData> _allEffectDataDic;

        private Dictionary<int, EffectData> _effectDatasDic = null;

        #endregion

        #region 属性

        // Inspector 请求定位时先检查文件，避免首次读取 Instance 创建默认设置。
        internal static bool HasSettingsFile => File.Exists(GetFilePath());

        // 写入前只核对现有登记，不能通过 AllEffectDatas 触发重扫，把刚解除登记的资产重新加入。
        internal bool ContainsEffect(EffectData effect) => effect && allEffectDatas?.Contains(effect) == true;

        // 选择器和效果窗口重绑或筛选时只读登记，不因列表为空重新扫描并保存。
        internal IReadOnlyList<EffectData> RegisteredEffects => allEffectDatas ?? (IReadOnlyList<EffectData>)Array.Empty<EffectData>();
        internal IReadOnlyList<GroupEffectData> RegisteredGroups =>
            allEffectDataWithType ?? (IReadOnlyList<GroupEffectData>)Array.Empty<GroupEffectData>();

        /// <summary>返回共用效果列表；读取可能清空失效项、重新扫描资产并保存项目设置。</summary>
        public List<EffectData> AllEffectDatas
        {
            get
            {
                if (allEffectDatas == null)
                {
                    allEffectDatas = new List<EffectData>();
                }

                bool remove = false;

                for (int i = allEffectDatas.Count - 1; i >= 0; i--)
                {
                    if (allEffectDatas[i] != null)
                    {
                        continue;
                    }

                    allEffectDatas.RemoveAt(i);
                    remove = true;
                }

                if (remove)
                {
                    UpdateAllEffectData();
                    SaveAfterRefresh();
                }

                if (allEffectDatas.Count == 0)
                {
                    SyncEffectData();
                }

                return allEffectDatas;
            }
        }

        /// <summary>返回按 C# 类型组织的共用分组；移除空组，必要时限频同步并保存。</summary>
        public List<GroupEffectData> AllEffectDataWithType
        {
            get
            {
                if (allEffectDataWithType == null)
                {
                    allEffectDataWithType = new List<GroupEffectData>();
                }

                for (int i = allEffectDataWithType.Count - 1; i >= 0; i--)
                {
                    if (allEffectDataWithType[i].IsEmpty())
                    {
                        allEffectDataWithType.RemoveAt(i);
                    }
                }

                if (allEffectDataWithType.Count == 0)
                {
                    SyncEffectDataWithType();
                }


                return allEffectDataWithType;
            }
        }

        /// <summary>取得可直接编辑的业务分类列表；首次读取会初始化空列表。</summary>
        public List<EffectType> AllEffectType
        {
            get
            {
                if (allEffectTypes == null)
                {
                    allEffectTypes = new List<EffectType>();
                }

                return allEffectTypes;
            }
        }

        #endregion


        /// <summary>将业务分类编号格式化为编号与名称，未登记分类时返回空分类提示。</summary>
        /// <param name="type">业务分类编号，不是 C# 类型。</param>
        /// <param name="richText">是否使用富文本将名称显示为灰色。</param>
        /// <returns>供作者界面显示的分类文本。</returns>
        public string GetType(int type, bool richText = true)
        {
            foreach (var item in AllEffectType)
            {
                if (item.type == type)
                {
                    if (string.IsNullOrEmpty(item.name))
                    {
                        return item.type.ToString();
                    }

                    if (richText)
                    {
                        return string.Format("{0}<color=grey>({1})</color>", type, item.name);
                    }
                    else
                    {
                        return string.Format("{0}({1})", type, item.name);
                    }
                }
            }

            return "空";
        }

        /// <summary>以一秒间隔限制资产重扫，并保存更新后的效果登记。</summary>
        internal void SyncEffectData()
        {
            if (Time.realtimeSinceStartup - _lastUpdateTime <= 1)
            {
                return;
            }

            _lastUpdateTime = Time.realtimeSinceStartup;

            UpdateAllEffectData();
            SaveAfterRefresh();
        }

        /// <summary>以一秒间隔限制类型分组重建，并保存更新后的设置。</summary>
        internal void SyncEffectDataWithType()
        {
            if (Time.realtimeSinceStartup - _lastUpdateTypeTime <= 1)
            {
                return;
            }

            _lastUpdateTypeTime = Time.realtimeSinceStartup;

            UpdateAllEffectDataWithType();
            SaveAfterRefresh();
        }

        /// <summary>扫描全部 EffectData 资产以重建登记列表并清空 ID 缓存，本方法不主动保存。</summary>
        internal void UpdateAllEffectData()
        {
            allEffectDatas ??= new List<EffectData>();
            allEffectDatas.Clear();
            ClearCache();
            string filter = string.Format("t:{0}", typeof(EffectData).FullName);

            string[] guids = AssetDatabase.FindAssets(filter);

            if (guids == null || guids.Length == 0)
            {
                return;
            }

            foreach (var guid in guids)
            {
                string assetpath = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(assetpath))
                {
                    continue;
                }

                EffectData config = AssetDatabase.LoadAssetAtPath<EffectData>(assetpath);
                if (config == null)
                {
                    continue;
                }

                allEffectDatas.Add(config);
            }

        }

        /// <summary>按效果实际 C# 类型重建分组列表，不按业务分类编号分组。</summary>
        internal void UpdateAllEffectDataWithType()
        {
            if (_allEffectDataDic == null)
            {
                _allEffectDataDic = new Dictionary<Type, GroupEffectData>();
            }

            foreach (var item in _allEffectDataDic.Keys)
            {
                _allEffectDataDic[item].Clear();
            }

            foreach (var item in AllEffectDatas)
            {
                Type type = item.GetType();
                if (!_allEffectDataDic.ContainsKey(type))
                {
                    _allEffectDataDic.Add(type, new GroupEffectData());
                }

                _allEffectDataDic[type].Add(item);
            }

            allEffectDataWithType ??= new List<GroupEffectData>();
            allEffectDataWithType.Clear();

            foreach (var item in _allEffectDataDic.Values)
            {
                allEffectDataWithType.Add(item);
            }


        }

        /// <summary>登记尚未收录的效果引用，更新分组、保存设置并清除 ID 缓存。</summary>
        /// <param name="effectData">要登记的有效效果资产。已收录同一引用时不重复添加。</param>
        public void AddEffectData(EffectData effectData)
        {
            VerifyFileVersion();
            var effects = AllEffectDatas;
            if (effects.Contains(effectData))
            {
                return;
            }

            effects.Add(effectData);

            UpdateAllEffectDataWithType();

            Save();
            ClearCache();
        }

        /// <summary>从登记列表移除效果引用并保存设置，不删除效果资产文件。</summary>
        /// <param name="effectData">按资产引用移除。未登记时不修改列表。</param>
        public void RemoveEffectData(EffectData effectData)
        {
            VerifyFileVersion();
            var effects = AllEffectDatas;
            if (!effects.Contains(effectData))
            {
                return;
            }

            effects.Remove(effectData);

            UpdateAllEffectDataWithType();

            Save();
            ClearCache();
        }


        /// <summary>按 ID 查询登记的效果定义；重复 ID 记录错误并保留首项，未找到时返回 null。</summary>
        /// <param name="id">需要定位的效果 ID，不是分类编号。</param>
        /// <returns>按登记顺序建立的索引中的效果资产，找不到时为 null。</returns>
        public EffectData GetEffectDataById(int id)
        {

            if (_effectDatasDic == null)
            {
                _effectDatasDic = new Dictionary<int, EffectData>();
            }

            if (_effectDatasDic.Count == 0)
            {
                foreach (var item in AllEffectDatas)
                {
                    if (_effectDatasDic.ContainsKey(item.id))
                    {
                        Debug.LogErrorFormat("EffectData发现重复的id:{0}", item.id);
                        continue;
                    }

                    _effectDatasDic.Add(item.id, item);
                }
            }


            if (_effectDatasDic.ContainsKey(id))
            {
                return _effectDatasDic[id];
            }

            return null;
        }


        /// <summary>清空效果 ID 查询缓存，不改动登记列表或资产文件。</summary>
        public void ClearCache()
        {
            if (_effectDatasDic != null)
            {
                _effectDatasDic.Clear();
            }
        }

        internal void RecordEffectOrderUndo(string operation)
        {
            // 这份对象由 ProjectSettings 单独保存。Unity 默认把未落在 AssetDatabase 的对象
            // 计入活动场景的 Undo，导致仅排序或重做就把用户场景标脏。
            hideFlags |= HideFlags.DontSaveInEditor;
            if (_effectOrderUndoOwner == null || !_effectOrderUndoOwner.TryGetTarget(out var owner) || owner != this)
            {
                _effectOrderUndoOwner = new WeakReference<BuffSystemSettings>(this);
                _effectOrderUndoGroups.Clear();
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(operation);
            Undo.RegisterCompleteObjectUndo(this, operation);
            _effectOrderUndoGroups.Add(Undo.GetCurrentGroup());
        }

        [InitializeOnLoadMethod]
        private static void ListenForEffectOrderUndo()
        {
            Undo.undoRedoEvent -= SaveEffectOrderAfterUndo;
            Undo.undoRedoEvent += SaveEffectOrderAfterUndo;
        }

        private static void SaveEffectOrderAfterUndo(in UndoRedoInfo info)
        {
            if ((info.undoName != SortEffectUndoName && info.undoName != MoveEffectUndoName) ||
                !_effectOrderUndoGroups.Contains(info.undoGroup) || _effectOrderUndoOwner == null ||
                !_effectOrderUndoOwner.TryGetTarget(out var owner) || !owner || Instance != owner)
            {
                return;
            }

            // 两份序列化列表随 Unity Undo 恢复。下次重建分组时从恢复后的登记顺序读取。
            owner.ClearCache();
            owner._allEffectDataDic = null;
            try
            {
                Save();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Debug.LogError("效果顺序已撤销或重做，但无法保存项目设置。\n" + error.Message);
            }
        }

    }

}

#endif

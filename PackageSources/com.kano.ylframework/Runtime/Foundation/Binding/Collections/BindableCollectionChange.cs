namespace YLFramework.Binding
{
    /// <summary>
    /// 集合变化类型
    /// </summary>
    public enum BindableCollectionChangeType
    {
        /// <summary>新增元素 / 键值对。</summary>
        Add,
        /// <summary>移除元素 / 键值对。</summary>
        Remove,
        /// <summary>替换已有元素 / 键的值（数量不变）。</summary>
        Replace,
        /// <summary>移动元素位置（仅 BindableList）。</summary>
        Move,
        /// <summary>清空集合。</summary>
        Clear,
        /// <summary>
        /// 批量通知结束时的合并通知，调用方应整体刷新
        /// </summary>
        Reset
    }

    /// <summary>描述列表的一次变化，供监听者按下标更新展示或重新读取整个列表。</summary>
    /// <typeparam name="T">列表元素类型。</typeparam>
    /// <remarks>移动时 Index 是旧下标，NewIndex 是目标下标，NewValue 为被移动的元素。Clear 和 Reset 不携带单项数据。</remarks>
    public readonly struct BindableListChange<T>
    {
        /// <summary>
        /// 直接构造变化数据；一般应使用静态工厂方法以保证字段组合正确。
        /// </summary>
        /// <param name="changeType">变化类型。</param>
        /// <param name="index">元素的操作位置，移动时为原位置，清空或重置时用 -1。</param>
        /// <param name="newIndex">移动后的目标位置，其他操作用 -1。</param>
        /// <param name="oldValue">移除或替换前的值，其他操作用 default。</param>
        /// <param name="newValue">新增、替换后的值或被移动的元素，其他操作用 default。</param>
        public BindableListChange(BindableCollectionChangeType changeType, int index, int newIndex, T oldValue, T newValue)
        {
            ChangeType = changeType;
            Index = index;
            NewIndex = newIndex;
            OldValue = oldValue;
            NewValue = newValue;
        }

        /// <summary>
        /// 本次变化的类型，决定其余字段的有效性。
        /// </summary>
        public BindableCollectionChangeType ChangeType
        {
            get;
        }

        /// <summary>
        /// Add/Remove/Replace 为元素下标；Move 为移动前下标；Clear/Reset 为 -1。
        /// </summary>
        public int Index
        {
            get;
        }

        /// <summary>
        /// 仅 Move 有效：移动后的目标下标；其余类型为 -1。
        /// </summary>
        public int NewIndex
        {
            get;
        }

        /// <summary>
        /// 旧值：Remove 为被移除值，Replace 为替换前值；其余类型为 default。
        /// </summary>
        public T OldValue
        {
            get;
        }

        /// <summary>
        /// 新值：Add 为新增值，Replace 为替换后值，Move 为被移动元素；其余类型为 default。
        /// </summary>
        public T NewValue
        {
            get;
        }

        /// <summary>
        /// 创建 Add 变化（Index 与 NewValue 有效）。
        /// </summary>
        /// <param name="index">插入后元素所在的下标。</param>
        /// <param name="value">新增的元素。</param>
        /// <returns>记录插入位置和新增值的通知数据。</returns>
        public static BindableListChange<T> Add(int index, T value) =>
            new(BindableCollectionChangeType.Add, index, -1, default, value);

        /// <summary>
        /// 创建 Remove 变化（Index 与 OldValue 有效）。
        /// </summary>
        /// <param name="index">移除前元素所在的下标。</param>
        /// <param name="value">已移除的元素。</param>
        /// <returns>可用于从视图移除原位置元素的通知数据。</returns>
        public static BindableListChange<T> Remove(int index, T value) =>
            new(BindableCollectionChangeType.Remove, index, -1, value, default);

        /// <summary>
        /// 创建 Replace 变化（Index、OldValue 与 NewValue 有效）。
        /// </summary>
        /// <param name="index">被覆盖的位置。</param>
        /// <param name="oldValue">替换前的元素。</param>
        /// <param name="newValue">写入该位置的元素。</param>
        /// <returns>保留该位置新旧值的通知数据。</returns>
        public static BindableListChange<T> Replace(int index, T oldValue, T newValue) =>
            new(BindableCollectionChangeType.Replace, index, -1, oldValue, newValue);

        /// <summary>
        /// 创建 Move 变化（Index=旧下标、NewIndex=新下标、NewValue=被移动元素）。
        /// </summary>
        /// <param name="oldIndex">元素移动前的下标。</param>
        /// <param name="newIndex">元素移动后在最终列表中的下标。</param>
        /// <param name="value">被移动的元素。</param>
        /// <returns>只描述一次移动，不拆成删除和插入。</returns>
        public static BindableListChange<T> Move(int oldIndex, int newIndex, T value) =>
            new(BindableCollectionChangeType.Move, oldIndex, newIndex, default, value);

        /// <summary>
        /// 创建 Clear 变化（无附带数据）。
        /// </summary>
        /// <returns>两个下标均为 -1 的清空通知，不保存旧元素。</returns>
        public static BindableListChange<T> Clear() =>
            new(BindableCollectionChangeType.Clear, -1, -1, default, default);

        /// <summary>
        /// 创建 Reset 变化（批量结束的合并通知，无附带数据）。
        /// </summary>
        /// <returns>要求重新读取列表的通知，不包含单项差异。</returns>
        public static BindableListChange<T> Reset() =>
            new(BindableCollectionChangeType.Reset, -1, -1, default, default);

        /// <summary>
        /// 返回 "ChangeType(Index:.., NewIndex:..)" 形式的调试字符串。
        /// </summary>
        /// <returns>包含变化类型和两个下标的文本，省略元素值。</returns>
        public override string ToString() => $"{ChangeType}(Index:{Index}, NewIndex:{NewIndex})";
    }

    /// <summary>描述字典的一次变化，按键提供新增值、被移除的值或替换前后的值。</summary>
    /// <typeparam name="TKey">发生变化的条目使用的键类型。</typeparam>
    /// <typeparam name="TValue">字典保存的值类型。</typeparam>
    /// <remarks>Clear 和 Reset 不携带单项数据，请重新读取集合。</remarks>
    public readonly struct BindableDictionaryChange<TKey, TValue>
    {
        /// <summary>
        /// 直接构造变化数据；一般应使用静态工厂方法以保证字段组合正确。
        /// </summary>
        /// <param name="changeType">变化类型。</param>
        /// <param name="key">发生变化的键，清空或重置时用 default。</param>
        /// <param name="oldValue">移除或替换前的值，其他操作用 default。</param>
        /// <param name="newValue">新增或替换后的值，其他操作用 default。</param>
        public BindableDictionaryChange(BindableCollectionChangeType changeType, TKey key, TValue oldValue, TValue newValue)
        {
            ChangeType = changeType;
            Key = key;
            OldValue = oldValue;
            NewValue = newValue;
        }

        /// <summary>
        /// 本次变化的类型，决定其余字段的有效性。
        /// </summary>
        public BindableCollectionChangeType ChangeType
        {
            get;
        }

        /// <summary>
        /// 发生变化的键；Clear/Reset 为 default。
        /// </summary>
        public TKey Key
        {
            get;
        }

        /// <summary>
        /// 旧值：Remove 为被移除值，Replace 为替换前值；其余类型为 default。
        /// </summary>
        public TValue OldValue
        {
            get;
        }

        /// <summary>
        /// 新值：Add 为新增值，Replace 为替换后值；其余类型为 default。
        /// </summary>
        public TValue NewValue
        {
            get;
        }

        /// <summary>
        /// 创建 Add 变化（Key 与 NewValue 有效）。
        /// </summary>
        /// <param name="key">新登记的键。</param>
        /// <param name="value">该键对应的值。</param>
        /// <returns>记录新增键值对的通知数据。</returns>
        public static BindableDictionaryChange<TKey, TValue> Add(TKey key, TValue value) =>
            new(BindableCollectionChangeType.Add, key, default, value);

        /// <summary>
        /// 创建 Remove 变化（Key 与 OldValue 有效）。
        /// </summary>
        /// <param name="key">被移除的键。</param>
        /// <param name="value">移除前与键关联的值。</param>
        /// <returns>保存已移除键值对的通知数据。</returns>
        public static BindableDictionaryChange<TKey, TValue> Remove(TKey key, TValue value) =>
            new(BindableCollectionChangeType.Remove, key, value, default);

        /// <summary>
        /// 创建 Replace 变化（Key、OldValue 与 NewValue 有效）。
        /// </summary>
        /// <param name="key">保持不变的键。</param>
        /// <param name="oldValue">此前与键关联的值。</param>
        /// <param name="newValue">写入该键的新值。</param>
        /// <returns>保留同一键下新旧值的通知数据。</returns>
        public static BindableDictionaryChange<TKey, TValue> Replace(TKey key, TValue oldValue, TValue newValue) =>
            new(BindableCollectionChangeType.Replace, key, oldValue, newValue);

        /// <summary>
        /// 创建 Clear 变化（无附带数据）。
        /// </summary>
        /// <returns>不携带原键值对的清空通知。</returns>
        public static BindableDictionaryChange<TKey, TValue> Clear() =>
            new(BindableCollectionChangeType.Clear, default, default, default);

        /// <summary>
        /// 创建 Reset 变化（批量结束的合并通知，无附带数据）。
        /// </summary>
        /// <returns>要求重新读取字典的通知，不包含单项差异。</returns>
        public static BindableDictionaryChange<TKey, TValue> Reset() =>
            new(BindableCollectionChangeType.Reset, default, default, default);

        /// <summary>
        /// 返回 "ChangeType(Key:..)" 形式的调试字符串。
        /// </summary>
        /// <returns>包含变化类型和键的文本，省略关联值。</returns>
        public override string ToString() => $"{ChangeType}(Key:{Key})";
    }
}

using System;
using UnityEngine;

namespace YLFramework.Binding
{
    /// <summary>构造时读取 PlayerPrefs，值变化时先写回再通知的绑定属性。</summary>
    /// <typeparam name="T">由派生类读写的偏好值类型。</typeparam>
    /// <remarks>外部直接修改 PlayerPrefs 后需调用 Reload。SetValueWithoutCallback 仅改变内存，ForceNotify 也会写回当前值。
    /// 本类不主动调用 PlayerPrefs.Save，持久化时机由应用决定。</remarks>
    public abstract class PlayerPrefsProperty<T> : BindableProperty<T>
    {
        private bool _skipNextSave;

        /// <summary>
        /// 构造时立即从 PlayerPrefs 读取（键不存在时使用 <paramref name="defaultValue"/>）。
        /// </summary>
        /// <param name="saveKey">PlayerPrefs 存储键，不能为 null 或空字符串。</param>
        /// <param name="defaultValue">键不存在时的默认值。</param>
        /// <exception cref="ArgumentException">saveKey 为 null 或空字符串。</exception>
        protected PlayerPrefsProperty(string saveKey, T defaultValue)
        {
            if (string.IsNullOrEmpty(saveKey))
            {
                throw new ArgumentException("saveKey 不能为空", nameof(saveKey));
            }

            Key = saveKey;
            DefaultValue = defaultValue;
            StoredValue = Load(defaultValue);
        }

        /// <summary>
        /// PlayerPrefs 存储键，构造后不可变。
        /// </summary>
        public string Key
        {
            get;
        }

        /// <summary>
        /// 键不存在或调用 <see cref="Delete"/> 后使用的默认值。
        /// </summary>
        public T DefaultValue
        {
            get;
        }

        /// <summary>
        /// PlayerPrefs 中当前是否存在该键。
        /// </summary>
        public bool HasKey => PlayerPrefs.HasKey(Key);

        /// <summary>
        /// 删除 PlayerPrefs 中的键，并尝试把内存值恢复为默认值。相等时保留原值，变化时通知监听，不写回默认值。
        /// </summary>
        public void Delete()
        {
            PlayerPrefs.DeleteKey(Key);
            SetValueFromStorage(DefaultValue);
        }

        /// <summary>
        /// 重新读取 PlayerPrefs 并按当前比较规则更新内存值，变化时通知监听。
        /// </summary>
        public void Reload() => SetValueFromStorage(Load(DefaultValue));

        /// <summary>
        /// 值变化时先写回 PlayerPrefs（Delete/Reload 触发的这一次会跳过），再执行基类通知。
        /// </summary>
        protected override void OnValueChange()
        {
            // 只跳过本次由 Delete/Reload 触发的写回；回调里再次改值仍会正常持久化
            if (_skipNextSave)
            {
                _skipNextSave = false;
            }
            else
            {
                Save(StoredValue);
            }
            base.OnValueChange();
        }

        /// <summary>
        /// 从 PlayerPrefs 读取值；由构造与 <see cref="Reload"/> 调用，读取本身不触发通知。
        /// </summary>
        /// <param name="defaultValue">键不存在时的默认值。</param>
        /// <returns>读到的值，或键不存在时的默认值。</returns>
        /// <remarks>基类构造期间即会调用；派生实现不能依赖派生构造函数体已经执行。</remarks>
        protected abstract T Load(T defaultValue);

        /// <summary>
        /// 把值写入 PlayerPrefs；在值变化通知之前调用，写入异常会中断后续通知并向上传播。
        /// </summary>
        /// <param name="value">已写入内存、待保存的当前值；保存失败不会回滚该内存值。</param>
        protected abstract void Save(T value);

        /// <summary>应用读取或删除后的值，保留变化通知并跳过本轮写回。</summary>
        private void SetValueFromStorage(T value)
        {
            _skipNextSave = true;
            try
            {
                Value = value;
            }
            finally
            {
                // 兜底复位：回调抛异常时也不会把跳过标记残留到下一次正常写入
                _skipNextSave = false;
            }
        }
    }
}

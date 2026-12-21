using System;

namespace YLFramework.Events
{
    /// <summary>按字符串、整数、枚举或类型标识事件。不同类别的键互不相等。</summary>
    /// <remarks>字符串按 Ordinal 比较，枚举保留其类型和完整数值。未经初始化的 <c>default(EventKey)</c> 不能用于分发。</remarks>
    public readonly struct EventKey : IEquatable<EventKey>
    {
        /// <summary>区分互不混用的键域，并识别未初始化的默认值。</summary>
        private enum KeyKind : byte
        {
            /// <summary>尚未构造的无效键域。</summary>
            Invalid,
            /// <summary>按 Ordinal 比较的字符串键域。</summary>
            String,
            /// <summary>整数键域。</summary>
            Int,
            /// <summary>保留枚举类型与底层值的键域。</summary>
            Enum,
            /// <summary>按声明类型识别消息的键域。</summary>
            Type
        }

        private readonly KeyKind _kind;
        private readonly object _value;
        private readonly int _intValue;

        /// <summary>创建区分大小写的字符串键，不与数值或类型键互换。</summary>
        /// <param name="value">非 null 的键值，允许空字符串。</param>
        /// <exception cref="ArgumentNullException">字符串为 null。</exception>
        public EventKey(string value)
        {
            _kind = KeyKind.String;
            _value = value ?? throw new ArgumentNullException(nameof(value));
            _intValue = 0;
        }

        /// <summary>创建整数键，保留整个 int 值而不转换为字符串。</summary>
        /// <param name="value">事件编号，允许零和负数。</param>
        public EventKey(int value)
        {
            _kind = KeyKind.Int;
            _value = null;
            _intValue = value;
        }

        /// <summary>创建枚举键，枚举类型不同则属于不同身份，即使底层数值相同。</summary>
        /// <param name="value">非 null 的枚举值。</param>
        /// <exception cref="ArgumentNullException">枚举为 null。</exception>
        public EventKey(Enum value)
        {
            _kind = KeyKind.Enum;
            _value = value ?? throw new ArgumentNullException(nameof(value));
            _intValue = 0;
        }

        /// <summary>创建类型键，用于按指定声明类型路由消息。</summary>
        /// <param name="value">非 null 的类型身份。</param>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        public EventKey(Type value)
        {
            _kind = KeyKind.Type;
            _value = value ?? throw new ArgumentNullException(nameof(value));
            _intValue = 0;
        }

        /// <summary>以泛型声明类型构造 payload 类型键，不读取对象的运行时类型。</summary>
        /// <typeparam name="T">发送与订阅双方约定的消息类型。</typeparam>
        /// <returns>与直接用 <c>typeof(T)</c> 构造的键相等。</returns>
        public static EventKey ForType<T>() => new EventKey(typeof(T));

        /// <summary>将非 null 字符串转换为字符串域的事件键。</summary>
        /// <inheritdoc cref="EventKey(string)"/>
        /// <returns>区分大小写的字符串键。</returns>
        public static implicit operator EventKey(string value) => new EventKey(value);
        /// <summary>将整数转换为整数域的事件键。</summary>
        /// <inheritdoc cref="EventKey(int)"/>
        /// <returns>独立于字符串键的整数键。</returns>
        public static implicit operator EventKey(int value) => new EventKey(value);
        /// <summary>将非 null 枚举转换为保留枚举类型的事件键。</summary>
        /// <inheritdoc cref="EventKey(Enum)"/>
        /// <returns>保留枚举类型与完整底层值的键。</returns>
        public static implicit operator EventKey(Enum value) => new EventKey(value);
        /// <summary>将非 null 类型转换为类型域的事件键。</summary>
        /// <inheritdoc cref="EventKey(Type)"/>
        /// <returns>对应该声明类型的键。</returns>
        public static implicit operator EventKey(Type value) => new EventKey(value);

        /// <summary>拒绝 default(EventKey)，防止未初始化的键进入通道映射。</summary>
        internal void Validate()
        {
            if (_kind == KeyKind.Invalid)
            {
                throw new ArgumentException("default(EventKey) is not a valid event key.");
            }
        }

        /// <summary>比较键域及域内值；字符串按 Ordinal 比较，不进行跨域数值转换。</summary>
        /// <param name="other">要与当前键比较的事件键。</param>
        /// <returns>键域和值都相同时返回 true，两个未初始化的键也相等。</returns>
        public bool Equals(EventKey other)
        {
            if (_kind != other._kind)
            {
                return false;
            }

            switch (_kind)
            {
                case KeyKind.String:
                    return StringComparer.Ordinal.Equals((string)_value, (string)other._value);
                case KeyKind.Int:
                    return _intValue == other._intValue;
                default:
                    return Equals(_value, other._value);
            }
        }

        /// <summary>仅与另一个 EventKey 比较键域和值，其他对象均不相等。</summary>
        /// <param name="obj">待比较的对象，可为 null。</param>
        /// <returns>对象是与当前键相等的事件键时返回 true。</returns>
        public override bool Equals(object obj) => obj is EventKey other && Equals(other);

        /// <summary>组合键域和值的哈希，保持与键相等判定一致。</summary>
        /// <returns>用于哈希查找的值，不能单独作为事件身份。</returns>
        public override int GetHashCode()
        {
            unchecked
            {
                var hash = _kind switch
                {
                    KeyKind.Int => _intValue,
                    KeyKind.String => StringComparer.Ordinal.GetHashCode((string)_value),
                    _ => _value?.GetHashCode() ?? 0
                };
                return ((int)_kind * 397) ^ hash;
            }
        }

        /// <summary>判断两个键的键域和值是否相等。</summary>
        /// <param name="left">比较左侧的事件键。</param>
        /// <param name="right">比较右侧的事件键。</param>
        /// <returns>键域与值均相同时返回 true。</returns>
        public static bool operator ==(EventKey left, EventKey right) => left.Equals(right);
        /// <summary>判断两个键的键域或值是否不同。</summary>
        /// <inheritdoc cref="operator ==(EventKey, EventKey)"/>
        /// <returns>键域或值有一项不同时返回 true。</returns>
        public static bool operator !=(EventKey left, EventKey right) => !left.Equals(right);

        /// <summary>生成包含键域的诊断文本，枚举同时显示类型名与完整十进制值。</summary>
        /// <returns>供日志显示的文本。未初始化时返回 <c>invalid</c>。</returns>
        public override string ToString()
        {
            switch (_kind)
            {
                case KeyKind.String:
                    return $"string:\"{_value}\"";
                case KeyKind.Int:
                    return $"int:{_intValue}";
                case KeyKind.Enum:
                    return $"enum:{_value.GetType().FullName}:{((Enum)_value).ToString("D")}";
                case KeyKind.Type:
                    return $"type:{((Type)_value).FullName}";
                default:
                    return "invalid";
            }
        }
    }
}

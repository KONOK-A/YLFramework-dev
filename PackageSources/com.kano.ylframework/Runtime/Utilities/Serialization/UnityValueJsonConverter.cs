using System;
using System.Globalization;
using Newtonsoft.Json;
using UnityEngine;
using BigInteger = System.Numerics.BigInteger;

namespace YLFramework.Serialization
{
    /// <summary>为十二种 Unity 值类型及其可空形式提供按分量读写的 Json.NET 转换器。</summary>
    /// <remarks>
    /// <para>将实例加入调用方的 JsonSerializerSettings.Converters 即可使用，不修改全局设置。</para>
    /// <para>支持 Vector2、Vector3、Vector4、Quaternion、Color、Rect、
    /// Vector2Int、Vector3Int、RectInt、Color32、Bounds 和 BoundsInt。</para>
    /// <para>Bounds 保存 center 和 extents，BoundsInt 保存 position 和 size。</para>
    /// <para>浮点分量必须有限，整数分量须为 Int32 范围内的 JSON 整数，Color32 各通道限 0 到 255。</para>
    /// </remarks>
    public sealed class UnityValueJsonConverter : JsonConverter
    {
        private static readonly string[] _vector2Names = { "x", "y" };
        private static readonly string[] _vector3Names = { "x", "y", "z" };
        private static readonly string[] _vector4Names = { "x", "y", "z", "w" };
        private static readonly string[] _colorNames = { "r", "g", "b", "a" };
        private static readonly string[] _rectNames = { "x", "y", "width", "height" };
        private static readonly string[] _boundsNames = { "center", "extents" };
        private static readonly string[] _boundsIntNames = { "position", "size" };
        private static readonly BigInteger _maximumSingleInteger = new BigInteger(float.MaxValue);

        /// <summary>检查目标是否属于支持的 Unity 值类型或其可空形式。</summary>
        /// <param name="objectType">Json.NET 请求转换的声明类型。</param>
        /// <returns>能按本转换器的分量格式处理时为 true。</returns>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        public override bool CanConvert(Type objectType)
        {
            var type = Nullable.GetUnderlyingType(objectType) ?? objectType;
            return type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4) ||
                type == typeof(Quaternion) || type == typeof(Color) || type == typeof(Rect) ||
                type == typeof(Vector2Int) || type == typeof(Vector3Int) || type == typeof(RectInt) ||
                type == typeof(Color32) || type == typeof(Bounds) || type == typeof(BoundsInt);
        }

        /// <summary>写出全部分量，保留零值，不归一化四元数或限制颜色范围。</summary>
        /// <param name="writer">调用方持有的输出写入器，转换完成后仍由调用方管理。</param>
        /// <param name="value">要写入的受支持值，null 写作 JSON null。</param>
        /// <param name="serializer">本次序列化上下文，嵌套向量仍由本转换器直接写出。</param>
        /// <exception cref="JsonSerializationException">值类型不受支持或含非有限分量，嵌套对象可能已部分写入。</exception>
        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            if (value == null)
            {
                writer.WriteNull();
                return;
            }

            var names = ComponentNames(value.GetType());
            var children = value switch
            {
                Bounds bounds => new object[] { bounds.center, bounds.extents },
                BoundsInt bounds => new object[] { bounds.position, bounds.size },
                _ => null
            };
            var integers = value switch
            {
                Vector2Int vector => new[] { vector.x, vector.y },
                Vector3Int vector => new[] { vector.x, vector.y, vector.z },
                RectInt rect => new[] { rect.x, rect.y, rect.width, rect.height },
                Color32 color => new[] { (int)color.r, color.g, color.b, color.a },
                _ => null
            };
            var values = children != null || integers != null ? null : value switch
            {
                Vector2 vector => new[] { vector.x, vector.y },
                Vector3 vector => new[] { vector.x, vector.y, vector.z },
                Vector4 vector => new[] { vector.x, vector.y, vector.z, vector.w },
                Quaternion quaternion => new[] { quaternion.x, quaternion.y, quaternion.z, quaternion.w },
                Color color => new[] { color.r, color.g, color.b, color.a },
                Rect rect => new[] { rect.x, rect.y, rect.width, rect.height },
                _ => throw new JsonSerializationException("Unsupported Unity value type: " + value.GetType().FullName)
            };
            for (var i = 0; values != null && i < values.Length; i++)
            {
                if (float.IsNaN(values[i]) || float.IsInfinity(values[i]))
                {
                    throw new JsonSerializationException("Non-finite component '" + names[i] + "' at path '" + writer.Path + "'.");
                }
            }

            writer.WriteStartObject();
            for (var i = 0; i < names.Length; i++)
            {
                writer.WritePropertyName(names[i]);
                if (children != null)
                {
                    WriteJson(writer, children[i], serializer);
                }
                else if (integers != null)
                {
                    writer.WriteValue(integers[i]);
                }
                else
                {
                    // Mono 的单精度短格式可能将 float.MaxValue 舍入到可读范围之外，扩为 double 后再写出。
                    writer.WriteValue((double)values[i]);
                }
            }
            writer.WriteEndObject();
        }

        /// <summary>按精确区分大小写的分量名读取完整对象，分量顺序不限。</summary>
        /// <param name="reader">已定位到值起始位置的读取器，由调用方持有。</param>
        /// <param name="objectType">待构造的 Unity 值类型或其可空形式。</param>
        /// <param name="existingValue">已有值，忽略该值，不用它补齐缺失分量。</param>
        /// <param name="serializer">本次反序列化上下文，嵌套向量直接按相同规则读取。</param>
        /// <returns>由完整分量构造的新值，仅可空目标读到 JSON null 时返回 null。</returns>
        /// <exception cref="JsonSerializationException">类型或结构不受支持，分量缺失、重复、未知，或数值不符合目标分量要求。</exception>
        public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
        {
            var nullable = Nullable.GetUnderlyingType(objectType);
            var type = nullable ?? objectType;
            var names = ComponentNames(type);
            if (reader.TokenType == JsonToken.Null && nullable != null)
            {
                return null;
            }
            if (reader.TokenType != JsonToken.StartObject)
            {
                throw Invalid(reader, "Expected a complete component object for " + type.Name + ".");
            }

            var isInteger = type == typeof(Vector2Int) || type == typeof(Vector3Int) || type == typeof(RectInt) || type == typeof(Color32);
            var isBounds = type == typeof(Bounds) || type == typeof(BoundsInt);
            var values = isInteger || isBounds ? null : new float[names.Length];
            var integers = isInteger ? new int[names.Length] : null;
            var children = isBounds ? new object[names.Length] : null;
            // 每个分量占一位，允许乱序输入，同时在读到重复字段或对象提前结束时拒绝数据。
            var seen = 0;
            while (reader.Read())
            {
                if (reader.TokenType == JsonToken.EndObject)
                {
                    if (seen != (1 << names.Length) - 1)
                    {
                        throw Invalid(reader, "All components are required: " + string.Join(", ", names) + ".");
                    }
                    if (isInteger)
                    {
                        return CreateIntegerValue(type, integers);
                    }
                    if (type == typeof(Bounds))
                    {
                        // Bounds 内部保存半尺寸，先换成整尺寸再构造可能使原本有限的分量溢出。
                        return new Bounds((Vector3)children[0], Vector3.zero) { extents = (Vector3)children[1] };
                    }
                    if (type == typeof(BoundsInt))
                    {
                        return new BoundsInt((Vector3Int)children[0], (Vector3Int)children[1]);
                    }
                    return CreateValue(type, values);
                }
                if (reader.TokenType != JsonToken.PropertyName)
                {
                    throw Invalid(reader, "Expected a component name.");
                }

                var name = (string)reader.Value;
                var index = Array.IndexOf(names, name);
                if (index < 0)
                {
                    throw Invalid(reader, "Unknown component '" + name + "' for " + type.Name + ".");
                }
                if ((seen & (1 << index)) != 0)
                {
                    throw Invalid(reader, "Duplicate component '" + name + "'.");
                }
                if (!reader.Read())
                {
                    throw Invalid(reader, "Unexpected end of component value.");
                }
                if (isBounds)
                {
                    children[index] = ReadJson(reader, type == typeof(Bounds) ? typeof(Vector3) : typeof(Vector3Int), null, serializer);
                }
                else if (isInteger)
                {
                    integers[index] = ReadIntegerComponent(reader, type == typeof(Color32));
                }
                else
                {
                    values[index] = ReadComponent(reader);
                }
                seen |= 1 << index;
            }
            throw Invalid(reader, "Unexpected end of component object.");
        }

        private static float ReadComponent(JsonReader reader)
        {
            if (reader.TokenType != JsonToken.Integer && reader.TokenType != JsonToken.Float)
            {
                throw Invalid(reader, "A component must be a JSON number, not " + reader.TokenType + ".");
            }
            // 大整数转为 double 时可能舍入到边界内，先按整数精度检查范围。
            if (reader.Value is BigInteger integer && (integer > _maximumSingleInteger || integer < -_maximumSingleInteger))
            {
                throw Invalid(reader, "The integer component is outside the Single range.");
            }
            var number = reader.Value is BigInteger large ? (double)large : Convert.ToDouble(reader.Value, CultureInfo.InvariantCulture);
            if (double.IsNaN(number) || double.IsInfinity(number) || number > float.MaxValue || number < float.MinValue)
            {
                throw Invalid(reader, "A component must be finite and within the Single range.");
            }
            var value = (float)number;
            // 保留能表示的次正规数，但不让非零输入静默变成零。
            if (number != 0 && value == 0)
            {
                throw Invalid(reader, "The nonzero component underflows to Single zero.");
            }
            return value;
        }

        private static int ReadIntegerComponent(JsonReader reader, bool byteChannel)
        {
            if (reader.TokenType != JsonToken.Integer)
            {
                throw Invalid(reader, "An integer component requires an Integer token, not " + reader.TokenType + ".");
            }
            var integer = reader.Value switch
            {
                BigInteger large => large,
                ulong unsigned => new BigInteger(unsigned),
                _ => new BigInteger(Convert.ToInt64(reader.Value, CultureInfo.InvariantCulture))
            };
            var minimum = byteChannel ? byte.MinValue : int.MinValue;
            var maximum = byteChannel ? byte.MaxValue : int.MaxValue;
            if (integer < minimum || integer > maximum)
            {
                throw Invalid(reader, byteChannel ? "A Color32 component must be an integer from 0 to 255." : "The integer component is outside the Int32 range.");
            }
            return (int)integer;
        }

        private static string[] ComponentNames(Type type)
        {
            if (type == typeof(Vector2) || type == typeof(Vector2Int))
            {
                return _vector2Names;
            }
            if (type == typeof(Vector3) || type == typeof(Vector3Int))
            {
                return _vector3Names;
            }
            if (type == typeof(Vector4) || type == typeof(Quaternion))
            {
                return _vector4Names;
            }
            if (type == typeof(Color) || type == typeof(Color32))
            {
                return _colorNames;
            }
            if (type == typeof(Rect) || type == typeof(RectInt))
            {
                return _rectNames;
            }
            if (type == typeof(Bounds))
            {
                return _boundsNames;
            }
            if (type == typeof(BoundsInt))
            {
                return _boundsIntNames;
            }
            throw new JsonSerializationException("Unsupported Unity value type: " + type.FullName);
        }

        private static object CreateIntegerValue(Type type, int[] values)
        {
            if (type == typeof(Vector2Int))
            {
                return new Vector2Int(values[0], values[1]);
            }
            if (type == typeof(Vector3Int))
            {
                return new Vector3Int(values[0], values[1], values[2]);
            }
            if (type == typeof(RectInt))
            {
                return new RectInt(values[0], values[1], values[2], values[3]);
            }
            return new Color32((byte)values[0], (byte)values[1], (byte)values[2], (byte)values[3]);
        }

        private static object CreateValue(Type type, float[] values)
        {
            if (type == typeof(Vector2))
            {
                return new Vector2(values[0], values[1]);
            }
            if (type == typeof(Vector3))
            {
                return new Vector3(values[0], values[1], values[2]);
            }
            if (type == typeof(Vector4))
            {
                return new Vector4(values[0], values[1], values[2], values[3]);
            }
            if (type == typeof(Quaternion))
            {
                return new Quaternion(values[0], values[1], values[2], values[3]);
            }
            if (type == typeof(Color))
            {
                return new Color(values[0], values[1], values[2], values[3]);
            }
            return new Rect(values[0], values[1], values[2], values[3]);
        }

        private static JsonSerializationException Invalid(JsonReader reader, string message)
        {
            return new JsonSerializationException(message + " Path '" + reader.Path + "'.");
        }
    }
}

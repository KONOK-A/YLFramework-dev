using System;
using UnityEngine;

namespace YLFramework.Save
{
    /// <summary>
    /// <see cref="Vector3"/> 的可序列化替身：以三个 float 字段存储，便于存档 JSON 或 Unity 序列化读写三维向量。
    /// 支持与 <see cref="Vector3"/> / <see cref="Vector3Int"/> 的隐式互转。
    /// </summary>
    /// <remarks>
    /// 从 <see cref="Vector3Int"/> 转入时按 float 存储分量，大整数可能损失精度；转回整数使用 <c>(int)</c>
    /// 向零截断，非整数分量会丢失小数，不做四舍五入或范围保护。
    /// </remarks>
    [Serializable]
    public class SerializedVector3
    {
        /// <summary>X 轴分量。</summary>
        public float x;
        /// <summary>Y 轴分量。</summary>
        public float y;
        /// <summary>Z 轴分量。</summary>
        public float z;

        /// <summary>
        /// 按分量创建向量。
        /// </summary>
        /// <param name="x">X 分量。</param>
        /// <param name="y">Y 分量。</param>
        /// <param name="z">Z 分量。</param>
        public SerializedVector3(float x, float y, float z)
        {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        /// <summary>
        /// 返回 <c>(x, y, z)</c> 形式的字符串，便于调试输出。
        /// </summary>
        /// <returns>按当前区域格式输出的三维分量，不作为存档格式。</returns>
        public override string ToString()
        {
            return $"({x}, {y}, {z})";
        }

        /// <summary>从 <see cref="Vector3"/> 隐式转换（逐分量复制）。</summary>
        /// <param name="vector3">要复制分量的 Unity 向量。</param>
        /// <returns>独立保存三个浮点分量的新对象。</returns>
        public static implicit operator SerializedVector3(Vector3 vector3)
        {
            return new SerializedVector3(vector3.x, vector3.y, vector3.z);
        }

        /// <summary>隐式转换回 <see cref="Vector3"/>（逐分量复制）。</summary>
        /// <param name="vector3">保存三维分量的序列化对象，不能为 null。</param>
        /// <returns>保留三个浮点分量的 Unity 向量。</returns>
        /// <exception cref="NullReferenceException">源对象为 null。</exception>
        public static implicit operator Vector3(SerializedVector3 vector3)
        {
            return new Vector3(vector3.x, vector3.y, vector3.z);
        }

        /// <summary>从 <see cref="Vector3Int"/> 隐式转换，各整数分量转为 float 存储。</summary>
        /// <param name="vector3">源整数向量，大整数转入时可能舍入。</param>
        /// <returns>以浮点数保存三个整数分量的新对象。</returns>
        public static implicit operator SerializedVector3(Vector3Int vector3)
        {
            return new SerializedVector3(vector3.x, vector3.y, vector3.z);
        }

        /// <summary>隐式转换为 <see cref="Vector3Int"/>（<c>(int)</c> 截断取整，非整数分量丢失小数）。</summary>
        /// <param name="vector3">保存三维分量的序列化对象，不能为 null。</param>
        /// <returns>在整数可表示范围内逐分量向零截断的向量。</returns>
        /// <exception cref="NullReferenceException">源对象为 null。</exception>
        public static implicit operator Vector3Int(SerializedVector3 vector3)
        {
            return new Vector3Int((int)vector3.x, (int)vector3.y, (int)vector3.z);
        }
    }

    /// <summary>
    /// <see cref="Vector2"/> 的可序列化替身：以两个 float 字段存储，便于存档 JSON 或 Unity 序列化读写二维向量。
    /// 支持与 <see cref="Vector2"/> / <see cref="Vector2Int"/> 的隐式互转。
    /// </summary>
    /// <remarks>
    /// 从 <see cref="Vector2Int"/> 转入时按 float 存储分量，大整数可能损失精度；转回整数使用 <c>(int)</c>
    /// 向零截断，非整数分量会丢失小数，不做四舍五入或范围保护。
    /// </remarks>
    [Serializable]
    public struct SerializedVector2
    {
        /// <summary>X 轴分量。</summary>
        public float x;
        /// <summary>Y 轴分量。</summary>
        public float y;

        /// <summary>
        /// 按分量创建向量。
        /// </summary>
        /// <param name="x">X 分量。</param>
        /// <param name="y">Y 分量。</param>
        public SerializedVector2(float x, float y)
        {
            this.x = x;
            this.y = y;
        }

        /// <summary>
        /// 返回 <c>(x,y)</c> 形式的字符串，便于调试输出。
        /// </summary>
        /// <returns>按当前区域格式输出的二维分量，不作为存档格式。</returns>
        public override string ToString()
        {
            return $"({x},{y})";
        }

        /// <summary>从 <see cref="Vector2"/> 隐式转换（逐分量复制）。</summary>
        /// <param name="vector2">要复制分量的 Unity 向量。</param>
        /// <returns>保留两个浮点分量的序列化值。</returns>
        public static implicit operator SerializedVector2(Vector2 vector2)
        {
            return new SerializedVector2(vector2.x, vector2.y);
        }

        /// <summary>隐式转换回 <see cref="Vector2"/>（逐分量复制）。</summary>
        /// <param name="vector2">保存二维分量的序列化值。</param>
        /// <returns>由两个存档分量还原的 Unity 向量。</returns>
        public static implicit operator Vector2(SerializedVector2 vector2)
        {
            return new Vector2(vector2.x, vector2.y);
        }

        /// <summary>从 <see cref="Vector2Int"/> 隐式转换，各整数分量转为 float 存储。</summary>
        /// <param name="vector2">源整数向量，大整数转入时可能舍入。</param>
        /// <returns>以浮点数保存两个整数分量的序列化值。</returns>
        public static implicit operator SerializedVector2(Vector2Int vector2)
        {
            return new SerializedVector2(vector2.x, vector2.y);
        }

        /// <summary>隐式转换为 <see cref="Vector2Int"/>（<c>(int)</c> 截断取整，非整数分量丢失小数）。</summary>
        /// <param name="vector2">保存二维分量的序列化值。</param>
        /// <returns>在整数可表示范围内逐分量向零截断的向量。</returns>
        public static implicit operator Vector2Int(SerializedVector2 vector2)
        {
            return new Vector2Int((int)vector2.x, (int)vector2.y);
        }
    }

    /// <summary>
    /// 序列化向量类型与 Unity 向量类型的显式转换扩展方法；
    /// 与各类型上的隐式转换运算符等价，提供可读性更强的调用形式。
    /// </summary>
    public static class SerializedVectorExtensions
    {
        /// <summary>将 <see cref="SerializedVector3"/> 转换回 <see cref="Vector3"/>。</summary>
        /// <param name="sv3">保存三维分量的非空对象。</param>
        /// <returns>等值的 <see cref="Vector3"/>。</returns>
        /// <exception cref="NullReferenceException">源对象为 null。</exception>
        public static Vector3 ConvertToVector3(this SerializedVector3 sv3)
        {
            return new Vector3(sv3.x, sv3.y, sv3.z);
        }

        /// <summary>将 <see cref="Vector3"/> 转换为 <see cref="SerializedVector3"/>。</summary>
        /// <param name="v3">源向量。</param>
        /// <returns>等值的 <see cref="SerializedVector3"/>。</returns>
        public static SerializedVector3 ConvertToSVector3(this Vector3 v3)
        {
            return new SerializedVector3(v3.x, v3.y, v3.z);
        }

        /// <summary>将 <see cref="SerializedVector3"/> 转换为 <see cref="Vector3Int"/>（<c>(int)</c> 截断取整）。</summary>
        /// <param name="sv3">保存三维分量的非空对象。</param>
        /// <returns>截断取整后的 <see cref="Vector3Int"/>。</returns>
        /// <exception cref="NullReferenceException">源对象为 null。</exception>
        public static Vector3Int ConvertToVector3Int(this SerializedVector3 sv3)
        {
            return new Vector3Int((int)sv3.x, (int)sv3.y, (int)sv3.z);
        }

        /// <summary>将三维整数向量保存为使用浮点分量的 <see cref="SerializedVector3"/>。</summary>
        /// <param name="v3">源向量。</param>
        /// <returns>逐分量转为 float 后的 <see cref="SerializedVector3"/>，大整数可能损失精度。</returns>
        public static SerializedVector3 ConvertToSVector3Int(this Vector3Int v3)
        {
            return new SerializedVector3(v3.x, v3.y, v3.z);
        }

        /// <summary>从序列化值还原 Unity 二维向量。反向转换使用同名重载 <see cref="ConvertToSVector2(Vector2)"/>。</summary>
        /// <param name="sv2">源向量。</param>
        /// <returns>等值的 <see cref="Vector2"/>。</returns>
        public static Vector2 ConvertToSVector2(this SerializedVector2 sv2)
        {
            return new Vector2(sv2.x, sv2.y);
        }

        /// <summary>将 <see cref="SerializedVector2"/> 转换为 <see cref="Vector2Int"/>（<c>(int)</c> 截断取整）。</summary>
        /// <param name="sv2">源向量。</param>
        /// <returns>截断取整后的 <see cref="Vector2Int"/>。</returns>
        public static Vector2Int ConvertToVector2Int(this SerializedVector2 sv2)
        {
            return new Vector2Int((int)sv2.x, (int)sv2.y);
        }

        /// <summary>将 <see cref="Vector2"/> 转换为 <see cref="SerializedVector2"/>。</summary>
        /// <param name="v2">源向量。</param>
        /// <returns>等值的 <see cref="SerializedVector2"/>。</returns>
        public static SerializedVector2 ConvertToSVector2(this Vector2 v2)
        {
            return new SerializedVector2(v2.x, v2.y);
        }

        /// <summary>将 <see cref="Vector2Int"/> 转换为 <see cref="SerializedVector2"/>。</summary>
        /// <param name="v2">源向量。</param>
        /// <returns>逐分量转为 float 后的 <see cref="SerializedVector2"/>，大整数可能损失精度。</returns>
        public static SerializedVector2 ConvertToSVector2(this Vector2Int v2)
        {
            return new SerializedVector2(v2.x, v2.y);
        }
    }
}

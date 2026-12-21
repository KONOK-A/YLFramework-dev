using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Extensions
{
    /// <summary>
    /// 数学与数字扩展：随机取项、角度/弧度换算、三角函数、方向换算。
    /// </summary>
    public static class MathExtension
    {
        /// <summary>按随机下标读取一项，保留列表内容。</summary>
        /// <typeparam name="T">列表元素类型。</typeparam>
        /// <param name="list">至少有一项的列表。</param>
        /// <returns>Unity 随机选中的元素。</returns>
        /// <exception cref="System.ArgumentOutOfRangeException">列表没有元素。</exception>
        public static T GetRandomItem<T>(this List<T> list)
        {
            return list[UnityEngine.Random.Range(0, list.Count)];
        }

        /// <summary>随机选中一项并从原列表移除该位置的元素。</summary>
        /// <typeparam name="T">列表元素类型。</typeparam>
        /// <param name="list">至少有一项的可修改列表。</param>
        /// <returns>本次移除的元素。</returns>
        /// <exception cref="System.ArgumentOutOfRangeException">列表没有元素。</exception>
        public static T GetAndRemoveRandomItem<T>(this List<T> list)
        {
            var randomIndex = UnityEngine.Random.Range(0, list.Count);
            var randomItem = list[randomIndex];
            list.RemoveAt(randomIndex);
            return randomItem;
        }

        /// <summary>修改精灵的透明度，保留 RGB 分量。</summary>
        /// <param name="self">要调整的精灵渲染器。</param>
        /// <param name="alpha">直接写入的透明度，通常为 0 到 1。</param>
        /// <returns>原渲染器。</returns>
        public static SpriteRenderer Alpha(this SpriteRenderer self, float alpha)
        {
            return self.ColorAlpha(alpha);
        }

        /// <summary>用当前数值作为插值比例，在两个端点之间线性插值。</summary>
        /// <param name="self">限制到 0 至 1 的比例。</param>
        /// <param name="a">比例为 0 时的值。</param>
        /// <param name="b">比例为 1 时的值。</param>
        /// <returns>限制比例后的插值结果。</returns>
        public static float Lerp(this float self, float a, float b)
        {
            return Mathf.Lerp(a, b, self);
        }

        /// <summary>计算浮点数的绝对值。</summary>
        /// <param name="self">待取绝对值的数。</param>
        /// <returns>输入的绝对值。</returns>
        public static float Abs(this float self)
        {
            return Mathf.Abs(self);
        }

        /// <summary>先按整数求绝对值，再转换为单精度浮点数。</summary>
        /// <param name="self">除 int.MinValue 以外的整数。</param>
        /// <returns>绝对值，较大整数可能损失精度。</returns>
        /// <exception cref="System.OverflowException">输入为 int.MinValue。</exception>
        public static float Abs(this int self)
        {
            return Mathf.Abs(self);
        }

        /// <summary>用正负一表示数值的符号，零按正数处理。</summary>
        /// <param name="self">要判断符号的数。</param>
        /// <returns>负数返回 -1，零或正数返回 1。</returns>
        public static float Sign(this float self)
        {
            return Mathf.Sign(self);
        }

        /// <inheritdoc cref="Sign(float)"/>
        public static float Sign(this int self)
        {
            return Mathf.Sign(self);
        }

        /// <summary>按弧度计算余弦。</summary>
        /// <param name="self">以弧度表示的角。</param>
        /// <returns>该角的余弦值。</returns>
        public static float CosAsRad(this float self)
        {
            return Mathf.Cos(self);
        }

        /// <inheritdoc cref="CosAsRad(float)"/>
        public static float CosAsRad(this int self)
        {
            return Mathf.Cos(self);
        }

        /// <summary>按弧度计算正弦。</summary>
        /// <param name="self">以弧度表示的角。</param>
        /// <returns>该角的正弦值。</returns>
        public static float SinAsRad(this float self)
        {
            return Mathf.Sin(self);
        }

        /// <inheritdoc cref="SinAsRad(float)"/>
        public static float SinAsRad(this int self)
        {
            return Mathf.Sin(self);
        }

        /// <summary>按度数计算余弦。</summary>
        /// <param name="self">以度表示的角。</param>
        /// <returns>换算为弧度后求得的余弦值。</returns>
        public static float CosAsDeg(this float self)
        {
            return Mathf.Cos(self * Mathf.Deg2Rad);
        }

        /// <inheritdoc cref="CosAsDeg(float)"/>
        public static float CosAsDeg(this int self)
        {
            return Mathf.Cos(self * Mathf.Deg2Rad);
        }

        /// <summary>按度数计算正弦。</summary>
        /// <param name="self">以度表示的角。</param>
        /// <returns>换算为弧度后求得的正弦值。</returns>
        public static float SinAsDeg(this float self)
        {
            return Mathf.Sin(self * Mathf.Deg2Rad);
        }

        /// <inheritdoc cref="SinAsDeg(float)"/>
        public static float SinAsDeg(this int self)
        {
            return Mathf.Sin(self * Mathf.Deg2Rad);
        }

        /// <summary>将度数换算为弧度。</summary>
        /// <param name="self">以度表示的角。</param>
        /// <returns>对应的弧度值，不限制圈数。</returns>
        public static float Deg2Rad(this float self)
        {
            return self * Mathf.Deg2Rad;
        }

        /// <inheritdoc cref="Deg2Rad(float)"/>
        public static float Deg2Rad(this int self)
        {
            return self * Mathf.Deg2Rad;
        }

        /// <summary>将弧度换算为度数。</summary>
        /// <param name="self">以弧度表示的角。</param>
        /// <returns>对应的度数，不限制圈数。</returns>
        public static float Rad2Deg(this float self)
        {
            return self * Mathf.Rad2Deg;
        }

        /// <inheritdoc cref="Rad2Deg(float)"/>
        public static float Rad2Deg(this int self)
        {
            return self * Mathf.Rad2Deg;
        }

        /// <inheritdoc cref="AngleToDirection2D(float)"/>
        public static Vector2 AngleToDirection2D(this int self)
        {
            return new Vector2(self.CosAsDeg(), self.SinAsDeg());
        }

        /// <summary>按度数求 XY 平面上的朝向。</summary>
        /// <param name="self">从正 X 轴向正 Y 轴为正的角度，单位为度。</param>
        /// <returns>以余弦为 x、正弦为 y 的单位方向。</returns>
        public static Vector2 AngleToDirection2D(this float self)
        {
            return new Vector2(self.CosAsDeg(), self.SinAsDeg());
        }

        /// <inheritdoc cref="RadiansToDirection2D(float)"/>
        public static Vector2 RadiansToDirection2D(this int self)
        {
            return new Vector2(self.CosAsRad(), self.SinAsRad());
        }

        /// <summary>按弧度求 XY 平面上的朝向。</summary>
        /// <param name="self">从正 X 轴向正 Y 轴为正的角度，单位为弧度。</param>
        /// <returns>以余弦为 x、正弦为 y 的单位方向。</returns>
        public static Vector2 RadiansToDirection2D(this float self)
        {
            return new Vector2(self.CosAsRad(), self.SinAsRad());
        }

        /// <summary>求向量相对正 X 轴的有符号角度。</summary>
        /// <param name="self">无需归一化的二维方向。</param>
        /// <returns>从正 X 轴向正 Y 轴为正，范围为 -180 到 180 度，零向量返回 0。</returns>
        public static float ToAngle(this Vector2 self)
        {
            return Mathf.Atan2(self.y, self.x).Rad2Deg();
        }

        /// <summary>求向量相对正 X 轴的有符号弧度。</summary>
        /// <param name="self">无需归一化的二维方向。</param>
        /// <returns>从正 X 轴向正 Y 轴为正，范围为 -π 到 π 弧度，零向量返回 0。</returns>
        public static float ToRadians(this Vector2 self)
        {
            return Mathf.Atan2(self.y, self.x);
        }
    }
}

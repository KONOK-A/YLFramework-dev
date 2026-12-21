using System;
using UnityEngine;

namespace YLFramework.Extensions
{
    /// <summary>
    /// 基于 Ray 的原点和方向计算距离与最近点，按具体方法区分无限直线和射线半轴。
    /// </summary>
    public static class RayExtensions
    {
        /// <summary>计算两条无限直线间的最短距离，零方向按原点处理。</summary>
        /// <param name="ray">确定第一条直线的原点与方向。</param>
        /// <param name="other">同一空间内的第二条直线。</param>
        /// <returns>两直线的非负间距，相交时为零。</returns>
        /// <exception cref="ArgumentException">距离无法表示为有限 float。</exception>
        public static float MinimumDistance(this Ray ray, Ray other)
        {
            Vector3 u = ray.direction;
            Vector3 v = other.direction;
            double nx = (double)u.y * v.z - (double)u.z * v.y;
            double ny = (double)u.z * v.x - (double)u.x * v.z;
            double nz = (double)u.x * v.y - (double)u.y * v.x;
            double lengthSquared = nx * nx + ny * ny + nz * nz;
            if (lengthSquared == 0)
            {
                return Dot(u, u) == 0 ? other.Distance(ray.origin) : ray.Distance(other.origin);
            }

            double dx = (double)other.origin.x - ray.origin.x;
            double dy = (double)other.origin.y - ray.origin.y;
            double dz = (double)other.origin.z - ray.origin.z;
            // 距离不经过 float 最近点重建，避免近乎平行时巨大的参数放大舍入误差。
            return FiniteParameter(Math.Abs(dx * nx + dy * ny + dz * nz) / Math.Sqrt(lengthSquared));
        }

        /// <summary>求两条无限直线上的一对最近点，允许落在原点后方。</summary>
        /// <param name="ray">确定第一条直线的原点与方向。</param>
        /// <param name="other">同一空间内的第二条直线。</param>
        /// <param name="rayPoint">第一条直线上的最近点，零方向时为原点。</param>
        /// <param name="otherPoint">第二条直线上与之对应的最近点，零方向时为原点。</param>
        /// <exception cref="ArgumentException">最近点参数无法表示为有限 float。</exception>
        public static void GetClosestPoints(this Ray ray, Ray other, out Vector3 rayPoint, out Vector3 otherPoint)
        {
            ray.GetClosestPoints(other, out float first, out float second);
            rayPoint = ray.GetPoint(first);
            otherPoint = other.GetPoint(second);
        }

        /// <summary>求两条无限直线的最近点参数，平行时选取一组解。</summary>
        /// <param name="ray">确定第一条直线的原点与方向。</param>
        /// <param name="other">同一空间内的第二条直线。</param>
        /// <param name="rayParameter">传给第一条射线 GetPoint 的参数，负数表示在原点后方。</param>
        /// <param name="otherParameter">传给第二条射线 GetPoint 的有符号参数，零方向的射线取 0。</param>
        /// <exception cref="ArgumentException">最近点参数无法表示为有限 float。</exception>
        public static void GetClosestPoints(this Ray ray, Ray other, out float rayParameter, out float otherParameter)
        {
            Vector3 u = ray.direction;
            Vector3 v = other.direction;
            Vector3 delta = other.origin - ray.origin;
            double a = Dot(u, u);
            double c = Dot(v, v);
            double first = 0;
            double second = 0;
            if (a == 0)
            {
                if (c != 0)
                {
                    second = -Dot(delta, v) / c;
                }
            }
            else if (c == 0)
            {
                first = Dot(delta, u) / a;
            }
            else
            {
                // 用 double 叉积求分母，避免 a*c-b*b 在近乎平行时消减为零。
                double nx = (double)u.y * v.z - (double)u.z * v.y;
                double ny = (double)u.z * v.x - (double)u.x * v.z;
                double nz = (double)u.x * v.y - (double)u.y * v.x;
                double denominator = nx * nx + ny * ny + nz * nz;
                // 平行线有无数组解。优先把第二个原点投到第一条线上，投影在后方时改用另一个原点。
                if (denominator == 0)
                {
                    first = Dot(delta, u) / a;
                    if (first < 0)
                    {
                        first = 0;
                        second = -Dot(delta, v) / c;
                    }
                }
                else
                {
                    first = (((double)delta.y * v.z - (double)delta.z * v.y) * nx
                        + ((double)delta.z * v.x - (double)delta.x * v.z) * ny
                        + ((double)delta.x * v.y - (double)delta.y * v.x) * nz) / denominator;
                    second = (((double)delta.y * u.z - (double)delta.z * u.y) * nx
                        + ((double)delta.z * u.x - (double)delta.x * u.z) * ny
                        + ((double)delta.x * u.y - (double)delta.y * u.x) * nz) / denominator;
                }
            }
            rayParameter = FiniteParameter(first);
            otherParameter = FiniteParameter(second);
        }

        /// <summary>计算点到无限直线的距离，投影可以落在反向延长线上。</summary>
        /// <param name="ray">给出投影的原点和方向。</param>
        /// <param name="point">同一坐标空间内的待测点。</param>
        /// <returns>点到直线的非负距离，方向为零时取到原点的距离。</returns>
        /// <exception cref="ArgumentException">距离无法表示为有限 float。</exception>
        public static float Distance(this Ray ray, Vector3 point)
        {
            return PointDistance(ray, point, halfLine: false);
        }

        /// <summary>计算点到射线半轴的最短距离。</summary>
        /// <param name="ray">给出投影的原点和方向。</param>
        /// <param name="point">同一坐标空间内的待测点。</param>
        /// <returns>点到射线的非负距离，方向为零或投影在后方时取到原点的距离。</returns>
        /// <exception cref="ArgumentException">距离无法表示为有限 float。</exception>
        public static float DistanceToRay(this Ray ray, Vector3 point)
        {
            return PointDistance(ray, point, halfLine: true);
        }

        /// <summary>按直线或半轴投影计算点距，零方向退化为到原点的距离。</summary>
        private static float PointDistance(Ray ray, Vector3 point, bool halfLine)
        {
            double dx = (double)point.x - ray.origin.x;
            double dy = (double)point.y - ray.origin.y;
            double dz = (double)point.z - ray.origin.z;
            double lengthSquared = Dot(ray.direction, ray.direction);
            double parameter = lengthSquared == 0 ? 0
                : (dx * ray.direction.x + dy * ray.direction.y + dz * ray.direction.z) / lengthSquared;
            if (halfLine && parameter < 0)
            {
                parameter = 0;
            }

            dx -= parameter * ray.direction.x;
            dy -= parameter * ray.direction.y;
            dz -= parameter * ray.direction.z;
            return FiniteParameter(Math.Sqrt(dx * dx + dy * dy + dz * dz));
        }

        /// <summary>以 double 计算点积，避免先以 float 进行分量乘法造成溢出或精度损失。</summary>
        private static double Dot(Vector3 a, Vector3 b) =>
            (double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z;

        /// <summary>将可表示的有限 double 转为 float，否则抛出 ArgumentException。</summary>
        private static float FiniteParameter(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > float.MaxValue)
            {
                throw new ArgumentException("几何参数必须可表示为有限 float。");
            }

            return (float)value;
        }
    }
}

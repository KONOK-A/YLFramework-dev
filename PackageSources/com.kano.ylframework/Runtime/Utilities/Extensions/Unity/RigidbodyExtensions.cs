using System;
using UnityEngine;

namespace YLFramework.Extensions
{
    /// <summary>按给定的竖直初速度求到达目标所需的完整初速度，可选择写入刚体。</summary>
    /// <remarks>假定重力恒定，无阻力且无运动约束，取最晚的正到达时间。连续解不保证物理引擎离散步进后恰好落在目标上。</remarks>
    public static class RigidbodyExtensions
    {
        /// <summary>按刚体的重力开关和 Physics.gravity 计算三维抛体初速度，保留当前速度。</summary>
        /// <param name="rigidbody">提供世界起点和重力开关的刚体。</param>
        /// <param name="upSpeed">沿世界 Y 轴的初速度，单位为世界单位每秒，可以为负。</param>
        /// <param name="targetPosition">世界空间目标位置。</param>
        /// <returns>世界空间三维初速度，单位为世界单位每秒。</returns>
        /// <exception cref="ArgumentNullException">刚体为空或已销毁。</exception>
        /// <exception cref="ArgumentException">参与计算的位置、初速度或有效重力含非有限分量。</exception>
        /// <exception cref="InvalidOperationException">无法确定最晚的正到达时间，或所需速度超出有限 float 的范围。</exception>
        public static Vector3 ParabolicMotionVelocity(this Rigidbody rigidbody, float upSpeed, Vector3 targetPosition)
        {
            if (rigidbody == null)
            {
                throw new ArgumentNullException(nameof(rigidbody));
            }

            return CalculateVelocity(rigidbody.position, upSpeed, targetPosition,
                rigidbody.useGravity ? Physics.gravity : Vector3.zero);
        }

        /// <summary>求解成功后覆盖三维刚体的速度，计算失败时保留原速度。</summary>
        /// <param name="rigidbody">提供起点和重力开关并接收初速度的刚体。</param>
        /// <param name="upSpeed">沿世界 Y 轴的初速度，单位为世界单位每秒，可以为负。</param>
        /// <param name="targetPosition">世界空间目标位置。</param>
        /// <exception cref="ArgumentNullException">刚体为空或已销毁。</exception>
        /// <exception cref="ArgumentException">参与计算的位置、初速度或有效重力含非有限分量。</exception>
        /// <exception cref="InvalidOperationException">无法确定最晚的正到达时间，或所需速度超出有限 float 的范围。</exception>
        public static void ParabolicMotion(this Rigidbody rigidbody, float upSpeed, Vector3 targetPosition)
        {
            Vector3 velocity = rigidbody.ParabolicMotionVelocity(upSpeed, targetPosition);
#if UNITY_6000_0_OR_NEWER
            rigidbody.linearVelocity = velocity;
#else
            rigidbody.velocity = velocity;
#endif
        }

        /// <summary>按 Physics2D.gravity 与 gravityScale 的乘积计算二维抛体初速度，保留当前速度。</summary>
        /// <param name="rigidbody">提供世界起点和重力缩放的二维刚体。</param>
        /// <param name="upSpeed">沿世界 Y 轴的初速度，单位为世界单位每秒，可以为负。</param>
        /// <param name="targetPosition">世界空间目标位置，忽略 z 分量。</param>
        /// <returns>世界 XY 平面内的初速度，单位为世界单位每秒。</returns>
        /// <exception cref="ArgumentNullException">刚体为空或已销毁。</exception>
        /// <exception cref="ArgumentException">参与计算的位置、初速度或有效重力含非有限分量。</exception>
        /// <exception cref="InvalidOperationException">无法确定最晚的正到达时间，或所需速度超出有限 float 的范围。</exception>
        public static Vector2 ParabolicMotionVelocity(this Rigidbody2D rigidbody, float upSpeed, Vector3 targetPosition)
        {
            if (rigidbody == null)
            {
                throw new ArgumentNullException(nameof(rigidbody));
            }

            Vector2 acceleration = Physics2D.gravity * rigidbody.gravityScale;
            return CalculateVelocity(rigidbody.position, upSpeed,
                new Vector3(targetPosition.x, targetPosition.y, 0), acceleration);
        }

        /// <summary>求解成功后覆盖二维刚体的速度，计算失败时保留原速度。</summary>
        /// <param name="rigidbody">提供起点和重力缩放并接收初速度的二维刚体。</param>
        /// <param name="upSpeed">沿世界 Y 轴的初速度，单位为世界单位每秒，可以为负。</param>
        /// <param name="targetPosition">世界空间目标位置，忽略 z 分量。</param>
        /// <exception cref="ArgumentNullException">刚体为空或已销毁。</exception>
        /// <exception cref="ArgumentException">参与计算的位置、初速度或有效重力含非有限分量。</exception>
        /// <exception cref="InvalidOperationException">无法确定最晚的正到达时间，或所需速度超出有限 float 的范围。</exception>
        public static void ParabolicMotion(this Rigidbody2D rigidbody, float upSpeed, Vector3 targetPosition)
        {
            Vector2 velocity = rigidbody.ParabolicMotionVelocity(upSpeed, targetPosition);
#if UNITY_6000_0_OR_NEWER
            rigidbody.linearVelocity = velocity;
#else
            rigidbody.velocity = velocity;
#endif
        }

        /// <summary>用竖直方程确定最晚正到达时间，再求解横向初速度，并拒绝非有限或不可达的结果。</summary>
        private static Vector3 CalculateVelocity(Vector3 origin, float upSpeed, Vector3 target, Vector3 acceleration)
        {
            if (!Finite(origin) || !Finite(target) || !Finite(acceleration) || float.IsNaN(upSpeed) || float.IsInfinity(upSpeed))
            {
                throw new ArgumentException("位置、速度和有效重力必须是有限值。");
            }

            double height = (double)target.y - origin.y;
            double time;
            // Y 方向先确定飞行时间。没有竖直加速度时只能靠初速度定时，二者都为零时同高度也没有唯一解。
            if (acceleration.y == 0)
            {
                if (upSpeed == 0)
                {
                    throw new InvalidOperationException("零竖直速度与零竖直重力无法确定正到达时间。");
                }

                time = height / upSpeed;
            }
            else
            {
                double discriminant = (double)upSpeed * upSpeed + 2.0 * acceleration.y * height;
                if (discriminant < 0)
                {
                    throw new InvalidOperationException("目标高度不可达。");
                }

                double root = Math.Sqrt(discriminant);
                // 稳定求根，避免极小高度差时 -v + sqrt(v*v + 2*a*h) 的消减。
                double q = -upSpeed - (upSpeed >= 0 ? root : -root);
                double first = q / acceleration.y;
                double second = q == 0 ? 0 : -2 * height / q;
                time = Math.Max(first, second);
            }
            if (time <= 0 || double.IsNaN(time) || double.IsInfinity(time))
            {
                throw new InvalidOperationException("目标没有正到达时间。");
            }

            double x = ((double)target.x - origin.x) / time - 0.5 * acceleration.x * time;
            double z = ((double)target.z - origin.z) / time - 0.5 * acceleration.z * time;
            var velocity = new Vector3((float)x, upSpeed, (float)z);
            if (!Finite(velocity))
            {
                throw new InvalidOperationException("所需速度无法表示为有限 float。");
            }

            return velocity;
        }

        /// <summary>判断向量的三个分量是否都既非 NaN 也非无穷大。</summary>
        private static bool Finite(Vector3 value) =>
            !float.IsNaN(value.x) && !float.IsInfinity(value.x)
            && !float.IsNaN(value.y) && !float.IsInfinity(value.y)
            && !float.IsNaN(value.z) && !float.IsInfinity(value.z);
    }
}

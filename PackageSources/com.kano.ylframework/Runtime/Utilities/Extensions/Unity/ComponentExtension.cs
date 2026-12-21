using System;
using UnityEngine;
using YLFramework.Foundation;

namespace YLFramework.Extensions
{
    /// <summary>从组件访问和修改对象的变换、层级与显隐状态，多数修改方法返回原组件以便链式调用。</summary>
    /// <remarks>
    /// 显隐操作改变 GameObject 的 activeSelf，不切换组件的 enabled。调整父子关系时保留世界变换，新增组件可能触发 Unity 回调。
    /// <para>查询变换前会先访问组件的 transform。即使查询有默认值，仍需传入有效组件。
    /// 销毁方法中仅 Gracefully 版本会跳过空引用和已销毁的组件。</para>
    /// </remarks>
    public static class ComponentExtension
    {
        #region 初始化

        /// <summary>重置局部变换，位置归零、旋转设为单位旋转、缩放设为一。</summary>
        /// <typeparam name="T">随对象重置变换的组件类型。</typeparam>
        /// <param name="self">要重置其 Transform 的组件。</param>
        /// <returns>原组件。</returns>
        public static T TransformLocalIdentity<T>(this T self) where T : Component
        {
            self.transform.localPosition = Vector3.zero;
            self.transform.localRotation = Quaternion.identity;
            self.transform.localScale = Vector3.one;
            return self;
        }

        /// <summary>重置世界位置和世界旋转，同时将局部缩放设为一。</summary>
        /// <typeparam name="T">随对象重置变换的组件类型。</typeparam>
        /// <param name="self">要重置其 Transform 的组件。</param>
        /// <returns>原组件。</returns>
        public static T TransformIdentity<T>(this T self) where T : Component
        {
            Transform transform = self.transform;
            if (transform != null)
            {
                transform.position = Vector3.zero;
                transform.rotation = Quaternion.identity;
                transform.localScale = Vector3.one;
            }
            return self;
        }

        #endregion

        #region 位置设置
        /// <summary>以三维向量设置组件所在对象的世界位置。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其世界位置的组件。</param>
        /// <param name="position">目标世界坐标。</param>
        /// <returns>原组件。</returns>
        public static T Position<T>(this T self, Vector3 position) where T : Component
        {
            var transform = self.transform;
            if (transform != null)
            {
                transform.position = position;
            }

            return self;
        }
        /// <summary>读取组件所在对象的世界位置。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>世界坐标，取得的 Transform 无效时为零向量。</returns>
        public static Vector3 Position(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.position : Vector3.zero;
        }
        /// <summary>按三个分量设置世界位置。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其世界位置的组件。</param>
        /// <param name="x">世界 X 坐标。</param>
        /// <param name="y">世界 Y 坐标。</param>
        /// <param name="z">世界 Z 坐标。</param>
        /// <returns>原组件。</returns>
        public static T Position<T>(this T selfComponent, float x, float y, float z) where T : Component
        {
            if (selfComponent.transform != null)
            {
                selfComponent.transform.position = new Vector3(x, y, z);
            }
            return selfComponent;
        }
        /// <summary>读取世界位置在 XY 平面上的投影。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>世界位置的 x、y 分量，取得的 Transform 无效时为零向量。</returns>
        public static Vector2 Position2D(this Component self)
        {
            var transform = self.transform;
            return transform != null ? new Vector2(self.PositionX(), self.PositionY()) : Vector2.zero;
        }
        /// <summary>以二维向量设置世界位置，保持世界 z。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其世界位置的组件。</param>
        /// <param name="position">目标世界 x、y 坐标。</param>
        /// <returns>原组件。</returns>
        public static T Position2D<T>(this T self, Vector2 position) where T : Component
        {
            if (self.transform != null)
            {
                var currentPosition = self.transform.position;
                currentPosition.x = position.x;
                currentPosition.y = position.y;
                self.transform.position = currentPosition;
            }
            return self;
        }
        /// <summary>按分量设置世界位置，保持世界 z。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其世界位置的组件。</param>
        /// <param name="x">世界 X 坐标。</param>
        /// <param name="y">世界 Y 坐标。</param>
        /// <returns>原组件。</returns>
        public static T Position2D<T>(this T self, float x, float y) where T : Component
        {
            var transform = self.transform;
            if (transform != null)
            {
                var currentPosition = transform.position;
                currentPosition.x = x;
                currentPosition.y = y;
                transform.position = currentPosition;
            }
            return self;
        }
        /// <summary>只修改世界位置的 x 分量。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其世界位置的组件。</param>
        /// <param name="x">新的世界 X 坐标。</param>
        /// <returns>原组件。</returns>
        public static T PositionX<T>(this T self, float x) where T : Component
        {
            var transform = self.transform;
            if (transform != null)
            {
                var position = transform.position;
                position.x = x;
                transform.position = position;
            }

            return self;
        }
        /// <summary>用当前世界 x 计算新值，再写回调用前读取的位置。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其世界位置的组件。</param>
        /// <param name="getter">接收原世界 x 并同步返回新 x 的函数。</param>
        /// <returns>原组件。</returns>
        public static T PositionX<T>(this T selfComponent, Func<float, float> getter) where T : Component
        {
            if (selfComponent.transform != null)
            {
                var position = selfComponent.transform.position;
                position.x = getter(position.x);
                selfComponent.transform.position = position;
            }
            return selfComponent;
        }
        /// <summary>读取世界位置的横坐标。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>世界 X 坐标，取得的 Transform 无效时为 0。</returns>
        public static float PositionX(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.position.x : 0;
        }
        /// <summary>只修改世界位置的 y 分量。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其世界位置的组件。</param>
        /// <param name="y">新的世界 Y 坐标。</param>
        /// <returns>原组件。</returns>
        public static T PositionY<T>(this T self, float y) where T : Component
        {
            var transform = self.transform;
            if (transform != null)
            {
                var position = transform.position;
                position.y = y;
                transform.position = position;
            }
            return self;
        }
        /// <summary>用当前世界 y 计算新值，再写回调用前读取的位置。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其世界位置的组件。</param>
        /// <param name="getter">接收原世界 y 并同步返回新 y 的函数。</param>
        /// <returns>原组件。</returns>
        public static T PositionY<T>(this T selfComponent, Func<float, float> getter) where T : Component
        {
            if (selfComponent.transform != null)
            {
                var position = selfComponent.transform.position;
                position.y = getter(position.y);
                selfComponent.transform.position = position;
            }
            return selfComponent;
        }
        /// <summary>读取世界位置的纵坐标。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>世界 Y 坐标，取得的 Transform 无效时为 0。</returns>
        public static float PositionY(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.position.y : 0;
        }
        /// <summary>只修改世界位置的 z 分量。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其世界位置的组件。</param>
        /// <param name="z">新的世界 Z 坐标。</param>
        /// <returns>原组件。</returns>
        public static T PositionZ<T>(this T self, float z) where T : Component
        {
            var transform = self.transform;
            if (transform != null)
            {
                var position = transform.position;
                position.z = z;
                transform.position = position;
            }
            return self;
        }
        /// <summary>仅当组件存活时计算并写回新的世界 z。</summary>
        /// <typeparam name="T">调用扩展的组件类型。</typeparam>
        /// <param name="self">要移动的组件，空引用或已销毁时跳过。</param>
        /// <param name="getter">接收原世界 z 并同步返回新 z 的函数。</param>
        /// <returns>原引用，包括被跳过的组件。</returns>
        public static T PositionZ<T>(this T self, Func<float, float> getter) where T : Component
        {
            if (self != null)
            {
                var position = self.transform.position;
                position.z = getter(position.z);
                self.transform.position = position;
            }
            return self;
        }
        /// <summary>读取世界位置的 z 分量。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>世界 Z 坐标，取得的 Transform 无效时为 0。</returns>
        public static float PositionZ(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.position.z : 0;
        }
        /// <summary>以三维向量设置相对父级的位置。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其局部位置的组件。</param>
        /// <param name="localPosition">目标局部坐标。</param>
        /// <returns>原组件。</returns>
        public static T LocalPosition<T>(this T self, Vector3 localPosition) where T : Component
        {
            var transform = self.transform;
            if (transform != null)
            {
                transform.localPosition = localPosition;
            }
            return self;
        }
        /// <summary>按三个分量设置相对父级的位置。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其局部位置的组件。</param>
        /// <param name="x">局部 X 坐标。</param>
        /// <param name="y">局部 Y 坐标。</param>
        /// <param name="z">局部 Z 坐标。</param>
        /// <returns>原组件。</returns>
        public static T LocalPosition<T>(this T selfComponent, float x, float y, float z) where T : Component
        {
            if (selfComponent.transform != null)
            {
                selfComponent.transform.localPosition = new Vector3(x, y, z);
            }
            return selfComponent;
        }
        /// <summary>读取组件所在对象相对父级的位置。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>局部坐标，取得的 Transform 无效时为零向量。</returns>
        public static Vector3 LocalPosition(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.localPosition : Vector3.zero;
        }
        /// <summary>读取相对父级的平面位置。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>局部位置的 x、y 分量，取得的 Transform 无效时为零向量。</returns>
        public static Vector2 LocalPosition2D(this Component self)
        {
            var transform = self.transform;
            return transform != null ? new Vector2(transform.localPosition.x, transform.localPosition.y) : Vector2.zero;
        }
        /// <summary>设置局部位置的 x、y，保持局部 z。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其局部位置的组件。</param>
        /// <param name="x">局部 X 坐标。</param>
        /// <param name="y">局部 Y 坐标。</param>
        /// <returns>原组件。</returns>
        public static T LocalPosition2D<T>(this T self, float x, float y) where T : Component
        {
            var transform = self.transform;
            if (transform != null)
            {
                var currentLocalPosition = transform.localPosition;
                currentLocalPosition.x = x;
                currentLocalPosition.y = y;
                transform.localPosition = currentLocalPosition;
            }
            return self;
        }
        /// <summary>只修改局部位置的 x 分量。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其局部位置的组件。</param>
        /// <param name="x">新的局部 X 坐标。</param>
        /// <returns>原组件。</returns>
        public static T LocalPositionX<T>(this T self, float x) where T : Component
        {
            var transform = self.transform;
            if (transform != null)
            {
                var localPosition = transform.localPosition;
                localPosition.x = x;
                transform.localPosition = localPosition;
            }
            return self;
        }
        /// <summary>读取相对父级的横坐标。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>局部 X 坐标，取得的 Transform 无效时为 0。</returns>
        public static float LocalPositionX(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.localPosition.x : 0;
        }
        /// <summary>只修改局部位置的 y 分量。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其局部位置的组件。</param>
        /// <param name="y">新的局部 Y 坐标。</param>
        /// <returns>原组件。</returns>
        public static T LocalPositionY<T>(this T self, float y) where T : Component
        {
            var transform = self.transform;
            if (transform != null)
            {
                var localPosition = transform.localPosition;
                localPosition.y = y;
                transform.localPosition = localPosition;
            }
            return self;
        }
        /// <summary>读取相对父级的纵坐标。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>局部 Y 坐标，取得的 Transform 无效时为 0。</returns>
        public static float LocalPositionY(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.localPosition.y : 0;
        }
        /// <summary>只修改局部位置的 z 分量。</summary>
        /// <typeparam name="T">随对象移动的组件类型。</typeparam>
        /// <param name="self">要修改其局部位置的组件。</param>
        /// <param name="z">新的局部 Z 坐标。</param>
        /// <returns>原组件。</returns>
        public static T LocalPositionZ<T>(this T self, float z) where T : Component
        {
            var transform = self.transform;
            if (transform != null)
            {
                var localPosition = transform.localPosition;
                localPosition.z = z;
                transform.localPosition = localPosition;
            }
            return self;
        }
        /// <summary>读取局部位置的 z 分量。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>局部 Z 坐标，取得的 Transform 无效时为 0。</returns>
        public static float LocalPositionZ(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.localPosition.z : 0;
        }


        #endregion

        #region 旋转设置

        /// <summary>读取世界旋转。</summary>
        /// <typeparam name="T">用于读取旋转的组件类型。</typeparam>
        /// <param name="selfComponent">提供当前旋转的组件。</param>
        /// <returns>世界旋转四元数，取得的 Transform 无效时为单位旋转。</returns>
        public static Quaternion Rotation<T>(this T selfComponent) where T : Component
        {
            return selfComponent.transform != null ? selfComponent.transform.rotation : Quaternion.identity;
        }
        /// <summary>用四元数设置世界旋转。</summary>
        /// <typeparam name="T">随对象旋转的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其世界旋转的组件。</param>
        /// <param name="rotation">目标世界旋转。</param>
        /// <returns>原组件。</returns>
        public static T Rotation<T>(this T selfComponent, Quaternion rotation) where T : Component
        {
            if (selfComponent.transform != null)
            {
                selfComponent.transform.rotation = rotation;
            }
            return selfComponent;
        }
        /// <summary>读取相对父级的旋转。</summary>
        /// <typeparam name="T">用于读取旋转的组件类型。</typeparam>
        /// <param name="selfComponent">提供当前旋转的组件。</param>
        /// <returns>局部旋转四元数，取得的 Transform 无效时为单位旋转。</returns>
        public static Quaternion LocalRotation<T>(this T selfComponent) where T : Component
        {
            return selfComponent.transform != null ? selfComponent.transform.localRotation : Quaternion.identity;
        }
        /// <summary>用四元数设置相对父级的旋转。</summary>
        /// <typeparam name="T">随对象旋转的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其局部旋转的组件。</param>
        /// <param name="localRotation">目标局部旋转。</param>
        /// <returns>原组件。</returns>
        public static T LocalRotation<T>(this T selfComponent, Quaternion localRotation) where T : Component
        {
            if (selfComponent.transform != null)
            {
                selfComponent.transform.localRotation = localRotation;
            }
            return selfComponent;
        }

        /// <summary>以欧拉角读取世界旋转。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>世界空间的三轴角度，单位为度，取得的 Transform 无效时为零向量。</returns>
        public static Vector3 EulerAngles(this Component self)
        {
            return self.transform != null ? self.transform.eulerAngles : Vector3.zero;
        }
        /// <summary>以欧拉角设置世界旋转。</summary>
        /// <typeparam name="T">随对象旋转的组件类型。</typeparam>
        /// <param name="self">要修改其世界旋转的组件。</param>
        /// <param name="eulerAngles">世界空间的三轴角度，单位为度。</param>
        /// <returns>原组件。</returns>
        public static T EulerAngles<T>(this T self, Vector3 eulerAngles) where T : Component
        {
            if (self.transform != null)
            {
                self.transform.eulerAngles = eulerAngles;
            }
            return self;
        }
        /// <summary>替换世界欧拉角的 x 分量后写回旋转。</summary>
        /// <typeparam name="T">随对象旋转的组件类型。</typeparam>
        /// <param name="self">要修改其世界旋转的组件。</param>
        /// <param name="x">世界 X 轴角度，单位为度。</param>
        /// <returns>原组件。</returns>
        public static T EulerAnglesX<T>(this T self, float x) where T : Component
        {
            self.EulerAngles(self.EulerAngles().X(x));
            return self;
        }

        /// <summary>读取世界欧拉角的 x 分量。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>世界 X 轴角度，单位为度，取得的 Transform 无效时为 0。</returns>
        public static float EulerAnglesX(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.eulerAngles.x : 0;
        }


        /// <summary>替换世界欧拉角的 y 分量后写回旋转。</summary>
        /// <typeparam name="T">随对象旋转的组件类型。</typeparam>
        /// <param name="self">要修改其世界旋转的组件。</param>
        /// <param name="y">世界 Y 轴角度，单位为度。</param>
        /// <returns>原组件。</returns>
        public static T EulerAnglesY<T>(this T self, float y) where T : Component
        {
            self.EulerAngles(self.EulerAngles().Y(y));
            return self;
        }

        /// <summary>读取世界欧拉角的 y 分量。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>世界 Y 轴角度，单位为度，取得的 Transform 无效时为 0。</returns>
        public static float EulerAnglesY(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.eulerAngles.y : 0;
        }

        /// <summary>替换世界欧拉角的 z 分量后写回旋转。</summary>
        /// <typeparam name="T">随对象旋转的组件类型。</typeparam>
        /// <param name="self">要修改其世界旋转的组件。</param>
        /// <param name="z">世界 Z 轴角度，单位为度。</param>
        /// <returns>原组件。</returns>
        public static T EulerAnglesZ<T>(this T self, float z) where T : Component
        {
            self.EulerAngles(self.EulerAngles().Z(z));
            return self;
        }

        /// <summary>读取世界欧拉角的 z 分量。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>世界 Z 轴角度，单位为度，取得的 Transform 无效时为 0。</returns>
        public static float EulerAnglesZ(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.eulerAngles.z : 0;
        }

        /// <summary>以欧拉角读取相对父级的旋转。</summary>
        /// <typeparam name="T">用于读取旋转的组件类型。</typeparam>
        /// <param name="selfComponent">提供当前旋转的组件。</param>
        /// <returns>局部三轴角度，单位为度，取得的 Transform 无效时为零向量。</returns>
        public static Vector3 LocalEulerAngles<T>(this T selfComponent) where T : Component
        {
            return selfComponent.transform != null ? selfComponent.transform.localEulerAngles : Vector3.zero;
        }
        /// <summary>以欧拉角设置相对父级的旋转。</summary>
        /// <typeparam name="T">随对象旋转的组件类型。</typeparam>
        /// <param name="self">要修改其局部旋转的组件。</param>
        /// <param name="localEulerAngles">局部三轴角度，单位为度。</param>
        /// <returns>原组件。</returns>
        public static T LocalEulerAngles<T>(this T self, Vector3 localEulerAngles) where T : Component
        {
            if (self.transform != null)
            {
                self.transform.localEulerAngles = localEulerAngles;
            }
            return self;
        }

        /// <summary>替换局部欧拉角的 z 分量后写回旋转。</summary>
        /// <typeparam name="T">随对象旋转的组件类型。</typeparam>
        /// <param name="self">要修改其局部旋转的组件。</param>
        /// <param name="z">局部 Z 轴角度，单位为度。</param>
        /// <returns>原组件。</returns>
        public static T LocalEulerAnglesZ<T>(this T self, float z) where T : Component
        {
            self.LocalEulerAngles(self.LocalEulerAngles().Z(z));
            return self;
        }

        /// <summary>读取局部欧拉角的 z 分量。</summary>
        /// <param name="self">提供变换的组件。</param>
        /// <returns>局部 Z 轴角度，单位为度，取得的 Transform 无效时为 0。</returns>
        public static float LocalEulerAnglesZ(this Component self)
        {
            var transform = self.transform;
            return transform != null ? transform.localEulerAngles.z : 0;
        }

        #endregion

        #region 缩放设置
        /// <summary>读取含父级影响的世界缩放估计值。</summary>
        /// <typeparam name="T">用于读取缩放的组件类型。</typeparam>
        /// <param name="selfComponent">提供当前缩放的组件。</param>
        /// <returns>只读的 lossyScale，取得的 Transform 无效时为 Vector3.one。</returns>
        public static Vector3 Scale<T>(this T selfComponent) where T : Component
        {
            return selfComponent.transform != null ? selfComponent.transform.lossyScale : Vector3.one;
        }
        /// <summary>以向量覆盖三轴局部缩放。</summary>
        /// <typeparam name="T">随对象缩放的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其局部缩放的组件。</param>
        /// <param name="scale">各轴的局部缩放系数。</param>
        /// <returns>原组件。</returns>
        public static T LocalScale<T>(this T selfComponent, Vector3 scale) where T : Component
        {
            if (selfComponent.transform != null)
            {
                selfComponent.transform.localScale = scale;
            }
            return selfComponent;
        }
        /// <summary>读取相对父级的缩放。</summary>
        /// <typeparam name="T">用于读取缩放的组件类型。</typeparam>
        /// <param name="selfComponent">提供当前缩放的组件。</param>
        /// <returns>三轴局部缩放系数，取得的 Transform 无效时为零向量。</returns>
        public static Vector3 LocalScale<T>(this T selfComponent) where T : Component
        {
            return selfComponent.transform != null ? selfComponent.transform.localScale : Vector3.zero;
        }
        /// <summary>将三个轴设为相同的局部缩放。</summary>
        /// <typeparam name="T">随对象缩放的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其局部缩放的组件。</param>
        /// <param name="xyz">统一写入的缩放系数，不与原值相乘。</param>
        /// <returns>原组件。</returns>
        public static T LocalScale<T>(this T selfComponent, float xyz) where T : Component
        {
            if (selfComponent.transform != null)
            {
                selfComponent.transform.localScale = Vector3.one * xyz;
            }
            return selfComponent;
        }
        /// <summary>分别设置三轴局部缩放。</summary>
        /// <typeparam name="T">随对象缩放的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其局部缩放的组件。</param>
        /// <param name="x">局部 X 轴缩放系数。</param>
        /// <param name="y">局部 Y 轴缩放系数。</param>
        /// <param name="z">局部 Z 轴缩放系数。</param>
        /// <returns>原组件。</returns>
        public static T LocalScale<T>(this T selfComponent, float x, float y, float z) where T : Component
        {
            if (selfComponent.transform != null)
            {
                var localScale = selfComponent.transform.localScale;
                localScale.x = x;
                localScale.y = y;
                localScale.z = z;
                selfComponent.transform.localScale = localScale;
            }
            return selfComponent;
        }
        /// <summary>设置局部 X、Y 轴缩放，保留 Z 轴缩放。</summary>
        /// <typeparam name="T">随对象缩放的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其局部缩放的组件。</param>
        /// <param name="x">局部 X 轴缩放系数。</param>
        /// <param name="y">局部 Y 轴缩放系数。</param>
        /// <returns>原组件。</returns>
        public static T LocalScale2D<T>(this T selfComponent, float x, float y) where T : Component
        {
            if (selfComponent.transform != null)
            {
                var localScale = selfComponent.transform.localScale;
                localScale.x = x;
                localScale.y = y;
                selfComponent.transform.localScale = localScale;
            }
            return selfComponent;
        }
        /// <summary>只设置局部 X 轴缩放。</summary>
        /// <typeparam name="T">随对象缩放的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其局部缩放的组件。</param>
        /// <param name="x">新的缩放系数。</param>
        /// <returns>原组件。</returns>
        public static T LocalScaleX<T>(this T selfComponent, float x) where T : Component
        {
            if (selfComponent.transform != null)
            {
                var localScale = selfComponent.transform.localScale;
                localScale.x = x;
                selfComponent.transform.localScale = localScale;
            }
            return selfComponent;
        }
        /// <summary>读取局部 X 轴缩放。</summary>
        /// <typeparam name="T">用于读取缩放的组件类型。</typeparam>
        /// <param name="self">提供当前缩放的组件。</param>
        /// <returns>局部缩放的 x 分量，取得的 Transform 无效时为 0。</returns>
        public static float LocalScaleX<T>(this T self) where T : Component
        {
            return self.transform != null ? self.transform.localScale.x : 0;
        }
        /// <summary>只设置局部 Y 轴缩放。</summary>
        /// <typeparam name="T">随对象缩放的组件类型。</typeparam>
        /// <param name="self">要修改其局部缩放的组件。</param>
        /// <param name="y">新的缩放系数。</param>
        /// <returns>原组件。</returns>
        public static T LocalScaleY<T>(this T self, float y) where T : Component
        {
            if (self.transform != null)
            {
                var localScale = self.transform.localScale;
                localScale.y = y;
                self.transform.localScale = localScale;
            }
            return self;
        }
        /// <summary>读取局部 Y 轴缩放。</summary>
        /// <typeparam name="T">用于读取缩放的组件类型。</typeparam>
        /// <param name="self">提供当前缩放的组件。</param>
        /// <returns>局部缩放的 y 分量，取得的 Transform 无效时为 0。</returns>
        public static float LocalScaleY<T>(this T self) where T : Component
        {
            return self.transform != null ? self.transform.localScale.y : 0;
        }
        /// <summary>只设置局部 Z 轴缩放。</summary>
        /// <typeparam name="T">随对象缩放的组件类型。</typeparam>
        /// <param name="selfComponent">要修改其局部缩放的组件。</param>
        /// <param name="z">新的缩放系数。</param>
        /// <returns>原组件。</returns>
        public static T LocalScaleZ<T>(this T selfComponent, float z) where T : Component
        {
            if (selfComponent.transform != null)
            {
                var localScale = selfComponent.transform.localScale;
                localScale.z = z;
                selfComponent.transform.localScale = localScale;
            }
            return selfComponent;
        }
        /// <summary>读取局部 Z 轴缩放。</summary>
        /// <typeparam name="T">用于读取缩放的组件类型。</typeparam>
        /// <param name="self">提供当前缩放的组件。</param>
        /// <returns>局部缩放的 z 分量，取得的 Transform 无效时为 0。</returns>
        public static float LocalScaleZ<T>(this T self) where T : Component
        {
            return self.transform != null ? self.transform.localScale.z : 0;
        }

        #endregion

        #region 显示、隐藏与销毁

        /// <summary>将所在对象设为激活，实际生效仍取决于祖先状态。</summary>
        /// <typeparam name="T">目标对象上的组件类型。</typeparam>
        /// <param name="selfComponent">用于定位待切换激活状态的 GameObject。</param>
        /// <returns>原组件。</returns>
        public static T Show<T>(this T selfComponent) where T : Component
        {
            selfComponent.gameObject.Show();
            return selfComponent;
        }
        /// <summary>停用组件所在对象及其子层级。</summary>
        /// <typeparam name="T">目标对象上的组件类型。</typeparam>
        /// <param name="selfComponent">用于定位待切换激活状态的 GameObject。</param>
        /// <returns>原组件。</returns>
        public static T Hide<T>(this T selfComponent) where T : Component
        {
            selfComponent.gameObject.Hide();
            return selfComponent;
        }

        /// <summary>直接请求延迟销毁组件所在的整个 GameObject。</summary>
        /// <typeparam name="T">调用扩展的组件类型。</typeparam>
        /// <param name="selfBehaviour">定位待销毁对象的组件。</param>
        public static void DestroyGameObj<T>(this T selfBehaviour) where T : Component
        {
            selfBehaviour.gameObject.DestroySelf();
        }

        /// <summary>组件及所属对象均存活时，请求延迟销毁整个 GameObject。</summary>
        /// <typeparam name="T">调用扩展的组件类型。</typeparam>
        /// <param name="selfBehaviour">定位待销毁对象的组件。</param>
        public static void DestroyGameObjGracefully<T>(this T selfBehaviour) where T : Component
        {
            if (selfBehaviour && selfBehaviour.gameObject)
            {
                selfBehaviour.gameObject.DestroySelfGracefully();
            }
        }

        /// <summary>安排定时销毁组件所在的整个 GameObject。</summary>
        /// <typeparam name="T">调用扩展的组件类型。</typeparam>
        /// <param name="selfBehaviour">定位待销毁对象的组件。</param>
        /// <param name="delay">受 Time.timeScale 影响的等待秒数。</param>
        /// <returns>原组件。</returns>
        public static T DestroyGameObjectWithDelay<T>(this T selfBehaviour, float delay) where T : Component
        {
            selfBehaviour.gameObject.DestroySelfWithDelay(delay);
            return selfBehaviour;
        }

        /// <summary>仅当组件和所属对象都存活时安排定时销毁整个 GameObject。</summary>
        /// <typeparam name="T">调用扩展的组件类型。</typeparam>
        /// <param name="selfBehaviour">定位待销毁对象的组件。</param>
        /// <param name="delay">受 Time.timeScale 影响的等待秒数。</param>
        /// <returns>原引用，包括被跳过的组件。</returns>
        public static T DestroyGameObjectWithDelayGracefully<T>(this T selfBehaviour, float delay) where T : Component
        {
            if (selfBehaviour && selfBehaviour.gameObject)
            {
                selfBehaviour.gameObject.DestroySelfWithDelay(delay);
            }

            return selfBehaviour;
        }

        #endregion

        #region 层级、标签

        /// <summary>仅修改组件所在对象的层，不递归处理子对象。</summary>
        /// <typeparam name="T">目标对象上的组件类型。</typeparam>
        /// <param name="selfComponent">用于定位待换层的 GameObject。</param>
        /// <param name="layer">层号，范围为 0 到 31。</param>
        /// <returns>原组件。</returns>
        public static T Layer<T>(this T selfComponent, int layer) where T : Component
        {
            selfComponent.gameObject.layer = layer;
            return selfComponent;
        }

        /// <summary>按层名修改组件所在对象的层，不影响子对象。</summary>
        /// <typeparam name="T">目标对象上的组件类型。</typeparam>
        /// <param name="selfComponent">用于定位待换层的 GameObject。</param>
        /// <param name="layerName">已定义的层名，未定义时会尝试写入 -1。</param>
        /// <returns>原组件。</returns>
        public static T Layer<T>(this T selfComponent, string layerName) where T : Component
        {
            selfComponent.gameObject.layer = LayerMask.NameToLayer(layerName);
            return selfComponent;
        }


        /// <summary>检查组件所在对象的层是否包含在掩码中。</summary>
        /// <typeparam name="T">调用扩展的组件类型。</typeparam>
        /// <param name="selfComponent">待测组件，可以为空或已销毁。</param>
        /// <param name="layerMask">允许通过的层集合。</param>
        /// <returns>组件存活且所在层被选中时为 true。</returns>
        public static bool IsInLayerMask<T>(this T selfComponent, LayerMask layerMask) where T : Component
        {
            return selfComponent != null && LayerMaskUtility.IsInLayerMask(selfComponent.gameObject, layerMask);
        }

        /// <summary>修改组件所在对象的标签。</summary>
        /// <typeparam name="T">目标对象上的组件类型。</typeparam>
        /// <param name="selfComponent">用于定位待修改标签的 GameObject。</param>
        /// <param name="tag">项目中已定义的标签。</param>
        /// <returns>原组件。</returns>
        public static T Tag<T>(this T selfComponent, string tag) where T : Component
        {
            selfComponent.gameObject.tag = tag;
            return selfComponent;
        }

        #endregion

        #region 组件获取和添加

        /// <summary>在同一 GameObject 上查找存活组件，找不到时调用 AddComponent。</summary>
        /// <typeparam name="T">要查找并可由 Unity 添加的组件类型。</typeparam>
        /// <param name="component">用于定位宿主的已有组件。</param>
        /// <returns>已有组件或 Unity 新增组件的结果。</returns>
        public static T GetOrAddComponent<T>(this Component component) where T : Component
        {
            return component.gameObject.GetOrAddComponent<T>();
        }

        #endregion

        #region 子物体设置

        /// <summary>请求延迟销毁所有直接子对象及其下级，保留组件所在对象。</summary>
        /// <typeparam name="T">父对象上的组件类型。</typeparam>
        /// <param name="selfComponent">用于定位要清理子层级的父对象。</param>
        /// <returns>原组件。</returns>
        public static T DestroyChildren<T>(this T selfComponent) where T : Component
        {
            if (selfComponent.transform == null || selfComponent.transform.childCount == 0)
            {
                return selfComponent;
            }

            var childCount = selfComponent.transform.childCount;
            for (var i = childCount - 1; i >= 0; i--)
            {
                selfComponent.transform.GetChild(i).DestroyGameObjGracefully();
            }
            return selfComponent;
        }

        /// <summary>逆序筛选直接子对象，请求延迟销毁匹配项及其下级。</summary>
        /// <typeparam name="T">父对象上的组件类型。</typeparam>
        /// <param name="selfComponent">用于定位要清理子层级的父对象。</param>
        /// <param name="condition">按同级索引从大到小同步判断，返回 true 时请求销毁。请勿在回调中改变子层级。</param>
        /// <returns>原组件。</returns>
        public static T DestroyChildrenWithCondition<T>(this T selfComponent, Func<Transform, bool> condition)
            where T : Component
        {
            if (selfComponent.transform == null || selfComponent.transform.childCount == 0)
            {
                return selfComponent;
            }

            var childCount = selfComponent.transform.childCount;
            for (var i = childCount - 1; i >= 0; i--)
            {
                var child = selfComponent.transform.GetChild(i);
                if (condition(child))
                {
                    child.DestroyGameObjGracefully();
                }
            }
            return selfComponent;
        }
        /// <summary>将所在对象移到同级末尾。</summary>
        /// <typeparam name="T">要重排的对象上的组件类型。</typeparam>
        /// <param name="selfComponent">用于定位要更改同级顺序的 GameObject。</param>
        /// <returns>原组件。</returns>
        public static T AsLastSibling<T>(this T selfComponent) where T : Component
        {
            if (selfComponent.transform != null)
            {
                selfComponent.transform.SetAsLastSibling();
            }
            return selfComponent;
        }

        /// <summary>将所在对象移到同级开头。</summary>
        /// <typeparam name="T">要重排的对象上的组件类型。</typeparam>
        /// <param name="selfComponent">用于定位要更改同级顺序的 GameObject。</param>
        /// <returns>原组件。</returns>
        public static T AsFirstSibling<T>(this T selfComponent) where T : Component
        {
            if (selfComponent.transform != null)
            {
                selfComponent.transform.SetAsFirstSibling();
            }
            return selfComponent;
        }

        /// <summary>调整所在对象的同级排列位置。</summary>
        /// <typeparam name="T">要重排的对象上的组件类型。</typeparam>
        /// <param name="selfComponent">用于定位要更改同级顺序的 GameObject。</param>
        /// <param name="index">从 0 开始的同级索引。</param>
        /// <returns>原组件。</returns>
        public static T AsIndexSibling<T>(this T selfComponent, int index) where T : Component
        {
            if (selfComponent.transform != null)
            {
                selfComponent.transform.SetSiblingIndex(index);
            }
            return selfComponent;
        }

        /// <summary>接收子对象并保留其世界变换。</summary>
        /// <typeparam name="T">父对象上的组件类型。</typeparam>
        /// <param name="self">提供新父变换的组件。</param>
        /// <param name="child">要改挂到组件所在对象下的子对象。</param>
        /// <returns>原组件。</returns>
        public static T AddChild<T>(this T self, Transform child) where T : Component
        {
            if (self.transform != null)
            {
                child.parent = self.transform;
            }
            return self;
        }

        /// <inheritdoc cref="AddChild{T}(T, Transform)"/>
        public static T AddChild<T>(this T self, GameObject child) where T : Component
        {
            if (self.transform != null)
            {
                child.transform.parent = self.transform;
            }
            return self;
        }

        /// <summary>接收子对象并将其置于同级开头或末尾。</summary>
        /// <typeparam name="T">父对象上的组件类型。</typeparam>
        /// <param name="self">提供新父变换的组件。</param>
        /// <param name="child">要改挂到组件所在对象下的子对象。</param>
        /// <param name="placeLast">true 放在末尾，false 放在开头。</param>
        /// <returns>原组件。</returns>
        public static T AddChild<T>(this T self, Transform child, bool placeLast) where T : Component
        {
            if (self.transform != null)
            {
                child.parent = self.transform;
                if (placeLast)
                {
                    child.SetAsLastSibling();
                }
                else
                {
                    child.SetAsFirstSibling();
                }
            }
            return self;
        }

        /// <summary>接收子对象并指定其同级索引。</summary>
        /// <typeparam name="T">父对象上的组件类型。</typeparam>
        /// <param name="self">提供新父变换的组件。</param>
        /// <param name="child">要改挂到组件所在对象下的子对象。</param>
        /// <param name="index">从 0 开始的同级索引。</param>
        /// <returns>原组件。</returns>
        public static T AddChild<T>(this T self, Transform child, int index) where T : Component
        {
            if (self.transform != null)
            {
                child.parent = self.transform;
                child.SetSiblingIndex(index);
            }
            return self;
        }

        #endregion

    }
}

using UnityEngine;

namespace YLFramework.Extensions
{
    /// <summary>
    /// 位置同步扩展：From 系列把源对象的位置写入自身；To 系列把自身位置写入目标对象。
    /// 2D 版本只覆盖 x/y，保留目标自身的 z。所有方法均返回自身以支持链式调用。
    /// </summary>
    public static class PositionSyncExtension
    {
        #region SyncPositionFrom

        /// <summary>将自身移到来源对象的世界位置。</summary>
        /// <param name="self">接收位置的对象。</param>
        /// <param name="from">提供位置的对象。</param>
        /// <returns>接收位置的原对象。</returns>
        public static GameObject SyncPositionFrom(this GameObject self, GameObject from)
        {
            return self.Position(from.Position());
        }

        /// <summary>将组件所在对象移到来源对象的世界位置。</summary>
        /// <typeparam name="T">接收位置的组件类型。</typeparam>
        /// <param name="self">要移动其 Transform 的组件。</param>
        /// <param name="from">提供位置的对象。</param>
        /// <returns>接收位置的原组件。</returns>
        public static T SyncPositionFrom<T>(this T self, GameObject from) where T : Component
        {
            return self.Position(from.Position());
        }

        /// <inheritdoc cref="SyncPositionFrom(GameObject, GameObject)"/>
        public static GameObject SyncPositionFrom(this GameObject self, Component from)
        {
            return self.Position(from.Position());
        }

        /// <inheritdoc cref="SyncPositionFrom{T}(T, GameObject)"/>
        public static T SyncPositionFrom<T>(this T self, Component from) where T : Component
        {
            return self.Position(from.Position());
        }

        #endregion

        #region SyncPosition2DFrom

        /// <summary>复制来源的世界 x、y，保留自身世界 z。</summary>
        /// <param name="self">接收位置的对象。</param>
        /// <param name="from">提供位置的对象。</param>
        /// <returns>接收位置的原对象。</returns>
        public static GameObject SyncPosition2DFrom(this GameObject self, GameObject from)
        {
            return self.Position2D(from.Position2D());
        }

        /// <summary>将来源的世界 x、y 写入组件所在对象，保留其世界 z。</summary>
        /// <typeparam name="T">接收位置的组件类型。</typeparam>
        /// <param name="self">要移动其 Transform 的组件。</param>
        /// <param name="from">提供位置的对象。</param>
        /// <returns>接收位置的原组件。</returns>
        public static T SyncPosition2DFrom<T>(this T self, GameObject from) where T : Component
        {
            return self.Position2D(from.Position2D());
        }

        /// <inheritdoc cref="SyncPosition2DFrom(GameObject, GameObject)"/>
        public static GameObject SyncPosition2DFrom(this GameObject self, Component from)
        {
            return self.Position2D(from.Position2D());
        }

        /// <inheritdoc cref="SyncPosition2DFrom{T}(T, GameObject)"/>
        public static T SyncPosition2DFrom<T>(this T self, Component from) where T : Component
        {
            return self.Position2D(from.Position2D());
        }

        #endregion

        #region SyncPositionTo

        /// <summary>将目标移到自身的世界位置。</summary>
        /// <param name="self">提供位置的对象。</param>
        /// <param name="to">要移动的目标对象。</param>
        /// <returns>提供位置的原对象。</returns>
        public static GameObject SyncPositionTo(this GameObject self, GameObject to)
        {
            to.Position(self.Position());
            return self;
        }

        /// <inheritdoc cref="SyncPositionTo(GameObject, GameObject)"/>
        public static GameObject SyncPositionTo(this GameObject self, Component to)
        {
            to.Position(self.Position());
            return self;
        }

        /// <summary>将目标移到组件所在对象的世界位置。</summary>
        /// <typeparam name="T">提供位置的组件类型。</typeparam>
        /// <param name="self">提供位置的组件。</param>
        /// <param name="to">要移动的目标对象。</param>
        /// <returns>提供位置的原组件。</returns>
        public static T SyncPositionTo<T>(this T self, GameObject to) where T : Component
        {
            to.Position(self.Position());
            return self;
        }

        /// <inheritdoc cref="SyncPositionTo{T}(T, GameObject)"/>
        public static T SyncPositionTo<T>(this T self, Component to) where T : Component
        {
            to.Position(self.Position());
            return self;
        }

        #endregion

        #region SyncPosition2DTo

        /// <summary>将自身的世界 x、y 复制给目标，保留目标的世界 z。</summary>
        /// <param name="self">提供位置的对象。</param>
        /// <param name="to">要移动的目标对象。</param>
        /// <returns>提供位置的原对象。</returns>
        public static GameObject SyncPosition2DTo(this GameObject self, GameObject to)
        {
            to.Position2D(self.Position2D());
            return self;
        }

        /// <inheritdoc cref="SyncPosition2DTo(GameObject, GameObject)"/>
        public static GameObject SyncPosition2DTo(this GameObject self, Component to)
        {
            to.Position2D(self.Position2D());
            return self;
        }

        /// <summary>将组件的世界 x、y 复制给目标，保留目标的世界 z。</summary>
        /// <typeparam name="T">提供位置的组件类型。</typeparam>
        /// <param name="self">提供位置的组件。</param>
        /// <param name="to">要移动的目标对象。</param>
        /// <returns>提供位置的原组件。</returns>
        public static T SyncPosition2DTo<T>(this T self, GameObject to) where T : Component
        {
            to.Position2D(self.Position2D());
            return self;
        }

        /// <inheritdoc cref="SyncPosition2DTo{T}(T, GameObject)"/>
        public static T SyncPosition2DTo<T>(this T self, Component to) where T : Component
        {
            to.Position2D(self.Position2D());
            return self;
        }

        #endregion
    }
}

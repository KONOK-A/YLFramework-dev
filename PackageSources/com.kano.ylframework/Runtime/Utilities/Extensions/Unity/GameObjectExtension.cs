using System;
using UnityEngine;
using YLFramework.Foundation;

namespace YLFramework.Extensions
{
    /// <summary>提供 GameObject 的显隐、层级和变换操作，多数修改方法返回原对象以便链式调用。</summary>
    /// <remarks>请传入有效对象。显隐操作只设置 activeSelf，实际激活状态还受祖先影响。变更父子关系时保留世界变换。</remarks>
    public static class GameObjectExtension
    {
        #region 显示与隐藏
        /// <summary>将自身设为激活，祖先未激活时仍不在层级中生效。</summary>
        /// <param name="selfObj">要激活的对象。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Show(this GameObject selfObj)
        {
            selfObj.SetActive(true);
            return selfObj;
        }

        /// <summary>停用自身，同时使子层级失活。</summary>
        /// <param name="selfObj">要停用的对象。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Hide(this GameObject selfObj)
        {
            selfObj.SetActive(false);
            return selfObj;
        }
        #endregion

        #region 层级、标签、父物体

        /// <summary>设置自身及层级中活跃子孙的层，跳过未激活的子孙。</summary>
        /// <param name="gameObject">从该对象开始向下查找。</param>
        /// <param name="layer">层号，范围为 0 到 31。</param>
        public static void SetLayer(this GameObject gameObject, int layer)
        {
            Transform[] transforms = gameObject.GetComponentsInChildren<Transform>();
            foreach (var item in transforms)
            {
                item.gameObject.layer = layer;
            }
        }

        /// <summary>按层名设置自身及层级中活跃子孙的层，跳过未激活的子孙。</summary>
        /// <param name="gameObject">从该对象开始向下查找。</param>
        /// <param name="layerName">已定义的层名，未定义时会尝试写入 -1。</param>
        public static void SetLayer(this GameObject gameObject, string layerName)
        {
            SetLayer(gameObject, LayerMask.NameToLayer(layerName));
        }

        /// <summary>仅修改自身的层，不递归处理子对象。</summary>
        /// <param name="selfObj">待换层的对象。</param>
        /// <param name="layer">层号，范围为 0 到 31。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Layer(this GameObject selfObj, int layer)
        {
            selfObj.layer = layer;
            return selfObj;
        }
        /// <summary>按层名修改自身的层，不影响子对象。</summary>
        /// <param name="selfObj">待换层的对象。</param>
        /// <param name="layerName">已定义的层名，未定义时会尝试写入 -1。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Layer(this GameObject selfObj, string layerName)
        {
            selfObj.layer = LayerMask.NameToLayer(layerName);
            return selfObj;
        }
        /// <summary>更改对象标签。</summary>
        /// <param name="selfObj">要标记的对象。</param>
        /// <param name="tag">项目中已定义的标签。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Tag(this GameObject selfObj, string tag)
        {
            selfObj.tag = tag;
            return selfObj;
        }
        /// <summary>检查对象所在层是否包含在给定掩码中。</summary>
        /// <param name="selfObj">待测对象，可以为空或已销毁。</param>
        /// <param name="layerMask">允许通过的层集合。</param>
        /// <returns>对象存活且所在层被选中时为 true。</returns>
        public static bool IsInLayerMask(this GameObject selfObj, LayerMask layerMask)
        {
            return LayerMaskUtility.IsInLayerMask(selfObj, layerMask);
        }
        /// <summary>更改组件所在对象的父级，保留世界变换。</summary>
        /// <typeparam name="T">要移动的组件类型。</typeparam>
        /// <param name="self">随所在对象移动的组件。</param>
        /// <param name="parent">提供父变换的对象，传 null 或已销毁对象时移到场景根。</param>
        /// <returns>原组件。</returns>
        public static T Parent<T>(this T self, Component parent) where T : Component
        {
            self.transform.SetParent(parent == null ? null : parent.transform);
            return self;
        }

        /// <summary>查询组件所在对象的直接父级。</summary>
        /// <typeparam name="T">提供子对象的组件类型。</typeparam>
        /// <param name="self">要查询父级的组件。</param>
        /// <returns>直接父变换，已在场景根时为 null。</returns>
        public static Transform Parent<T>(this T self) where T : Component
        {
            return self.transform.parent;
        }

        /// <summary>更改父级并保留世界变换。</summary>
        /// <param name="self">要移动的子对象。</param>
        /// <param name="parent">提供父变换的对象，传 null 或已销毁对象时移到场景根。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Parent(this GameObject self, Component parent)
        {
            self.transform.SetParent(parent == null ? null : parent.transform);
            return self;
        }

        /// <inheritdoc cref="Parent{T}(T, Component)"/>
        public static T Parent<T>(this T self, GameObject parent) where T : Component
        {
            self.transform.SetParent(parent == null ? null : parent.transform);
            return self;
        }

        /// <inheritdoc cref="Parent(GameObject, Component)"/>
        public static GameObject Parent(this GameObject self, GameObject parent)
        {
            self.transform.SetParent(parent == null ? null : parent.transform);
            return self;
        }

        #endregion

        #region 初始化

        /// <summary>将世界位置归零、世界旋转重置为单位旋转、局部缩放设为一。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Identity(this GameObject self)
        {
            self.transform.position = Vector3.zero;
            self.transform.rotation = Quaternion.identity;
            self.transform.localScale = Vector3.one;
            return self;
        }
        /// <summary>将局部位置归零、局部旋转重置为单位旋转、局部缩放设为一。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalIdentity(this GameObject self)
        {
            self.transform.localPosition = Vector3.zero;
            self.transform.localRotation = Quaternion.identity;
            self.transform.localScale = Vector3.one;
            return self;
        }

        #endregion

        #region 位置设置

        /// <summary>读取完整世界位置。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>当前世界坐标。</returns>
        public static Vector3 Position(this GameObject self)
        {
            return self.transform.position;
        }
        /// <summary>用三维向量设置世界位置。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="position">目标世界坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Position(this GameObject self, Vector3 position)
        {
            self.transform.position = position;
            return self;
        }
        /// <summary>按三个分量设置世界位置。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="x">世界 X 坐标。</param>
        /// <param name="y">世界 Y 坐标。</param>
        /// <param name="z">世界 Z 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Position(this GameObject self, float x, float y, float z)
        {
            self.transform.position = new Vector3(x, y, z);
            return self;
        }
        /// <summary>读取世界位置在 XY 平面上的投影。</summary>
        /// <param name="selfObj">提供变换的对象。</param>
        /// <returns>世界坐标的 x、y 分量。</returns>
        public static Vector2 Position2D(this GameObject selfObj)
        {
            return selfObj.transform.position;
        }
        /// <summary>以二维向量设置世界位置，保留世界 z。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="position">目标世界 x、y 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Position2D(this GameObject self, Vector2 position)
        {
            var currentPosition = self.transform.position;
            currentPosition.x = position.x;
            currentPosition.y = position.y;
            self.transform.position = currentPosition;
            return self;
        }
        /// <summary>按分量设置世界位置，保留世界 z。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="x">世界 X 坐标。</param>
        /// <param name="y">世界 Y 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Position2D(this GameObject self, float x, float y)
        {
            var position = self.transform.position;
            position.x = x;
            position.y = y;
            self.transform.position = position;
            return self;
        }
        /// <summary>读取世界位置的横坐标。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>世界 X 坐标。</returns>
        public static float PositionX(this GameObject self)
        {
            return self.transform.position.x;
        }
        /// <summary>仅修改世界位置的 x 分量。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="x">新的世界 X 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject PositionX(this GameObject self, float x)
        {
            var position = self.transform.position;
            position.x = x;
            self.transform.position = position;
            return self;
        }
        /// <summary>用当前世界 x 计算新值，再写回调用前读取的位置。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="getter">接收原世界 x 并同步返回新 x 的函数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject PositionX(this GameObject self, Func<float, float> getter)
        {
            var position = self.transform.position;
            position.x = getter(position.x);
            self.transform.position = position;
            return self;
        }
        /// <summary>读取世界位置的纵坐标。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>世界 Y 坐标。</returns>
        public static float PositionY(this GameObject self)
        {
            return self.transform.position.y;
        }
        /// <summary>仅修改世界位置的 y 分量。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="y">新的世界 Y 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject PositionY(this GameObject self, float y)
        {
            var position = self.transform.position;
            position.y = y;
            self.transform.position = position;
            return self;
        }
        /// <summary>用当前世界 y 计算新值，再写回调用前读取的位置。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="gettter">接收原世界 y 并同步返回新 y 的函数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject PositionY(this GameObject self, Func<float, float> gettter)
        {
            var position = self.transform.position;
            position.y = gettter(position.y);
            self.transform.position = position;
            return self;
        }
        /// <summary>读取世界位置的 z 分量。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>世界 Z 坐标。</returns>
        public static float PositionZ(this GameObject self)
        {
            return self.transform.position.z;
        }
        /// <summary>仅修改世界位置的 z 分量。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="z">新的世界 Z 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject PositionZ(this GameObject self, float z)
        {
            var position = self.transform.position;
            position.z = z;
            self.transform.position = position;
            return self;
        }
        /// <summary>用当前世界 z 计算新值，再写回调用前读取的位置。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="getter">接收原世界 z 并同步返回新 z 的函数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject PositionZ(this GameObject self, Func<float, float> getter)
        {
            var position = self.transform.position;
            position.z = getter(position.z);
            self.transform.position = position;
            return self;
        }
        /// <summary>读取对象相对父级的位置。</summary>
        /// <param name="selfObj">提供变换的对象。</param>
        /// <returns>当前局部坐标。</returns>
        public static Vector3 LocalPosition(this GameObject selfObj)
        {
            return selfObj.transform.localPosition;
        }
        /// <summary>用三维向量设置相对父级的位置。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="localPos">目标局部坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalPosition(this GameObject self, Vector3 localPos)
        {
            self.transform.localPosition = localPos;
            return self;
        }
        /// <summary>按三个分量设置相对父级的位置。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="x">局部 X 坐标。</param>
        /// <param name="y">局部 Y 坐标。</param>
        /// <param name="z">局部 Z 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalPosition(this GameObject self, float x, float y, float z)
        {
            self.transform.localPosition = new Vector3(x, y, z);
            return self;
        }
        /// <summary>读取相对父级的平面位置。</summary>
        /// <param name="selfObj">提供变换的对象。</param>
        /// <returns>局部坐标的 x、y 分量。</returns>
        public static Vector2 LocalPosition2D(this GameObject selfObj)
        {
            var localPosition = selfObj.transform.localPosition;
            return new Vector2(localPosition.x, localPosition.y);
        }
        /// <summary>以二维向量设置局部位置，保留局部 z。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="localPos">目标局部 x、y 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalPosition2D(this GameObject self, Vector2 localPos)
        {
            var currentLocalPosition = self.transform.localPosition;
            currentLocalPosition.x = localPos.x;
            currentLocalPosition.y = localPos.y;
            self.transform.localPosition = currentLocalPosition;
            return self;
        }
        /// <summary>按分量设置局部位置，保留局部 z。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="x">局部 X 坐标。</param>
        /// <param name="y">局部 Y 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalPosition2D(this GameObject self, float x, float y)
        {
            var localPosition = self.transform.localPosition;
            localPosition.x = x;
            localPosition.y = y;
            self.transform.localPosition = localPosition;
            return self;
        }
        /// <summary>读取相对父级的横坐标。</summary>
        /// <param name="selfObj">提供变换的对象。</param>
        /// <returns>局部 X 坐标。</returns>
        public static float LocalPositionX(this GameObject selfObj)
        {
            return selfObj.transform.localPosition.x;
        }
        /// <summary>仅修改局部位置的 x 分量。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="x">新的局部 X 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalPositionX(this GameObject self, float x)
        {
            var localPosition = self.transform.localPosition;
            localPosition.x = x;
            self.transform.localPosition = localPosition;
            return self;
        }
        /// <summary>读取相对父级的纵坐标。</summary>
        /// <param name="selfObj">提供变换的对象。</param>
        /// <returns>局部 Y 坐标。</returns>
        public static float LocalPositionY(this GameObject selfObj)
        {
            return selfObj.transform.localPosition.y;
        }
        /// <summary>仅修改局部位置的 y 分量。</summary>
        /// <param name="selfComponent">要调整的对象。</param>
        /// <param name="y">新的局部 Y 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalPositionY(this GameObject selfComponent, float y)
        {
            var localPosition = selfComponent.transform.localPosition;
            localPosition.y = y;
            selfComponent.transform.localPosition = localPosition;
            return selfComponent;
        }
        /// <summary>读取相对父级的 z 分量。</summary>
        /// <param name="selfObj">提供变换的对象。</param>
        /// <returns>局部 Z 坐标。</returns>
        public static float LocalPositionZ(this GameObject selfObj)
        {
            return selfObj.transform.localPosition.z;
        }
        /// <summary>仅修改局部位置的 z 分量。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="z">新的局部 Z 坐标。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalPositionZ(this GameObject self, float z)
        {
            var localPosition = self.transform.localPosition;
            localPosition.z = z;
            self.transform.localPosition = localPosition;
            return self;
        }

        #endregion

        #region 旋转设置

        /// <summary>设置对象的世界旋转。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="rotation">表示目标世界旋转的四元数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject Rotation(this GameObject self, Quaternion rotation)
        {
            self.transform.rotation = rotation;
            return self;
        }
        /// <summary>读取对象的世界旋转。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>世界旋转四元数。</returns>
        public static Quaternion Rotation(this GameObject self)
        {
            return self.transform.rotation;
        }
        /// <summary>读取相对父级的旋转。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>局部旋转四元数。</returns>
        public static Quaternion LocalRotation(this GameObject self)
        {
            return self.transform.localRotation;
        }
        /// <summary>设置相对父级的旋转。</summary>
        /// <param name="selfComponent">要调整的对象。</param>
        /// <param name="localRotation">表示目标局部旋转的四元数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalRotation(this GameObject selfComponent, Quaternion localRotation)
        {
            selfComponent.transform.localRotation = localRotation;
            return selfComponent;
        }
        /// <summary>以欧拉角读取局部旋转。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>相对父级的三轴角度，单位为度。</returns>
        public static Vector3 LocalEulerAngles(this GameObject self) => self.transform.localEulerAngles;
        /// <summary>以欧拉角设置局部旋转。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="localEulerAngles">相对父级的三轴角度，单位为度。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalEulerAngles(this GameObject self, Vector3 localEulerAngles)
        {
            self.transform.localEulerAngles = localEulerAngles;
            return self;
        }
        /// <summary>替换当前局部欧拉角的 z 分量后写回旋转。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="z">局部 Z 轴角度，单位为度。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalEulerAnglesZ(this GameObject self, float z)
        {
            self.LocalEulerAngles(self.LocalEulerAngles().Z(z));
            return self;
        }
        /// <summary>以欧拉角读取世界旋转。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>世界空间的三轴角度，单位为度。</returns>
        public static Vector3 EulerAngles(this GameObject self) => self.transform.eulerAngles;
        /// <summary>以欧拉角设置世界旋转。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="eulerAngles">世界空间的三轴角度，单位为度。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject EulerAngles(this GameObject self, Vector3 eulerAngles)
        {
            self.transform.eulerAngles = eulerAngles;
            return self;
        }
        /// <summary>替换当前世界欧拉角的 z 分量后写回旋转。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="z">世界 Z 轴角度，单位为度。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject EulerAnglesZ(this GameObject self, float z)
        {
            self.EulerAngles(self.EulerAngles().Z(z));
            return self;
        }

        #endregion

        #region 缩放设置

        /// <summary>读取含父级影响的世界缩放估计值。</summary>
        /// <param name="selfComponent">提供变换的对象。</param>
        /// <returns>Unity 给出的只读 lossyScale。</returns>
        public static Vector3 Scale(this GameObject selfComponent)
        {
            return selfComponent.transform.lossyScale;
        }
        /// <summary>用向量覆盖三轴局部缩放。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="scale">三个轴各自的缩放系数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalScale(this GameObject self, Vector3 scale)
        {
            self.transform.localScale = scale;
            return self;
        }
        /// <summary>读取相对父级的缩放。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>三轴局部缩放系数。</returns>
        public static Vector3 LocalScale(this GameObject self)
        {
            return self.transform.localScale;
        }
        /// <summary>将三个轴设为相同的局部缩放。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="xyz">统一写入的缩放系数，不与原值相乘。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalScale(this GameObject self, float xyz)
        {
            self.transform.localScale = Vector3.one * xyz;
            return self;
        }
        /// <summary>分别设置三轴局部缩放。</summary>
        /// <param name="selfComponent">要调整的对象。</param>
        /// <param name="x">局部 X 轴缩放系数。</param>
        /// <param name="y">局部 Y 轴缩放系数。</param>
        /// <param name="z">局部 Z 轴缩放系数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalScale(this GameObject selfComponent, float x, float y, float z)
        {
            var localScale = selfComponent.transform.localScale;
            localScale.x = x;
            localScale.y = y;
            localScale.z = z;
            selfComponent.transform.localScale = localScale;
            return selfComponent;
        }
        /// <summary>设置局部 X、Y 轴缩放，保留 Z 轴缩放。</summary>
        /// <param name="selfComponent">要调整的对象。</param>
        /// <param name="x">局部 X 轴缩放系数。</param>
        /// <param name="y">局部 Y 轴缩放系数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalScale(this GameObject selfComponent, float x, float y)
        {
            var localScale = selfComponent.transform.localScale;
            localScale.x = x;
            localScale.y = y;
            selfComponent.transform.localScale = localScale;
            return selfComponent;
        }
        /// <summary>只设置局部 X 轴缩放。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="x">新的缩放系数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalScaleX(this GameObject self, float x)
        {
            var localScale = self.transform.localScale;
            localScale.x = x;
            self.transform.localScale = localScale;
            return self;
        }
        /// <summary>读取局部 X 轴缩放。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>局部缩放的 x 分量。</returns>
        public static float LocalScaleX(this GameObject self)
        {
            return self.transform.localScale.x;
        }
        /// <summary>只设置局部 Y 轴缩放。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="y">新的缩放系数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalScaleY(this GameObject self, float y)
        {
            var localScale = self.transform.localScale;
            localScale.y = y;
            self.transform.localScale = localScale;
            return self;
        }
        /// <summary>读取局部 Y 轴缩放。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>局部缩放的 y 分量。</returns>
        public static float LocalScaleY(this GameObject self)
        {
            return self.transform.localScale.y;
        }
        /// <summary>只设置局部 Z 轴缩放。</summary>
        /// <param name="selfComponent">要调整的对象。</param>
        /// <param name="z">新的缩放系数。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject LocalScaleZ(this GameObject selfComponent, float z)
        {
            var localScale = selfComponent.transform.localScale;
            localScale.z = z;
            selfComponent.transform.localScale = localScale;
            return selfComponent;
        }
        /// <summary>读取局部 Z 轴缩放。</summary>
        /// <param name="self">提供变换的对象。</param>
        /// <returns>局部缩放的 z 分量。</returns>
        public static float LocalScaleZ(this GameObject self)
        {
            return self.transform.localScale.z;
        }

        #endregion

        #region 组件获取与添加

        /// <summary>复用自身已有的存活组件，找不到时调用 AddComponent。</summary>
        /// <typeparam name="T">要查询并可由 Unity 添加的组件类型。</typeparam>
        /// <param name="self">待查询的宿主。</param>
        /// <returns>已有组件或 Unity 新增组件的结果。</returns>
        public static T GetOrAddComponent<T>(this GameObject self) where T : Component
        {
            var comp = self.gameObject.GetComponent<T>();
            return comp ? comp : self.gameObject.AddComponent<T>();
        }
        /// <summary>按运行时类型查找自身的存活组件，找不到时调用 AddComponent。</summary>
        /// <param name="self">待查询的宿主。</param>
        /// <param name="type">要查询并可由 Unity 添加的组件类型。</param>
        /// <returns>已有组件或 Unity 新增组件的结果。</returns>
        public static Component GetOrAddComponent(this GameObject self, Type type)
        {
            var component = self.gameObject.GetComponent(type);
            return component ? component : self.gameObject.AddComponent(type);
        }

        #endregion

        #region 子物体设置

        /// <summary>请求延迟销毁所有直接子对象及其下级，保留自身。</summary>
        /// <param name="selfGameObj">要清空子层级的父对象。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject DestroyChildren(this GameObject selfGameObj)
        {
            var childCount = selfGameObj.transform.childCount;
            for (var i = childCount - 1; i >= 0; i--)
            {
                selfGameObj.transform.GetChild(i).DestroyGameObjGracefully();
            }
            return selfGameObj;
        }
        /// <summary>逆序筛选直接子对象，请求延迟销毁匹配项及其下级。</summary>
        /// <param name="self">要筛选子对象的父级。</param>
        /// <param name="condition">按同级索引从大到小同步判断，返回 true 时请求销毁。请勿在回调中改变子层级。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject DestroyChildren(this GameObject self, Func<Transform, bool> condition)
        {
            var childCount = self.transform.childCount;
            for (var i = childCount - 1; i >= 0; i--)
            {
                var child = self.transform.GetChild(i);
                if (condition(child))
                {
                    child.DestroyGameObjGracefully();
                }
            }
            return self;
        }
        /// <summary>移到同级末尾。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject AsLastSibling(this GameObject self)
        {
            self.transform.SetAsLastSibling();
            return self;
        }
        /// <summary>移到同级开头。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject AsFirstSibling(this GameObject self)
        {
            self.transform.SetAsFirstSibling();
            return self;
        }
        /// <summary>调整同级排列位置。</summary>
        /// <param name="self">要调整的对象。</param>
        /// <param name="index">从 0 开始的同级索引。</param>
        /// <returns>原 GameObject。</returns>
        public static GameObject AsIndexSibling(this GameObject self, int index)
        {
            self.transform.SetSiblingIndex(index);
            return self;
        }

        /// <summary>保留世界变换并接收子对象。</summary>
        /// <param name="self">接收子对象的父级。</param>
        /// <param name="child">要改挂到当前对象下的子对象。</param>
        /// <returns>作为父级的原对象。</returns>
        public static GameObject AddChild(this GameObject self, Transform child)
        {
            child.parent = self.transform;
            return self;
        }

        /// <inheritdoc cref="AddChild(GameObject, Transform)"/>
        public static GameObject AddChild(this GameObject self, GameObject child)
        {
            child.transform.parent = self.transform;
            return self;
        }

        /// <summary>接收子对象并将其置于同级开头或末尾。</summary>
        /// <param name="self">接收子对象的父级。</param>
        /// <param name="child">要改挂到当前对象下的子对象。</param>
        /// <param name="isLastOrFirstSibling">true 放在末尾，false 放在开头。</param>
        /// <returns>作为父级的原对象。</returns>
        public static GameObject AddChild(this GameObject self, Transform child, bool isLastOrFirstSibling)
        {
            child.parent = self.transform;
            if (isLastOrFirstSibling)
            {
                child.SetAsLastSibling();
            }
            else
            {
                child.SetAsFirstSibling();
            }
            return self;
        }

        /// <summary>接收子对象并指定其同级索引。</summary>
        /// <param name="self">接收子对象的父级。</param>
        /// <param name="child">要改挂到当前对象下的子对象。</param>
        /// <param name="index">从 0 开始的同级索引。</param>
        /// <returns>作为父级的原对象。</returns>
        public static GameObject AddChild(this GameObject self, Transform child, int index)
        {
            child.parent = self.transform;
            child.SetSiblingIndex(index);
            return self;
        }

        #endregion
    }
}

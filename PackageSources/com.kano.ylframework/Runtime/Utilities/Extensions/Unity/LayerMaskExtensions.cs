using System;
using System.Collections.Generic;
using UnityEngine;


namespace YLFramework.Extensions
{
    /// <summary>
    /// 原地修改层掩码的指定位，或用当前物理层碰撞关系生成掩码；不修改物理设置。
    /// </summary>
    public static class LayerMaskExtensions
    {
        /// <summary>按名称修改掩码中的一位。</summary>
        /// <param name="layerMask">按引用修改的层掩码。</param>
        /// <param name="layerName">项目中已定义的层名。</param>
        /// <param name="open">设为 true 加入该层，设为 false 移除该层。</param>
        /// <exception cref="ArgumentOutOfRangeException">层名未定义，原掩码不变。</exception>
        public static void Set(this ref LayerMask layerMask, string layerName, bool open)
        {
            layerMask.Set(LayerMask.NameToLayer(layerName), open);
        }

        /// <summary>按层号修改掩码中的一位。</summary>
        /// <param name="layerMask">按引用修改的层掩码。</param>
        /// <param name="layer">要修改的层号，范围为 0 到 31。</param>
        /// <param name="open">设为 true 加入该层，设为 false 移除该层。</param>
        /// <exception cref="ArgumentOutOfRangeException">层号超出 0 到 31，原掩码不变。</exception>
        public static void Set(this ref LayerMask layerMask, int layer, bool open)
        {
            ValidateLayer(layer);
            if (open)
            {
                layerMask = layerMask.value | (1 << layer);
            }
            else
            {
                layerMask = layerMask.value & ~(1 << layer);
            }

        }

        /// <summary>用当前 2D 碰撞矩阵中可与指定层碰撞的已命名层覆盖掩码。</summary>
        /// <param name="layerMask">接收结果的掩码，原有位不保留。</param>
        /// <param name="layer">待查询的层号，范围为 0 到 31。</param>
        /// <exception cref="ArgumentOutOfRangeException">层号超出 0 到 31，原掩码不变。</exception>
        public static void Physics2DSetting(this ref LayerMask layerMask, int layer)
        {
            ValidateLayer(layer);

            List<string> layers = new List<string>();

            for (int i = 0; i < 32; i++)
            {
                string name = LayerMask.LayerToName(i);
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                bool ignore = Physics2D.GetIgnoreLayerCollision(layer, i);
                if (ignore)
                {
                    continue;
                }

                layers.Add(name);
            }

            layerMask = LayerMask.GetMask(layers.ToArray());
        }

        /// <summary>用当前 3D 碰撞矩阵中可与指定层碰撞的已命名层覆盖掩码。</summary>
        /// <param name="layerMask">接收结果的掩码，原有位不保留。</param>
        /// <param name="layer">待查询的层号，范围为 0 到 31。</param>
        /// <exception cref="ArgumentOutOfRangeException">层号超出 0 到 31，原掩码不变。</exception>
        public static void PhysicsSetting(this ref LayerMask layerMask, int layer)
        {
            ValidateLayer(layer);

            List<string> layers = new List<string>();

            for (int i = 0; i < 32; i++)
            {
                string name = LayerMask.LayerToName(i);
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                bool ignore = Physics.GetIgnoreLayerCollision(layer, i);
                if (ignore)
                {
                    continue;
                }

                layers.Add(name);
            }

            layerMask = LayerMask.GetMask(layers.ToArray());
        }

        // 位移运算只取 int 移位量的低 5 位，必须先拒绝越界值以免误改其他层。
        private static void ValidateLayer(int layer)
        {
            if (layer < 0 || layer > 31)
            {
                throw new ArgumentOutOfRangeException(nameof(layer), layer, "层号必须在 0..31 范围内。");
            }
        }

    }

}

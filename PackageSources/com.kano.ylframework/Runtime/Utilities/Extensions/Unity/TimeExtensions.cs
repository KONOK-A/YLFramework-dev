using System.Collections;
using System.Collections.Generic;
using UnityEngine;


namespace YLFramework.Extensions
{
    /// <summary>
    /// 按是否忽略时间缩放读取帧间隔，并对未缩放的长帧使用固定回退值。
    /// </summary>
    public class TimeExtensions
    {
        /// <summary>按是否忽略时间缩放选择帧间隔，并对过长的未缩放帧使用固定回退值。</summary>
        /// <param name="ignoreTimeScale">是否读取不受 Time.timeScale 影响的帧间隔。</param>
        /// <returns>缩放时为 Time.deltaTime 秒。忽略缩放时为 Time.unscaledDeltaTime 秒，超过 0.2 秒则回退到 0.02 秒。</returns>
        public static float GetDeltaTime(bool ignoreTimeScale)
        {
            if (ignoreTimeScale)
            {
                return Time.unscaledDeltaTime > 0.2f ? 0.02f : Time.unscaledDeltaTime;
            }

            return Time.deltaTime;
        }

    }
}

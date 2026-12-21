using UnityEngine;

namespace YLFramework.Extensions
{
    /// <summary>同步截取相机离屏渲染的画面。</summary>
    public static class CameraExtension
    {
        /// <summary>按当前屏幕尺寸渲染一次相机，读回指定矩形的像素。</summary>
        /// <param name="camera">暂时改用离屏渲染目标的相机。</param>
        /// <param name="rect">以左下角为原点的屏幕像素区域，应使用屏内正整数尺寸，此处不裁剪或校验。</param>
        /// <returns>新建的 RGB24 纹理，不含 mipmap，使用完由调用方销毁。</returns>
        /// <remarks>退出时恢复相机原目标和活动渲染纹理，销毁临时渲染目标。像素读回失败时不会清理已创建的 Texture2D。</remarks>
        public static Texture2D CaptureCamera(this Camera camera, Rect rect)
        {
            var previousTarget = camera.targetTexture;
            var previousActive = RenderTexture.active;

            var renderTexture = new RenderTexture(Screen.width, Screen.height, 0);
            try
            {
                camera.targetTexture = renderTexture;
                camera.Render();

                RenderTexture.active = renderTexture;

                var screenShot = new Texture2D((int)rect.width, (int)rect.height, TextureFormat.RGB24, false);
                screenShot.ReadPixels(rect, 0, 0);
                screenShot.Apply();
                return screenShot;
            }
            finally
            {
                camera.targetTexture = previousTarget;
                RenderTexture.active = previousActive;

                if (Application.isPlaying)
                {
                    Object.Destroy(renderTexture);
                }
                else
                {
                    Object.DestroyImmediate(renderTexture);
                }
            }
        }
    }
}

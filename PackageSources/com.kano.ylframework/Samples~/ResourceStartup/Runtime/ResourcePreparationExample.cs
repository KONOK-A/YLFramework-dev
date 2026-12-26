using System;
using System.Threading;
using UnityEngine;
using YLFramework.Resource;

namespace YLFramework.Samples.Resource
{
    /// <summary>将组件挂在已启动资源服务的场景中，按地址或标签准备依赖，再读取一个文本资产。</summary>
    /// <remarks>组件只借用当前服务。禁用时取消本轮等待，不停止服务。所有操作都在运行模式的主线程发起。</remarks>
    [AddComponentMenu("YLFramework/样例/资源准备")]
    public sealed class ResourcePreparationExample : MonoBehaviour
    {
        /// <summary>需要准备的精确资源地址或已发布的 Label。</summary>
        [Tooltip("需要准备的地址或标签，例如 Chapter_02。")]
        public string key;

        /// <summary>准备成功后要读取的 TextAsset 地址。一并计算其依赖，留空时使用 key 本身。</summary>
        [Tooltip("Label 包含多个资产时，填写一个唯一的文本地址。")]
        public string textAddress;

        private CancellationTokenSource _active;
        private ResourcePreparationRequest _preparation;
        private string _status = "先查询大小，或直接准备资源。";
        private string _estimateKey;
        private string _estimateAddress;
        private bool _lastRunWasEstimate;
        private double _startedAt;
        private double? _speed;
        private ResourceDownloadProgress _progress;

        /// <summary>当前有一轮估算、下载或文本读取尚未收尾。</summary>
        public bool IsRunning => _active != null;
        /// <summary>上次查询得到的预计依赖字节数。尚未查询或查询失败时为空。</summary>
        public long? EstimatedBytes
        {
            get; private set;
        }
        /// <summary>本次读取到的文本副本。准备失败、取消或尚未读取时为空。</summary>
        public string PreparedText
        {
            get; private set;
        }
        /// <summary>本次失败或取消的异常，发起下一次操作时清空。</summary>
        public Exception LastFailure
        {
            get; private set;
        }

        private void Reset()
        {
            if (TryGetComponent<ResourceStartupExample>(out var example) && !string.IsNullOrEmpty(example.contentProjectId))
            {
                key = example.contentProjectId + "/message";
            }
        }

        /// <summary>查询当前输入的依赖大小，不发起准备。已有操作或组件已禁用时忽略。</summary>
        public void QuerySize() => Run(estimateOnly: true);

        /// <summary>按当前输入准备依赖并读取文本。失败后可手动重试，已有操作或组件已禁用时忽略。</summary>
        public void Prepare() => Run(estimateOnly: false);

        /// <summary>请求取消当前等待。等 IsRunning 恢复为 false 后可再次发起，官方传输可能仍在收尾。</summary>
        public void Cancel() => _active?.Cancel();

        private void OnDisable() => Cancel();

        private async void Run(bool estimateOnly)
        {
            if (!Application.isPlaying || !isActiveAndEnabled || IsRunning)
            {
                return;
            }

            using var source = new CancellationTokenSource();
            _active = source;
            var cancellation = source.Token;
            var input = key;
            var address = string.IsNullOrEmpty(textAddress) ? input : textAddress;
            var keys = new[] { input, address };
            LastFailure = null;
            PreparedText = null;
            _progress = default;
            _speed = null;
            _lastRunWasEstimate = estimateOnly;
            if (estimateOnly)
            {
                EstimatedBytes = null;
            }
            try
            {
                var resources = ResourceSystem.Current;
                if (resources == null || !resources.IsAvailable)
                {
                    throw new InvalidOperationException("请先启动资源服务。");
                }

                if (estimateOnly)
                {
                    _status = "正在查询依赖大小";
                    var size = await resources.GetDownloadSizeAsync(keys, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    EstimatedBytes = size;
                    _estimateKey = input;
                    _estimateAddress = address;
                    _status = "估算完成，点击准备并读取。";
                    return;
                }

                _startedAt = Time.realtimeSinceStartupAsDouble;
                _preparation = resources.PrepareDependenciesAsync(keys, cancellation);
                try
                {
                    await _preparation;
                }
                finally
                {
                    // 最后一份快照可能在两次 Update 之间产生，失败或取消时也要显示。
                    RefreshProgress();
                    _preparation = null;
                }
                cancellation.ThrowIfCancellationRequested();

                _status = "依赖已就绪，正在读取文本";
                using var lease = await resources.AcquireAssetAsync<TextAsset>(address, cancellation);
                cancellation.ThrowIfCancellationRequested();
                PreparedText = lease.Asset.text;
                _status = $"读取成功 · {PreparedText.Length} 个字符";
            }
            catch (OperationCanceledException error)
            {
                LastFailure = error;
                _status = estimateOnly ? "已取消查询。" : "已取消准备。";
            }
            catch (Exception error)
            {
                LastFailure = error;
                _status = error is ResourceException failure
                    ? $"操作失败 · {failure.Kind}，请核对输入后重试。" : error.Message;
            }
            finally
            {
                _active = null;
            }
        }

        private void Update()
        {
            if (_preparation != null)
            {
                RefreshProgress();
            }
        }

        private void RefreshProgress()
        {
            _progress = _preparation.DownloadProgress;
            var seconds = Time.realtimeSinceStartupAsDouble - _startedAt;
            _speed = seconds > 0 && _progress.DownloadedBytes is long received ? received / seconds : null;
            _status = _progress.Stage switch
            {
                ResourcePreparationStage.Downloading => "正在下载",
                ResourcePreparationStage.Verifying => "正在验证文件",
                ResourcePreparationStage.Completed => "依赖已就绪",
                _ => "正在准备依赖"
            };
        }

        private void OnGUI()
        {
            var enabledBefore = GUI.enabled;
            var width = Mathf.Clamp(Screen.width - 24, 180, 440);
            GUILayout.BeginArea(new Rect(12, 12, width, Screen.height - 24), GUI.skin.box);
            try
            {
                GUILayout.Label("当前版本 · 资源准备");
                GUI.enabled = enabledBefore && !IsRunning;
                GUILayout.Label("地址或 Label");
                key = GUILayout.TextField(key ?? "");
                GUILayout.Label("读取的文本地址（可留空）");
                textAddress = GUILayout.TextField(textAddress ?? "");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(LastFailure != null && _lastRunWasEstimate ? "重试查询" : "查询大小"))
                {
                    QuerySize();
                }
                if (GUILayout.Button(LastFailure != null && !_lastRunWasEstimate ? "重试准备" : "准备并读取"))
                {
                    Prepare();
                }
                GUI.enabled = enabledBefore && IsRunning;
                if (GUILayout.Button("取消"))
                {
                    Cancel();
                }
                GUILayout.EndHorizontal();
                GUI.enabled = enabledBefore;

                var address = string.IsNullOrEmpty(textAddress) ? key : textAddress;
                bool matches = key == _estimateKey && address == _estimateAddress;
                GUILayout.Label($"预计下载  {Bytes(matches ? EstimatedBytes : null)}");
                var percent = _progress.Percent is float value ? $"{value:P0}" : "—";
                GUILayout.Label($"已接收  {Bytes(_progress.DownloadedBytes)} / {Bytes(_progress.TotalBytes)}    {percent}");
                var track = GUILayoutUtility.GetRect(1, 6, GUILayout.ExpandWidth(true));
                GUI.Box(track, GUIContent.none);
                if (_progress.Percent is float fraction)
                {
                    track.width *= fraction;
                    GUI.DrawTexture(track, Texture2D.whiteTexture);
                }
                var speed = _speed is double bytes ? $"{bytes / 1048576d:F2} MiB/s" : "—";
                GUILayout.Label($"本轮平均速度  {speed}");
                GUILayout.Label(_status);
            }
            finally
            {
                GUI.enabled = enabledBefore;
                GUILayout.EndArea();
            }
        }

        private static string Bytes(long? bytes) => bytes.HasValue ? $"{bytes.Value:N0} B" : "—";
    }
}

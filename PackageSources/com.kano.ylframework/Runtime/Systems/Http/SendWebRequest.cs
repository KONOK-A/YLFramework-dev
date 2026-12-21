using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using UnityEngine;
using UnityEngine.Networking;
using YLFramework.Singletons;

namespace YLFramework.Http
{
    /// <summary>HTTP 请求的业务状态；Pending 之外的值均为不可再改写的终态。</summary>
    public enum HttpRequestStatus
    {
        /// <summary>尚未结束，不能据此读取最终响应。</summary>
        Pending,
        /// <summary>原生传输成功，响应快照已提交。</summary>
        Succeeded,
        /// <summary>构造、配置、发送或响应处理失败，也包含原生协议与网络错误。</summary>
        Failed,
        /// <summary>由调用方取消，仅停止本请求拥有的传输。</summary>
        Canceled,
        /// <summary>执行会话不可用，请求不再继续。</summary>
        Invalidated
    }

    /// <summary>由 HttpManager 在主线程创建并独占原生传输的请求，结束后保留响应快照。</summary>
    /// <remarks>传输和接管的 Handler 在常规完成通知与 AsTask 完成前释放。等待不会因 HTTP 失败、取消或失效而抛错，请检查 Status。
    /// 提前退出时用 Abort 停止本次传输。关闭业务模块不会自动取消 HTTP 请求。</remarks>
    public sealed class SendWebRequest : YLFramework.Async.CustomAsyncOperation<SendWebRequest>
    {
        /// <summary>当前业务状态；先提交终态，再执行后置观察、资源释放和基类完成通知。</summary>
        public HttpRequestStatus Status
        {
            get; private set;
        }
        /// <summary>构造、配置、发送或读取快照时捕获的原始异常。协议或网络错误时可为 null，另查 Error 和 NativeResult。</summary>
        public Exception Exception
        {
            get; private set;
        }
        /// <summary>已提交快照中的原生结果；未取得快照时仍为默认值，不能替代 Status 判断终态。</summary>
        public UnityWebRequest.Result NativeResult
        {
            get; private set;
        }
        /// <summary>已提交快照中的 HTTP 状态码；未取得响应时为 0。</summary>
        public long ResponseCode
        {
            get; private set;
        }
        /// <summary>独立响应快照；协议失败也保留可读内容，取消/未发送时可能为 null。</summary>
        public string Text
        {
            get; private set;
        }
        /// <summary>从下载 Handler 复制的响应字节；释放传输后仍可读取，但返回数组本身允许调用方修改。</summary>
        public byte[] Data
        {
            get; private set;
        }
        /// <summary>脱离原生请求、按 OrdinalIgnoreCase 查询的只读响应头快照；未取得响应头时为 null。</summary>
        public IReadOnlyDictionary<string, string> ResponseHeaders
        {
            get; private set;
        }
        /// <summary>从创建请求到提交终态的未缩放耗时，单位为秒；进行中不实时更新。</summary>
        public float ElapsedSeconds
        {
            get; private set;
        }

        private UnityWebRequest _transport;
        private UnityWebRequestAsyncOperation _nativeOperation;
        private readonly HashSet<IDisposable> _handlers = new();
        private readonly object _session = SingletonSessionState.ExecutionSession;
        private readonly int _threadId = Thread.CurrentThread.ManagedThreadId;
        private readonly double _startedAt = Time.realtimeSinceStartupAsDouble;

        /// <summary>捕获接受线程与执行会话，并登记在途身份，便于退出时统一收尾。</summary>
        internal SendWebRequest() => HttpManager.Register(this);

        /// <summary>接管待释放的 Handler；若请求已经结束，立即释放传入对象并拒绝继续配置。</summary>
        internal T Own<T>(T handler) where T : IDisposable
        {
            if (Status != HttpRequestStatus.Pending)
            {
                handler.Dispose();
                throw new InvalidOperationException("HTTP request has already ended.");
            }
            _handlers.Add(handler);
            return handler;
        }

        /// <summary>接管原生传输及其当前 Handler；请求已经结束时释放传入传输并拒绝接管。</summary>
        internal void TakeOwnership(UnityWebRequest request)
        {
            if (Status != HttpRequestStatus.Pending)
            {
                request?.Dispose();
                throw new InvalidOperationException("HTTP request has already ended.");
            }
            _transport = request ?? throw new ArgumentNullException(nameof(request));
            CaptureHandlers(request);
        }

        /// <summary>记住当前附着的 Handler，使配置替换后的旧对象仍能在收尾时释放。</summary>
        private void CaptureHandlers(UnityWebRequest request)
        {
            if (request.downloadHandler != null)
            {
                _handlers.Add(request.downloadHandler);
            }

            if (request.uploadHandler != null)
            {
                _handlers.Add(request.uploadHandler);
            }

            if (request.certificateHandler != null)
            {
                _handlers.Add(request.certificateHandler);
            }
        }

        /// <summary>本请求是否仍属于可接受工作的当前执行会话。</summary>
        private bool IsCurrent => ReferenceEquals(_session, SingletonSessionState.ExecutionSession) && HttpManager.CanRun;

        /// <summary>在当前会话同步配置并发送。正常响应依赖原生完成通知，不需要协程宿主。</summary>
        internal void Start()
        {
            if (Status != HttpRequestStatus.Pending)
            {
                return;
            }

            if (!IsCurrent)
            {
                Invalidate();
                return;
            }
            try
            {
                var before = HttpManager.Before;
                if (before != null)
                {
                    foreach (Action<UnityWebRequest> callback in before.GetInvocationList())
                    {
                        if (Status != HttpRequestStatus.Pending || !IsCurrent)
                        {
                            break;
                        }

                        try
                        {
                            callback(_transport);
                        }
                        finally
                        {
                            if (Status == HttpRequestStatus.Pending)
                            {
                                CaptureHandlers(_transport);
                            }
                        }
                    }
                }

                if (Status != HttpRequestStatus.Pending)
                {
                    return;
                }

                if (!IsCurrent)
                {
                    Invalidate();
                    return;
                }

                _nativeOperation = _transport.SendWebRequest();
                // 所有权、登记及字段均已就绪；+= 可能同步收尾，此后不能再写回请求字段。
                _nativeOperation.completed += OnNativeCompleted;
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
        }

        /// <summary>读取原生结果到局部快照，确认未被重入取消后再一次提交响应与终态。</summary>
        private void OnNativeCompleted(AsyncOperation operation)
        {
            if (Status != HttpRequestStatus.Pending)
            {
                return;
            }

            if (!IsCurrent)
            {
                Invalidate();
                return;
            }
            try
            {
                var request = _transport;
                var result = request.result;
                var code = request.responseCode;
                var responseHeaders = request.GetResponseHeaders();
                var headers = responseHeaders == null ? null : new ReadOnlyDictionary<string, string>(
                    new Dictionary<string, string>(responseHeaders, StringComparer.OrdinalIgnoreCase));
                var nativeError = request.error;
                var handler = request.downloadHandler;
                string text = null;
                byte[] data = null;
                if (handler != null)
                {
                    // 自定义 Handler 的虚方法可同步取消/退出，不能边读取边写入可观察结果。
                    text = handler.text;
                    if (Status != HttpRequestStatus.Pending)
                    {
                        return;
                    }

                    if (!IsCurrent)
                    {
                        Invalidate();
                        return;
                    }
                    data = handler.data;
                    if (Status != HttpRequestStatus.Pending)
                    {
                        return;
                    }

                    if (!IsCurrent)
                    {
                        Invalidate();
                        return;
                    }
                    if (data != null)
                    {
                        data = (byte[])data.Clone();
                    }
                }
                NativeResult = result;
                ResponseCode = code;
                ResponseHeaders = headers;
                Text = text;
                Data = data;
                Finish(result == UnityWebRequest.Result.Success ? HttpRequestStatus.Succeeded : HttpRequestStatus.Failed,
                    nativeError, null, true);
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
        }

        /// <summary>保存原始异常并结束请求；异常自身无法格式化时仍保留可用错误描述。</summary>
        internal void Fail(Exception exception)
        {
            if (Status != HttpRequestStatus.Pending)
            {
                return;
            }

            string message = FormatFailure(exception, out _);
            Finish(HttpRequestStatus.Failed, message, exception, false);
        }
        /// <summary>结束不再属于有效执行会话的请求，跳过原生完成后的观察钩子。</summary>
        internal void Invalidate() => Finish(HttpRequestStatus.Invalidated, "HTTP execution session is unavailable.", null, false);

        /// <summary>只取消自己拥有的 HTTP 传输；不保证撤销服务器已执行的副作用。</summary>
        /// <remarks>必须在创建请求的接受线程调用，包括请求已结束时；同线程重复取消不改写既有终态。</remarks>
        /// <exception cref="InvalidOperationException">调用线程不是请求的接受线程。</exception>
        public void Abort()
        {
            if (Thread.CurrentThread.ManagedThreadId != _threadId)
            {
                throw new InvalidOperationException("HTTP Abort must run on its accepting thread.");
            }

            Finish(HttpRequestStatus.Canceled, "request abort!", null, false);
        }

        /// <summary>仅首次提交终态并撤销在途身份，按需借读观察后释放原生资源，最后通知基类完成。</summary>
        private void Finish(HttpRequestStatus status, string error, Exception exception, bool observe)
        {
            if (Status != HttpRequestStatus.Pending)
            {
                return;
            }

            // 后置观察可重入 Abort 或发起新请求。先固定结果并撤销登记，再开放原生对象的最后一次借读。
            Status = status;
            Exception = exception;
            ElapsedSeconds = (float)(Time.realtimeSinceStartupAsDouble - _startedAt);
            try
            {
                try
                {
                    HttpManager.Unregister(this);
                }
                catch (Exception cleanupError)
                {
                    Debug.LogException(cleanupError);
                }

                try
                {
                    if (_nativeOperation != null)
                    {
                        _nativeOperation.completed -= OnNativeCompleted;
                    }
                }
                catch (Exception cleanupError)
                {
                    Debug.LogException(cleanupError);
                }

                if (observe)
                {
                    var after = HttpManager.After;
                    if (after != null)
                    {
                        foreach (Action<UnityWebRequest, float> callback in after.GetInvocationList())
                        {
                            try
                            {
                                callback(_transport, ElapsedSeconds);
                            }
                            catch (Exception notificationError)
                            {
                                Debug.LogException(notificationError);
                            }
                            finally
                            {
                                try
                                {
                                    CaptureHandlers(_transport);
                                }
                                catch (Exception cleanupError)
                                {
                                    Debug.LogException(cleanupError);
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                try
                {
                    ReleaseTransport();
                }
                catch (Exception cleanupError)
                {
                    Debug.LogException(cleanupError);
                }
                finally
                {
                    // 基类按注册顺序同步通知；清理/通知异常只报告，不反写 HTTP 终态。
                    try
                    {
                        if (status == HttpRequestStatus.Canceled)
                        {
                            CompleteAborted(error);
                        }
                        else
                        {
                            Complete(error);
                        }
                    }
                    catch (Exception notificationError)
                    {
                        Debug.LogException(notificationError);
                    }
                }
            }
        }

        /// <summary>停止未完成传输并释放请求及所有接管过的 Handler，逐项报告释放异常。</summary>
        private void ReleaseTransport()
        {
            var request = _transport;
            _transport = null;
            _nativeOperation = null;
            try
            {
                if (request != null)
                {
                    try
                    {
                        CaptureHandlers(request);
                    }
                    catch (Exception cleanupError)
                    {
                        Debug.LogException(cleanupError);
                    }

                    try
                    {
                        if (!request.isDone)
                        {
                            request.Abort();
                        }
                    }
                    catch (Exception cleanupError)
                    {
                        Debug.LogException(cleanupError);
                    }
                    finally
                    {
                        try
                        {
                            // 显式释放所有接管过的 Handler，包含被替换的旧对象；忽略外部修改的 Dispose 标志。
                            request.disposeDownloadHandlerOnDispose = false;
                            request.disposeUploadHandlerOnDispose = false;
                            request.disposeCertificateHandlerOnDispose = false;
                        }
                        catch (Exception cleanupError)
                        {
                            Debug.LogException(cleanupError);
                        }
                        finally
                        {
                            try
                            {
                                request.Dispose();
                            }
                            catch (Exception cleanupError)
                            {
                                Debug.LogException(cleanupError);
                            }
                        }
                    }
                }
            }
            finally
            {
                try
                {
                    foreach (var handler in _handlers)
                    {
                        try
                        {
                            handler.Dispose();
                        }
                        catch (Exception cleanupError)
                        {
                            Debug.LogException(cleanupError);
                        }
                    }
                }
                finally
                {
                    _handlers.Clear();
                }
            }
        }
    }
}

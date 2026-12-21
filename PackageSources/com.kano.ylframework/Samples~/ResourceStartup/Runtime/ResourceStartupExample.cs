using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using YLFramework.Audio;
using YLFramework.Core;
using YLFramework.Resource;

namespace YLFramework.Samples.Resource
{
    /// <summary>在独立的 Bootstrap 场景中演示启动资源服务、借用资源和关闭会话。</summary>
    /// <remarks>在运行模式下从组件菜单启动，或在 Unity 主线程调用 <see cref="StartExampleAsync"/>。
    /// 查看 <see cref="Result"/> 核对借用、实例和可选的图片与音频。正常退出时先等待 <see cref="StopExampleAsync"/>，再销毁组件。</remarks>
    public sealed class ResourceStartupExample : MonoBehaviour
    {
        /// <summary>必填的消息文本。同一作用域连续加载两次，用来验证借用的是同一份资产。</summary>
        public AssetReferenceT<TextAsset> message;
        /// <summary>必填的配置资产，启动成功后其文本会出现在结果中。</summary>
        public AssetReferenceT<ResourceStartupExampleData> data;
        /// <summary>必填的预制体，实例由本次业务作用域负责归还。</summary>
        public AssetReferenceGameObject prefab;
        /// <summary>可选预览图。加载期间显示白色占位图，确认属于可跳过的内容错误时保留占位图。</summary>
        public AssetReferenceT<Texture2D> preview;
        /// <summary>可选音频引用。配置后按项目下的 cue 地址预热并播放，需与该地址指向同一素材。</summary>
        public AssetReferenceT<AudioClip> audioCue;
        /// <summary>包含 cue 的已发布标签。填写后额外演示下载依赖和批量加载，留空仍按精确键预热音频。</summary>
        [Tooltip("包含示例音频的 Addressables 标签。留空时只按精确地址预热。")]
        public string audioPreloadLabel;
        /// <summary>可选业务场景，以 Additive 模式加载。不要指回承载此组件的 Bootstrap 场景。</summary>
        [Tooltip("可选的业务场景；以 Additive 加载并自动激活，不替换中立启动场景。")]
        public AssetReference scene;
        /// <summary>默认新建实例。开启后演示预热、归还前复位和再次借出同一实例。</summary>
        [Tooltip("勾选后预热实例，重置后复用。取消勾选则每次新建实例。")]
        public bool reusePrefab;
        /// <summary>默认装配 Core 资源适配器。配有项目标识时还会按名读取消息并核对文本。</summary>
        public bool bindCoreResourceProvider = true;
        /// <summary>命名消息和音频地址的项目标识。使用音频时必填，不使用两种命名加载时可留空。</summary>
        [Tooltip("消息和音频地址的共同前缀。无需命名加载时可留空。")]
        public string contentProjectId;
        /// <summary>可选的启动目录标识。填写后由样例控制首次初始化和目录更新，要求关闭官方启动时自动检查。</summary>
        [Tooltip("可选的 Catalog ID。仅当此组件首先初始化 Addressables 且已禁用启动时自动检查时填写。")]
        public string startupCatalogId;
        /// <summary>仅在启动前检查格式的项目标识列表，填写它不会预热音频。</summary>
        [Tooltip("启动前校验这些音频项目名，仅检查格式，不加载或预热音频。")]
        public string[] audioProjects = Array.Empty<string>();

        private static readonly HashSet<Session> _pendingShutdowns = new HashSet<Session>();
        private Session _session;

        /// <summary>本轮使用的启动对象，首次启动前为 null。关闭后仍可取得原对象。</summary>
        public ResourceStartup Startup => _session?.Startup;
        /// <summary>供 Inspector 展示的业务结果和会话状态。未能完成关闭时还会列出待处理的资源责任。</summary>
        public string Result => _session?.Result ?? "Not started";
        /// <summary>优先返回启动与关闭的合并错误，其次为清理错误或业务错误。没有记录时为 null。</summary>
        public Exception LastFailure => _session?.StartFailure ?? _session?.CleanupError ?? _session?.BusinessError;
        /// <summary>组件已销毁而资源服务仍待关闭的样例会话数。成功关闭后从集合中移除。</summary>
        public static int PendingShutdownCount => _pendingShutdowns.Count;
        /// <summary>逐行汇总各待关闭会话的诊断文本。没有遗留会话时为空串。</summary>
        public static string PendingShutdownDetails => string.Join("\n", _pendingShutdowns.Select(session => session.Result));

        /// <summary>按随包基线分别配置签名更新的本地存储，演示如何避免新旧 Player 共用同一份版本记录。</summary>
        /// <param name="trust">与安装基线匹配的信任配置。</param>
        /// <param name="announcementUri">受信目录下的完整公告地址。</param>
        /// <param name="storageRoot">独立于安装内容的绝对存储根目录。</param>
        /// <param name="playerBaselineGeneration">随包基线代数，形成 player-N 子目录。重新封存基线时更换该值。</param>
        /// <param name="extension">随 Player 安装的可选交付扩展。</param>
        /// <returns>供启动流程使用的更新对象。此处不会替当前样例切换版本。</returns>
        /// <exception cref="ArgumentException">存储根不是绝对路径，或存储目录与安装目录重叠。</exception>
        /// <exception cref="ArgumentNullException">未提供信任配置。</exception>
        /// <exception cref="InvalidDataException">公告地址不在受信范围内。</exception>
        /// <exception cref="InvalidOperationException">未在 Unity 主线程创建。</exception>
        public static ResourceContentUpdates CreateSignedUpdates(ResourceContentManifestTrust trust, Uri announcementUri,
            string storageRoot, uint playerBaselineGeneration, IResourceContentExtension extension = null)
        {
            if (string.IsNullOrWhiteSpace(storageRoot) || !Path.IsPathFullyQualified(storageRoot))
            {
                throw new ArgumentException("Supply an absolute content storage root.", nameof(storageRoot));
            }
            var storageDirectory = Path.Combine(storageRoot,
                "player-" + playerBaselineGeneration.ToString(CultureInfo.InvariantCulture));
            return new ResourceContentUpdates(trust, announcementUri, storageDirectory, extension);
        }

        /// <summary>检查必填引用、可选引用和命名输入的格式，不加载内容，也不验证 Catalog 中是否存在条目。</summary>
        /// <exception cref="ArgumentException">引用无效、项目或目录标识格式错误，或设置了音频标签却未配置音频。</exception>
        public void ValidateReferences()
        {
            Key(message, nameof(message));
            Key(data, nameof(data));
            Key(prefab, nameof(prefab));
            Key(scene, nameof(scene), optional: true);
            Key(preview, nameof(preview), optional: true);
            ValidateNamedInputs();
        }

        /// <summary>固定本轮资源键和选项，显式启动服务并加载样例内容。成功后由业务作用域继续持有借用结果。</summary>
        /// <param name="cancellation">默认不取消。取消启动中的等待会进入关闭流程，已启动的业务请显式停止。</param>
        /// <returns>成功时返回业务结果文本。业务失败时先尝试收尾，若收尾也失败则任务报告两项错误。</returns>
        /// <exception cref="InvalidOperationException">未进入运行模式、本组件的上轮会话尚未关闭或仍有待收尾的样例会话。</exception>
        /// <exception cref="ArgumentException">启动前检查发现无效的资源引用或命名输入。</exception>
        /// <exception cref="OperationCanceledException">等待期间取消且清理成功。</exception>
        /// <exception cref="AggregateException">业务与清理均失败，或清理中有多项错误。</exception>
        public Task<string> StartExampleAsync(CancellationToken cancellation = default)
        {
            if (!Application.isPlaying)
            {
                throw new InvalidOperationException("Run native initialization in Play Mode or a Player, not an Editor authoring command.");
            }
            if (_session != null && !_session.IsClosed || _pendingShutdowns.Count != 0)
            {
                throw new InvalidOperationException("Await the previous shutdown, or retry the retained pending shutdown owner first.");
            }
            var messageKey = Key(message, nameof(message));
            var dataKey = Key(data, nameof(data));
            var prefabKey = Key(prefab, nameof(prefab));
            var sceneKey = Key(scene, nameof(scene), optional: true);
            var previewKey = Key(preview, nameof(preview), optional: true);
            var hasCue = ValidateNamedInputs();
            var cueLabel = string.IsNullOrEmpty(audioPreloadLabel) ? null : audioPreloadLabel;
            var projectId = string.IsNullOrEmpty(contentProjectId) ? null : contentProjectId;
            var catalogId = string.IsNullOrEmpty(startupCatalogId) ? null : startupCatalogId;
            var session = new Session
            {
                Startup = new ResourceStartup(bindCoreResourceProvider: bindCoreResourceProvider, startupCatalogId: catalogId),
                CallerToken = cancellation,
                Cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, CancellationToken.None),
                Owner = gameObject,
                Label = "ResourceStartupExample/" + GetInstanceID()
            };
            _session = session;
            session.Business = LoadBusinessAsync(session, messageKey, dataKey, prefabKey, sceneKey, reusePrefab,
                (projectId, previewKey, hasCue, cueLabel));
            return ObserveStartAsync(session);
        }

        /// <summary>请求停止当前样例。等待业务退出后先结束播放和借用，再停止本例拥有的资源服务。</summary>
        /// <returns>关闭中的调用共用任务。尚未启动或已关闭时任务直接完成。未能停止服务时保留原会话，可在归还外部租约后重试。</returns>
        public Task StopExampleAsync() =>
            _session == null || _session.IsClosed ? Task.CompletedTask : CloseSessionAsync(_session);

        /// <summary>重试已销毁组件留下的关闭工作，不代替其他使用者释放独立租约。</summary>
        /// <returns>等待调用时所有遗留会话结束的任务。仍失败的会话可通过 <see cref="PendingShutdownDetails"/> 排查。</returns>
        public static Task RetryPendingShutdownsAsync() => Task.WhenAll(_pendingShutdowns.ToArray().Select(CloseSessionAsync));

        /// <summary>从组件菜单发起启动，在 Inspector 查看结果。代码需要等待时请调用 <see cref="StartExampleAsync"/>。</summary>
        [ContextMenu("YLFramework/样例/启动资源示例（仅运行模式）")]
        public void Begin() => ObserveAsync(StartExampleAsync(), _session);

        /// <summary>从组件菜单发起或重试关闭。要确认关闭完成，请等待 <see cref="StopExampleAsync"/>。</summary>
        [ContextMenu("YLFramework/样例/停止示例或重试关闭")]
        public void StopExample() => ObserveAsync(StopExampleAsync(), _session);

        [ContextMenu("YLFramework/样例/重试关闭待处理的资源会话")]
        private void RetryShutdowns() => ObserveAsync(RetryPendingShutdownsAsync());

        private static async Task StartResourcesAsync(Session session, CancellationToken token)
        {
            var start = session.Startup.StartAsync();
            var mainThread = Thread.CurrentThread;
            var context = SynchronizationContext.Current;
            void CancelStartup()
            {
                if (start.IsDone || !session.Startup.OwnsResourceSystem)
                {
                    return;
                }
                // 样例独占此启动入口。先冻结尚未开始的 Apply 和装配，再取消等待，关闭流程负责等实际排空。
                session.StartupStop = session.Startup.StopAsync();
                start.Cancel();
            }

            using var registration = token.Register(() =>
            {
                if (Thread.CurrentThread == mainThread)
                {
                    CancelStartup();
                }
                else
                {
                    context.Post(_ => CancelStartup(), null);
                }
            });
            await start;
        }

        private static async Task<string> LoadBusinessAsync(Session session, string messageKey, string dataKey,
            string prefabKey, string sceneKey, bool reuse,
            (string Project, string Preview, bool Cue, string CueLabel) options)
        {
            // 先发布 Business Task，再允许用户组件回调重入 Stop/OnDestroy；所有 await 保留 Unity 主线程上下文。
            await Task.Yield();
            var token = session.Cancellation.Token;
            token.ThrowIfCancellationRequested();
            await StartResourcesAsync(session, token);
            token.ThrowIfCancellationRequested();

            // 常规加载只借用 Scope 持有的资源。重复加载同一键和类型会复用已有资产。
            var resources = session.Startup.Resources;
            session.Resources = resources;
            session.Scope = resources.CreateScope(session.Label).BindToDestroy(session.Owner);
            var messageAsset = await session.Scope.LoadAssetAsync<TextAsset>(messageKey, token);
            var sameMessage = await session.Scope.LoadAssetAsync<TextAsset>(messageKey, token);
            if (!ReferenceEquals(messageAsset, sameMessage))
            {
                throw new InvalidOperationException("The example scope did not reuse its borrowed text.");
            }
            token.ThrowIfCancellationRequested();
            var configuration = await session.Scope.LoadAssetAsync<ResourceStartupExampleData>(dataKey, token);
            token.ThrowIfCancellationRequested();

            var destination = default(Scene);
            if (sceneKey != null)
            {
                destination = await session.Scope.LoadSceneAsync(sceneKey, cancellation: token);
                token.ThrowIfCancellationRequested();
            }
            var instance = reuse
                ? await RentPrewarmedAsync(session, prefabKey, destination, token)
                : await session.Scope.InstantiateAsync(prefabKey, scene: destination, cancellation: token);
            token.ThrowIfCancellationRequested();

            // 独立读取需要自己的租约。先登记增持的那一份，再归还原租约，最后用增持的租约读取结果。
            var localResources = new List<IDisposable>();
            string result;
            Exception failure = null;
            try
            {
                var messageLease = await resources.AcquireAssetAsync<TextAsset>(messageKey, token);
                localResources.Add(messageLease);
                var retainedMessage = messageLease.Retain(session.Label + "/independent-read");
                localResources.Add(retainedMessage);
                localResources.Remove(messageLease);
                messageLease.Dispose();
                token.ThrowIfCancellationRequested();

                var coreResult = "off";
                if (options.Project != null && session.Startup.CoreProvider != null)
                {
                    var coreRead = session.Startup.CoreProvider.ReadTextAsync(options.Project, "message");
                    localResources.Add(coreRead);
                    while (coreRead.keepWaiting)
                    {
                        token.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }

                    if (coreRead.TakeResult() != messageAsset.text)
                    {
                        throw new InvalidOperationException("Core did not read the authored message.");
                    }
                    coreResult = "ok";
                }
                token.ThrowIfCancellationRequested();

                var imageResult = "off";
                if (options.Preview != null || options.Cue)
                {
                    imageResult = await PresentAsync(session, options.Project, options.Preview,
                        options.Cue, options.CueLabel, token);
                }
                token.ThrowIfCancellationRequested();

                result = messageAsset.text + " / " + configuration.text + " / " + instance.name +
                    " / retained=" + retainedMessage.Asset.text.Length +
                    " / core=" + coreResult + " / audio=" + (options.Cue ? "ok" : "off") + " / image=" + imageResult +
                    " / instance=" + (reuse ? "prewarmed, reset and reused" : "fresh") +
                    (options.CueLabel != null ? " / audio-preload=dependencies, batch, exact key" : "");
            }
            catch (Exception error)
            {
                failure = error;
                throw;
            }
            finally
            {
                ReleaseLocals(localResources, failure);
            }

            // 归还过程中可能触发外部回调，发布 Running 前再确认本轮业务和预览仍有效。
            CheckActive(session);
            if (options.Preview != null)
            {
                CheckDisplay(session);
            }
            session.Result = "Running: " + result + ". Await StopExampleAsync before destroying the owner.";
            return result;
        }

        private static async Task<GameObject> RentPrewarmedAsync(Session session, string key,
            Scene destination, CancellationToken token)
        {
            var resources = session.Startup.Resources;
            var localResources = new List<IDisposable>();
            Exception failure = null;
            try
            {
                var prefabLease = await resources.AcquireAssetAsync<GameObject>(key, token);
                localResources.Add(prefabLease);
                token.ThrowIfCancellationRequested();
                var pool = resources.GetOrCreateInstanceCache(prefabLease, scene: destination);
                pool.Prewarm(1);

                var firstLease = pool.Rent();
                localResources.Add(firstLease);
                var firstInstance = firstLease.GameObject;
                var originalName = firstInstance.name;
                // 改名代表本轮新增的业务状态。归还前由借用方复位，下一位借用者才会看到原名。
                firstInstance.name = "Sample first checkout";
                firstInstance.name = originalName;
                localResources.Remove(firstLease);
                firstLease.Dispose();

                var reusedLease = pool.Rent();
                try
                {
                    if (reusedLease.GameObject != firstInstance || reusedLease.GameObject.name != originalName)
                    {
                        throw new InvalidOperationException("Prewarmed instance was not reset and reused.");
                    }
                    session.Scope.Own(reusedLease);
                }
                catch (Exception error)
                {
                    try
                    {
                        reusedLease.Discard();
                    }
                    catch (Exception cleanup)
                    {
                        throw new AggregateException(error, cleanup);
                    }
                    throw;
                }
                return reusedLease.GameObject;
            }
            catch (Exception error)
            {
                failure = error;
                throw;
            }
            finally
            {
                ReleaseLocals(localResources, failure);
            }
        }

        private static async Task<string> PresentAsync(Session session, string projectId, string previewKey, bool hasCue,
            string cueLabel, CancellationToken token)
        {
            session.View = new GameObject("Resource Startup Preview");
            session.View.transform.SetParent(session.Owner.transform, false);

            var imageResult = "off";
            if (previewKey != null)
            {
                CreatePreviewImage(session);

                // 单独用一个作用域借用预览图。遇到可跳过的图片错误时只关闭预览作用域，保留消息和场景。
                session.PreviewScope = session.Startup.Resources.CreateScope(session.Label + "/preview");
                var request = session.PreviewScope.LoadAssetAsync<UnityEngine.Object>(previewKey, token);
                ResourceException contentError = null;
                UnityEngine.Object asset = null;
                try
                {
                    asset = await request;
                }
                catch (ResourceException error) when (request.IsAssetContentFailure && ReferenceEquals(error, request.Error))
                {
                    contentError = error;
                }

                CheckActive(session);
                CheckDisplay(session);
                if (contentError == null && !(asset is Texture))
                {
                    contentError = new ResourceException(ResourceError.TypeMismatch, "RawImage requires a Texture: " + previewKey);
                }
                if (contentError != null)
                {
                    try
                    {
                        await session.PreviewScope.CloseAsync();
                        session.PreviewScope = null;
                    }
                    catch (Exception cleanup)
                    {
                        throw new AggregateException(contentError, cleanup);
                    }
                    CheckActive(session);
                    CheckDisplay(session);
                    imageResult = $"skipped ({previewKey}: {contentError.Kind})\n{contentError}";
                }
                else
                {
                    SetImage(session, (Texture)asset);
                    imageResult = "ok";
                }
            }

            if (hasCue)
            {
                var resources = session.Startup.Resources;
                var labels = cueLabel == null ? null : new[] { cueLabel };
                if (labels != null)
                {
                    // 下载只准备依赖文件，批量租约也不会登记单项结果。要让音频适配器同步取得素材，仍需按 cue 的精确键加载。
                    await resources.DownloadDependenciesAsync(labels, token);
                }

                var localResources = new List<IDisposable>();
                Exception failure = null;
                try
                {
                    var batch = labels == null ? null : await resources.AcquireBatchAsync<AudioClip>(labels, token);
                    if (batch != null)
                    {
                        localResources.Add(batch);
                    }

                    var cueKey = projectId + "/cue";
                    var clip = await session.Scope.LoadAssetAsync<AudioClip>(cueKey, token);
                    token.ThrowIfCancellationRequested();
                    if (batch != null && !batch.Assets.Contains(clip))
                    {
                        throw new InvalidOperationException($"The sample label '{cueLabel}' does not contain '{cueKey}'.");
                    }

                    PlayWarmedCue(session, resources, projectId, clip);
                }
                catch (Exception error)
                {
                    failure = error;
                    throw;
                }
                finally
                {
                    ReleaseLocals(localResources, failure);
                }
            }
            return imageResult;
        }

        private static void CreatePreviewImage(Session session)
        {
            var canvas = new GameObject("Preview Canvas", typeof(Canvas));
            canvas.transform.SetParent(session.View.transform, false);
            canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var image = new GameObject("Addressable Preview", typeof(RawImage));
            image.transform.SetParent(canvas.transform, false);
            var target = image.GetComponent<RawImage>();
            target.raycastTarget = false;
            target.rectTransform.sizeDelta = new Vector2(96, 96);
            session.Image = target;
            session.Previous = target.texture;
            SetImage(session, Texture2D.whiteTexture);
        }

        private static void PlayWarmedCue(Session session, ResourceSystem resources, string projectId, AudioClip clip)
        {
            // 音频适配器在这次同步读取时取得独立租约。停止播放并清空音源后，再单独归还它。
            session.Cue = resources.GetAudioClipProvider(projectId).Load("cue");
            if (session.Cue.Clip != clip)
            {
                throw new InvalidOperationException("Audio did not borrow the warmed clip.");
            }

            var source = session.View.AddComponent<AudioSource>();
            session.Audio = source;
            source.playOnAwake = false;
            source.clip = session.Cue.Clip;
            source.Play();
        }

        private static void SetImage(Session session, Texture texture)
        {
            // RawImage 先写纹理再通知界面刷新。回调可能抛错或换图，预先记录本次赋值才能在退出时只恢复自己改过的内容。
            session.Assigned = texture;
            session.Image.texture = texture;
            CheckDisplay(session);
        }

        private static void CheckDisplay(Session session)
        {
            var target = session.Image;
            if (!target || !target.isActiveAndEnabled || !target.canvas || !target.canvas.isActiveAndEnabled ||
                !session.Assigned || target.texture != session.Assigned)
            {
                throw new InvalidOperationException("The example preview is no longer displayed.");
            }
        }

        private static void CheckActive(Session session)
        {
            session.CallerToken.ThrowIfCancellationRequested();
            session.Cancellation.Token.ThrowIfCancellationRequested();
            var resources = session.Resources;
            if (session.IsStopping || !session.Owner || resources == null ||
                !ReferenceEquals(resources, ResourceSystem.Current) ||
                !resources.IsSessionActive || resources.State != ResourceSystemState.Ready ||
                session.Scope == null || session.Scope.IsDisposed)
            {
                throw new ResourceException(ResourceError.SessionUnavailable, "The original preview owner or resource session ended.");
            }
        }

        private static void ReleaseLocals(List<IDisposable> locals, Exception primary)
        {
            var errors = new List<Exception>();
            for (int i = locals.Count - 1; i >= 0; i--)
            {
                Attempt(locals[i].Dispose, errors);
            }
            if (errors.Count != 0)
            {
                if (primary != null)
                {
                    errors.Insert(0, primary);
                }
                ThrowErrors(errors);
            }
        }

        private static void Attempt(Action cleanup, List<Exception> errors)
        {
            try
            {
                cleanup();
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
        }

        private static void ThrowErrors(List<Exception> errors)
        {
            if (errors.Count == 1)
            {
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }
            if (errors.Count > 1)
            {
                throw new AggregateException(errors);
            }
        }

        private static async Task<string> ObserveStartAsync(Session session)
        {
            try
            {
                return await session.Business;
            }
            catch (Exception error)
            {
                session.BusinessError = error;
                try
                {
                    await CloseSessionAsync(session);
                }
                catch (Exception cleanup)
                {
                    session.StartFailure = new AggregateException("Business and shutdown both reported errors.", error, cleanup);
                    throw session.StartFailure;
                }
                throw;
            }
        }

        private static Task CloseSessionAsync(Session session)
        {
            if (!session.IsClosed &&
                (session.Shutdown == null || session.Shutdown.IsFaulted || session.Shutdown.IsCanceled))
            {
                // 取消回调可能同步请求停止。先保存关闭任务，重入时就能共用同一轮清理。
                session.IsStopping = true;
                session.Shutdown = CloseCoreAsync(session);
                session.Cancellation.Cancel();
            }
            return session.Shutdown;
        }

        private static async Task CloseCoreAsync(Session session)
        {
            await Task.Yield();
            session.Result = "Closing; native cleanup is not yet complete.";
            session.CleanupError = null;
            try
            {
                try
                {
                    await session.Business;
                }
                catch (Exception error)
                {
                    // 原业务 Task 仍向 StartExampleAsync 的调用方交付原异常；关闭只结算所有权，不改写失败为成功。
                    session.BusinessError = error;
                }
                var errors = new List<Exception>();
                if (session.Audio)
                {
                    Attempt(session.Audio.Stop, errors);
                    Attempt(() => session.Audio.clip = null, errors);
                    session.Audio = null;
                }
                var cue = session.Cue;
                session.Cue = null;
                if (cue != null)
                {
                    Attempt(cue.Dispose, errors);
                }
                if (session.Image && session.Image.texture == session.Assigned)
                {
                    Attempt(() => session.Image.texture = session.Previous, errors);
                }
                session.Image = null;
                session.Assigned = null;
                session.Previous = null;
                if (session.View)
                {
                    Attempt(() => Destroy(session.View), errors);
                }
                session.View = null;
                if (session.PreviewScope != null)
                {
                    try
                    {
                        await session.PreviewScope.CloseAsync();
                        session.PreviewScope = null;
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
                if (session.Scope != null)
                {
                    try
                    {
                        await session.Scope.CloseAsync();
                        session.Scope = null;
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
                try
                {
                    var stop = session.StartupStop ?? session.Startup.StopAsync();
                    session.StartupStop = null;
                    await stop;
                    session.Resources = null;
                    session.PreviewScope = null;
                    session.Scope = null;
                    session.IsClosed = true;
                    session.Cancellation.Dispose();
                    _pendingShutdowns.Remove(session);
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
                ThrowErrors(errors);
                session.Result = "Stopped: owned cleanup completed." + (session.BusinessError == null ? "" : "\nBusiness outcome: " + session.BusinessError);
            }
            catch (Exception error)
            {
                session.CleanupError = error;
                session.Result = (session.IsClosed ? "Stopped with cleanup errors.\n" :
                    "Shutdown incomplete; retain this owner and retry after returning the listed responsibilities.\n") +
                    error + (session.BusinessError == null ? "" : "\nBusiness outcome: " + session.BusinessError) +
                    "\n" + Responsibilities(session.Startup.Resources);
                throw;
            }
        }

        private static string Responsibilities(ResourceSystem resources)
        {
            if (resources == null)
            {
                return "No published ResourceSystem; the original error above remains authoritative.";
            }
            var report = resources.GetDiagnostics();
            return "YL state=" + report.State + ", requests=" + report.RequestCount + ", work=" + report.PendingWorkCount +
                ", draining=" + report.DrainingHandleCount + "\n" +
                string.Join("\n", report.Leases.Select(lease => lease.Kind + " key=" + lease.Key + " owner=" + lease.Owner +
                    " internal=" + lease.IsInternal + " settled=" + lease.IsSettled)) + "\n" +
                string.Join("\n", report.Scopes.Select(scope =>
                    "Scope owner=" + scope.Owner + " closing=" + scope.IsClosing + " error=" + scope.Error)) +
                "\n" + string.Join("\n", report.Errors);
        }

        private static string Key(AssetReference reference, string name, bool optional = false)
        {
            if (optional && (reference == null || string.IsNullOrEmpty(reference.AssetGUID)))
            {
                return null;
            }
            if (reference == null || !reference.RuntimeKeyIsValid() || !(reference.RuntimeKey is string key) || string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("请为 " + name + " 选择有效的 Addressables 资产引用。", name);
            }
            return key;
        }

        private bool ValidateNamedInputs()
        {
            foreach (var project in audioProjects ?? Array.Empty<string>())
            {
                _ = new ResourceAddress(project, "audio");
            }
            var cue = Key(audioCue, nameof(audioCue), optional: true);
            if (!string.IsNullOrEmpty(audioPreloadLabel) && (cue == null || string.IsNullOrWhiteSpace(audioPreloadLabel)))
            {
                throw new ArgumentException("音频预热需要指定音频资源和完整的非空标签。", nameof(audioPreloadLabel));
            }
            if (!string.IsNullOrEmpty(contentProjectId) || cue != null)
            {
                _ = new ResourceAddress(contentProjectId, "cue");
            }
            if (!string.IsNullOrEmpty(startupCatalogId) && string.IsNullOrWhiteSpace(startupCatalogId))
            {
                throw new ArgumentException("请输入完整的 Catalog ID，或将此项留空。", nameof(startupCatalogId));
            }
            return cue != null;
        }

        private void OnDestroy()
        {
            var session = _session;
            if (session == null || session.IsClosed)
            {
                return;
            }
            // 组件销毁后不能再靠它的协程收尾。保留会话和关闭任务，失败后仍可从其他组件显式重试。
            _pendingShutdowns.Add(session);
            ObserveAsync(CloseSessionAsync(session), session);
        }

        private static async void ObserveAsync(Task task, Session session = null)
        {
            try
            {
                await task;
            }
            catch (OperationCanceledException)
            {
                Debug.Log("Resource startup example wait canceled. Cleanup state: " + session?.Result + "\n" + PendingShutdownDetails);
            }
            catch (Exception error)
            {
                Debug.LogError("Resource startup example did not complete: " + error + "\n" + session?.Result +
                    "\nRetained shutdown owners: " + PendingShutdownDetails);
            }
        }

        private sealed class Session
        {
            public ResourceStartup Startup;
            public ResourceSystem Resources;
            public ResourceScope Scope;
            public GameObject Owner;
            public GameObject View;
            public RawImage Image;
            public Texture Previous;
            public Texture Assigned;
            public ResourceScope PreviewScope;
            public CancellationToken CallerToken;
            public bool IsStopping;
            public AudioSource Audio;
            public AudioClipLease Cue;
            public CancellationTokenSource Cancellation;
            public Task<string> Business;
            public ResourceRequest<bool> StartupStop;
            public Task Shutdown;
            public Exception BusinessError;
            public Exception StartFailure;
            public Exception CleanupError;
            public string Label;
            public string Result = "Starting";
            public bool IsClosed;
        }
    }
}

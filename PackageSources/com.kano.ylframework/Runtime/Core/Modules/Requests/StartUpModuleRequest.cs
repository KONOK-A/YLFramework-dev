using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.SceneManagement;
using CoroutineStarter = YLFramework.Async.CoroutineStarter;

namespace YLFramework.Core
{

    /// <summary>本轮启动正在执行或最终停止的阶段。</summary>
    public enum ModuleStartupStep
    {
        /// <summary>读取启动配置并检查本次启动是否需要资源。已运行模块的成功重取也保留此默认值。</summary>
        Prepare,
        /// <summary>逐表读取文本并登记反序列化得到的 Model。</summary>
        PreloadConfigTables,
        /// <summary>执行模块的 OnRegister，准备默认场景所需的业务依赖。</summary>
        OnRegister,
        /// <summary>以 Single 模式加载默认场景并检查加载结果。</summary>
        LoadScene,
        /// <summary>挂接实际加载场景中的表现组件并释放场景请求。</summary>
        AttachViews,
        /// <summary>执行模块的 OnStart，等待启动结果提交。</summary>
        OnStart
    }

    /// <summary>
    /// 启动请求记录本次登记、处理阶段和失败原因。只有实际需要等待的启动才持有协程宿主。
    /// </summary>
    public sealed class StartUpModuleRequest : YLFramework.Async.CustomAsyncOperation<StartUpModuleRequest>
    {
        private ModuleManager _owner;
        private IEnumerator _routine;
        private IDisposable _input;
        private Coroutine _coroutine;
        private bool _isExecuting;
        private bool _isFinishing;
        /// <summary>本次生产者的实际宿主身份；完成后释放引用，不跟随静态新宿主。</summary>
        internal CoroutineStarter Host
        {
            get; private set;
        }

        /// <summary>失败时保留实际发生错误的阶段。</summary>
        public ModuleStartupStep Step
        {
            get; private set;
        }

        /// <summary>本请求启动的模块实例；请求完成后仍保留此引用供调用方检查。</summary>
        public Module Module
        {
            get;
        }

        /// <summary>本轮启动的首个异常。请在完成后判断，成功时为 null，失败时本轮登记已回滚。</summary>
        /// <remarks>附加的清理异常可从原异常的 <c>Data["YLFramework.Core.CleanupException"]</c> 读取。</remarks>
        public Exception Exception
        {
            get; private set;
        }

        /// <summary>只在本轮登记仍有效时为真。同一对象关闭后再启动不会使旧请求复活。</summary>
        public bool IsCurrent => ModuleManager.IsRegistered(Module, Registration);

        internal object Registration
        {
            get;
        }

        internal ModuleState InitialState
        {
            get;
        }

        /// <summary>成功重取沿用当前登记身份，新一轮启动分配独立身份。</summary>
        internal StartUpModuleRequest(ModuleManager owner, Module module)
        {
            _owner = owner;
            Module = module;
            InitialState = module.State;
            Registration = module.Registration ?? new object();
        }

        /// <summary>先提交模块生命周期与回滚结果，再完成请求；完成回调异常只记日志，不改写结果。</summary>
        internal void Finish(Exception error = null)
        {
            if (IsDone || _isFinishing)
            {
                return;
            }
            _isFinishing = true;
            RecordFailure(error);
            try
            {
                var coroutine = _coroutine;
                _coroutine = null;
                try
                {
                    CoroutineStarter.Stop(coroutine);
                }
                catch (Exception stopError)
                {
                    RecordFailure(stopError);
                }
                ReleaseRoutine();
                try
                {
                    _owner?.CompleteStartup(this, Exception);
                }
                catch (Exception cleanupError)
                {
                    RecordFailure(cleanupError);
                }
            }
            finally
            {
                if (ReferenceEquals(Module.PendingStartup, this))
                {
                    Module.PendingStartup = null;
                }
                // 完成请求不应把整个旧 manager 或执行句柄留给后续 Task 等待者。
                _owner = null;
                Host = null;
                string message = FormatFailure(Exception, out var formattingError);
                try
                {
                    if (formattingError != null)
                    {
                        RecordFailure(formattingError);
                        Debug.LogException(formattingError);
                    }
                    else if (Exception?.Data[RequestErrors.CleanupKey] is Exception cleanupError)
                    {
                        message += "\nStartup cleanup errors: " + FormatFailure(cleanupError, out var cleanupFormatting);
                        RecordFailure(cleanupFormatting);
                    }
                }
                catch (Exception diagnosticError)
                {
                    RecordFailure(diagnosticError);
                }
                finally
                {
                    try
                    {
                        Complete(message);
                    }
                    catch (Exception notificationError)
                    {
                        Debug.LogException(notificationError);
                    }
                }
            }
        }

        /// <summary>原会话失效时只登记失败；启动或所属 MVC 事务仍在栈内时由其真实出口续接回滚。</summary>
        internal void Invalidate(Exception error)
        {
            if (IsDone || _isFinishing)
            {
                return;
            }
            RecordFailure(error);
            TryFinishInvalidated();
        }

        internal void TryFinishInvalidated()
        {
            if (!IsDone && !_isFinishing && !_isExecuting && Exception != null && !Module.MustDeferStartupRollback)
            {
                Finish();
            }
        }

        private void AttachCoroutine(Coroutine coroutine)
        {
            if (IsDone || _isFinishing)
            {
                CoroutineStarter.Stop(coroutine);
            }
            else
            {
                _coroutine = coroutine;
            }
        }

        private void RecordFailure(Exception error)
        {
            if (error == null || ReferenceEquals(Exception, error))
            {
                return;
            }
            if (Exception == null)
            {
                Exception = error;
            }
            else
            {
                RequestErrors.AttachCleanupError(Exception, error);
            }
        }

        // 不用迭代器内的 using 覆盖 MoveNext 的原始错误；取结果失败时在记录首错之后统一释放。
        private void ReleaseInput()
        {
            var input = _input;
            _input = null;
            try
            {
                input?.Dispose();
            }
            catch (Exception cleanupError)
            {
                RecordFailure(cleanupError);
            }
        }

        private void ReleaseRoutine()
        {
            var routine = _routine;
            _routine = null;
            try
            {
                (routine as IDisposable)?.Dispose();
            }
            catch (Exception cleanupError)
            {
                RecordFailure(cleanupError);
            }
            ReleaseInput();
        }

        private void EnsureActive()
        {
            if (Exception != null)
            {
                throw Exception;
            }
            if (IsDone || _isFinishing)
            {
                throw new InvalidOperationException("Module startup has already ended.");
            }
        }

        /// <summary>配置只读一次。有资源输入时由真实协程宿主接管，无输入时在本次调用内完成。</summary>
        internal void Begin(bool synchronous)
        {
            if (IsDone || _isFinishing)
            {
                return;
            }

            bool needsResources;
            _isExecuting = true;
            try
            {
                EnsureActive();
                var tables = Module.PreloadConfigTables;
                EnsureActive();
                string scene = Module.DefaultStartUpScene;
                EnsureActive();
                needsResources = tables is { Count: > 0 } || !string.IsNullOrEmpty(scene);
                if (synchronous && needsResources)
                {
                    throw new InvalidOperationException($"Module requires resource loading. Use StartAsync: {Module.ModuleName}");
                }

                _routine = RunStartup(tables, scene, needsResources);
                if (!needsResources && _owner.MoveStartup(_routine))
                {
                    throw new InvalidOperationException("A startup without resource inputs cannot suspend.");
                }
            }
            finally
            {
                _isExecuting = false;
            }

            if (!needsResources)
            {
                Finish();
                return;
            }

            var coroutine = CoroutineStarter.Start(DriveStartup());
            AttachCoroutine(coroutine);
            if (coroutine == null && !IsDone)
            {
                Finish(new InvalidOperationException("Module startup requires an active coroutine host."));
            }
        }

        /// <summary>逐步推进启动迭代器，收集原始失败和迭代器释放错误后统一结束请求。</summary>
        private IEnumerator DriveStartup()
        {
            if (IsDone || _isFinishing)
            {
                yield break;
            }
            Host = CoroutineStarter.CurrentHost;
            try
            {
                while (!IsDone && !_isFinishing && Exception == null)
                {
                    bool hasNext = false;
                    _isExecuting = true;
                    try
                    {
                        hasNext = _owner.MoveStartup(_routine);
                    }
                    catch (Exception error)
                    {
                        RecordFailure(error);
                    }
                    finally
                    {
                        _isExecuting = false;
                    }
                    if (!hasNext || IsDone || _isFinishing || Exception != null)
                    {
                        break;
                    }

                    yield return _routine.Current;
                }
            }
            finally
            {
                // 失败时输入仍待释放。Dispose 可能使宿主失活，须先收齐清理错误再通知调用方。
                _isExecuting = true;
                try
                {
                    ReleaseRoutine();
                }
                finally
                {
                    _isExecuting = false;
                }
            }
            _coroutine = null; // 正常展开的驱动即将退出，不在自身调用栈再次 StopCoroutine。
            Finish();
        }

        /// <summary>依次接管配表与场景的输入，交付前复核本轮会话。</summary>
        private IEnumerator RunStartup(Dictionary<string, Type> tables, string sceneName, bool needsResources)
        {
            EnsureActive();
            var module = Module;
            Progress = 0;
            string projectName = needsResources ? module.ProjectName : null;
            EnsureActive();
            var provider = needsResources ? CoreResourceAccess.Provider : null;
            if (needsResources && string.IsNullOrWhiteSpace(projectName))
            {
                throw new InvalidOperationException($"Resource project name is required: {module.ModuleName}");
            }

            if (tables is { Count: > 0 })
            {
                Step = ModuleStartupStep.PreloadConfigTables;
                float allCount = tables.Count;
                float currentCount = 0;
                foreach (var table in tables)
                {
                    string assetName = table.Key;
                    if (string.IsNullOrWhiteSpace(assetName))
                    {
                        throw new InvalidOperationException("Config table asset name is required.");
                    }

                    if (table.Value == null || !table.Value.IsArray || table.Value.GetArrayRank() != 1 ||
                        !typeof(Model).IsAssignableFrom(table.Value.GetElementType()))
                    {
                        throw new InvalidOperationException($"Config table must specify a Model array type: {assetName}");
                    }

                    var request = CoreResourceAccess.RequireProvider(provider).ReadTextAsync(projectName, assetName);
                    _input = request;
                    if (request == null)
                    {
                        throw new InvalidOperationException($"Config table request is null: {projectName}/{assetName}");
                    }

                    EnsureActive();
                    yield return request;
                    EnsureActive();
                    if (request.Status != CoreResourceStatus.Succeeded)
                    {
                        throw new InvalidOperationException($"Config table load failed: {projectName}/{assetName}", request.Error);
                    }

                    string json = request.TakeResult();
                    EnsureActive();
                    if (string.IsNullOrWhiteSpace(json))
                    {
                        throw new InvalidOperationException($"Config table asset or JSON text is empty: {projectName}/{assetName}");
                    }
                    ReleaseInput();
                    EnsureActive();
                    // 文本请求已释放；之后的 JSON 构造及 Model 初始化不再占用本次文本请求。
                    var models = JsonConvert.DeserializeObject(json, table.Value,
                        new JsonSerializerSettings { CheckAdditionalContent = true }) as Model[];
                    EnsureActive();
                    if (models == null)
                    {
                        throw new InvalidOperationException($"Config table JSON must contain a Model array: {projectName}/{assetName}");
                    }

                    foreach (var model in models)
                    {
                        module.AddModel(model);
                        EnsureActive();
                    }

                    currentCount++;
                    Progress = currentCount / allCount * 0.5f;
                }
            }


            Step = ModuleStartupStep.OnRegister;
            module.InvokeRegister();
            EnsureActive();
            if (!string.IsNullOrEmpty(sceneName))
            {
                Step = ModuleStartupStep.LoadScene;
                var operation = CoreResourceAccess.RequireProvider(provider).LoadSceneAsync(projectName, sceneName, LoadSceneMode.Single);
                _input = operation;
                if (operation == null)
                {
                    throw new InvalidOperationException($"Default scene request is null: {projectName}/{sceneName}");
                }
                EnsureActive();

                while (operation.Status == CoreResourceStatus.Pending)
                {
                    yield return null;
                    EnsureActive();
                    Progress = 0.5f + operation.Progress * 0.5f;
                }
                if (operation.Status != CoreResourceStatus.Succeeded)
                {
                    throw new InvalidOperationException($"Default scene load failed: {projectName}/{sceneName}", operation.Error);
                }

                var loadedScene = operation.TakeResult().Scene;
                EnsureActive();
                if (!loadedScene.IsValid() || !loadedScene.isLoaded)
                {
                    throw new InvalidOperationException($"Default scene result is not loaded: {projectName}/{sceneName}");
                }

                // 纳管真实加载结果的场景实例；模块关闭只结束这些表现会话，不负责卸载场景。
                Step = ModuleStartupStep.AttachViews;
                module.AttachViews(loadedScene);
                EnsureActive();
                ReleaseInput();
            }

            EnsureActive(); // 场景输入的 Dispose 也是外部回调边界，不能跨过已登记的失效。
            Step = ModuleStartupStep.OnStart;
            module.InvokeStart();
            EnsureActive();
        }
    }
}

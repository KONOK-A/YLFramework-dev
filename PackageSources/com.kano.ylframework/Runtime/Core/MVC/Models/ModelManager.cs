using System;
using System.Collections.Generic;
using YLFramework.Pooling;


namespace YLFramework.Core
{

    /// <summary>管理 Module 内 Model 的类型与 ID 索引、自动编号及注册失败回滚，不使用 Model 对象池。</summary>
    internal static class ModelManager
    {
        /// <summary>建立数据归属后执行初始化；失败时解除注册并恢复传入时的业务 ID。</summary>
        public static void AddModel(Module module, Model model)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            if (model == null)
            {
                throw new ArgumentNullException(nameof(model));
            }

            module.EnsureCanAddObjects();
            Type type = model.GetType();
            if (model.Module != null)
            {
                if (!ReferenceEquals(model.Module, module))
                {
                    throw new InvalidOperationException("Model is already owned by another Module.");
                }

                if (model.IsInitializing || model.IsExiting)
                {
                    throw new InvalidOperationException("Cannot register a Model during its lifecycle callback.");
                }

                if (ReferenceEquals(GetModel(module, type, model.Id), model))
                {
                    return;
                }

                throw new InvalidOperationException("Model owner and registration do not match.");
            }
            if (module.CreatingModels.Contains(type))
            {
                throw new InvalidOperationException("Cannot register a Model while its constructor is running.");
            }

            module.Models.TryGetValue(type, out var models);
            long originalId = model.Id;
            long id = originalId;
            if (id == -1)
            {
                do
                {
                    id = module.NextModelId;
                    module.NextModelId = id == long.MaxValue ? 0 : id + 1;
                } while (models != null && models.ContainsKey(id));
            }
            if (models != null && models.ContainsKey(id))
            {
                throw new InvalidOperationException($"Model {type.FullName} with ID {id} is already registered.");
            }

            if (models == null)
            {
                models = new Dictionary<long, Model>();
                module.Models.Add(type, models);
            }
            model.Id = id;
            models.Add(id, model);
            model.Module = module;
            model.Registration = new object();
            module.BeginObjectTransaction();
            model.IsInitializing = true;
            try
            {
                model.InvokeInit();
                model.IsInitializing = false;
            }
            catch (Exception initializationError)
            {
                model.IsInitializing = false;
                try
                {
                    ExitModel(module, model);
                }
                catch (Exception cleanupError)
                {
                    RequestErrors.AttachCleanupError(initializationError, cleanupError);
                }
                model.Id = originalId;
                throw;
            }
            finally
            {
                module.EndObjectTransaction();
            }
        }

        /// <summary>仅退出归属与索引均匹配的实例；初始化期间拒绝移除，重复退出不再执行钩子。</summary>
        public static void RemoveModel(Module module, Model model)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            if (model == null || !ReferenceEquals(model.Module, module))
            {
                return;
            }

            Type type = model.GetType();
            if (!ReferenceEquals(GetModel(module, type, model.Id), model))
            {
                return;
            }

            if (model.IsExiting)
            {
                return;
            }

            if (model.IsInitializing)
            {
                throw new InvalidOperationException("Cannot remove a Model during initialization.");
            }

            ExitModel(module, model);
        }

        /// <summary>在旧归属仍有效时调用退出钩子，并在 finally 中清除匹配索引与注册身份。</summary>
        private static void ExitModel(Module module, Model model)
        {
            module.BeginObjectTransaction();
            model.IsExiting = true;
            try
            {
                model.InvokeExit();
            }
            finally
            {
                Type type = model.GetType();
                if (module.Models.TryGetValue(type, out var models) &&
                    models.TryGetValue(model.Id, out var registered) && ReferenceEquals(registered, model))
                {
                    models.Remove(model.Id);
                    if (models.Count == 0)
                    {
                        module.Models.Remove(type);
                    }
                }
                model.Module = null;
                model.Registration = null;
                model.IsExiting = false;
                module.EndObjectTransaction();
            }
        }

        /// <summary>查询本模块精确类型的唯一实例，不创建；缺失返回 null，多实例要求调用方指定 ID。</summary>
        public static Model GetModel(Module module, Type modelType)
        {
            ValidateModelType(modelType);
            if (!module.Models.TryGetValue(modelType, out var models))
            {
                return null;
            }
            if (models.Count > 1)
            {
                throw new InvalidOperationException($"Multiple Models of type {modelType.FullName} are registered. Specify an ID.");
            }
            foreach (var model in models.Values)
            {
                return model;
            }
            return null;
        }

        /// <summary>按本模块的精确类型与业务 ID 查询，不存在时返回 null。</summary>
        public static Model GetModel(Module module, Type modelType, long id)
        {
            ValidateModelType(modelType);
            return module.Models.TryGetValue(modelType, out var models) && models.TryGetValue(id, out var model)
                ? model : null;
        }

        /// <summary>按调用时的注册身份清理本模块数据，保留退出回调中的新登记。</summary>
        public static void ClearModel(Module module) => ClearRegistrations(module, module.Models.Keys);

        /// <summary>快照筛选指定类型及派生类型的数据后逐个移除，所有临时列表均在 finally 归还。</summary>
        public static void ClearModel(Module module, Type modelType)
        {
            ValidateModelType(modelType);
            var keys = ListPool<Type>.Allocate();
            try
            {
                foreach (var key in module.Models.Keys)
                {
                    if (key == modelType || key.IsSubclassOf(modelType))
                    {
                        keys.Add(key);
                    }
                }

                ClearRegistrations(module, keys);
            }
            finally
            {
                ListPool<Type>.Recycle(keys);
            }
        }

        private static void ClearRegistrations(Module module, IEnumerable<Type> keys)
        {
            var snapshot = ListPool<(Model Model, object Registration)>.Allocate();
            try
            {
                foreach (var key in keys)
                {
                    foreach (var model in module.Models[key].Values)
                    {
                        snapshot.Add((model, model.Registration));
                    }
                }

                // 退出钩子可能移除并重新登记尚未处理的同一对象，业务 ID 和引用均可能不变。
                foreach (var item in snapshot)
                {
                    if (ReferenceEquals(item.Model.Registration, item.Registration))
                    {
                        RemoveModel(module, item.Model);
                    }
                }
            }
            finally
            {
                ListPool<(Model, object)>.Recycle(snapshot);
            }
        }

        /// <summary>复制本模块中指定类型及派生类型的注册实例，不改变任何实例的归属。</summary>
        internal static List<T> GetModels<T>(Module module, Type modelType) where T : Model
        {
            ValidateModelType(modelType);
            var models = new List<T>();

            foreach (var item in module.Models.Keys)
            {
                if (item == modelType || item.IsSubclassOf(modelType))
                {
                    foreach (var model in module.Models[item].Values)
                    {
                        models.Add((T)model);
                    }
                }
            }


            return models;
        }

        /// <summary>复用本模块精确类型的唯一实例，缺失时构造并初始化；退出中拒绝复用。</summary>
        public static Model GetOrCreateModel(Module module, Type modelType)
        {
            ValidateModelType(modelType);

            Model model = GetModel(module, modelType);
            if (model != null)
            {
                if (model.IsExiting)
                {
                    throw new InvalidOperationException("Cannot get or create a Model during exit.");
                }

                return model;
            }
            module.EnsureCanAddObjects();
            if (modelType.IsAbstract || modelType.ContainsGenericParameters || modelType.GetConstructor(Type.EmptyTypes) == null)
            {
                throw new ArgumentException("Model type must be concrete and have a public parameterless constructor.", nameof(modelType));
            }

            if (!module.CreatingModels.Add(modelType))
            {
                throw new InvalidOperationException("Recursive Model construction is not allowed.");
            }

            var registration = module.Registration;
            object modelRegistration;
            module.BeginObjectTransaction();
            try
            {
                try
                {
                    model = (Model)Activator.CreateInstance(modelType);
                }
                finally
                {
                    module.CreatingModels.Remove(modelType);
                }
                AddModel(module, model);
                modelRegistration = model.Registration;
            }
            finally
            {
                module.EndObjectTransaction();
            }

            // 外层事务结束时可能同步回滚启动，甚至在完成通知中重新登记同一对象。
            if (!ModuleManager.IsRegistered(module, registration) || !ReferenceEquals(model.Registration, modelRegistration))
            {
                throw new InvalidOperationException("Model registration ended during initialization.");
            }
            return model;
        }

        internal static void ExitAll(Module module, List<Exception> errors)
        {
            foreach (var model in GetModels<Model>(module, typeof(Model)))
            {
                try
                {
                    RemoveModel(module, model);
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
            }
        }

        /// <summary>拒绝空类型及非 Model 类型，不在查询入口要求类型可构造。</summary>
        private static void ValidateModelType(Type modelType)
        {
            if (modelType == null)
            {
                throw new ArgumentNullException(nameof(modelType));
            }

            if (!typeof(Model).IsAssignableFrom(modelType))
            {
                throw new ArgumentException("Type must inherit from Model.", nameof(modelType));
            }
        }

    }

}

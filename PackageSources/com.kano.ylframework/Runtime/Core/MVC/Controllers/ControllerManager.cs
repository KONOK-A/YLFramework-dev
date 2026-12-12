using System;
using YLFramework.Pooling;

namespace YLFramework.Core
{
    /// <summary>维护 Module 内按具体类型唯一的 Controller 注册，并在初始化失败时撤销本次归属。</summary>
    internal class ControllerManager
    {
        /// <summary>先建立可查询的归属再调用初始化，失败时退出该对象并保留原始异常。</summary>
        internal static void AddController(Module module, Controller controller)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            if (controller == null)
            {
                throw new ArgumentNullException(nameof(controller));
            }

            module.EnsureCanAddObjects();
            Type type = controller.GetType();
            if (controller.Module != null)
            {
                if (!ReferenceEquals(controller.Module, module))
                {
                    throw new InvalidOperationException("Controller is already owned by another Module.");
                }

                if (controller.IsInitializing || controller.IsExiting)
                {
                    throw new InvalidOperationException("Cannot register a Controller during its lifecycle callback.");
                }

                if (ReferenceEquals(GetController(module, type), controller))
                {
                    return;
                }

                throw new InvalidOperationException("Controller owner and registration do not match.");
            }
            if (module.Controllers.ContainsKey(type) || module.CreatingControllers.Contains(type))
            {
                throw new InvalidOperationException($"Controller {type.FullName} is already registered or being constructed.");
            }

            module.Controllers.Add(type, controller);
            controller.Module = module;
            controller.RegistrationVersion++;
            module.BeginObjectTransaction();
            controller.IsInitializing = true;
            try
            {
                controller.OnInit();
                controller.IsInitializing = false;
            }
            catch (Exception initializationError)
            {
                controller.IsInitializing = false;
                try
                {
                    ExitController(module, controller);
                }
                catch (Exception cleanupError)
                {
                    StartUpModuleRequest.AttachCleanupError(initializationError, cleanupError);
                }
                throw;
            }
            finally
            {
                module.EndObjectTransaction();
            }
        }

        internal static void RemoveController(Module module, Type controllerType)
        {
            RemoveController(module, GetController(module, controllerType));
        }

        internal static void RemoveController(Module module, Controller controller)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            if (controller == null || !ReferenceEquals(controller.Module, module))
            {
                return;
            }

            if (!ReferenceEquals(GetController(module, controller.GetType()), controller))
            {
                return;
            }

            if (controller.IsExiting)
            {
                return;
            }

            if (controller.IsInitializing)
            {
                throw new InvalidOperationException("Cannot remove a Controller during initialization.");
            }

            ExitController(module, controller);
        }

        /// <summary>在归属仍有效时调用退出钩子，并在 finally 中解除匹配索引及对象归属。</summary>
        private static void ExitController(Module module, Controller controller)
        {
            module.BeginObjectTransaction();
            controller.IsExiting = true;
            try
            {
                controller.OnExit();
            }
            finally
            {
                Type type = controller.GetType();
                if (module.Controllers.TryGetValue(type, out var registered) && ReferenceEquals(registered, controller))
                {
                    module.Controllers.Remove(type);
                }

                controller.Module = null;
                controller.IsExiting = false;
                module.EndObjectTransaction();
            }
        }

        internal static Controller GetController(Module module, Type controllerType)
        {
            ValidateControllerType(controllerType);
            Controller controller;
            if (module.Controllers.TryGetValue(controllerType, out controller))
            {
                return controller;
            }

            return null;
        }

        internal static Controller LoadController(Module module, Type controllerType)
        {

            Controller controller = GetController(module, controllerType);
            if (controller != null)
            {
                if (controller.IsExiting)
                {
                    throw new InvalidOperationException("Cannot load a Controller during exit.");
                }

                return controller;
            }

            return CreateController(module, controllerType);
        }

        internal static T LoadController<T>(Module module) where T : Controller
        {
            return LoadController(module, typeof(T)) as T;
        }

        /// <summary>只退出快照中的那次注册，重入时同一实例可以重新登记。</summary>
        internal static void ClearController(Module module)
        {
            var snapshot = ListPool<(Controller Controller, ulong Version)>.Allocate();
            try
            {
                foreach (var controller in module.Controllers.Values)
                {
                    snapshot.Add((controller, controller.RegistrationVersion));
                }

                foreach (var item in snapshot)
                {
                    if (item.Controller.RegistrationVersion == item.Version)
                    {
                        RemoveController(module, item.Controller);
                    }
                }
            }
            finally
            {
                ListPool<(Controller, ulong)>.Recycle(snapshot);
            }
        }

        internal static Controller CreateController(Module module, Type controllerType)
        {
            ValidateControllerType(controllerType);
            module.EnsureCanAddObjects();
            if (module.Controllers.ContainsKey(controllerType))
            {
                throw new InvalidOperationException($"Controller {controllerType.FullName} is already registered.");
            }

            if (controllerType.IsAbstract || controllerType.ContainsGenericParameters || controllerType.GetConstructor(Type.EmptyTypes) == null)
            {
                throw new ArgumentException("Controller type must be concrete and have a public parameterless constructor.", nameof(controllerType));
            }

            if (!module.CreatingControllers.Add(controllerType))
            {
                throw new InvalidOperationException("Recursive Controller construction is not allowed.");
            }

            Controller controller;
            module.BeginObjectTransaction();
            try
            {
                try
                {
                    controller = (Controller)Activator.CreateInstance(controllerType);
                }
                finally
                {
                    module.CreatingControllers.Remove(controllerType);
                }
                AddController(module, controller);

                return controller;
            }
            finally
            {
                module.EndObjectTransaction();
            }
        }


        internal static T CreateController<T>(Module module) where T : Controller
        {
            return CreateController(module, typeof(T)) as T;
        }

        /// <summary>拒绝空类型及非 Controller 类型；具体可构造性由创建入口继续检查。</summary>
        private static void ValidateControllerType(Type controllerType)
        {
            if (controllerType == null)
            {
                throw new ArgumentNullException(nameof(controllerType));
            }

            if (!typeof(Controller).IsAssignableFrom(controllerType))
            {
                throw new ArgumentException("Type must inherit from Controller.", nameof(controllerType));
            }
        }

    }

}

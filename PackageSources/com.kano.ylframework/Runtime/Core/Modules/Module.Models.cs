using System;
using System.Collections.Generic;

namespace YLFramework.Core
{
    public abstract partial class Module
    {
        #region Model
        /// <summary>接管外部构造的 Model 并初始化。重复传入本模块已完成登记的同一实例时直接返回。</summary>
        /// <param name="model">按实际类型和 ID 登记，ID 为 -1 时自动分配。初始化失败时退出、解除归属并恢复原 ID。</param>
        /// <exception cref="ArgumentNullException">实例为 null。</exception>
        /// <exception cref="InvalidOperationException">模块不接受登记、同型对象正在构造、ID 冲突，或实例属于其他模块或正在初始化、退出。</exception>
        public void AddModel(Model model)
        {
            ModelManager.AddModel(this, model);
        }


        /// <summary>
        /// 仅移除本模块拥有且与索引完全一致的实例；退出异常也会清除索引及归属。
        /// </summary>
        /// <param name="model">要退出的对象。传入 null、未登记在本模块或正在退出的实例时直接返回。</param>
        /// <exception cref="InvalidOperationException">该实例还在初始化。</exception>
        public void RemoveModel(Model model)
        {
            ModelManager.RemoveModel(this, model);
        }

        /// <summary>查询本模块按具体类型登记的唯一 Model，不创建实例或转移归属。</summary>
        /// <param name="modelType">要精确匹配的数据类型。</param>
        /// <returns>唯一实例；不存在时为 null。</returns>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        /// <exception cref="ArgumentException">类型不属于 Model 体系。</exception>
        /// <exception cref="InvalidOperationException">该类型已登记多份，须按 ID 查询。</exception>
        public Model GetModel(Type modelType)
        {
            return ModelManager.GetModel(this, modelType);
        }

        /// <summary>按精确类型和业务 ID 查询登记的 Model，初始化和退出钩子中也能查到。</summary>
        /// <param name="modelType">要精确匹配的数据类型。</param>
        /// <param name="id">该类型下的业务 ID。</param>
        /// <returns>匹配实例；不存在时为 null。</returns>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        /// <exception cref="ArgumentException">类型不属于 Model 体系。</exception>
        public Model GetModel(Type modelType, long id)
        {
            return ModelManager.GetModel(this, modelType, id);
        }

        /// <summary>
        /// 查询本模块该类型及其派生类型的所有数据，不创建；缺失返回空集合。
        /// </summary>
        /// <param name="modelType">用于筛选的 Model 基类或具体类型。</param>
        /// <returns>包含匹配实例的独立列表。列表中的实例仍归本模块管理。</returns>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        /// <exception cref="ArgumentException">类型不属于 Model 体系。</exception>
        public List<Model> GetModels(Type modelType)
        {
            return ModelManager.GetModels<Model>(this, modelType);
        }

        /// <summary>
        /// 按快照移除本模块的数据，保留退出回调中的新登记。某项退出抛错时停止，未处理项仍保留。
        /// </summary>
        /// <exception cref="InvalidOperationException">尝试移除仍在初始化的对象。</exception>
        public void ClearModel()
        {
            ModelManager.ClearModel(this);
        }

        /// <summary>
        /// 按调用时快照移除指定类型及派生类型的数据；某项退出抛错时停止。
        /// </summary>
        /// <param name="modelType">筛选数据的基类或具体类型。</param>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        /// <exception cref="ArgumentException">类型不属于 Model 体系。</exception>
        /// <exception cref="InvalidOperationException">尝试移除仍在初始化的对象。</exception>
        public void ClearModel(Type modelType)
        {
            ModelManager.ClearModel(this, modelType);
        }

        /// <summary>按快照移除指定类型及派生类型的数据，保留回调中的新登记。退出抛错时停止。</summary>
        /// <typeparam name="T">筛选数据的基类或具体类型。</typeparam>
        /// <exception cref="InvalidOperationException">尝试移除仍在初始化的对象。</exception>
        public void ClearModel<T>() where T : Model
        {
            ClearModel(typeof(T));
        }

        /// <summary>按精确类型和业务 ID 查询登记的 Model，初始化和退出钩子中也能查到。</summary>
        /// <typeparam name="T">要精确匹配的数据类型。</typeparam>
        /// <param name="id">该类型下的业务 ID。</param>
        /// <returns>匹配实例；不存在时为 null。</returns>
        public T GetModel<T>(long id) where T : Model
        {
            return GetModel(typeof(T), id) as T;
        }

        /// <summary>查询本模块按具体类型登记的唯一 Model，不自动创建。</summary>
        /// <typeparam name="T">要精确匹配的数据类型。</typeparam>
        /// <returns>唯一实例；不存在时为 null。</returns>
        /// <exception cref="InvalidOperationException">该类型已登记多份，须按 ID 查询。</exception>
        public T GetModel<T>() where T : Model
        {
            return GetModel(typeof(T)) as T;
        }

        /// <summary>
        /// 查询本模块该类型及其派生类型的所有数据，不创建；缺失返回空集合。
        /// </summary>
        /// <typeparam name="T">筛选数据的基类或具体类型。</typeparam>
        /// <returns>包含匹配实例的独立列表。</returns>
        public List<T> GetModels<T>() where T : Model => ModelManager.GetModels<T>(this, typeof(T));

        /// <summary>取得精确类型的唯一对象，缺失时构造并登记。已有多份时须按 ID 查询。</summary>
        /// <param name="type">精确匹配的 Model 类型。需要创建时必须有公开无参构造函数。</param>
        /// <returns>已登记的实例（包括初始化中的实例）或完成初始化的新实例。</returns>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        /// <exception cref="ArgumentException">类型不属于 Model 体系，或需要创建但类型不可构造。</exception>
        /// <exception cref="InvalidOperationException">匹配多份、对象正在退出、递归构造、模块拒绝创建或登记在交付前失效。</exception>
        /// <exception cref="System.Reflection.TargetInvocationException">构造函数抛出异常。</exception>
        public Model GetOrCreateModel(Type type) => ModelManager.GetOrCreateModel(this, type);

        /// <summary>取得本模块唯一的同型 Model，缺失时创建并登记。</summary>
        /// <typeparam name="T">精确匹配的 Model 类型。需要创建时必须有公开无参构造函数。</typeparam>
        /// <returns>已登记的实例（包括初始化中的实例）或完成初始化的新实例。</returns>
        /// <exception cref="ArgumentException">需要创建但类型不可构造。</exception>
        /// <exception cref="InvalidOperationException">匹配多份、对象正在退出、递归构造、模块拒绝创建或登记在交付前失效。</exception>
        /// <exception cref="System.Reflection.TargetInvocationException">构造函数抛出异常。</exception>
        public T GetOrCreateModel<T>() where T : Model => (T)GetOrCreateModel(typeof(T));

        #endregion
    }
}

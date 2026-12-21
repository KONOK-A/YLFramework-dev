using System;
using System.Collections.Generic;

namespace YLFramework.DependencyInjection
{
    /// <summary>
    /// 类型/实例注册、解析与成员注入的容器契约。
    /// 解析优先级、冲突覆盖、循环检测与对象所有权等具体语义以 <see cref="IOCContainer"/> 的文档为准。
    /// </summary>
    /// <remarks>
    /// 注册实例与类型映射可以共存。解析时实例优先，显式注册 null 也会阻止创建。
    /// 容器不接管实例和解析结果的释放责任。立即注入失败保留注册和已写入的成员，构造与注入异常向外传播。
    /// </remarks>
    public interface IIOCContainer
    {
        /// <summary>
        /// 清空所有类型映射、实例与关系映射；不会 Dispose 已注册实例，清空后可继续注册与解析。
        /// </summary>
        void Clear();

        /// <inheritdoc cref="IOCContainer.Inject"/>
        void Inject(object obj);

        /// <inheritdoc cref="IOCContainer.InjectAll"/>
        void InjectAll();

        /// <inheritdoc cref="IOCContainer.Register{TSource}(string)"/>
        void Register<TSource>(string name = null);

        /// <inheritdoc cref="IOCContainer.Register{TSource,TTarget}(string)"/>
        void Register<TSource, TTarget>(string name = null);

        /// <inheritdoc cref="IOCContainer.Register(Type, Type, string)"/>
        void Register(Type source, Type target, string name = null);

        /// <inheritdoc cref="IOCContainer.RegisterRelation{TFor,TBase,TConcrete}"/>
        void RegisterRelation<TFor, TBase, TConcrete>();

        /// <inheritdoc cref="IOCContainer.RegisterRelation(Type, Type, Type)"/>
        void RegisterRelation(Type tfor, Type tbase, Type tconcrete);

        /// <inheritdoc cref="IOCContainer.RegisterInstance(Type, object, bool)"/>
        void RegisterInstance(Type baseType, object instance, bool injectNow);

        /// <inheritdoc cref="IOCContainer.RegisterInstance(Type, object, string, bool)"/>
        void RegisterInstance(Type baseType, object instance = null, string name = null, bool injectNow = true);

        /// <inheritdoc cref="IOCContainer.RegisterInstance{TBase}(TBase)"/>
        void RegisterInstance<TBase>(TBase instance) where TBase : class;

        /// <inheritdoc cref="IOCContainer.RegisterInstance{TBase}(TBase, bool)"/>
        void RegisterInstance<TBase>(TBase instance, bool injectNow) where TBase : class;

        /// <inheritdoc cref="IOCContainer.RegisterInstance{TBase}(TBase, string, bool)"/>
        void RegisterInstance<TBase>(TBase instance, string name, bool injectNow = true) where TBase : class;

        /// <inheritdoc cref="IOCContainer.Resolve{T}"/>
        T Resolve<T>(string name = null, bool requireInstance = false, params object[] args) where T : class;

        /// <inheritdoc cref="IOCContainer.Resolve(Type, string, bool, object[])"/>
        object Resolve(Type baseType, string name = null, bool requireInstance = false, params object[] constructorArgs);

        /// <summary>
        /// 按类型创建实例（自动解析构造函数参数并执行成员注入）。
        /// </summary>
        /// <param name="type">要创建的类型。</param>
        /// <param name="args">至少含一个元素时按显式实参匹配构造函数；null 或空数组使用自动构造注入。</param>
        /// <returns>新创建的实例。</returns>
        /// <exception cref="ArgumentNullException">待创建的类型为 null。</exception>
        /// <exception cref="IOCResolutionException">无法构造目标或其依赖，包括循环依赖。</exception>
        /// <exception cref="IOCInjectionException">实例不支持注入或成员注入失败。</exception>
        object CreateInstance(Type type, params object[] args);

        /// <inheritdoc cref="IOCContainer.ResolveAll{TType}"/>
        IEnumerable<TType> ResolveAll<TType>();

        /// <inheritdoc cref="IOCContainer.ResolveAll(Type)"/>
        IEnumerable<object> ResolveAll(Type type);

        /// <summary>
        /// 按 (tfor, tbase) 解析关系映射；关系缺失时返回 null。
        /// </summary>
        /// <param name="tfor">关系主体类型。</param>
        /// <param name="tbase">关系基类型。</param>
        /// <param name="arg">传给具体实现构造函数的显式参数。</param>
        /// <returns>解析结果；关系缺失时返回 null。</returns>
        /// <exception cref="ArgumentNullException">主体类型或关系基类型为 null。</exception>
        /// <exception cref="IOCException">找到关系但构造或成员注入失败。</exception>
        object ResolveRelation(Type tfor, Type tbase, params object[] arg);

        /// <summary>
        /// 按 tfor + TBase 解析关系映射；关系缺失时返回 default。
        /// </summary>
        /// <typeparam name="TBase">关系基类型。</typeparam>
        /// <param name="tfor">关系主体类型。</param>
        /// <param name="arg">传给具体实现构造函数的显式参数。</param>
        /// <returns>解析结果；关系缺失时返回 default。</returns>
        /// <exception cref="ArgumentNullException">主体类型为 null。</exception>
        /// <exception cref="IOCException">找到关系但无法创建或转换具体实现。</exception>
        TBase ResolveRelation<TBase>(Type tfor, params object[] arg);

        /// <inheritdoc cref="IOCContainer.ResolveRelation{TFor,TBase}"/>
        TBase ResolveRelation<TFor, TBase>(params object[] arg);

        /// <inheritdoc cref="IOCContainer.IsRegistered{T}"/>
        bool IsRegistered<T>(string name = null);

        /// <inheritdoc cref="IOCContainer.IsRegistered(Type, string)"/>
        bool IsRegistered(Type type, string name = null);

        /// <inheritdoc cref="IOCContainer.TryResolve{T}"/>
        bool TryResolve<T>(out T value, string name = null) where T : class;

        /// <inheritdoc cref="IOCContainer.TryResolve(Type, out object, string)"/>
        bool TryResolve(Type type, out object value, string name = null);

        /// <summary>按需复制当前注册表。实例值保留原引用，不触发解析或成员注入。</summary>
        /// <returns>与后续注册和清空操作相互独立的只读表副本。</returns>
        IOCRegistrationSnapshot GetRegistrationSnapshot();
    }
}

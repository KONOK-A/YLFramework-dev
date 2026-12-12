using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace YLFramework.DependencyInjection
{
    /// <summary>某一时刻的注册信息。只复制表结构，实例仍由原调用方持有。</summary>
    public sealed class IOCRegistrationSnapshot
    {
        /// <summary>服务类型和注册名称对应的实现类型。无名注册使用 null。</summary>
        public IReadOnlyDictionary<Tuple<Type, string>, Type> Mappings
        {
            get;
        }

        /// <summary>服务类型和注册名称对应的原实例。已显式注册的 null 也保留其键。</summary>
        public IReadOnlyDictionary<Tuple<Type, string>, object> Instances
        {
            get;
        }

        /// <summary>关系主体类型与服务类型对应的实现类型。</summary>
        public IReadOnlyDictionary<Tuple<Type, Type>, Type> RelationshipMappings
        {
            get;
        }

        /// <summary>从三张注册表创建独立的只读副本，供容器实现返回诊断数据。</summary>
        public IOCRegistrationSnapshot(IDictionary<Tuple<Type, string>, Type> mappings,
            IDictionary<Tuple<Type, string>, object> instances,
            IDictionary<Tuple<Type, Type>, Type> relationshipMappings)
        {
            Mappings = Copy(mappings);
            Instances = Copy(instances);
            RelationshipMappings = Copy(relationshipMappings);
        }

        private static IReadOnlyDictionary<TKey, TValue> Copy<TKey, TValue>(IDictionary<TKey, TValue> source) =>
            new ReadOnlyDictionary<TKey, TValue>(new Dictionary<TKey, TValue>(source));
    }
}

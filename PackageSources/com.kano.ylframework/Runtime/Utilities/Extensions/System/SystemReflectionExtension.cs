using System;
using System.Linq;
using System.Reflection;

namespace YLFramework.Extensions
{
    /// <summary>
    /// 反射扩展：创建实例、调用私有方法、Attribute 查询。
    /// 仅做单类型反射，不做程序集扫描；不缓存任何业务实例。
    /// </summary>
    public static class SystemReflectionExtension
    {

        /// <summary>调用公共无参构造函数，再尝试将新实例转为指定引用类型。</summary>
        /// <typeparam name="T">期望的引用类型，可以是接口。</typeparam>
        /// <param name="self">要实例化的类型。</param>
        /// <returns>转换后的新实例，找不到构造函数或构造后类型不兼容时为 null。</returns>
        /// <exception cref="MemberAccessException">尝试调用抽象类的构造函数。</exception>
        /// <exception cref="TargetInvocationException">构造函数抛出异常。</exception>
        public static T CreateInstance<T>(this Type self) where T : class
        {
            var constructorInfos = self.GetConstructors(BindingFlags.Instance | BindingFlags.Public);
            var ctor = Array.Find(constructorInfos, c => c.GetParameters().Length == 0);
            return ctor != null ? ctor.Invoke(null) as T : null;
        }

        /// <summary>通过编译期类型查找并调用非公共实例方法。</summary>
        /// <typeparam name="T">查找方法所用的编译期类型，不改用运行时类型。</typeparam>
        /// <param name="self">执行方法的实例。</param>
        /// <param name="methodName">区分大小写的方法名，仅按名称查找非公共实例方法。</param>
        /// <param name="args">按形参顺序传入的实参，无参时可省略。</param>
        /// <returns>方法返回的对象，未找到方法、无返回值或返回空引用时均为 null。</returns>
        /// <remarks>可以查找继承的受保护方法，不查找基类私有方法。此入口不负责构造泛型方法。</remarks>
        /// <exception cref="AmbiguousMatchException">按名称找到多个候选方法。</exception>
        /// <exception cref="TargetParameterCountException">实参数量与形参不符。</exception>
        /// <exception cref="TargetInvocationException">被调用的方法抛出异常。</exception>
        public static object ReflectionCallPrivateMethod<T>(this T self, string methodName, params object[] args)
        {
            var type = typeof(T);
            var methodInfo = type.GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            return methodInfo?.Invoke(self, args);
        }

        /// <summary>调用非公共实例方法并将结果强制转换为目标类型。</summary>
        /// <typeparam name="T">查找方法所用的编译期类型，不改用运行时类型。</typeparam>
        /// <typeparam name="TReturnType">强制转换或拆箱的目标类型。</typeparam>
        /// <param name="self">执行方法的实例。</param>
        /// <param name="methodName">区分大小写的方法名，仅按名称查找非公共实例方法。</param>
        /// <param name="args">按形参顺序传入的实参，无参时可省略。</param>
        /// <returns>转换后的结果，未找到方法或方法无返回值时按 null 转换。</returns>
        /// <exception cref="AmbiguousMatchException">按名称找到多个候选方法。</exception>
        /// <exception cref="TargetParameterCountException">实参数量与形参不符。</exception>
        /// <exception cref="TargetInvocationException">被调用的方法抛出异常。</exception>
        /// <exception cref="NullReferenceException">将 null 转为不可空值类型。</exception>
        /// <exception cref="InvalidCastException">返回值不能直接转换为目标类型。</exception>
        public static TReturnType ReflectionCallPrivateMethod<T, TReturnType>(this T self, string methodName,
            params object[] args)
        {
            return (TReturnType)self.ReflectionCallPrivateMethod(methodName, args);
        }

        /// <summary>检查类型上是否定义了指定特性。</summary>
        /// <typeparam name="T">待查找的特性类型。</typeparam>
        /// <param name="type">要检查的类型。</param>
        /// <param name="inherit">默认只查当前类型，传 true 时按特性继承规则查找基类。</param>
        /// <returns>查到匹配的特性时为 true。</returns>
        public static bool HasAttribute<T>(this Type type, bool inherit = false) where T : Attribute
        {
            return type.IsDefined(typeof(T), inherit);
        }

        /// <summary>按运行时特性类型检查类型声明。</summary>
        /// <param name="type">要检查的类型。</param>
        /// <param name="attributeType">运行时指定的特性类型。</param>
        /// <param name="inherit">默认只查当前类型，传 true 时按特性继承规则查找基类。</param>
        /// <returns>查到匹配的特性时为 true。</returns>
        public static bool HasAttribute(this Type type, Type attributeType, bool inherit = false)
        {
            return type.IsDefined(attributeType, inherit);
        }
        /// <summary>检查属性声明上是否定义了指定特性。</summary>
        /// <typeparam name="T">待查找的特性类型。</typeparam>
        /// <param name="prop">要检查的属性。</param>
        /// <param name="inherit">传给 PropertyInfo 的查找选项，该实例查询忽略此标志。</param>
        /// <returns>查到匹配的特性时为 true。</returns>
        public static bool HasAttribute<T>(this PropertyInfo prop, bool inherit = false) where T : Attribute
        {
            return prop.IsDefined(typeof(T), inherit);
        }

        /// <summary>按运行时特性类型检查属性声明。</summary>
        /// <param name="prop">要检查的属性。</param>
        /// <param name="attributeType">运行时指定的特性类型。</param>
        /// <param name="inherit">传给 PropertyInfo 的查找选项，该实例查询忽略此标志。</param>
        /// <returns>查到匹配的特性时为 true。</returns>
        public static bool HasAttribute(this PropertyInfo prop, Type attributeType, bool inherit = false)
        {
            return prop.IsDefined(attributeType, inherit);
        }
        /// <summary>检查字段上是否定义了指定特性。</summary>
        /// <typeparam name="T">待查找的特性类型。</typeparam>
        /// <param name="field">要检查的字段。</param>
        /// <param name="inherit">传给 FieldInfo 的查找选项，不会改查基类中的同名字段。</param>
        /// <returns>查到匹配的特性时为 true。</returns>
        public static bool HasAttribute<T>(this FieldInfo field, bool inherit = false) where T : Attribute
        {
            return field.IsDefined(typeof(T), inherit);
        }

        /// <summary>按运行时特性类型检查字段声明。</summary>
        /// <param name="field">要检查的字段。</param>
        /// <param name="attributeType">运行时指定的特性类型。</param>
        /// <param name="inherit">传给 FieldInfo 的查找选项，不会改查基类中的同名字段。</param>
        /// <returns>查到匹配的特性时为 true。</returns>
        public static bool HasAttribute(this FieldInfo field, Type attributeType, bool inherit = false)
        {
            return field.IsDefined(attributeType, inherit);
        }

        /// <summary>检查方法上是否定义了指定特性。</summary>
        /// <typeparam name="T">待查找的特性类型。</typeparam>
        /// <param name="method">要检查的方法。</param>
        /// <param name="inherit">默认只查当前方法，传 true 时按特性继承规则查找被重写的方法。</param>
        /// <returns>查到匹配的特性时为 true。</returns>
        public static bool HasAttribute<T>(this MethodInfo method, bool inherit = false) where T : Attribute
        {
            return method.IsDefined(typeof(T), inherit);
        }

        /// <summary>按运行时特性类型检查方法声明。</summary>
        /// <param name="method">要检查的方法。</param>
        /// <param name="attributeType">运行时指定的特性类型。</param>
        /// <param name="inherit">默认只查当前方法，传 true 时按特性继承规则查找被重写的方法。</param>
        /// <returns>查到匹配的特性时为 true。</returns>
        public static bool HasAttribute(this MethodInfo method, Type attributeType, bool inherit = false)
        {
            return method.IsDefined(attributeType, inherit);
        }


        /// <summary>从类型上取得指定特性的首个实例。</summary>
        /// <typeparam name="T">待查找的特性类型。</typeparam>
        /// <param name="type">要检查的类型。</param>
        /// <param name="inherit">默认只查当前类型，传 true 时按特性继承规则查找基类。</param>
        /// <returns>反射返回的首个匹配特性实例，没有匹配项时为 null。</returns>
        public static T GetAttribute<T>(this Type type, bool inherit = false) where T : Attribute
        {
            return type.GetCustomAttributes<T>(inherit).FirstOrDefault();
        }

        /// <summary>按运行时特性类型读取类型声明上的首个匹配项。</summary>
        /// <param name="type">要检查的类型。</param>
        /// <param name="attributeType">运行时指定的特性类型。</param>
        /// <param name="inherit">默认只查当前类型，传 true 时按特性继承规则查找基类。</param>
        /// <returns>反射返回的首个匹配特性实例，没有匹配项时为 null。</returns>
        public static object GetAttribute(this Type type, Type attributeType, bool inherit = false)
        {
            return type.GetCustomAttributes(attributeType, inherit).FirstOrDefault();
        }

        /// <summary>从方法上取得指定特性的首个实例。</summary>
        /// <typeparam name="T">待查找的特性类型。</typeparam>
        /// <param name="method">要检查的方法。</param>
        /// <param name="inherit">默认只查当前方法，传 true 时按特性继承规则查找被重写的方法。</param>
        /// <returns>反射返回的首个匹配特性实例，没有匹配项时为 null。</returns>
        public static T GetAttribute<T>(this MethodInfo method, bool inherit = false) where T : Attribute
        {
            return method.GetCustomAttributes<T>(inherit).FirstOrDefault();
        }

        /// <summary>按运行时特性类型读取方法声明上的首个匹配项。</summary>
        /// <param name="method">要检查的方法。</param>
        /// <param name="attributeType">运行时指定的特性类型。</param>
        /// <param name="inherit">默认只查当前方法，传 true 时按特性继承规则查找被重写的方法。</param>
        /// <returns>反射返回的首个匹配特性实例，没有匹配项时为 null。</returns>
        public static object GetAttribute(this MethodInfo method, Type attributeType, bool inherit = false)
        {
            return method.GetCustomAttributes(attributeType, inherit).FirstOrDefault();
        }

        /// <summary>从字段上取得指定特性的首个实例。</summary>
        /// <typeparam name="T">待查找的特性类型。</typeparam>
        /// <param name="field">要检查的字段。</param>
        /// <param name="inherit">传给 FieldInfo 的查找选项，不会改查基类中的同名字段。</param>
        /// <returns>反射返回的首个匹配特性实例，没有匹配项时为 null。</returns>
        public static T GetAttribute<T>(this FieldInfo field, bool inherit = false) where T : Attribute
        {
            return field.GetCustomAttributes<T>(inherit).FirstOrDefault();
        }

        /// <summary>按运行时特性类型读取字段声明上的首个匹配项。</summary>
        /// <param name="field">要检查的字段。</param>
        /// <param name="attributeType">运行时指定的特性类型。</param>
        /// <param name="inherit">传给 FieldInfo 的查找选项，不会改查基类中的同名字段。</param>
        /// <returns>反射返回的首个匹配特性实例，没有匹配项时为 null。</returns>
        public static object GetAttribute(this FieldInfo field, Type attributeType, bool inherit = false)
        {
            return field.GetCustomAttributes(attributeType, inherit).FirstOrDefault();
        }

        /// <summary>通过泛型反射扩展读取属性上的首个匹配特性。</summary>
        /// <typeparam name="T">待查找的特性类型。</typeparam>
        /// <param name="prop">要检查的属性。</param>
        /// <param name="inherit">默认只查当前属性，传 true 时按特性继承规则查找被重写的属性。</param>
        /// <returns>反射返回的首个匹配特性实例，没有匹配项时为 null。</returns>
        public static T GetAttribute<T>(this PropertyInfo prop, bool inherit = false) where T : Attribute
        {
            return prop.GetCustomAttributes<T>(inherit).FirstOrDefault();
        }

        /// <summary>按运行时特性类型直接读取属性声明上的首个匹配项。</summary>
        /// <param name="prop">要检查的属性。</param>
        /// <param name="attributeType">运行时指定的特性类型。</param>
        /// <param name="inherit">传给 PropertyInfo 的查找选项，该实例查询忽略此标志。</param>
        /// <returns>反射返回的首个匹配特性实例，没有匹配项时为 null。</returns>
        public static object GetAttribute(this PropertyInfo prop, Type attributeType, bool inherit = false)
        {
            return prop.GetCustomAttributes(attributeType, inherit).FirstOrDefault();
        }
    }
}

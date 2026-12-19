using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace YLFramework.Editor.Help
{
    /// <summary>从编译元数据生成成员列表和参数说明，不读取窗口或实例状态。</summary>
    internal static class HelpMemberPresentation
    {
        /// <summary>为构造函数显示所属类型名，其他成员保留元数据名称。</summary>
        internal static string DisplayName(HelpApiType type, HelpApiMember entry) => entry.Name == ".ctor" ? type.Name : entry.Name;

        /// <summary>仅从编译元数据生成成员标题旁的参数或类型简表，不读取运行时成员值。</summary>
        internal static string DescribeBrief(MemberInfo member, string[] shortNamespaces)
        {
            if (member is ConstructorInfo constructor)
            {
                return "(" + BriefParameters(constructor, shortNamespaces) + ")";
            }

            if (member is MethodInfo method)
            {
                return (method.IsGenericMethod
                ? "<" + string.Join(", ", method.GetGenericArguments().Select(argument => argument.Name)) + ">" : "") +
                "(" + BriefParameters(method, shortNamespaces) + ")";
            }

            if (member is PropertyInfo property)
            {
                var propertyType = HelpApiFormatter.FormatType(property.PropertyType, shortNamespaces);
                var index = property.GetIndexParameters();
                return index.Length == 0 ? ": " + propertyType : "[" + string.Join(", ", index.Select(parameter =>
                    HelpApiFormatter.FormatType(parameter.ParameterType, shortNamespaces) + " " + parameter.Name)) + "] : " + propertyType;
            }
            if (member is FieldInfo field)
            {
                return field.DeclaringType != null && field.DeclaringType.IsEnum
                ? " = " + field.GetRawConstantValue()
                : ": " + HelpApiFormatter.FormatType(field.FieldType, shortNamespaces);
            }

            if (member is EventInfo signal)
            {
                return ": " + HelpApiFormatter.FormatType(signal.EventHandlerType, shortNamespaces);
            }

            return "";
        }

        /// <summary>为成员标题列出参数修饰符、类型和名称，省略默认值以压缩展示。</summary>
        private static string BriefParameters(MethodBase method, string[] shortNamespaces)
        {
            var extension = method.IsDefined(typeof(ExtensionAttribute), false);
            return string.Join(", ", method.GetParameters().Select((parameter, index) =>
                (extension && index == 0 ? "this " : "") +
                (parameter.IsDefined(typeof(ParamArrayAttribute), false) ? "params " :
                    parameter.ParameterType.IsByRef ? parameter.IsOut ? "out " : parameter.IsIn ? "in " : "ref " : "") +
                HelpApiFormatter.FormatType(parameter.ParameterType, shortNamespaces) + " " + parameter.Name));
        }

        /// <summary>按真实参数名称取得带引用修饰符的显示类型；文档名称无对应声明时留空。</summary>
        internal static string ParameterType(MemberInfo member, string name, string[] shortNamespaces)
        {
            var parameters = member is ConstructorInfo constructor ? constructor.GetParameters() :
                member is MethodInfo method ? method.GetParameters() :
                member is PropertyInfo property ? property.GetIndexParameters() : Array.Empty<ParameterInfo>();
            var parameter = parameters.FirstOrDefault(item => item.Name == name);
            if (parameter == null)
            {
                return "";
            }

            var prefix = parameter.ParameterType.IsByRef ? parameter.IsOut ? "out " : parameter.IsIn ? "in " : "ref " : "";
            return prefix + HelpApiFormatter.FormatType(parameter.ParameterType, shortNamespaces);
        }

        /// <summary>按成员元数据生成静态性、访问级别和常量等标签，并标记全局查询中的成员命中。</summary>
        internal static string[] MemberBadges(HelpApiType type, HelpApiMember entry, string search)
        {
            var member = entry.Member;
            var badges = new List<string>();
            var isEnumValue = member is FieldInfo enumField && enumField.DeclaringType.IsEnum;
            var isStatic = member is MethodBase callable ? callable.IsStatic :
                member is FieldInfo field ? field.IsStatic :
                member is PropertyInfo property ? (property.GetGetMethod(true) ?? property.GetSetMethod(true))?.IsStatic == true :
                member is EventInfo signal && signal.GetAddMethod(true) is MethodInfo add && add.IsStatic;
            if (isStatic && !isEnumValue)
            {
                badges.Add("static");
            }

            var accessibility = member is MethodBase method ? AccessBadge(method.IsPublic, method.IsFamily, method.IsFamilyOrAssembly) :
                member is FieldInfo declared ? AccessBadge(declared.IsPublic, declared.IsFamily, declared.IsFamilyOrAssembly) :
                member is PropertyInfo declaredProperty ? PropertyAccess(declaredProperty) :
                member is EventInfo declaredEvent && declaredEvent.GetAddMethod(true) is MethodInfo handler
                    ? AccessBadge(handler.IsPublic, handler.IsFamily, handler.IsFamilyOrAssembly) : "";
            if (accessibility.Length != 0)
            {
                badges.Add(accessibility);
            }

            if (!isEnumValue && member is FieldInfo constant && constant.IsLiteral)
            {
                badges.Add("const");
            }
            else if (!isEnumValue && member is FieldInfo readonlyField && readonlyField.IsInitOnly)
            {
                badges.Add("readonly");
            }

            if (type.MemberMatches(entry, search))
            {
                badges.Add("匹配");
            }

            return badges.ToArray();
        }

        /// <summary>只为受保护访问级别生成标签，公开成员不额外占用标签空间。</summary>
        private static string AccessBadge(bool isPublic, bool isFamily, bool isFamilyOrAssembly) => isPublic ? "" :
            isFamilyOrAssembly ? "protected internal" : isFamily ? "protected" : "";

        /// <summary>优先按公开访问器确定属性标签；没有公开访问器时使用首个访问器的级别。</summary>
        private static string PropertyAccess(PropertyInfo property)
        {
            var accessors = property.GetAccessors(true);
            var primary = accessors.FirstOrDefault(method => method.IsPublic) ?? accessors.FirstOrDefault();
            return primary == null ? "" : AccessBadge(primary.IsPublic, primary.IsFamily, primary.IsFamilyOrAssembly);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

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
                return HelpApiFormatter.FormatParameterList(constructor, shortNamespaces, includeDefaults: false);
            }

            if (member is MethodInfo method)
            {
                var genericArguments = method.IsGenericMethod
                    ? "<" + string.Join(", ", method.GetGenericArguments().Select(argument => argument.Name)) + ">"
                    : "";
                return genericArguments +
                       HelpApiFormatter.FormatParameterList(method, shortNamespaces, includeDefaults: false);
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

        /// <summary>按真实参数名称取得带引用修饰符的显示类型；文档名称无对应声明时留空。</summary>
        internal static string ParameterType(MemberInfo member, string name, string[] shortNamespaces)
        {
            var parameters = member switch
            {
                ConstructorInfo constructor => constructor.GetParameters(),
                MethodInfo method => method.GetParameters(),
                PropertyInfo property => property.GetIndexParameters(),
                _ => Array.Empty<ParameterInfo>()
            };
            var parameter = parameters.FirstOrDefault(item => item.Name == name);
            if (parameter == null)
            {
                return "";
            }

            return HelpApiFormatter.ReferenceModifier(parameter) +
                   HelpApiFormatter.FormatType(parameter.ParameterType, shortNamespaces);
        }

        /// <summary>按成员元数据生成静态性、访问级别和常量等标签，并标记全局查询中的成员命中。</summary>
        internal static string[] MemberBadges(HelpApiType type, HelpApiMember entry, string search)
        {
            var member = entry.Member;
            var badges = new List<string>();
            bool isStatic = false;
            bool isEnumValue = false;
            string accessibility = "";
            switch (member)
            {
                case MethodBase method:
                    isStatic = method.IsStatic;
                    accessibility = AccessBadge(method.IsPublic, method.IsFamily, method.IsFamilyOrAssembly);
                    break;
                case FieldInfo field:
                    isEnumValue = field.DeclaringType.IsEnum;
                    isStatic = field.IsStatic;
                    accessibility = AccessBadge(field.IsPublic, field.IsFamily, field.IsFamilyOrAssembly);
                    break;
                case PropertyInfo property:
                    // 静态性优先取 getter，访问级别则优先取公开访问器。
                    var accessor = property.GetGetMethod(true) ?? property.GetSetMethod(true);
                    isStatic = accessor?.IsStatic == true;
                    accessibility = PropertyAccess(property);
                    break;
                case EventInfo signal when signal.GetAddMethod(true) is MethodInfo add:
                    isStatic = add.IsStatic;
                    accessibility = AccessBadge(add.IsPublic, add.IsFamily, add.IsFamilyOrAssembly);
                    break;
            }

            if (isStatic && !isEnumValue)
            {
                badges.Add("static");
            }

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
        private static string AccessBadge(bool isPublic, bool isFamily, bool isFamilyOrAssembly)
        {
            if (isPublic)
            {
                return "";
            }
            if (isFamilyOrAssembly)
            {
                return "protected internal";
            }

            return isFamily ? "protected" : "";
        }

        /// <summary>优先按公开访问器确定属性标签；没有公开访问器时使用首个访问器的级别。</summary>
        private static string PropertyAccess(PropertyInfo property)
        {
            var accessors = property.GetAccessors(true);
            var primary = accessors.FirstOrDefault(method => method.IsPublic) ?? accessors.FirstOrDefault();
            return primary == null ? "" : AccessBadge(primary.IsPublic, primary.IsFamily, primary.IsFamilyOrAssembly);
        }
    }
}

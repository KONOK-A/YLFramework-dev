using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace YLFramework.Editor.Help
{
    /// <summary>仅从编译元数据生成帮助声明，不构造对象或执行成员。</summary>
    public static class HelpApiFormatter
    {
        /// <summary>取得类型直接声明的 public/protected API，排除访问器、操作符和委托生成成员。</summary>
        /// <param name="type">要检查的实际类型；委托类型返回空集合。</param>
        /// <returns>该类型直接声明的可展示成员；顺序未定义，由调用方决定展示排序。</returns>
        /// <remarks>包含 protected internal 成员和非静态构造函数；不展开继承成员或嵌套类型，也不执行成员。</remarks>
        public static IEnumerable<MemberInfo> GetDeclaredApi(Type type)
        {
            const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                       BindingFlags.Static | BindingFlags.DeclaredOnly;
            if (typeof(Delegate).IsAssignableFrom(type))
            {
                return Array.Empty<MemberInfo>();
            }

            return type.GetMembers(Flags).Where(member =>
            {
                if (member is MethodBase method)
                {
                    return !method.IsSpecialName && Accessible(method) ||
                        method is ConstructorInfo && !method.IsStatic && Accessible(method);
                }

                if (member is PropertyInfo property)
                {
                    return property.GetAccessors(true).Any(Accessible);
                }

                if (member is FieldInfo field)
                {
                    return !field.IsSpecialName && (field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly);
                }

                if (member is EventInfo signal)
                {
                    return signal.GetAddMethod(true) != null && Accessible(signal.GetAddMethod(true));
                }

                return false;
            });
        }

        /// <summary>确认方法或访问器属于帮助窗口展示的 public、protected 或 protected internal 范围。</summary>
        private static bool Accessible(MethodBase method) => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;
        /// <summary>将已选定可见方法的访问级别转换为声明前缀。</summary>
        private static string Access(MethodBase method) => method.IsPublic ? "public " : method.IsFamilyOrAssembly ? "protected internal " : "protected ";

        /// <summary>格式化类型名；指定的模块命名空间使用短名，其他外部类型保留限定名。</summary>
        /// <param name="type">非空的实际类型。按引用传递时仅格式化元素类型，ref、in 或 out 由签名格式化器补充。</param>
        /// <param name="shortNamespaces">允许省略的完整命名空间；System 与 System.Collections.Generic 始终使用短名。</param>
        /// <returns>C# 风格的类型显示名；泛型实参与嵌套关系一并展开。</returns>
        public static string FormatType(Type type, params string[] shortNamespaces)
        {
            if (type.IsByRef)
            {
                return FormatType(type.GetElementType(), shortNamespaces);
            }

            if (type.IsArray)
            {
                return FormatType(type.GetElementType(), shortNamespaces) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
            }

            if (type.IsGenericParameter)
            {
                return type.Name;
            }

            if (type == typeof(void))
            {
                return "void";
            }

            if (type == typeof(bool))
            {
                return "bool";
            }

            if (type == typeof(int))
            {
                return "int";
            }

            if (type == typeof(ulong))
            {
                return "ulong";
            }

            if (type == typeof(float))
            {
                return "float";
            }

            if (type == typeof(double))
            {
                return "double";
            }

            if (type == typeof(string))
            {
                return "string";
            }

            if (type == typeof(object))
            {
                return "object";
            }

            var name = type.Name.Split('`')[0];
            var arguments = type.IsGenericType ? type.GetGenericArguments() : Type.EmptyTypes;
            // 反射给出的嵌套类型实参包含外层实参。只把新增部分写在内层名称后，前半段用于还原具体的外层类型。
            var inherited = type.IsNested && type.DeclaringType.IsGenericType ? type.DeclaringType.GetGenericArguments().Length : 0;
            if (arguments.Length > inherited)
            {
                name += "<" + string.Join(", ", arguments.Skip(inherited).Select(argument => FormatType(argument, shortNamespaces))) + ">";
            }

            if (type.IsNested)
            {
                var declaring = type.DeclaringType;
                if (inherited != 0)
                {
                    declaring = declaring.MakeGenericType(arguments.Take(inherited).ToArray());
                }

                return FormatType(declaring, shortNamespaces) + "." + name;
            }
            return string.IsNullOrEmpty(type.Namespace) || type.Namespace == "System" || type.Namespace == "System.Collections.Generic" ||
                   shortNamespaces != null && shortNamespaces.Contains(type.Namespace) ? name : type.Namespace + "." + name;
        }

        /// <summary>为公开类型生成帮助窗口使用的声明，委托按 Invoke 的参数和返回类型展示。</summary>
        /// <param name="type">要声明的实际类型；委托类型输出 delegate 声明。</param>
        /// <param name="shortNamespaces">允许省略的完整命名空间；System 与 System.Collections.Generic 始终使用短名。</param>
        /// <returns>以 public 开头的展示文本。普通类型按需列出基类、可见接口和约束，枚举列出非 int 的底层类型。</returns>
        public static string FormatDeclaration(Type type, params string[] shortNamespaces)
        {
            if (typeof(Delegate).IsAssignableFrom(type))
            {
                var invoke = type.GetMethod("Invoke");
                return "public delegate " + FormatType(invoke.ReturnType, shortNamespaces) + " " + FormatType(type, shortNamespaces) +
                       FormatParameterList(invoke, shortNamespaces) + ";";
            }
            var kind = type switch
            {
                { IsEnum: true } => "enum ",
                { IsInterface: true } => "interface ",
                { IsValueType: true } => "struct ",
                _ => "class "
            };
            string modifiers = "";
            if (!type.IsInterface && !type.IsValueType)
            {
                if (type.IsAbstract)
                {
                    modifiers = type.IsSealed ? "static " : "abstract ";
                }
                else if (type.IsSealed)
                {
                    modifiers = "sealed ";
                }
            }

            var bases = new List<Type>();
            if (type.IsEnum)
            {
                var underlying = Enum.GetUnderlyingType(type);
                if (underlying != typeof(int))
                {
                    bases.Add(underlying);
                }
            }
            else
            {
                if (type.BaseType != null && type.BaseType != typeof(object) && !type.IsValueType)
                {
                    bases.Add(type.BaseType);
                }

                bases.AddRange(type.GetInterfaces().Where(contract => contract.IsVisible)
                    .OrderBy(contract => FormatType(contract, shortNamespaces), StringComparer.Ordinal));
            }
            return "public " + modifiers + kind + FormatType(type, shortNamespaces) +
                   (bases.Count == 0 ? "" : " : " + string.Join(", ", bases.Select(baseType => FormatType(baseType, shortNamespaces)))) +
                   Constraints(type.IsGenericType ? type.GetGenericArguments().Where(argument => argument.IsGenericParameter).ToArray() : Type.EmptyTypes, shortNamespaces);
        }

        /// <summary>格式化一个 API 成员的声明签名，不读取字段或属性的运行时值。</summary>
        /// <param name="member">由 <see cref="GetDeclaredApi"/> 筛选出的构造函数、方法、属性、字段或事件。</param>
        /// <param name="shortNamespaces">允许省略的完整命名空间；System 与 System.Collections.Generic 始终使用短名。</param>
        /// <returns>供帮助页显示的声明。属性包含访问器，枚举值以逗号结尾，其他签名以分号结尾。</returns>
        /// <remarks>常量值与可选参数默认值取自编译元数据。索引器也按属性访问器展示。</remarks>
        /// <exception cref="ArgumentException">member 不是受支持的成员种类（例如传入 Type）。</exception>
        public static string FormatSignature(MemberInfo member, params string[] shortNamespaces)
        {
            if (member is ConstructorInfo constructor)
            {
                return Access(constructor) + constructor.DeclaringType.Name.Split('`')[0] +
                       FormatParameterList(constructor, shortNamespaces) + ";";
            }

            if (member is MethodInfo method)
            {
                var generic = method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes;
                return Access(method) + Modifiers(method) + FormatType(method.ReturnType, shortNamespaces) + " " +
                    MethodName(method, generic, shortNamespaces) +
                    FormatParameterList(method, shortNamespaces) + Constraints(generic, shortNamespaces) + ";";
            }
            if (member is PropertyInfo property)
            {
                var accessors = property.GetAccessors(true);
                var primary = accessors.FirstOrDefault(method => method.IsPublic) ?? accessors.First(Accessible);
                var index = property.GetIndexParameters();
                string Accessor(MethodInfo method, string name)
                {
                    if (method == null)
                    {
                        return "";
                    }

                    string access = "";
                    if (method.IsPrivate)
                    {
                        access = "private ";
                    }
                    else if (method.IsAssembly)
                    {
                        access = "internal ";
                    }
                    else if (Accessible(method) && Access(method) != Access(primary))
                    {
                        access = Access(method);
                    }

                    return access + name + "; ";
                }

                return Access(primary) + Modifiers(primary) + FormatType(property.PropertyType, shortNamespaces) + " " +
                    (index.Length == 0 ? property.Name : IndexerName(index, shortNamespaces)) +
                    " { " + Accessor(property.GetGetMethod(true), "get") + Accessor(property.GetSetMethod(true), "set") + "}";
            }
            if (member is FieldInfo field)
            {
                if (field.DeclaringType.IsEnum)
                {
                    return field.Name + " = " + Convert.ToString(field.GetRawConstantValue(), CultureInfo.InvariantCulture) + ",";
                }

                var access = field switch
                {
                    { IsPublic: true } => "public ",
                    { IsFamilyOrAssembly: true } => "protected internal ",
                    _ => "protected "
                };
                var modifier = field switch
                {
                    { IsLiteral: true } => "const ",
                    { IsStatic: true } => "static ",
                    _ => ""
                };

                return access + modifier + (field.IsInitOnly ? "readonly " : "") +
                    FormatType(field.FieldType, shortNamespaces) + " " + field.Name +
                    (field.IsLiteral ? " = " + Literal(field.GetRawConstantValue(), shortNamespaces) : "") + ";";
            }
            if (member is EventInfo signal)
            {
                var add = signal.GetAddMethod(true);
                return Access(add) + (add.IsStatic ? "static " : "") + "event " + FormatType(signal.EventHandlerType, shortNamespaces) + " " + signal.Name + ";";
            }
            throw new ArgumentException("不支持的 API 成员：" + member);
        }

        /// <summary>目录结果保留可区分重载的泛型与参数，完整声明交由正文和悬浮提示展示。</summary>
        internal static string FormatNavigationLabel(MemberInfo member, string typeName, string[] shortNamespaces)
        {
            if (member is MethodInfo method)
            {
                var generic = method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes;
                return typeName + "." + MethodName(method, generic, shortNamespaces) +
                    FormatParameterList(method, shortNamespaces, includeDefaults: false);
            }

            if (member is ConstructorInfo constructor)
            {
                return typeName + FormatParameterList(constructor, shortNamespaces, includeDefaults: false);
            }

            if (member is PropertyInfo property && property.GetIndexParameters() is { Length: > 0 } index)
            {
                return typeName + "." + IndexerName(index, shortNamespaces);
            }

            return typeName + "." + member.Name;
        }

        private static string MethodName(MethodInfo method, Type[] genericArguments, string[] shortNamespaces) =>
            genericArguments.Length == 0 ? method.Name :
                method.Name + "<" + string.Join(", ", genericArguments.Select(argument => FormatType(argument, shortNamespaces))) + ">";

        private static string IndexerName(ParameterInfo[] index, string[] shortNamespaces) =>
            "this[" + string.Join(", ", index.Select(parameter => FormatType(parameter.ParameterType, shortNamespaces) + " " + parameter.Name)) + "]";

        /// <summary>从方法元数据选择静态、覆写或虚方法修饰符，接口成员不额外展示隐含的 abstract。</summary>
        private static string Modifiers(MethodInfo method)
        {
            if (method.IsStatic)
            {
                return "static ";
            }
            if (method.GetBaseDefinition() != method)
            {
                return method.IsFinal ? "sealed override " : "override ";
            }
            if (method.IsAbstract && !method.DeclaringType.IsInterface)
            {
                return "abstract ";
            }

            return method.IsVirtual && !method.IsFinal && !method.DeclaringType.IsInterface ? "virtual " : "";
        }

        /// <summary>组织声明参数列表，从元数据读取扩展接收者、参数数组、引用方式与可选默认值。</summary>
        internal static string FormatParameterList(MethodBase method, string[] shortNamespaces,
            bool includeDefaults = true)
        {
            var isExtension = method.IsDefined(typeof(ExtensionAttribute), false);
            var parameters = method.GetParameters().Select((parameter, index) =>
            {
                var prefix = isExtension && index == 0 ? "this " : "";
                prefix += parameter.IsDefined(typeof(ParamArrayAttribute), false)
                    ? "params "
                    : ReferenceModifier(parameter);

                return prefix + FormatType(parameter.ParameterType, shortNamespaces) + " " + parameter.Name +
                    (includeDefaults && parameter.HasDefaultValue
                        ? " = " + Literal(parameter.DefaultValue, shortNamespaces) : "");
            });
            return "(" + string.Join(", ", parameters) + ")";
        }

        internal static string ReferenceModifier(ParameterInfo parameter)
        {
            if (!parameter.ParameterType.IsByRef)
            {
                return "";
            }
            if (parameter.IsOut)
            {
                return "out ";
            }

            return parameter.IsIn ? "in " : "ref ";
        }

        /// <summary>按泛型参数元数据组织 where 子句，避免为 struct 再重复输出 ValueType 或 new()。</summary>
        private static string Constraints(Type[] arguments, string[] shortNamespaces)
        {
            var result = "";
            foreach (var argument in arguments)
            {
                var constraints = new List<string>();
                var flags = argument.GenericParameterAttributes;
                var value = (flags & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0;
                if (value)
                {
                    constraints.Add("struct");
                }
                else if ((flags & GenericParameterAttributes.ReferenceTypeConstraint) != 0)
                {
                    constraints.Add("class");
                }

                constraints.AddRange(argument.GetGenericParameterConstraints().Where(type => type != typeof(ValueType))
                    .Select(type => FormatType(type, shortNamespaces)));
                if (!value && (flags & GenericParameterAttributes.DefaultConstructorConstraint) != 0)
                {
                    constraints.Add("new()");
                }

                if (constraints.Count != 0)
                {
                    result += " where " + argument.Name + " : " + string.Join(", ", constraints);
                }
            }
            return result;
        }

        /// <summary>把编译元数据中的常量或默认值转为展示文本，使用固定区域格式避免本机语言影响数值。</summary>
        private static string Literal(object value, string[] shortNamespaces)
        {
            if (value == null)
            {
                return "null";
            }

            if (value is string text)
            {
                return "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            }

            if (value is bool flag)
            {
                return flag ? "true" : "false";
            }

            if (value is float number)
            {
                return number.ToString("R", CultureInfo.InvariantCulture) + "f";
            }

            if (value is Enum)
            {
                return FormatType(value.GetType(), shortNamespaces) + "." + value;
            }

            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>一个成员的只读声明、导航分组与合并后的实际说明。</summary>
    public sealed class HelpApiMember
    {
        /// <summary>原始编译元数据。</summary>
        public readonly MemberInfo Member;
        /// <summary>展示用 C# 签名。</summary>
        public readonly string Signature;
        /// <summary>成员类别的中文名称。</summary>
        public readonly string Group;
        /// <summary>元数据中的成员名。</summary>
        public readonly string Name;
        /// <summary>模块覆盖优先于 XML 的字段级合并说明。</summary>
        public readonly HelpDocumentation Help;

        internal readonly string NavigationLabel;

        /// <summary>为一个真实成员建立展示签名和类别，保存已由索引构建流程合并的说明。</summary>
        internal HelpApiMember(MemberInfo member, string typeName, string[] shortNamespaces, HelpDocumentation help)
        {
            Member = member;
            Signature = HelpApiFormatter.FormatSignature(member, shortNamespaces);
            NavigationLabel = HelpApiFormatter.FormatNavigationLabel(member, typeName, shortNamespaces);
            Name = member.Name;
            Group = member switch
            {
                ConstructorInfo => "构造函数",
                PropertyInfo => "属性",
                EventInfo => "事件",
                FieldInfo => member.DeclaringType.IsEnum ? "枚举值" : "字段与常量",
                _ => member.IsDefined(typeof(ExtensionAttribute), false) ? "扩展方法" : "方法"
            };
            Help = help;
        }

        /// <summary>成员签名、摘要、返回值、备注，以及参数和泛型参数的名称与说明组成的检索文本。</summary>
        public string SearchText => Signature + "\n" + HelpApiIndex.DocumentationText(Help);

        /// <summary>把成员名、所属类型、说明与签名按权重加入评分字段。</summary>
        /// <param name="fields">追加搜索字段的调用方缓冲；本方法不清空已有内容。</param>
        /// <param name="owner">声明类型的短名；为空时跳过。</param>
        /// <param name="includeDocumentation">false 时只加入名称类字段，用于判断查询词是否已被类型上下文覆盖。</param>
        internal void AppendSearchFields(List<HelpSearchField> fields, string owner, bool includeDocumentation = true)
        {
            fields.Add(new HelpSearchField(Name, HelpSearch.TitleWeight));
            if (!string.IsNullOrEmpty(owner))
            {
                fields.Add(new HelpSearchField(owner, HelpSearch.TechnicalWeight));
            }

            if (!includeDocumentation)
            {
                return;
            }

            fields.Add(new HelpSearchField(Help.Summary, HelpSearch.SummaryWeight));
            fields.Add(new HelpSearchField(HelpApiIndex.DocumentationNotes(Help), HelpSearch.DocWeight));
            fields.Add(new HelpSearchField(Signature, HelpSearch.TechnicalWeight));
        }
    }

    /// <summary>一个明确选定的类型及其直接声明的 API 索引。</summary>
    public sealed class HelpApiType
    {
        /// <summary>实际类型，不按简单名称猜测身份。</summary>
        public readonly Type Type;
        /// <summary>直接声明的 API，按签名的 Ordinal 顺序排列。</summary>
        public readonly MemberInfo[] Members;
        /// <summary>与 Members 一一对应的说明条目。</summary>
        public readonly HelpApiMember[] Entries;
        /// <summary>与 Members 一一对应的展示签名。</summary>
        public readonly string[] MemberSignatures;
        /// <summary>模块命名空间内的短类型名。</summary>
        public readonly string Name;
        /// <summary>模块指定的导航分组。</summary>
        public readonly string Group;
        /// <summary>合并后的类型摘要。</summary>
        public readonly string Summary;
        /// <summary>类型声明、基类、接口与约束。</summary>
        public readonly string Declaration;
        /// <summary>全部成员签名的展示文本。</summary>
        public readonly string Signatures;
        /// <summary>类型级摘要、备注和类型参数等实际说明。</summary>
        public readonly HelpDocumentation Help;
        /// <summary>RelatedTypes 明确关联到该实际 Type 的指南或关于页面。</summary>
        public readonly HelpPage[] RelatedPages;
        /// <summary>程序集限定名，用于区分不同程序集内同名的类型。</summary>
        public string Id => Type.AssemblyQualifiedName;

        /// <summary>为明确选定的类型建立直接声明成员索引，合并真实文档并按实际 Type 关联页面。</summary>
        internal HelpApiType(HelpApiTypeDefinition definition, string[] shortNamespaces, HelpPage[] pages,
            HelpXmlDocumentation xml, Func<MemberInfo, HelpDocumentation> documentation)
        {
            Type = definition.Type;
            Group = definition.Group;
            Name = HelpApiFormatter.FormatType(Type, shortNamespaces);
            Declaration = HelpApiFormatter.FormatDeclaration(Type, shortNamespaces);
            Help = HelpXmlDocumentation.Merge(xml.Get(Type), documentation?.Invoke(Type));
            Summary = Help.Summary;
            Members = HelpApiFormatter.GetDeclaredApi(Type)
                .OrderBy(member => HelpApiFormatter.FormatSignature(member, shortNamespaces), StringComparer.Ordinal).ToArray();
            Entries = Members.Select(member => new HelpApiMember(member, Name, shortNamespaces,
                HelpXmlDocumentation.Merge(xml.Get(member), documentation?.Invoke(member)))).ToArray();
            MemberSignatures = Entries.Select(member => member.Signature).ToArray();
            Signatures = string.Join("\n\n", MemberSignatures);
            RelatedPages = pages.Where(page => page.RelatedTypes.Contains(Type)).ToArray();
        }

        /// <summary>按空白分词 AND 搜索声明、说明及关联页面。</summary>
        /// <param name="search">查询文本；null、空或全空白匹配所有类型。</param>
        /// <returns>所有分词都出现在类型可搜索文本中时为 true。</returns>
        public bool Matches(string search) => HelpSearch.Contains(SearchText, search);

        /// <summary>把类型名、限定名、分组、说明与声明按权重加入评分字段；可选纳入成员字段供全局搜索。</summary>
        /// <param name="fields">追加搜索字段的调用方缓冲；本方法不清空已有内容。</param>
        /// <param name="includeMembers">true 时加入成员名、成员说明与签名，使命中成员的查询能显示该类型。</param>
        /// <param name="includeDocumentation">false 时只加入名称与声明等身份字段，用于判断查询词是否已被类型上下文覆盖。</param>
        internal void AppendSearchFields(List<HelpSearchField> fields, bool includeMembers, bool includeDocumentation = true)
        {
            fields.Add(new HelpSearchField(Name, HelpSearch.TitleWeight));
            fields.Add(new HelpSearchField(QualifiedName, HelpSearch.TechnicalWeight));
            if (includeDocumentation)
            {
                fields.Add(new HelpSearchField(Group, HelpSearch.KeywordWeight));
                fields.Add(new HelpSearchField(Summary, HelpSearch.SummaryWeight));
                fields.Add(new HelpSearchField(HelpApiIndex.DocumentationNotes(Help), HelpSearch.DocWeight));
            }
            fields.Add(new HelpSearchField(Declaration, HelpSearch.TechnicalWeight));
            if (!includeMembers)
            {
                return;
            }

            foreach (var entry in Entries)
            {
                fields.Add(new HelpSearchField(entry.Name, HelpSearch.MemberNameWeight));
                fields.Add(new HelpSearchField(entry.Help.Summary, HelpSearch.DocWeight));
                fields.Add(new HelpSearchField(HelpApiIndex.DocumentationNotes(entry.Help), HelpSearch.DocWeight));
                fields.Add(new HelpSearchField(entry.Signature, HelpSearch.TechnicalWeight));
            }
        }

        /// <summary>类型上下文之外的查询词须由成员匹配；纯类型查询不高亮所有成员。</summary>
        /// <param name="member">同一类型下的成员条目。</param>
        /// <param name="search">查询文本。</param>
        /// <returns>查询词中未被类型上下文覆盖的部分全部命中该成员时为 true；没有这类剩余词时为 false。</returns>
        public bool MemberMatches(HelpApiMember member, string search)
        {
            if (string.IsNullOrWhiteSpace(search))
            {
                return false;
            }

            var context = QualifiedName + "\n" + Declaration;
            var terms = search.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var memberTerms = terms.Where(term => !HelpSearch.Contains(context, term)).ToArray();
            return memberTerms.Length != 0 && memberTerms.All(term => HelpSearch.Contains(member.SearchText, term));
        }

        private string QualifiedName => string.IsNullOrEmpty(Type.Namespace) ? Name : Type.Namespace + "." + Name;

        private string SearchText => QualifiedName + "\n" + Group + "\n" + Declaration + "\n" +
            HelpApiIndex.DocumentationText(Help) + "\n" +
            string.Join("\n", Entries.Select(entry => entry.SearchText)) + "\n" + string.Join("\n", RelatedPages.Select(page => page.SearchText));
    }

    /// <summary>建立一次模块索引；仅处理提供方选定的类型，不扫描项目。</summary>
    public static class HelpApiIndex
    {
        /// <summary>保持模块类型顺序，成员按签名排序；XML 缓存和警告仅属于本次构建。</summary>
        /// <param name="module">非 null 的模块内容，由提供方明确指定 API 类型和文档来源。</param>
        /// <returns>本次构建的新索引；类型身份和页面关联使用实际 Type，不按简单名称匹配。</returns>
        /// <remarks>XML 缺失时保留声明。先用继承文档补全成员自己的说明，再按名称合并提供方的非空覆盖。覆盖回调的异常向调用方传播。</remarks>
        /// <exception cref="ArgumentNullException">module 为 null。</exception>
        public static HelpApiType[] Build(HelpModule module)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            var definitions = module.ApiTypes ?? Array.Empty<HelpApiTypeDefinition>();
            var shortNamespaces = definitions.Select(definition => definition.Type.Namespace).Distinct().ToArray();
            var pages = (module.Guides ?? Array.Empty<HelpPage>()).Concat(module.About ?? Array.Empty<HelpPage>()).ToArray();
            var xml = new HelpXmlDocumentation(module);
            return definitions.Select(definition => new HelpApiType(definition, shortNamespaces, pages, xml, module.Documentation)).ToArray();
        }

        /// <summary>组合摘要与其他已提供的说明，供字面搜索使用，不补造缺失文档。</summary>
        internal static string DocumentationText(HelpDocumentation help) => help.Summary + "\n" + DocumentationNotes(help);

        /// <summary>摘要之外的说明文本：返回值、备注与参数/类型参数说明。</summary>
        internal static string DocumentationNotes(HelpDocumentation help) => help.Returns + "\n" + help.Remarks + "\n" +
            string.Join("\n", help.Parameters.Concat(help.TypeParameters).Select(parameter => parameter.Name + " " + parameter.Description));
    }
}

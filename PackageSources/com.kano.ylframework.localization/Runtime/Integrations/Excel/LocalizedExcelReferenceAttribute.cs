using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine.Localization;
using UnityEngine.Localization.Tables;
using YLFramework.Excel;

namespace YLFramework.Localization
{
    /// <summary>通过工作簿的 Json 列导入和导出本地化表项引用。更新已有引用时保留回退策略和局部变量。</summary>
    /// <remarks>将特性标在具体的本地化引用字段上。读取时只解析表和条目的标识，表项存在性与资产类型由编辑器导入流程核对。</remarks>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class LocalizedExcelReferenceAttribute : CustomExcelFieldImportAndExport
    {
        /// <summary>明确允许空引用；默认拒绝以空单元格意外擦除必需引用。</summary>
        public bool AllowEmpty
        {
            get; set;
        }

        /// <summary>读取一对可读名称或一对稳定标识，不修改业务对象。</summary>
        /// <param name="scriptableObject">工作簿提供的上下文对象，此步骤不访问。</param>
        /// <param name="value">JSON 文本，使用 table/entry 或 tableGuid/entryId。GUID 用 N 格式，非零 Int64 ID 用十进制字符串。</param>
        /// <param name="type">列类型，必须为 Json。</param>
        /// <returns>交给 <see cref="SetValue"/> 的解析结果。允许留空时，空白、null 或 JSON null 返回 null。</returns>
        /// <exception cref="FormatException">列类型、字段组合或标识格式不符，或必填项为空。</exception>
        /// <exception cref="JsonException">JSON 文本无效或有重复属性。</exception>
        public override object Import(object scriptableObject, object value, ExcelFieldsType type)
        {
            RequireJson(type);
            var text = value as string;
            if (value != null && !(value is string))
            {
                throw new FormatException("Localization references must be JSON text.");
            }
            if (string.IsNullOrWhiteSpace(text) || string.Equals(text.Trim(), "null", StringComparison.Ordinal))
            {
                if (!AllowEmpty)
                {
                    throw new FormatException("This localization reference cannot be empty.");
                }
                return null;
            }
            using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
            var json = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read())
            {
                throw new FormatException("Unexpected content after the localization reference.");
            }
            if (json.Count != 2)
            {
                throw new FormatException("Use only table/entry or tableGuid/entryId.");
            }
            if (json.Property("table") != null && json.Property("entry") != null)
            {
                return new ReferenceValue((TableReference)Text(json, "table"), (TableEntryReference)Text(json, "entry"));
            }
            if (json.Property("tableGuid") == null || json.Property("entryId") == null)
            {
                throw new FormatException("Do not mix readable and stable localization reference fields.");
            }
            if (!Guid.TryParseExact(Text(json, "tableGuid"), "N", out var guid) || guid == Guid.Empty)
            {
                throw new FormatException("tableGuid must be a non-empty 32-character collection GUID.");
            }
            // 条目 ID 可能超过浮点数能精确表示的整数范围。只接受十进制文本，避免导入时悄悄指向另一条记录。
            var idText = Text(json, "entryId");
            if (!long.TryParse(idText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id) || id == 0)
            {
                throw new FormatException("entryId must be a non-zero Int64 encoded as decimal text.");
            }
            return new ReferenceValue((TableReference)guid, (TableEntryReference)id);
        }

        /// <summary>导出稳定的集合 GUID 与条目 ID。可读名称应先由编辑器工作簿流程解析。</summary>
        /// <param name="scriptableObject">工作簿提供的上下文对象，导出时不修改。</param>
        /// <param name="value">含稳定标识的官方本地化引用。</param>
        /// <param name="type">列类型，必须为 Json。</param>
        /// <returns>使用字符串保存 tableGuid 和 entryId 的 JSON 文本。允许留空且未取得有效引用时返回空字符串。</returns>
        /// <exception cref="FormatException">列类型不符、必填引用缺失或引用尚未具备稳定身份。</exception>
        public override object Export(object scriptableObject, object value, ExcelFieldsType type)
        {
            RequireJson(type);
            if (!(value is LocalizedReference reference) || reference.IsEmpty)
            {
                if (AllowEmpty)
                {
                    return "";
                }
                throw new FormatException("This localization reference cannot be empty.");
            }
            var guid = reference.TableReference.TableCollectionNameGuid;
            var id = reference.TableEntryReference.KeyId;
            if (guid == Guid.Empty || id == 0)
            {
                throw new FormatException("Export through DataAssetsExcelCommands to resolve readable references to stable IDs.");
            }
            return new JObject
            {
                ["tableGuid"] = guid.ToString("N"),
                ["entryId"] = id.ToString(CultureInfo.InvariantCulture)
            }.ToString(Formatting.None);
        }

        /// <summary>将解析出的表和条目写入目标字段，优先复用该字段已有的官方引用实例。</summary>
        /// <param name="scriptableObject">接收导入值的暂存行对象。</param>
        /// <param name="fieldInfo">具体的官方本地化引用字段。原值为空时需能通过公开无参构造函数创建。</param>
        /// <param name="value">由 <see cref="Import"/> 返回的结果。null 会清除引用的表项身份，字段仍保留引用对象。</param>
        /// <exception cref="ArgumentException">字段缺失、类型为抽象类或非官方引用，或传入了不匹配的解析结果。</exception>
        /// <exception cref="MissingMethodException">需要创建引用，但字段类型缺少公开无参构造函数。</exception>
        public override void SetValue(object scriptableObject, FieldInfo fieldInfo, object value)
        {
            if (fieldInfo == null || !typeof(LocalizedReference).IsAssignableFrom(fieldInfo.FieldType) || fieldInfo.FieldType.IsAbstract)
            {
                throw new ArgumentException("Use LocalizedExcelReference on a concrete official localization reference field.");
            }
            var reference = fieldInfo.GetValue(scriptableObject) as LocalizedReference
                ?? (LocalizedReference)Activator.CreateInstance(fieldInfo.FieldType);
            if (value != null)
            {
                if (!(value is ReferenceValue parsed))
                {
                    throw new ArgumentException("The localization reference was not parsed by this converter.");
                }
                reference.SetReference(parsed.Table, parsed.Entry);
            }
            else
            {
                reference.SetReference(default, default);
            }
            fieldInfo.SetValue(scriptableObject, reference);
        }

        private static string Text(JObject json, string key)
        {
            if (json[key]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)json[key]))
            {
                throw new FormatException(key + " must be non-empty text; numeric IDs must not pass through Excel floating-point cells.");
            }
            return (string)json[key];
        }

        private static void RequireJson(ExcelFieldsType type)
        {
            if (type != ExcelFieldsType.Json)
            {
                throw new FormatException("Localization reference columns must use Json.");
            }
        }

        private sealed class ReferenceValue
        {
            internal readonly TableReference Table;
            internal readonly TableEntryReference Entry;
            internal ReferenceValue(TableReference table, TableEntryReference entry)
            {
                Table = table;
                Entry = entry;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;

namespace YLFramework.Editor.Resource
{
    /// <summary>只读解析 Addressables 本机缓存中的 Play Mode Script 索引，浏览工作台时不触发 SDK 迁移或重置文件。</summary>
    internal static class ResourcePlayModeCache
    {
        private const int MaximumFileBytes = 1024 * 1024;
        private const string IndexMember = "activePlayModeIndex";
        private const string ConfigNamespace = "http://schemas.datacontract.org/2004/07/UnityEditor.AddressableAssets.Settings";
        private static readonly UTF8Encoding _utf8 = new(
            encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        internal static bool TryRead(string path, out int index) => TryRead(path, allowBinaryXml: true, out index);

        internal static bool TryReadInstalledFormat(string path, out int index)
        {
#if !YL_ADDRESSABLES_5
            // 1.29 仅读 NRBF，不能把新版编辑器留下的 ACD 当作当前偏好。
            return TryRead(path, allowBinaryXml: false, out index);
#else
            return TryRead(path, allowBinaryXml: true, out index);
#endif
        }

        private static bool TryRead(string path, bool allowBinaryXml, out int index)
        {
            index = -1;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length < 4 || stream.Length > MaximumFileBytes)
                {
                    return false;
                }

                using var reader = new BinaryReader(stream, _utf8, leaveOpen: true);
                uint header = reader.ReadUInt32();
                if (allowBinaryXml && header == 0x01444341) // Addressables 5 的 ACD 文件头后接版本号 1。
                {
                    index = new BinaryXmlConfig(reader).Read();
                }
                else if ((header & 0xff) == 0) // NRBF 的首字节标识流头，后续从头验证完整记录。
                {
                    stream.Position = 0;
                    index = new LegacyConfig(reader).Read();
                }

                return index >= 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                XmlException or FormatException or OverflowException or DecoderFallbackException)
            {
                return false;
            }
        }

        /// <summary>读取 Addressables 5 写入的无字典 NBFX 记录，校验命名空间和完整文档后只返回索引。</summary>
        private sealed class BinaryXmlConfig
        {
            private const int MaximumDepth = 16;
            private const int MaximumNamespaceDeclarations = 32;
            private const string RootName = "ProjectConfigData.ConfigSaveData";
            private const string SchemaInstance = "http://www.w3.org/2001/XMLSchema-instance";
            private const byte EndElement = 0x01;
            private const byte ShortAttribute = 0x04;
            private const byte Attribute = 0x05;
            private const byte ShortXmlnsAttribute = 0x08;
            private const byte XmlnsAttribute = 0x09;
            private const byte PrefixAttributeA = 0x26;
            private const byte PrefixAttributeZ = 0x3f;
            private const byte ShortElement = 0x40;
            private const byte Element = 0x41;
            private const byte PrefixElementA = 0x5e;
            private const byte PrefixElementZ = 0x77;
            private static readonly UnicodeEncoding _utf16 = new(
                bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);

            private readonly BinaryReader _reader;
            private readonly List<(string Prefix, string Namespace)> _namespaces = new();
            private int? _index;

            internal BinaryXmlConfig(BinaryReader reader)
            {
                _reader = reader;
            }

            internal int Read()
            {
                ReadElement(_reader.ReadByte(), 0);
                Require(_reader.BaseStream.Position == _reader.BaseStream.Length);
                return _index ?? -1;
            }

            private void ReadElement(byte start, int depth)
            {
                Require(depth < MaximumDepth && IsElement(start));
                string prefix = ReadPrefix(start, ShortElement, Element, PrefixElementA);
                string name = ReadName();
                // 记录当前元素进入前的声明数。子元素允许遮蔽父级前缀，读完后须恢复父级的命名空间。
                int namespaceFloor = _namespaces.Count;
                byte token = _reader.ReadByte();
                string nilPrefix = null;
                bool isNil = false;
                while (IsAttribute(token))
                {
                    if (token == ShortXmlnsAttribute || token == XmlnsAttribute)
                    {
                        string declaredPrefix = token == ShortXmlnsAttribute ? "" : ReadName();
                        AddNamespace(declaredPrefix, ReadNameOrNamespace(), namespaceFloor);
                    }
                    else
                    {
                        Require(nilPrefix == null);
                        nilPrefix = ReadPrefix(token, ShortAttribute, Attribute, PrefixAttributeA);
                        Require(ReadName() == "nil");
                        byte value = _reader.ReadByte();
                        Require((value & 1) == 0);
                        isNil = XmlConvert.ToBoolean(ReadText(value, decode: true));
                    }

                    token = _reader.ReadByte();
                }

                string elementNamespace = NamespaceFor(prefix);
                if (nilPrefix != null)
                {
                    Require(NamespaceFor(nilPrefix) == SchemaInstance);
                }

                if (depth == 0)
                {
                    Require(name == RootName && elementNamespace == ConfigNamespace && !isNil);
                }

                // 只接受配置根的直接子项，跳过嵌套节点或其他命名空间中的同名字段。
                if (depth == 1 && name == IndexMember && elementNamespace == ConfigNamespace)
                {
                    Require(!_index.HasValue && nilPrefix == null);
                    _index = XmlConvert.ToInt32(ReadText(token, decode: true));
                    Require(EndsElement(token) || _reader.ReadByte() == EndElement);
                }
                else
                {
                    ReadContents(token, depth, isNil);
                }

                _namespaces.RemoveRange(namespaceFloor, _namespaces.Count - namespaceFloor);
            }

            private void ReadContents(byte token, int depth, bool isNil)
            {
                while (token != EndElement)
                {
                    Require(!isNil);
                    if (IsElement(token))
                    {
                        ReadElement(token, depth + 1);
                    }
                    else
                    {
                        Require(depth != 0);
                        ReadText(token, decode: false);
                        if (EndsElement(token))
                        {
                            return;
                        }
                    }

                    token = _reader.ReadByte();
                }
            }

            private void AddNamespace(string prefix, string value, int floor)
            {
                Require(_namespaces.Count < MaximumNamespaceDeclarations && prefix != "xmlns");
                Require(prefix != "xml" || value == "http://www.w3.org/XML/1998/namespace");
                for (int i = floor; i < _namespaces.Count; i++)
                {
                    Require(_namespaces[i].Prefix != prefix);
                }

                _namespaces.Add((prefix, value));
            }

            private string NamespaceFor(string prefix)
            {
                for (int i = _namespaces.Count - 1; i >= 0; i--)
                {
                    if (_namespaces[i].Prefix == prefix)
                    {
                        return _namespaces[i].Namespace;
                    }
                }

                if (prefix == "xml")
                {
                    return "http://www.w3.org/XML/1998/namespace";
                }

                Require(prefix.Length == 0);
                return "";
            }

            private static bool IsElement(byte token) =>
                token is ShortElement or Element || token is >= PrefixElementA and <= PrefixElementZ;

            private static bool IsAttribute(byte token) =>
                token is ShortAttribute or Attribute or ShortXmlnsAttribute or XmlnsAttribute ||
                token is >= PrefixAttributeA and <= PrefixAttributeZ;

            private static bool EndsElement(byte token) => (token & 1) != 0;

            private string ReadPrefix(byte token, byte shortName, byte fullName, byte firstLetter)
            {
                if (token == shortName)
                {
                    return "";
                }

                return token == fullName ? ReadName() : ((char)('a' + token - firstLetter)).ToString();
            }

            private string ReadName() => XmlConvert.VerifyNCName(ReadNameOrNamespace());

            private string ReadNameOrNamespace()
            {
                // 长度使用 MultiByteInt31 编码，每字节贡献 7 位。按文件大小上限，三字节就能容纳合法长度。
                int length = 0;
                for (int shift = 0; shift <= 14; shift += 7)
                {
                    byte part = _reader.ReadByte();
                    length |= (part & 0x7f) << shift;
                    if ((part & 0x80) == 0)
                    {
                        return ReadCharacters(_utf8, length);
                    }
                }

                throw new InvalidDataException();
            }

            private string ReadText(byte record, bool decode)
            {
                // [MC-NBFX] 2.2.3 规定最低位表示文本记录是否同时结束元素，去掉该位后再判断数据类型。
                switch (record & 0xfe)
                {
                    case 0x80:
                        return "0";
                    case 0x82:
                        return "1";
                    case 0x84:
                        return "false";
                    case 0x86:
                        return "true";
                    case 0x88:
                        return Format(_reader.ReadSByte(), decode);
                    case 0x8a:
                        return Format(_reader.ReadInt16(), decode);
                    case 0x8c:
                        return Format(_reader.ReadInt32(), decode);
                    case 0x8e:
                        return Format(_reader.ReadInt64(), decode);
                    case 0x98:
                        return ReadCharacters(_utf8, _reader.ReadByte());
                    case 0x9a:
                        return ReadCharacters(_utf8, _reader.ReadUInt16());
                    case 0x9c:
                        return ReadCharacters(_utf8, _reader.ReadInt32());
                    case 0xa8:
                        return "";
                    case 0xb2:
                        ulong unsigned = _reader.ReadUInt64();
                        return decode ? unsigned.ToString(CultureInfo.InvariantCulture) : null;
                    case 0xb4:
                        byte boolean = _reader.ReadByte();
                        Require(boolean <= 1);
                        return boolean == 0 ? "false" : "true";
                    case 0xb6:
                        return ReadCharacters(_utf16, _reader.ReadByte());
                    case 0xb8:
                        return ReadCharacters(_utf16, _reader.ReadUInt16());
                    case 0xba:
                        return ReadCharacters(_utf16, _reader.ReadInt32());
                    default:
                        throw new InvalidDataException();
                }
            }

            private static string Format(long number, bool decode) =>
                decode ? number.ToString(CultureInfo.InvariantCulture) : null;

            private string ReadCharacters(Encoding encoding, int count)
            {
                Require(count >= 0 && count <= MaximumFileBytes &&
                    count <= _reader.BaseStream.Length - _reader.BaseStream.Position);
                byte[] data = _reader.ReadBytes(count);
                Require(data.Length == count);
                return encoding.GetString(data);
            }

            private static void Require(bool condition)
            {
                if (!condition)
                {
                    throw new InvalidDataException();
                }
            }
        }

        /// <summary>解析 1.29.0 所写的固定 NRBF 记录结构，只提取整数，不实例化类型。</summary>
        private sealed class LegacyConfig
        {
            private const string ConfigType = "UnityEditor.AddressableAssets.Settings.ProjectConfigData+ConfigSaveData";
            private const string ReportFormatType = "UnityEditor.AddressableAssets.Settings.ProjectConfigData+ReportFileFormat";
            private const string ReportListPrefix = "System.Collections.Generic.List\u00601[[System.String, ";
            private const byte SystemClassWithMembersAndTypes = 4;
            private const byte ClassWithMembersAndTypes = 5;
            private const byte BinaryObjectString = 6;
            private const byte MemberReference = 9;
            private const byte ObjectNull = 10;
            private const byte MessageEnd = 11;
            private const byte BinaryLibrary = 12;
            private const byte ObjectNullMultiple256 = 13;
            private const byte ObjectNullMultiple = 14;
            private const byte ArraySingleString = 17;
            private const byte PrimitiveType = 0;
            private const byte SystemClassType = 3;
            private const byte ClassType = 4;
            private const byte StringArrayType = 6;
            private const byte BooleanType = 1;
            private const byte Int32Type = 8;
            private const byte Int64Type = 9;

            private readonly BinaryReader _reader;
            private readonly HashSet<int> _objectIds = new();
            private int _libraryId;

            internal LegacyConfig(BinaryReader reader)
            {
                _reader = reader;
            }

            internal int Read()
            {
                ExpectByte(0); // 流头记录的类型码。
                int rootId = _reader.ReadInt32();
                Expect(_reader.ReadInt32() == -1 && _reader.ReadInt32() == 1 && _reader.ReadInt32() == 0);
                ExpectByte(BinaryLibrary);
                _libraryId = _reader.ReadInt32();
                Expect(_libraryId > 0 && ReadText().StartsWith("Unity.Addressables.Editor, ", StringComparison.Ordinal));

                ExpectByte(ClassWithMembersAndTypes);
                Expect(ReadObjectId() == rootId && ReadText() == ConfigType);
                int count = _reader.ReadInt32();
                Expect(count >= 10 && count <= 16);
                var names = new string[count];
                var nameSet = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < count; i++)
                {
                    names[i] = ReadText();
                    Expect(nameSet.Add(names[i]));
                }

                Expect(nameSet.Contains(IndexMember) && nameSet.Contains("localLoadSpeedInternal") &&
                    nameSet.Contains("remoteLoadSpeedInternal") && nameSet.Contains("hierarchicalSearchInternal") &&
                    nameSet.Contains("hideSubObjectsInGroupView") && nameSet.Contains("showGroupsAsHierarchy") &&
                    nameSet.Contains("generateBuildLayout") && nameSet.Contains("buildLayoutReportFileFormat") &&
                    nameSet.Contains("buildReports"));

                // 先核对成员名称与类型，再按文件声明顺序读取值。即使已读到索引，也必须验证后续记录和结束标记。
                var types = ReadBytes(count);
                for (int i = 0; i < count; i++)
                {
                    switch (names[i])
                    {
                        case IndexMember:
                            Expect(types[i] == PrimitiveType);
                            ExpectByte(Int32Type);
                            break;
                        case "localLoadSpeedInternal":
                        case "remoteLoadSpeedInternal":
                            Expect(types[i] == PrimitiveType);
                            ExpectByte(Int64Type);
                            break;
                        case "postProfilerEventsInternal":
                        case "hierarchicalSearchInternal":
                        case "hideSubObjectsInGroupView":
                        case "showGroupsAsHierarchy":
                        case "generateBuildLayout":
                        case "autoOpenAddressablesReport":
                        case "userHasBeenInformedAboutBuildReportSettingPreBuild":
                        case "userHasBeenInformedAboutNestedFolderStructure":
                        case "userHasBeenInformedAboutPathPairMigration":
                            Expect(types[i] == PrimitiveType);
                            ExpectByte(BooleanType);
                            break;
                        case "buildLayoutReportFileFormat":
                            Expect(types[i] == ClassType && ReadText() == ReportFormatType && _reader.ReadInt32() == _libraryId);
                            break;
                        case "buildReports":
                            Expect(types[i] == SystemClassType && IsReportList(ReadText()));
                            break;
                        default:
                            throw new InvalidDataException();
                    }
                }

                Expect(_reader.ReadInt32() == _libraryId);
                int index = -1;
                int? reportListId = null;
                foreach (string name in names)
                {
                    switch (name)
                    {
                        case IndexMember:
                            index = _reader.ReadInt32();
                            break;
                        case "localLoadSpeedInternal":
                        case "remoteLoadSpeedInternal":
                            _reader.ReadInt64();
                            break;
                        case "buildLayoutReportFileFormat":
                            ReadReportFormat();
                            break;
                        case "buildReports":
                            byte record = _reader.ReadByte();
                            if (record == MemberReference)
                            {
                                reportListId = _reader.ReadInt32();
                                Expect(reportListId.Value > 0);
                            }
                            else
                            {
                                Expect(record == ObjectNull);
                            }
                            break;
                        default:
                            Expect(_reader.ReadByte() <= 1);
                            break;
                    }
                }

                if (reportListId.HasValue)
                {
                    ReadReports(reportListId.Value);
                }

                ExpectByte(MessageEnd);
                Expect(_reader.BaseStream.Position == _reader.BaseStream.Length);
                return index;
            }

            private void ReadReportFormat()
            {
                ExpectByte(ClassWithMembersAndTypes);
                ReadObjectId();
                Expect(ReadText() == ReportFormatType && _reader.ReadInt32() == 1 && ReadText() == "value__");
                ExpectByte(PrimitiveType);
                ExpectByte(Int32Type);
                Expect(_reader.ReadInt32() == _libraryId);
                Expect(_reader.ReadInt32() is 0 or 1);
            }

            private void ReadReports(int listId)
            {
                ExpectByte(SystemClassWithMembersAndTypes);
                Expect(ReadObjectId() == listId && IsReportList(ReadText()) && _reader.ReadInt32() == 3);
                Expect(ReadText() == "_items" && ReadText() == "_size" && ReadText() == "_version");
                ExpectByte(StringArrayType);
                ExpectByte(PrimitiveType);
                ExpectByte(PrimitiveType);
                ExpectByte(Int32Type);
                ExpectByte(Int32Type);
                ExpectByte(MemberReference);
                int arrayId = _reader.ReadInt32();
                int size = _reader.ReadInt32();
                _reader.ReadInt32(); // 跳过列表的修改版本，下一条记录才是底层数组。
                ExpectByte(ArraySingleString);
                Expect(ReadObjectId() == arrayId);
                int sizeAllocated = _reader.ReadInt32();
                Expect(size >= 0 && size <= sizeAllocated && sizeAllocated <= MaximumFileBytes);

                // 文件包含整个底层数组，空槽可能连续编码。按容量推进游标，避免把剩余槽位误读成下一条记录。
                var strings = new HashSet<int>();
                for (int offset = 0; offset < sizeAllocated;)
                {
                    byte record = _reader.ReadByte();
                    switch (record)
                    {
                        case BinaryObjectString:
                            strings.Add(ReadObjectId());
                            ReadText();
                            offset++;
                            break;
                        case MemberReference:
                            Expect(strings.Contains(_reader.ReadInt32()));
                            offset++;
                            break;
                        case ObjectNull:
                            offset++;
                            break;
                        case ObjectNullMultiple256:
                        case ObjectNullMultiple:
                            int length = record == ObjectNullMultiple256 ? _reader.ReadByte() : _reader.ReadInt32();
                            Expect(length > 0 && length <= sizeAllocated - offset);
                            offset += length;
                            break;
                        default:
                            throw new InvalidDataException();
                    }
                }
            }

            private static bool IsReportList(string name) =>
                name.StartsWith(ReportListPrefix, StringComparison.Ordinal) && name.EndsWith("]]", StringComparison.Ordinal);

            private int ReadObjectId()
            {
                int id = _reader.ReadInt32();
                Expect(id != 0 && _objectIds.Add(id));
                return id;
            }

            private string ReadText()
            {
                // NRBF 字符串先以每字节 7 位编码 UTF-8 字节数，再存放文本。
                int length = 0;
                for (int shift = 0; shift <= 14; shift += 7)
                {
                    byte next = _reader.ReadByte();
                    length |= (next & 0x7f) << shift;
                    if ((next & 0x80) == 0)
                    {
                        Expect(length <= MaximumFileBytes);
                        return _utf8.GetString(ReadBytes(length));
                    }
                }

                throw new InvalidDataException();
            }

            private byte[] ReadBytes(int count)
            {
                Expect(count <= _reader.BaseStream.Length - _reader.BaseStream.Position);
                byte[] bytes = _reader.ReadBytes(count);
                Expect(bytes.Length == count);
                return bytes;
            }

            private void ExpectByte(byte value) => Expect(_reader.ReadByte() == value);

            private static void Expect(bool condition)
            {
                if (!condition)
                {
                    throw new InvalidDataException();
                }
            }
        }
    }
}

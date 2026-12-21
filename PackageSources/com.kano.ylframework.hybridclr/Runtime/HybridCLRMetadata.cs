using System;
using System.IO;
using System.Text;

namespace YLFramework.Integrations.HybridCLR
{
    /// <summary>仅从有界 PE/CLR 字节读取 Module.Mvid，不加载程序集，也不依赖运行时 dnlib。</summary>
    internal static class HybridCLRMetadata
    {
        // 只读 ECMA-335 Module.Mvid；IL2CPP 没有实现 CLR Module GUID，不能用空 Guid 冒充核验。
        internal static Guid ReadMvid(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.LongLength > HybridCLRManifest.MaximumPayloadBytes)
            {
                throw new InvalidDataException("Missing or oversized managed PE input.");
            }

            var metadata = LocateMetadata();
            var streams = ReadMetadataStreams(metadata.Offset, metadata.Size);
            return ReadModuleMvid(streams.TablesOffset, streams.TablesSize,
                streams.GuidHeapOffset, streams.GuidHeapSize);

            (int Offset, int Size) LocateMetadata()
            {
                if (ReadUInt16(0) != 0x5a4d)
                {
                    throw new InvalidDataException("Not a managed PE file.");
                }

                var peOffset = ToOffset(ReadUInt32(0x3c));
                if (ReadUInt32(peOffset) != 0x00004550)
                {
                    throw new InvalidDataException("Invalid PE signature.");
                }

                var sectionCount = ReadUInt16(AddOffsets(peOffset, 6));
                var optionalHeaderSize = ReadUInt16(AddOffsets(peOffset, 20));
                if (sectionCount == 0 || sectionCount > 96)
                {
                    throw new InvalidDataException("Unsupported PE section count.");
                }

                var optionalHeaderOffset = AddOffsets(peOffset, 24);
                RequireRange(optionalHeaderOffset, optionalHeaderSize);
                var magic = ReadUInt16(optionalHeaderOffset);
                var dataDirectoryOffset = magic switch
                {
                    0x10b => 96,
                    0x20b => 112,
                    _ => throw new InvalidDataException("Unsupported PE optional header.")
                };
                if (optionalHeaderSize < dataDirectoryOffset + 15 * 8 ||
                    ReadUInt32(AddOffsets(optionalHeaderOffset, dataDirectoryOffset - 4)) < 15)
                {
                    throw new InvalidDataException("The PE has no CLR directory.");
                }

                var sectionTableOffset = AddOffsets(optionalHeaderOffset, optionalHeaderSize);
                RequireRange(sectionTableOffset, sectionCount * 40);

                // CLR 目录给出的是映像中的相对虚拟地址。按节映射回文件，只接受完整落在节原始字节内的范围。
                int MapRvaToOffset(uint rva, int size)
                {
                    for (var index = 0; index < sectionCount; index++)
                    {
                        var sectionOffset = sectionTableOffset + index * 40;
                        var sectionRva = ReadUInt32(sectionOffset + 12);
                        var rawSize = ReadUInt32(sectionOffset + 16);
                        if (rva < sectionRva || rva - sectionRva >= rawSize ||
                            size < 0 || (uint)size > rawSize - (rva - sectionRva))
                        {
                            continue;
                        }

                        var rawOffset = ReadUInt32(sectionOffset + 20);
                        var delta = rva - sectionRva;
                        if ((ulong)rawOffset + delta > int.MaxValue)
                        {
                            throw new InvalidDataException("PE RVA overflow.");
                        }

                        var fileOffset = (int)(rawOffset + delta);
                        RequireRange(fileOffset, size);
                        return fileOffset;
                    }
                    throw new InvalidDataException("CLR metadata RVA is not backed by file bytes.");
                }

                var clrHeaderOffset = MapRvaToOffset(
                    ReadUInt32(AddOffsets(optionalHeaderOffset, dataDirectoryOffset + 14 * 8)), 24);
                if (ReadUInt32(clrHeaderOffset) < 24)
                {
                    throw new InvalidDataException("Invalid CLR header.");
                }

                var metadataSize = ToOffset(ReadUInt32(clrHeaderOffset + 12));
                var metadataOffset = MapRvaToOffset(ReadUInt32(clrHeaderOffset + 8), metadataSize);

                return (metadataOffset, metadataSize);
            }

            (int TablesOffset, int TablesSize, int GuidHeapOffset, int GuidHeapSize) ReadMetadataStreams(
                int metadataOffset, int metadataSize)
            {
                RequireSubrange(metadataOffset, metadataSize, metadataOffset, 16);
                if (ReadUInt32(metadataOffset) != 0x424a5342)
                {
                    throw new InvalidDataException("Invalid CLR metadata signature.");
                }

                var versionLength = ToOffset(ReadUInt32(metadataOffset + 12));
                var cursor = AddOffsets(metadataOffset, AddOffsets(16, versionLength));
                RequireSubrange(metadataOffset, metadataSize, metadataOffset + 16, versionLength);
                cursor = AddOffsets(cursor, (4 - cursor % 4) % 4);
                RequireSubrange(metadataOffset, metadataSize, cursor, 4);
                var streamCount = ReadUInt16(cursor + 2);
                cursor += 4;
                if (streamCount == 0 || streamCount > 64)
                {
                    throw new InvalidDataException("Unsupported metadata stream count.");
                }

                var tablesOffset = -1;
                var tablesSize = 0;
                var guidHeapOffset = -1;
                var guidHeapSize = 0;
                for (var stream = 0; stream < streamCount; stream++)
                {
                    RequireSubrange(metadataOffset, metadataSize, cursor, 8);
                    var relativeOffset = ToOffset(ReadUInt32(cursor));
                    var streamSize = ToOffset(ReadUInt32(cursor + 4));
                    cursor += 8;
                    var nameStart = cursor;
                    while (true)
                    {
                        RequireSubrange(metadataOffset, metadataSize, cursor, 1);
                        if (bytes[cursor++] == 0)
                        {
                            break;
                        }

                        if (cursor - nameStart > 32)
                        {
                            throw new InvalidDataException("Invalid metadata stream name.");
                        }
                    }
                    var name = Encoding.ASCII.GetString(bytes, nameStart, cursor - nameStart - 1);
                    cursor = AddOffsets(cursor, (4 - cursor % 4) % 4);
                    var streamOffset = AddOffsets(metadataOffset, relativeOffset);
                    RequireSubrange(metadataOffset, metadataSize, streamOffset, streamSize);
                    if (name == "#GUID")
                    {
                        if (guidHeapOffset >= 0)
                        {
                            throw new InvalidDataException("Duplicate GUID heap.");
                        }
                        guidHeapOffset = streamOffset;
                        guidHeapSize = streamSize;
                    }
                    if (name == "#~" || name == "#-")
                    {
                        if (tablesOffset >= 0)
                        {
                            throw new InvalidDataException("Duplicate metadata tables.");
                        }
                        tablesOffset = streamOffset;
                        tablesSize = streamSize;
                    }
                }
                if (tablesOffset < 0 || guidHeapOffset < 0)
                {
                    throw new InvalidDataException("Missing Module table or GUID heap.");
                }

                return (tablesOffset, tablesSize, guidHeapOffset, guidHeapSize);
            }

            Guid ReadModuleMvid(int tablesOffset, int tablesSize, int guidHeapOffset, int guidHeapSize)
            {
                RequireSubrange(tablesOffset, tablesSize, tablesOffset, 24);
                var heapFlags = bytes[tablesOffset + 6];
                var validTables = ReadUInt32(tablesOffset + 8) | (ulong)ReadUInt32(tablesOffset + 12) << 32;
                if ((validTables & 1) == 0)
                {
                    throw new InvalidDataException("The PE is not a manifest module.");
                }

                // Module 是首张表。表头仅为实际存在的表记录行数，先跳过这些计数和可选附加数据才能读首行。
                var cursor = tablesOffset + 24;
                for (var table = 0; table < 64; table++)
                {
                    if ((validTables & 1UL << table) == 0)
                    {
                        continue;
                    }

                    RequireSubrange(tablesOffset, tablesSize, cursor, 4);
                    if (table == 0 && ReadUInt32(cursor) != 1)
                    {
                        throw new InvalidDataException("A single manifest Module row is required.");
                    }

                    cursor += 4;
                }
                if ((heapFlags & 0x40) != 0)
                {
                    RequireSubrange(tablesOffset, tablesSize, cursor, 4);
                    cursor += 4;
                }

                // 堆标志决定索引宽度。Mvid 位于 Generation 和 Name 之后，按从 1 开始的 GUID 序号定位。
                var stringIndexWidth = (heapFlags & 1) == 0 ? 2 : 4;
                var guidIndexWidth = (heapFlags & 2) == 0 ? 2 : 4;
                RequireSubrange(tablesOffset, tablesSize, cursor, 2 + stringIndexWidth + guidIndexWidth * 3);
                var mvidOffset = cursor + 2 + stringIndexWidth;
                var mvidIndex = guidIndexWidth == 2 ? ReadUInt16(mvidOffset) : ReadUInt32(mvidOffset);
                if (mvidIndex == 0 || (ulong)(mvidIndex - 1) * 16 + 16 > (ulong)guidHeapSize)
                {
                    throw new InvalidDataException("MVID is outside the GUID heap.");
                }

                var mvidBytes = new byte[16];
                Buffer.BlockCopy(bytes, guidHeapOffset + (int)(mvidIndex - 1) * 16, mvidBytes, 0, 16);
                var mvid = new Guid(mvidBytes);
                if (mvid == Guid.Empty)
                {
                    throw new InvalidDataException("A nonempty module MVID is required.");
                }

                return mvid;
            }

            void RequireRange(int offset, int length)
            {
                if (offset < 0 || length < 0 || length > bytes.Length || offset > bytes.Length - length)
                {
                    throw new InvalidDataException("Managed PE metadata offset is outside its payload.");
                }
            }

            int ToOffset(uint value)
            {
                if (value > int.MaxValue)
                {
                    throw new InvalidDataException("Managed PE offset overflow.");
                }

                return (int)value;
            }

            int AddOffsets(int left, int right)
            {
                if (left < 0 || right < 0 || left > int.MaxValue - right)
                {
                    throw new InvalidDataException("Managed PE offset overflow.");
                }

                return left + right;
            }

            ushort ReadUInt16(int offset)
            {
                RequireRange(offset, 2);
                return (ushort)(bytes[offset] | bytes[offset + 1] << 8);
            }

            uint ReadUInt32(int offset)
            {
                RequireRange(offset, 4);
                return (uint)(bytes[offset] | bytes[offset + 1] << 8 |
                    bytes[offset + 2] << 16 | bytes[offset + 3] << 24);
            }

            void RequireSubrange(int start, int size, int offset, int length)
            {
                RequireRange(offset, length);
                if (offset < start || length > size || offset - start > size - length)
                {
                    throw new InvalidDataException("Managed metadata stream escaped its declared range.");
                }
            }
        }
    }
}

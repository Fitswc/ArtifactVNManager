using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using Avalonia.Media.Imaging;

namespace ArtifactVNManager.Views;

/// exe 图标是 PE 文件里的资源，任何平台都能读：资源目录找到 RT_GROUP_ICON，选中的 RT_ICON
/// 原样包成 ICO 交给 Skia 解码
internal static class PeExecutableIcon
{
    private const int GroupIconType = 14;
    private const int IconType = 3;
    private const int GroupIconEntrySize = 14;
    private const int MaxResourceSectionBytes = 8 * 1024 * 1024;
    private const int MaxResourceBytes = 1024 * 1024;

    public static Bitmap? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var pe = new PEReader(stream);
            if (pe.PEHeaders.PEHeader is not { } header)
                return null;
            var directory = header.ResourceTableDirectory;
            if (directory.RelativeVirtualAddress <= 0 || directory.Size <= 0)
                return null;

            int rva = directory.RelativeVirtualAddress;
            var section = pe.PEHeaders.SectionHeaders.FirstOrDefault(candidate =>
                rva >= candidate.VirtualAddress
                && rva < (long)candidate.VirtualAddress + Math.Max(candidate.VirtualSize, candidate.SizeOfRawData));
            if (string.IsNullOrEmpty(section.Name))
                return null;

            var block = pe.GetSectionData(section.VirtualAddress);
            if (block.Length is <= 0 or > MaxResourceSectionBytes)
                return null;
            return Read(block.GetContent().ToArray(), section.VirtualAddress, rva);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException
                                          or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    // section 是资源节原始字节，virtualAddress 是它的 RVA，directoryRva 是资源目录根。
    internal static Bitmap? Read(byte[] section, int virtualAddress, int directoryRva)
    {
        int root = directoryRva - virtualAddress;
        if (root < 0
            || !TryFindEntry(section, root, root, GroupIconType, subdirectory: true, out int groupType)
            || !TryFindEntry(section, root, groupType, null, subdirectory: true, out int groupName)
            || !TryFindEntry(section, root, groupName, null, subdirectory: false, out int groupLeaf)
            || !TryReadData(section, virtualAddress, groupLeaf, out byte[] group)
            || group.Length < 6)
            return null;

        int count = BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(4));
        if (count == 0 || group.Length < 6 + count * GroupIconEntrySize)
            return null;

        int best = 0;
        int bestWidth = EntryWidth(group, 0);
        for (int index = 1; index < count; index++)
        {
            int size = EntryWidth(group, index);
            if (Math.Abs(size - 32) < Math.Abs(bestWidth - 32)
                || Math.Abs(size - 32) == Math.Abs(bestWidth - 32) && size > bestWidth)
            {
                best = index;
                bestWidth = size;
            }
        }

        int entry = 6 + best * GroupIconEntrySize;
        int iconId = BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(entry + 12));
        if (!TryFindEntry(section, root, root, IconType, subdirectory: true, out int iconType)
            || !TryFindEntry(section, root, iconType, iconId, subdirectory: true, out int iconName)
            || !TryFindEntry(section, root, iconName, null, subdirectory: false, out int iconLeaf)
            || !TryReadData(section, virtualAddress, iconLeaf, out byte[] icon))
            return null;

        return Decode(group, entry, icon);
    }

    private static int EntryWidth(byte[] group, int index)
    {
        int width = group[6 + index * GroupIconEntrySize];
        return width == 0 ? 256 : width;
    }

    private static Bitmap Decode(byte[] group, int entry, byte[] icon)
    {
        // ICO = ICONDIR(6) + ICONDIRENTRY(16) + 单张图像；组图标条目记录尺寸/位深，图像字节原样使用。
        var file = new byte[22 + icon.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(file, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(4), 1);
        file[6] = group[entry];
        file[7] = group[entry + 1];
        file[8] = group[entry + 2];
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(10),
            BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(entry + 4)));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(12),
            BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(entry + 6)));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), icon.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18), 22);
        icon.CopyTo(file.AsSpan(22));
        return new Bitmap(new MemoryStream(file, writable: false));
    }

    private static bool TryReadDirectory(byte[] section, int directory, out int named, out int ids)
    {
        named = ids = 0;
        if (directory < 0 || directory + 16 > section.Length)
            return false;
        named = BinaryPrimitives.ReadUInt16LittleEndian(section.AsSpan(directory + 12));
        ids = BinaryPrimitives.ReadUInt16LittleEndian(section.AsSpan(directory + 14));
        return (long)named + ids <= section.Length / 8;
    }

    // id 为空取第一个子目录/数据项，否则按数字 ID 精确查找。两种查找都要求层级符合预期。
    private static bool TryFindEntry(byte[] section, int root, int directory, int? id, bool subdirectory,
        out int offset)
    {
        offset = 0;
        if (!TryReadDirectory(section, directory, out int named, out int ids))
            return false;
        for (int index = 0; index < named + ids; index++)
        {
            int entry = directory + 16 + index * 8;
            if (entry + 8 > section.Length)
                return false;
            if (id is { } wanted)
            {
                uint name = BinaryPrimitives.ReadUInt32LittleEndian(section.AsSpan(entry));
                // shortcut: 只按数字 ID 查找，命名资源不解析；遇到命名图标的 exe 再补名字表。
                if ((name & 0x8000_0000) != 0 || name != (uint)wanted)
                    continue;
            }

            uint data = BinaryPrimitives.ReadUInt32LittleEndian(section.AsSpan(entry + 4));
            bool isSubdirectory = (data & 0x8000_0000) != 0;
            if (isSubdirectory != subdirectory)
            {
                if (id is null)
                    continue;
                return false;
            }

            offset = root + (int)(data & 0x7FFF_FFFF);
            return offset >= 0 && offset + 16 <= section.Length;
        }
        return false;
    }

    private static bool TryReadData(byte[] section, int virtualAddress, int leaf, out byte[] data)
    {
        data = [];
        if (leaf < 0 || leaf + 16 > section.Length)
            return false;
        uint rva = BinaryPrimitives.ReadUInt32LittleEndian(section.AsSpan(leaf));
        int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(section.AsSpan(leaf + 4));
        long offset = rva - virtualAddress;
        if (size <= 0 || size > MaxResourceBytes || offset < 0 || offset + size > section.Length)
            return false;
        data = section[(int)offset..(int)(offset + size)];
        return true;
    }
}

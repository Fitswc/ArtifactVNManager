using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using ArtifactVNManager.Views;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Headless")]
public sealed class PeExecutableIconTests
{
    // 1×1 PNG：资源图像既可能是 PNG，也可能是 DIB，这里覆盖 PNG 条目。
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task ReadsGroupIconFromResourceSection()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        byte[] section = BuildSection(OnePixelPng);

        var size = await session.Dispatch(() => PeExecutableIcon.Read(section, 0, 0)?.PixelSize,
            TestContext.Current.CancellationToken);

        Assert.Equal(new PixelSize(1, 1), size);
    }

    [Fact]
    public void RejectsMalformedSection()
    {
        Assert.Null(PeExecutableIcon.Read([0, 1, 2, 3], 0, 0));
    }

    // 资源树：根 → 类型(14/3) → 名称 → 语言 → 数据项。RVA 与节偏移相同（virtualAddress = 0）。
    private static byte[] BuildSection(byte[] icon)
    {
        const int groupDirectory = 32;
        const int iconDirectory = 56;
        const int groupName = 80;
        const int iconName = 104;
        const int groupLeaf = 128;
        const int iconLeaf = 144;
        const int groupData = 160;
        const int iconData = 180;

        using var stream = new MemoryStream(iconData + icon.Length);
        using var writer = new BinaryWriter(stream);
        WriteDirectory(writer, 2);
        WriteEntry(writer, 14, groupDirectory, subdirectory: true);
        WriteEntry(writer, 3, iconDirectory, subdirectory: true);
        WriteDirectory(writer, 1);
        WriteEntry(writer, 1, groupName, subdirectory: true);
        WriteDirectory(writer, 1);
        WriteEntry(writer, 2, iconName, subdirectory: true);
        WriteDirectory(writer, 1);
        WriteEntry(writer, 1033, groupLeaf, subdirectory: false);
        WriteDirectory(writer, 1);
        WriteEntry(writer, 1033, iconLeaf, subdirectory: false);
        WriteDataEntry(writer, groupData, 20);
        WriteDataEntry(writer, iconData, icon.Length);

        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((byte)1);
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(icon.Length);
        writer.Write((ushort)2);
        writer.Write(icon);
        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteDirectory(BinaryWriter writer, int ids)
    {
        writer.Write(0u);
        writer.Write(0u);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)ids);
    }

    private static void WriteEntry(BinaryWriter writer, int id, int offset, bool subdirectory)
    {
        writer.Write((uint)id);
        writer.Write(subdirectory ? (uint)offset | 0x8000_0000u : (uint)offset);
    }

    private static void WriteDataEntry(BinaryWriter writer, int rva, int size)
    {
        writer.Write((uint)rva);
        writer.Write((uint)size);
        writer.Write(0u);
        writer.Write(0u);
    }
}

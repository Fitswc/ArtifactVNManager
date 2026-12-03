using System;
using System.IO;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

internal static class TestArtwork
{
    internal const string LandscapePng = "iVBORw0KGgoAAAANSUhEUgAAACAAAAASCAIAAAC1qksFAAAAH0lEQVR4nGOonLSWpohh1IJRC0YtGLVg1IJRC+hhAQBlot4ukkyfFAAAAABJRU5ErkJggg==";

    internal static void AssertPng(string path) =>
        Assert.Equal("89504E470D0A1A0A", Convert.ToHexString(File.ReadAllBytes(path).AsSpan(0, 8)));
}

using System;
using System.IO;
using ArtifactVNManager.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class SecretProtectorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avn-secret-" + Guid.NewGuid().ToString("N"));
    private readonly AppDataPaths _paths;

    public SecretProtectorTests() => _paths = new AppDataPaths(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ProtectAndUnprotectRoundTrip()
    {
        var protector = new SecretProtector(_paths);
        string encrypted = protector.Protect("sk-test-密钥-123")!;

        Assert.StartsWith("aes:", encrypted);
        Assert.DoesNotContain("sk-test", encrypted);
        Assert.Equal("sk-test-密钥-123", protector.Unprotect(encrypted));
    }

    [Fact]
    public void LegacyPlaintextPassesThrough()
    {
        var protector = new SecretProtector(_paths);

        Assert.Equal("plain-value", protector.Unprotect("plain-value"));
        Assert.Null(protector.Protect(null));
    }

    [Fact]
    public void TamperedCiphertextReturnsNull()
    {
        var protector = new SecretProtector(_paths);
        string encrypted = protector.Protect("secret")!;
        char last = encrypted[^1];
        string tampered = encrypted[..^1] + (last == 'A' ? 'B' : 'A');

        Assert.Null(protector.Unprotect(tampered));
    }

    [Fact]
    public void KeyIsStoredInLibraryDatabase()
    {
        _ = new SecretProtector(_paths).Protect("value");

        using var connection = new SqliteConnection($"Data Source={_paths.LibraryDatabase};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM app_secrets WHERE name = 'translation-key'";
        Assert.Equal(32, Assert.IsType<byte[]>(command.ExecuteScalar()).Length);
    }
}

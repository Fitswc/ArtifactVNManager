using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace ArtifactVNManager.Infrastructure.Data;

/// 轻量混淆：AES-GCM 加密翻译密钥，密钥存app_secrets
public sealed class SecretProtector(AppDataPaths paths)
{
    private const string Prefix = "aes:";
    private readonly Lazy<byte[]> _key = new(() => LoadOrCreateKey(paths));

    public string? Protect(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return value;

        byte[] key = _key.Value;
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] plain = Encoding.UTF8.GetBytes(value);
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[16];
        using (var aes = new AesGcm(key, tag.Length))
            aes.Encrypt(nonce, plain, cipher, tag);

        byte[] payload = new byte[nonce.Length + tag.Length + cipher.Length];
        nonce.CopyTo(payload, 0);
        tag.CopyTo(payload, nonce.Length);
        cipher.CopyTo(payload, nonce.Length + tag.Length);
        return Prefix + Convert.ToBase64String(payload);
    }

    public string? Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value) || !value.StartsWith(Prefix, StringComparison.Ordinal))
            return value;

        try
        {
            byte[] payload = Convert.FromBase64String(value[Prefix.Length..]);
            byte[] nonce = payload.AsSpan(0, 12).ToArray();
            byte[] tag = payload.AsSpan(12, 16).ToArray();
            byte[] cipher = payload.AsSpan(28).ToArray();
            byte[] plain = new byte[cipher.Length];
            using (var aes = new AesGcm(_key.Value, tag.Length))
                aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception error) when (error is FormatException or CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    private static byte[] LoadOrCreateKey(AppDataPaths paths)
    {
        Directory.CreateDirectory(paths.DataDirectory);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = paths.LibraryDatabase,
            Pooling = false
        };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();

        using (var create = connection.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE IF NOT EXISTS app_secrets
                (
                    name TEXT NOT NULL PRIMARY KEY,
                    value BLOB NOT NULL
                );
                """;
            create.ExecuteNonQuery();
        }

        if (ReadKey(connection) is { Length: 32 } existing)
            return existing;

        byte[] key = RandomNumberGenerator.GetBytes(32);
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT OR IGNORE INTO app_secrets (name, value) VALUES ('translation-key', $value)";
            insert.Parameters.AddWithValue("$value", key);
            insert.ExecuteNonQuery();
        }

        return ReadKey(connection) ?? key;
    }

    private static byte[]? ReadKey(SqliteConnection connection)
    {
        using var read = connection.CreateCommand();
        read.CommandText = "SELECT value FROM app_secrets WHERE name = 'translation-key'";
        return read.ExecuteScalar() as byte[];
    }
}

using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace GalManager.Infrastructure.Data;

public sealed class LocalDatabases(AppDataPaths paths)
{
    public void InitializeLibrary() => Initialize(paths.LibraryDatabase, "library-v1.sql");

    public void InitializeTelemetry() => Initialize(paths.TelemetryDatabase, "telemetry-v1.sql");

    private void Initialize(string path, string schemaResource)
    {
        Directory.CreateDirectory(paths.DataDirectory);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false
        };

        using var connection = new SqliteConnection(connectionString.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = ReadSql("enable-wal.sql");
        if (!string.Equals(command.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"SQLite could not enable WAL for {Path.GetFileName(path)}.");

        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = ReadSql("read-schema-version.sql");
        switch (Convert.ToInt64(command.ExecuteScalar()))
        {
            case 0:
                command.CommandText = ReadSql(schemaResource);
                command.ExecuteNonQuery();
                break;
            case 1:
                break;
            default:
                throw new InvalidDataException($"Unsupported database version for {Path.GetFileName(path)}.");
        }
        transaction.Commit();
    }

    private static string ReadSql(string resource)
    {
        using var stream = typeof(LocalDatabases).Assembly.GetManifestResourceStream($"GalManager.Sql.{resource}")
            ?? throw new InvalidOperationException($"Missing embedded SQLite script: {resource}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

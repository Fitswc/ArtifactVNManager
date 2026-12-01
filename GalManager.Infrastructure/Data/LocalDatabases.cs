using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using GalManager.Core.Library;
using Microsoft.Data.Sqlite;

namespace GalManager.Infrastructure.Data;

public sealed class LocalDatabases(AppDataPaths paths)
{
    public void InitializeLibrary() => Initialize(paths.LibraryDatabase, "library-v1.sql");

    public void InitializeTelemetry() => Initialize(paths.TelemetryDatabase, "telemetry-v1.sql");

    public IReadOnlyList<LibraryGame> ReadLibraryGames(CancellationToken cancellationToken)
    {
        var settings = new SqliteConnectionStringBuilder
        {
            DataSource = paths.LibraryDatabase,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        };
        using var connection = new SqliteConnection(settings.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = ReadSql("read-library-games.sql");
        using var reader = command.ExecuteReader();
        var games = new List<LibraryGame>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var tags = JsonDocument.Parse(reader.GetString(14));
            string? directory = Text(9);
            string? executable = Text(10);
            games.Add(new LibraryGame(reader.GetString(0), reader.GetString(1), Text(2), Text(3),
                Text(4), Text(5), reader.IsDBNull(6) ? null : reader.GetDouble(6),
                ArtworkPath(Text(7)), ArtworkPath(Text(8)), directory, executable, Text(11),
                LocalGameExecutable.CurrentStatus(directory, executable), reader.GetInt64(13),
                tags.RootElement.EnumerateArray().Select(tag => tag.GetString()!).ToArray(), reader.GetString(15), Text(12),
                Text(16), Text(17), Text(18)));
        }
        return games;

        string? Text(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private string? ArtworkPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            var absolute = Path.GetFullPath(path, paths.RootDirectory);
            if (Path.IsPathFullyQualified(path))
                return absolute;

            var relative = Path.GetRelativePath(paths.RootDirectory, absolute);
            return relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || Path.IsPathRooted(relative) ? null : absolute;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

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

    internal static string ReadSql(string resource)
    {
        using var stream = typeof(LocalDatabases).Assembly.GetManifestResourceStream($"GalManager.Sql.{resource}")
            ?? throw new InvalidOperationException($"Missing embedded SQLite script: {resource}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

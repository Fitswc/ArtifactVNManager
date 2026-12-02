using System;
using System.IO;

namespace GalManager.Infrastructure.Data;

public sealed class AppDataPaths
{
    public AppDataPaths(string rootDirectory)
    {
        if (!Path.IsPathFullyQualified(rootDirectory))
            throw new ArgumentException("The data directory must be an absolute path.", nameof(rootDirectory));

        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    public string RootDirectory { get; }
    public string DataDirectory => Path.Combine(RootDirectory, "data");
    public string ConfigDirectory => Path.Combine(RootDirectory, "config");
    public string MediaDirectory => Path.Combine(RootDirectory, "media");
    public string LibraryDatabase => Path.Combine(DataDirectory, "library.db");
    public string TelemetryDatabase => Path.Combine(DataDirectory, "telemetry.db");

    public static AppDataPaths ForDesktop(bool portable)
    {
        var root = portable
            ? Path.Combine(AppContext.BaseDirectory, "userdata")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GalManager");
        return new AppDataPaths(root);
    }
}

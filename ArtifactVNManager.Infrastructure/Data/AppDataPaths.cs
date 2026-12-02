using System;
using System.IO;

namespace ArtifactVNManager.Infrastructure.Data;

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
        if (portable)
            return new AppDataPaths(Path.Combine(AppContext.BaseDirectory, "userdata"));

        string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string root = Path.Combine(localData, "ArtifactVNManager");
        string previousRoot = Path.Combine(localData, "GalManager");
        return new AppDataPaths(!Directory.Exists(root) && Directory.Exists(previousRoot) ? previousRoot : root);
    }
}

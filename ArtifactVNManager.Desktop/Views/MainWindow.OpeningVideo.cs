using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Avalonia.Threading;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class MainWindow
{
    private FileSystemWatcher? _openingVideoWatcher;

    private void UpdateOpeningVideoWatcher()
    {
        _openingVideoWatcher?.Dispose();
        _openingVideoWatcher = null;
        if (_navigationModel is not { HomeOpeningVideoPath: { } path } model)
            return;

        try
        {
            var watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.FileName
            };
            _openingVideoWatcher = watcher;
            watcher.Deleted += (_, _) => CheckPath();
            watcher.Renamed += (_, _) => CheckPath();
            watcher.Error += (_, _) => CheckPath();
            watcher.EnableRaisingEvents = true;

            void CheckPath() => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(watcher, _openingVideoWatcher))
                    model.CheckHomeOpeningVideo(path);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
        {
            _openingVideoWatcher?.Dispose();
            _openingVideoWatcher = null;
            Trace.TraceWarning($"无法监视 OP 视频文件：{error.Message}");
        }

        // The file may disappear between selecting the path and starting the watcher.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(model, _navigationModel))
                model.CheckHomeOpeningVideo(path);
        });
    }
}

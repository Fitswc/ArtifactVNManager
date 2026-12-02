using System;
using System.Threading;
using Avalonia.Threading;

namespace ArtifactVNManager.ViewModels;

/// <summary>
/// One notification row per game covering every image download it needs (VNDB artwork and character
/// portraits). Reference counted: whichever pipeline starts first creates the row, and the row ends
/// when the last one finishes.
/// </summary>
internal sealed class GameImageActivity(MainViewModel owner, string gameId, string title) : IDisposable
{
    private readonly BackgroundActivity _activity = owner.BeginImageActivityRow($"正在下载 {title} 图片");
    private int _references = 1;
    private int _disposed;

    internal string GameId { get; } = gameId;

    internal void AddReference() => Interlocked.Increment(ref _references);

    internal void AddTotal(int count)
    {
        if (Volatile.Read(ref _disposed) != 0 || count <= 0)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (Volatile.Read(ref _disposed) == 0)
                _activity.AddTotal(count);
        }, DispatcherPriority.Background);
    }

    internal void ReportImage()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        // Downloads report from the thread pool; the activity feeds bindings and must stay on the UI
        // thread, and at background priority so it never delays animations.
        Dispatcher.UIThread.Post(() =>
        {
            if (Volatile.Read(ref _disposed) == 0)
                _activity.Completed++;
        }, DispatcherPriority.Background);
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _references) != 0)
            return;

        Interlocked.Exchange(ref _disposed, 1);
        owner.EndImageActivityRow(this);
        _activity.Dispose();
    }
}

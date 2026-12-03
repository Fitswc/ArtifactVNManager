using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace ArtifactVNManager.ViewModels;

/// <summary>
/// One notification row per game covering every image download it needs (VNDB artwork and character
/// portraits). The row also owns a download lane: it starts as "queued" with an indeterminate bar and
/// only becomes active once a slot is free, so the configured limit bounds games, not files.
/// </summary>
internal sealed class GameImageActivity : IDisposable
{
    private readonly MainViewModel _owner;
    private readonly ImageDownloadSlots _slots;
    private readonly BackgroundActivity _activity;
    private readonly CancellationTokenSource _cancellation;
    private readonly Task _admitted;
    private int _references = 1;
    private int _disposed;
    private int _holdsSlot;

    internal GameImageActivity(MainViewModel owner, ImageDownloadSlots slots, string gameId, string title,
        CancellationToken shutdown)
    {
        _owner = owner;
        _slots = slots;
        GameId = gameId;
        _activity = owner.BeginImageActivityRow($"正在排队：{title} 图片");
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        _admitted = AdmitAsync(title);
    }

    internal string GameId { get; }

    /// <summary>Completes when a download slot was granted; queued rows never start work before this.</summary>
    internal Task Admitted => _admitted;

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
        _cancellation.Cancel();
        ReleaseSlot();
        _owner.EndImageActivityRow(this);
        _cancellation.Dispose();
        _activity.Dispose();
    }

    private async Task AdmitAsync(string title)
    {
        try
        {
            await _slots.WaitAsync(_cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // 最后一个引用可能在准入的同时释放。若释放已发生，由此续体归还刚拿到的名额。
        Interlocked.Exchange(ref _holdsSlot, 1);
        if (Volatile.Read(ref _disposed) != 0)
        {
            ReleaseSlot();
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (Volatile.Read(ref _disposed) == 0)
                _activity.Title = $"正在下载 {title} 图片";
        }, DispatcherPriority.Background);
    }

    private void ReleaseSlot()
    {
        if (Interlocked.Exchange(ref _holdsSlot, 0) == 1)
            _slots.Release();
    }
}

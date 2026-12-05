using System;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactVNManager.ViewModels;

/// <summary>
/// One notification row per game covering every image download it needs (VNDB artwork and character
/// portraits). The row also owns a download lane: it starts as "queued" with an indeterminate bar and
/// only becomes active once a slot is free, so the configured limit bounds games, not files.
/// </summary>
internal sealed class GameImageActivity : IDisposable
{
    private readonly MainViewModel _owner;
    private readonly DownloadSlots _slots;
    private readonly BackgroundActivity _activity;
    private readonly CancellationTokenSource _cancellation;
    private readonly Task _admitted;
    private int _references = 1;
    private int _disposed;
    private int _holdsSlot;

    internal GameImageActivity(MainViewModel owner, DownloadSlots slots, BackgroundActivity activity, string gameId, string title,
        CancellationToken shutdown)
    {
        _owner = owner;
        _slots = slots;
        GameId = gameId;
        _activity = activity;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        _admitted = AdmitAsync(title);
    }

    internal string GameId { get; }

    /// <summary>Completes when a download slot was granted; queued rows never start work before this.</summary>
    internal Task Admitted => _admitted;

    internal void AddReference() => _references++;

    internal bool ReleaseReference() => --_references == 0;

    internal void AddTotal(int count)
    {
        if (Volatile.Read(ref _disposed) != 0 || count <= 0)
            return;

        _activity.PostUpdate(row => row.AddTotal(count));
    }

    internal void ReportImage()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _activity.PostUpdate(static row => row.Advance());
    }

    public void Dispose()
    {
        if (!_owner.ReleaseImageActivityRow(this))
            return;

        Interlocked.Exchange(ref _disposed, 1);
        _cancellation.Cancel();
        ReleaseSlot();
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

        _activity.PostUpdate(row => row.Rename($"正在下载 {title} 图片"));
    }

    private void ReleaseSlot()
    {
        if (Interlocked.Exchange(ref _holdsSlot, 0) == 1)
            _slots.Release();
    }
}

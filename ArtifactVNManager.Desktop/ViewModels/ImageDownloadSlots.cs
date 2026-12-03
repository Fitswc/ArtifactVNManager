using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Data;

namespace ArtifactVNManager.ViewModels;

internal sealed class ImageDownloadSlots
{
    internal const int Minimum = 1;
    internal const int Maximum = 8;

    private readonly Lock _gate = new();
    private readonly LinkedList<TaskCompletionSource> _waiting = [];
    private int _limit = AppSettings.DefaultImageDownloadConcurrency;
    private int _active;

    internal int Limit
    {
        get
        {
            lock (_gate)
                return _limit;
        }
    }

    /// <summary>降低并发上限只影响后续准入，已获得名额的下载继续运行。</summary>
    internal void SetLimit(int limit)
    {
        lock (_gate)
        {
            _limit = Math.Clamp(limit, Minimum, Maximum);
            AdmitWaitingDownloads();
        }
    }

    internal async Task WaitAsync(CancellationToken token)
    {
        LinkedListNode<TaskCompletionSource> entry;
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_active < _limit)
            {
                _active++;
                return;
            }

            entry = _waiting.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        try
        {
            await entry.Value.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                if (entry.List is not null)
                    _waiting.Remove(entry);
                else
                {
                    // Cancellation can win after admission has already reserved the slot.
                    _active--;
                    AdmitWaitingDownloads();
                }
            }
            throw;
        }
    }

    internal void Release()
    {
        lock (_gate)
        {
            _active--;
            AdmitWaitingDownloads();
        }
    }

    internal async Task<T> RunAsync<T>(Func<Task<T>> download, CancellationToken token)
    {
        await WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await download().ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    private void AdmitWaitingDownloads()
    {
        while (_active < _limit && _waiting.First is { } entry)
        {
            _waiting.RemoveFirst();
            _active++;
            entry.Value.SetResult();
        }
    }
}

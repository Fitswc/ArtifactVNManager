using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactVNManager.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<string, HashSet<GameDownload>> _gameDownloads = [];
    private readonly HashSet<string> _removingGameIds = [];

    private GameDownload? TryBeginGameDownload(string gameId, CancellationToken callerToken = default)
    {
        if (_shutdown.IsCancellationRequested || callerToken.IsCancellationRequested || _removingGameIds.Contains(gameId))
            return null;

        var request = CancellationTokenSource.CreateLinkedTokenSource(_shutdown, callerToken);
        var download = new GameDownload(this, gameId, request);
        if (!_gameDownloads.TryGetValue(gameId, out var active))
            _gameDownloads.Add(gameId, active = []);
        active.Add(download);
        return download;
    }

    private Task StopGameDownloadsAsync(IReadOnlyList<string> ids)
    {
        var active = ids.Where(_gameDownloads.ContainsKey).SelectMany(id => _gameDownloads[id]).ToArray();
        foreach (var download in active)
            download.Cancel();
        return Task.WhenAll(active.Select(download => download.Completion));
    }

    private void EndGameDownload(string gameId, GameDownload download)
    {
        var active = _gameDownloads[gameId];
        active.Remove(download);
        if (active.Count == 0)
            _gameDownloads.Remove(gameId);
    }

    private sealed class GameDownload(MainViewModel owner, string gameId, CancellationTokenSource request) : IDisposable
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal CancellationTokenSource Request { get; } = request;
        internal CancellationToken Token => Request.Token;
        internal Task Completion => _completion.Task;

        internal void Cancel()
        {
            if (!Completion.IsCompleted)
                Request.Cancel();
        }

        public void Dispose()
        {
            owner.EndGameDownload(gameId, this);
            Request.Dispose();
            _completion.SetResult();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;

namespace ArtifactVNManager.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<string, byte[]> _portraitBytes = [];
    private readonly HashSet<string> _queuedPortraits = [];
    private readonly Dictionary<string, Task> _portraitGameDownloads = [];

    internal async Task PrefetchCharacterPortraitsAsync(string gameId, string title, GameCharacter[]? characters = null)
    {
        using var operation = TryBeginGameDownload(gameId);
        if (operation is null)
            return;

        var request = operation.Request;
        try
        {
            var candidates = await Task.Run(() =>
            {
                var entries = (characters ?? _gameRepository.ReadScrapedDetails(gameId).Details?.Characters ?? [])
                    .Where(character => character.LocalImagePath is null && character.Image is not null);
                return entries.Select(character => character.Image!).Distinct()
                    .Select(address => (Address: address, Path: CharacterPortraitPath(gameId, address)))
                    .ToArray();
            }, request.Token);
            request.Token.ThrowIfCancellationRequested();

            // 已经有缓存文件但 metadata 里没记录的老数据，直接补记路径，不必重下。
            var present = candidates.Where(portrait => new FileInfo(portrait.Path) is { Exists: true, Length: > 0 })
                .ToDictionary(portrait => portrait.Address, portrait => portrait.Path);
            if (present.Count != 0)
                _gameRepository.SaveCharacterPortraitPaths(gameId, present);

            var pending = candidates.Where(portrait => !present.ContainsKey(portrait.Address))
                .Where(portrait => _queuedPortraits.Add(portrait.Path)).ToArray();
            if (pending.Length == 0)
                return;

            try
            {
                // Shares the game's single image notification row with the VNDB artwork download.
                using var activity = BeginGameImageActivity(gameId, title);
                await activity.Admitted.WaitAsync(request.Token);
                using var lane = ImageDownloadScope.Enter();
                activity.AddTotal(pending.Length);
                int failures = 0;
                var downloaded = new Dictionary<Uri, string>();
                foreach (var (address, path) in pending)
                {
                    try
                    {
                        await ReadOrDownloadPortraitAsync(gameId, address, path, request.Token);
                        downloaded[address] = path;
                    }
                    catch (Exception error) when (!request.IsCancellationRequested && error is
                                                      (IOException or UnauthorizedAccessException or HttpRequestException or ArgumentException
                                                      or InvalidOperationException or NotSupportedException or OperationCanceledException))
                    {
                        failures++;
                        Trace.TraceWarning($"无法下载角色图像 · {address}。{error.Message}");
                    }

                    activity.ReportImage();
                }

                if (downloaded.Count != 0)
                    _gameRepository.SaveCharacterPortraitPaths(gameId, downloaded);
                if (failures > 0)
                    Notify($"{title} · {failures} 张角色图像下载失败。", NotificationSeverity.Warning);
            }
            finally
            {
                foreach (var portrait in pending)
                    _queuedPortraits.Remove(portrait.Path);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            Trace.TraceWarning($"无法读取角色图像缓存任务 · {title}。{error.Message}");
        }
    }

    internal async Task<Bitmap?> LoadCharacterPortraitAsync(string gameId, Uri address, int width,
        CancellationTokenSource cancellation)
    {
        using var operation = TryBeginGameDownload(gameId, cancellation.Token);
        if (operation is null)
            return null;

        var request = operation.Request;
        string path = CharacterPortraitPath(gameId, address);
        byte[]? bytes;
        lock (_portraitBytes)
            _portraitBytes.TryGetValue(path, out bytes);

        if (bytes is null)
        {
            bytes = await ReadOrDownloadPortraitAsync(gameId, address, path, request.Token);
            lock (_portraitBytes)
            {
                if (_portraitBytes.Count >= 128)
                    _portraitBytes.Clear();
                _portraitBytes[path] = bytes;
            }
        }

        return await ScraperCover.DecodeAsync(bytes, width, request.Token);
    }

    private async Task<byte[]> ReadOrDownloadPortraitAsync(string gameId, Uri address, string path, CancellationToken token)
    {
        if (await ReadCachedPortraitAsync(path, token) is { } cached)
            return cached;

        // Requests for one game share its cache, while other games can use the remaining slots.
        while (_portraitGameDownloads.TryGetValue(gameId, out var pending))
            await pending.WaitAsync(token);

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _portraitGameDownloads.Add(gameId, finished.Task);
        try
        {
            return await ReadCachedPortraitAsync(path, token) ?? await DownloadPortraitAsync(gameId, address, path, token);
        }
        finally
        {
            _portraitGameDownloads.Remove(gameId);
            finished.SetResult();
        }
    }

    private async Task<byte[]> DownloadPortraitAsync(string gameId, Uri address, string path, CancellationToken token)
    {
        // Inside a game lane the slot is already held, so the limit counts games, not files.
        bool ownLane = !ImageDownloadScope.IsAdmitted;
        if (ownLane)
            await _imageDownloads.WaitAsync(token);
        try
        {
            // 角色图可能来自 YMGal、Bangumi 或 VNDB；混合源按域名分派下载器。
            byte[] bytes = await _scrapers.BuiltInSources.OfType<MixedScraper>().First()
                .DownloadImageAsync(address, original: true, token);
            byte[] png = await Task.Run(() => ArtworkCacheFile.EncodePng(bytes), token);
            try
            {
                if (await Task.Run(() => _gameRepository.TryCreateCharacterPortraitDirectory(gameId), token))
                    await ArtworkCacheFile.WriteAsync(path, png, token);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"无法缓存角色图像 · {path}。{error.Message}");
            }

            return png;
        }
        finally
        {
            if (ownLane)
                _imageDownloads.Release();
        }
    }

    private static async Task<byte[]?> ReadCachedPortraitAsync(string path, CancellationToken token)
    {
        try
        {
            byte[] data = await File.ReadAllBytesAsync(path, token);
            return data.Length == 0 ? null : data;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // 下载目标文件名：只为去重和稳定，路径本身会写回 metadata，读取不依赖这一约定。
    private string CharacterPortraitPath(string gameId, Uri address)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri)));
        return Path.Combine(_gameRepository.CharacterPortraitDirectory(gameId), hash[..32] + ".png");
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Views;

namespace ArtifactVNManager.ViewModels;

public sealed partial class GameDetailsViewModel
{
    private const int BackdropDecodeWidth = 1600;
    private CancellationTokenSource? _backdropRequest;
    private ArtworkCache.Lease? _bannerLease;

    public Bitmap? Banner => _bannerLease?.Bitmap;
    [ObservableProperty] public partial Bitmap? Backdrop { get; private set; }

    private async Task LoadBackdropAsync(GameCard card, CancellationToken cancellationToken)
    {
        _backdropRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _backdropRequest = request;
        var token = request.Token;
        ArtworkCache.Lease? banner = null;
        Bitmap? backdrop = null;
        try
        {
            string gameId = card.Game.Id;
            var presentation = await Library.ReadEditedBackdropsAsync(gameId, token);
            token.ThrowIfCancellationRequested();
            if (!presentation.HideBannerBackdrop && card.HeroPath is { } path)
            {
                banner = await LocalThumbnailCache.GetArtworkAsync(path, BackdropDecodeWidth);
                if (banner is { Bitmap.PixelSize: var size } && size.Width <= size.Height)
                {
                    banner.Dispose();
                    banner = null;
                }
            }

            var added = presentation.AdditionalBackdropPaths ?? [];
            if (presentation.BackdropPath is { } customPath)
                backdrop = await Task.Run(() => DecodeCustomBackdrop(customPath, added, token), token);
            if (backdrop is null)
            {
                token.ThrowIfCancellationRequested();
                // 详情页只读本地缓存，下载由搜索信息或编辑器里的手动操作触发。
                var local = card.Game.VndbId is { } vndbId
                    ? (await Library.ReadLocalVndbArtworkAsync(gameId, vndbId, token)).Images
                    : [];
                backdrop = await Task.Run(() => DecodeRandomArtwork(added, local, token), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or JsonException
                                          or ArgumentException or InvalidOperationException or NotSupportedException or OperationCanceledException)
        {
            Trace.TraceWarning($"Failed to load details backdrop for {card.Title}: {error.Message}");
        }
        finally
        {
            if (ReferenceEquals(_backdropRequest, request))
                _backdropRequest = null;

            if (token.IsCancellationRequested)
            {
                banner?.Dispose();
                backdrop?.Dispose();
            }
            else
                ReplaceBackdrop(banner, backdrop);
        }
    }

    internal void ReleaseBackdrop()
    {
        _backdropRequest?.Cancel();
        ReplaceBackdrop(null, null);
    }

    private void ReplaceBackdrop(ArtworkCache.Lease? banner, Bitmap? backdrop)
    {
        var previousBanner = _bannerLease;
        var previousBackdrop = Backdrop;
        _bannerLease = banner;
        Backdrop = backdrop;
        OnPropertyChanged(nameof(Banner));
        previousBanner?.Dispose();
        previousBackdrop?.Dispose();
    }

    private static Bitmap? DecodeCustomBackdrop(string path, string[] added, CancellationToken token)
    {
        if (LocalArtwork.Decode(path, BackdropDecodeWidth) is not { } original)
            return null;

        try
        {
            // Existing custom backdrops keep precedence over the automatic VNDB gallery.
            var candidates = added.Append(path).Distinct(LocalGameScanner.PathComparer).ToArray();
            Random.Shared.Shuffle(candidates);
            foreach (string candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (LocalGameScanner.PathComparer.Equals(candidate, path))
                    break;
                if (LocalArtwork.Decode(candidate, BackdropDecodeWidth) is not { } image)
                    continue;
                original.Dispose();
                return image;
            }

            return original;
        }
        catch
        {
            original.Dispose();
            throw;
        }
    }

    private static Bitmap? DecodeRandomArtwork(string[] custom, string[] cached, CancellationToken token)
    {
        var candidates = custom.Select(path => (Path: path, LandscapeOnly: false))
            .Concat(cached.Select(path => (Path: path, LandscapeOnly: true)))
            .DistinctBy(candidate => candidate.Path, LocalGameScanner.PathComparer).ToArray();
        Random.Shared.Shuffle(candidates);
        foreach (var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (LocalArtwork.Decode(candidate.Path, BackdropDecodeWidth, candidate.LandscapeOnly) is { } bitmap)
                return bitmap;
        }

        return null;
    }
}

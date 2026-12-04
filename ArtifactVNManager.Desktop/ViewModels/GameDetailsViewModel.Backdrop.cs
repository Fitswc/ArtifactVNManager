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

    internal async Task LoadBackdropAsync(GameCard card, CancellationToken cancellationToken)
    {
        _backdropRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _backdropRequest = request;
        var token = request.Token;
        try
        {
            var (banner, backdrop) = await Library.TakeDetailArtworkAsync(card, token);
            if (token.IsCancellationRequested)
            {
                banner?.Dispose();
                backdrop?.Dispose();
                return;
            }

            ReplaceBackdrop(banner, backdrop);
        }
        finally
        {
            if (ReferenceEquals(_backdropRequest, request))
                _backdropRequest = null;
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

    // 选中卡片后即可调用；转场结束前位图已经解好。
    internal static async Task<(ArtworkCache.Lease? Banner, Bitmap? Backdrop)> LoadArtworkAsync(
        MainViewModel library, GameCard card, CancellationToken token)
    {
        Task<ArtworkCache.Lease?>? bannerLoad = null;
        try
        {
            var presentation = await library.ReadEditedBackdropsAsync(card.Game.Id, token);
            token.ThrowIfCancellationRequested();
            if (!presentation.HideBannerBackdrop && card.HeroPath is { } heroPath)
                bannerLoad = LocalThumbnailCache.GetArtworkAsync(heroPath, BackdropDecodeWidth);

            var added = presentation.AdditionalBackdropPaths ?? [];
            var backdrop = presentation.BackdropPath is { } customPath
                ? await Task.Run(() => DecodeCustomBackdrop(customPath, added, token), token)
                : null;
            if (backdrop is null)
            {
                token.ThrowIfCancellationRequested();
                // 详情页只读本地缓存，下载由搜索信息或编辑器里的手动操作触发。
                var local = card.Game.VndbId is { } vndbId
                    ? (await library.ReadLocalVndbArtworkAsync(card.Game.Id, vndbId, token)).Images
                    : [];
                backdrop = await Task.Run(() => DecodeRandomArtwork(added, local, token), token);
            }

            ArtworkCache.Lease? banner = null;
            if (bannerLoad is not null)
            {
                banner = await bannerLoad;
                banner = Landscape(banner);
            }

            return (banner, backdrop);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or JsonException
                                          or ArgumentException or InvalidOperationException or NotSupportedException or OperationCanceledException)
        {
            Trace.TraceWarning($"Failed to load details artwork for {card.Title}: {error.Message}");
        }

        // 背景失败时仍保留已经解好的横幅。取消由调用方释放。
        ArtworkCache.Lease? fallbackBanner = null;
        if (bannerLoad is not null)
        {
            try
            {
                fallbackBanner = Landscape(await bannerLoad);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException
                                              or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                Trace.TraceWarning($"Failed to load details banner for {card.Title}: {error.Message}");
            }
        }

        return (fallbackBanner, null);
    }

    private static ArtworkCache.Lease? Landscape(ArtworkCache.Lease? banner)
    {
        if (banner is { Bitmap.PixelSize: var size } && size.Width <= size.Height)
        {
            banner.Dispose();
            return null;
        }

        return banner;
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

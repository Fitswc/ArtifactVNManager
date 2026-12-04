using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class GameEditorWindow
{
    private readonly List<string> _addedBackdrops = [];
    private readonly HashSet<string> _availableBackdrops = new(LocalGameScanner.PathComparer);
    private string[] _cachedBackdrops = [];
    // 本次编辑中被移除的 VNDB 缓存背景：保存时删掉文件即可，下次下载会重新补回。
    private readonly HashSet<string> _removedVndbBackdrops = new(LocalGameScanner.PathComparer);
    private bool _hideBannerBackdrop;
    private string? _legacyBackdrop;
    private string? _cachedBanner;
    private string? _bannerPath;
    private string? _detailBannerFallback;
    private bool _pickerOpen;
    private ArtworkPreviewSession? _artworkPreviews;
    private Task _stagedImage = Task.CompletedTask;

    private void InitializeBackdropFiles(GamePresentation presentation)
    {
        _legacyBackdrop = presentation.BackdropPath;
        _addedBackdrops.AddRange(presentation.AdditionalBackdropPaths ?? []);
        _hideBannerBackdrop = presentation.HideBannerBackdrop;
    }

    private async Task LoadLocalMediaAsync(MainViewModel library, GameCard card)
    {
        var token = _imageLifetime.Token;
        try
        {
            var cached = card.Game.VndbId is { } id
                ? await library.ReadLocalVndbArtworkAsync(card.Game.Id, id, token)
                : new LocalVndbArtwork([], null);
            var custom = _addedBackdrops.Concat(new[] { _legacyBackdrop }.OfType<string>()).ToArray();
            var (available, backdrops) = await Task.Run(() => (ReadableImages(custom, false, token), ReadableImages(cached.Images, true, token)), token);
            token.ThrowIfCancellationRequested();
            _availableBackdrops.UnionWith(available);
            _cachedBackdrops = backdrops;
            _cachedBanner = backdrops.FirstOrDefault(path => LocalGameScanner.PathComparer.Equals(path, cached.Home));
            MediaPage.ShowBanner(_bannerPath, _cachedBanner);
            RefreshBackdrops();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                ReportError(error.Message);
        }
    }

    private static string[] ReadableImages(IEnumerable<string> paths, bool landscapeOnly, CancellationToken token)
    {
        var readable = new List<string>();
        foreach (string path in paths.Distinct(LocalGameScanner.PathComparer))
        {
            token.ThrowIfCancellationRequested();
            using var image = LocalArtwork.Decode(path, 180, landscapeOnly);
            if (image is not null)
                readable.Add(path);
        }
        return [.. readable];
    }

    private void RefreshBackdrops()
    {
        var tiles = _addedBackdrops.Where(_availableBackdrops.Contains)
            .Select(path => new EditorBackdrop(path, "自定义背景"));
        if (_legacyBackdrop is { } legacy && _availableBackdrops.Contains(legacy))
            tiles = tiles.Prepend(new EditorBackdrop(legacy, "自定义背景"));
        else
            tiles = _cachedBackdrops.Where(path => !_removedVndbBackdrops.Contains(path))
                .Select(path => new EditorBackdrop(path, "VNDB 缓存背景")).Concat(tiles);
        var visible = tiles.DistinctBy(tile => tile.Path, LocalGameScanner.PathComparer).ToArray();
        MediaPage.ShowBackdrops(visible.Length == 0 && !_hideBannerBackdrop && _detailBannerFallback is { } fallback
            ? [new EditorBackdrop(fallback, "主页横幅 · 后备背景", IsBannerFallback: true)]
            : visible);
    }

    internal void SetBanner(string? path)
    {
        if (!LocalGameScanner.PathComparer.Equals(_bannerPath, path))
            _hideBannerBackdrop = false;
        _bannerPath = path;
        _detailBannerFallback = null;
        MediaPage.ShowBanner(path, _cachedBanner);
        RefreshBackdrops();
        if (path is not null)
            _ = CheckDetailBannerFallbackAsync(path);
    }

    private async Task CheckDetailBannerFallbackAsync(string path)
    {
        var token = _imageLifetime.Token;
        try
        {
            var readable = await Task.Run(() => ReadableImages([path], landscapeOnly: true, token), token);
            if (!token.IsCancellationRequested && _bannerPath == path && readable.Length != 0)
            {
                _detailBannerFallback = path;
                RefreshBackdrops();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    internal Task ReplaceCoverAsync() => PickLocalImageAsync("替换封面", path => MediaPage.CoverPath = path);

    internal Task ReplaceBannerAsync() => PickLocalImageAsync("替换主页横幅", SetBanner);

    private Task PickLocalImageAsync(string title, Action<string> use) => PickAsync(async () =>
    {
        if (await StorageProvider.PickLocalFileAsync(title, [FilePickerFileTypes.ImageAll]) is { } path)
            use(await ValidateLocalImageAsync(path));
    });

    internal Task PickCoverAsync() => PickArtworkAsync("选择封面", path => MediaPage.CoverPath = path);

    internal Task PickBannerAsync() => PickArtworkAsync("选择主页横幅图片", SetBanner);

    internal Task PickBackdropAsync() => PickArtworkAsync("添加详情页背景", paths =>
    {
        foreach (string path in paths)
        {
            _removedVndbBackdrops.Remove(path);
            if (LocalGameScanner.PathComparer.Equals(_legacyBackdrop, path)
                || _addedBackdrops.Contains(path, LocalGameScanner.PathComparer)
                || _legacyBackdrop is null && _cachedBackdrops.Contains(path, LocalGameScanner.PathComparer))
                continue;
            _addedBackdrops.Add(path);
            _availableBackdrops.Add(path);
        }
        RefreshBackdrops();
    }, includePortraits: false, allowsMultiple: true);

    internal void RemoveBackdrop(EditorBackdrop backdrop)
    {
        if (backdrop.IsBannerFallback)
            _hideBannerBackdrop = true;
        else
        {
            string path = backdrop.Path;
            if (_cachedBackdrops.Contains(path, LocalGameScanner.PathComparer))
                _removedVndbBackdrops.Add(path);
            if (LocalGameScanner.PathComparer.Equals(_legacyBackdrop, path))
                _legacyBackdrop = null;
            _addedBackdrops.RemoveAll(candidate => LocalGameScanner.PathComparer.Equals(candidate, path));
        }
        RefreshBackdrops();
    }

    internal Task PickCharacterArtworkAsync(EditorCharacter character) =>
        PickArtworkAsync("选择角色头像", path => character.ImagePath = path, includePortraits: true);

    private Task PickArtworkAsync(string title, Action<string> use, bool includePortraits = false) =>
        PickArtworkAsync(title, paths => use(paths[0]), includePortraits, allowsMultiple: false);

    private Task PickArtworkAsync(string title, Action<string[]> use, bool includePortraits, bool allowsMultiple) => PickAsync(async () =>
    {
        if (_pickerOpen || _editorLibrary is not { } library)
            return;
        _pickerOpen = true;
        try
        {
            await _sourceLoad;
            if (_imageLifetime.IsCancellationRequested || _saving)
                return;
            _artworkPreviews ??= new ArtworkPreviewSession(_imageLifetime.Token);
            var picker = new EditorArtworkWindow(library, title, _preferredScraper, _mediaSources, _scraperIds, _artworkPreviews,
                StageImageAsync, includePortraits, allowsMultiple)
            {
                RequestedThemeVariant = ActualThemeVariant
            };
            if (await picker.ShowDialog<string[]?>(this) is { Length: > 0 } paths && !_imageLifetime.IsCancellationRequested)
                use(paths);
        }
        finally
        {
            _pickerOpen = false;
        }
    });

    private async Task<string> StageImageAsync(byte[] bytes, CancellationToken token)
    {
        _imageDownloads ??= Directory.CreateTempSubdirectory("GalManager-Editor-");
        string path = Path.Combine(_imageDownloads.FullName, $"{Guid.NewGuid():N}.img");
        _stagedImage = File.WriteAllBytesAsync(path, bytes, token);
        await _stagedImage;
        return path;
    }
}

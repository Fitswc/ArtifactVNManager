using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class GameDetailsView : UserControl
{
    private GameDetailsViewModel? _model;
    private CancellationTokenSource? _backdropRequest;
    private GameCard? _backdropCard;

    public GameDetailsView()
    {
        InitializeComponent();
        Loaded += (_, _) => BackToLibrary.Focus();
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree())
                BindBackdrop(DataContext as GameDetailsViewModel);
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        BindBackdrop(DataContext as GameDetailsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        BindBackdrop(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void BindBackdrop(GameDetailsViewModel? model)
    {
        if (_model == model)
            return;
        if (_model is not null)
            _model.PropertyChanged -= OnDetailsPropertyChanged;
        _model = model;
        if (_model is not null)
            _model.PropertyChanged += OnDetailsPropertyChanged;
        UpdateBackdrop();
    }

    private void OnDetailsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(GameDetailsViewModel.Card))
            return;

        if (DetailPoster.FilePath is { } path && path == _model?.Card.CoverPath)
            DetailPoster.Reload();
        UpdateBackdrop();
    }

    private void UpdateBackdrop()
    {
        var model = _model;
        var card = model?.Card;
        if (_backdropCard == card)
            return;

        _backdropCard = card;
        _backdropRequest?.Cancel();
        _backdropRequest = null;
        DetailBanner.FilePath = null;
        SetBackdrop(null);
        if (model is not null && card is not null)
            _ = LoadBackdropAsync(model.Library, card);
    }

    private async Task LoadBackdropAsync(MainViewModel library, GameCard card)
    {
        using var request = new CancellationTokenSource();
        _backdropRequest = request;
        try
        {
            string gameId = card.Game.Id;
            var presentation = await library.ReadEditedBackdropsAsync(gameId);
            request.Token.ThrowIfCancellationRequested();
            if (!presentation.HideBannerBackdrop)
                DetailBanner.FilePath = card.HeroPath;
            var added = presentation.AdditionalBackdropPaths ?? [];
            var token = request.Token;
            var edited = await Task.Run(() => DecodeCustomBackdrop(presentation.BackdropPath, added, token), token);
            if (edited is not null)
            {
                if (request.IsCancellationRequested)
                    edited.Dispose();
                else
                    SetBackdrop(edited);
                return;
            }
            token.ThrowIfCancellationRequested();
            string? vndbId = card.Game.VndbId;
            var local = vndbId is null ? [] : (await library.ReadLocalVndbArtworkAsync(gameId, vndbId, token)).Images;
            var image = await Task.Run(() => DecodeRandomArtwork(added, local, token), token);
            bool loadedLocally = image is not null;
            if (!loadedLocally && vndbId is not null)
            {
                await library.ReadVndbArtworkAsync(gameId, vndbId, card.Title).WaitAsync(token);
                var downloaded = await library.ReadLocalVndbArtworkAsync(gameId, vndbId, token);
                image = await Task.Run(() => DecodeRandomArtwork([], downloaded.Images, token), token);
            }
            if (request.IsCancellationRequested)
            {
                image?.Dispose();
                return;
            }

            SetBackdrop(image);
            if (loadedLocally && vndbId is not null)
                await library.ReadVndbArtworkAsync(gameId, vndbId, card.Title);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
#if DEBUG
            Trace.TraceInformation($"Details backdrop for {card.Title} was cancelled.");
#endif
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or JsonException
                                          or ArgumentException or InvalidOperationException or NotSupportedException or OperationCanceledException)
        {
#if DEBUG
            Trace.TraceWarning($"Failed to load details backdrop for {card.Title}: {error.Message}");
#endif
        }
        finally
        {
            if (_backdropRequest == request)
                _backdropRequest = null;
        }
    }

    private static Bitmap? DecodeCustomBackdrop(string? path, string[] added, CancellationToken token)
    {
        if (path is null || LocalArtwork.Decode(path, 1600) is not { } original)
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
                if (LocalArtwork.Decode(candidate, 1600) is not { } image)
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
            if (LocalArtwork.Decode(candidate.Path, 1600, candidate.LandscapeOnly) is { } bitmap)
                return bitmap;
        }

        return null;
    }

    private void SetBackdrop(Bitmap? image)
    {
        var previous = DetailBackdrop.Source as Bitmap;
        DetailBackdrop.Source = image;
        previous?.Dispose();
    }
}

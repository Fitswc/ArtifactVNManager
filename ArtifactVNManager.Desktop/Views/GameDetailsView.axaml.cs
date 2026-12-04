using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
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
            if (await library.ReadEditedBackdropAsync(gameId) is { } custom
                && await Task.Run(() => LocalArtwork.Decode(custom, 1600), request.Token) is { } edited)
            {
                if (request.IsCancellationRequested)
                    edited.Dispose();
                else
                    SetBackdrop(edited);
                return;
            }
            if (request.IsCancellationRequested || card.Game.VndbId is not { } vndbId)
                return;
            var local = await library.ReadLocalVndbArtworkAsync(gameId, vndbId, request.Token);
            var image = await DecodeRandomArtworkAsync(local.Images, request.Token);
            bool loadedLocally = image is not null;
            if (!loadedLocally)
            {
                var downloaded = await library.ReadVndbArtworkAsync(gameId, vndbId, card.Title).WaitAsync(request.Token);
                image = await DecodeRandomArtworkAsync(downloaded.Images, request.Token);
            }
            if (request.IsCancellationRequested)
            {
                image?.Dispose();
                return;
            }

            SetBackdrop(image);
            if (loadedLocally)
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

    private static Task<Bitmap?> DecodeRandomArtworkAsync(string[] paths, CancellationToken token) => Task.Run(() =>
    {
        Random.Shared.Shuffle(paths);
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (LocalArtwork.Decode(path, 1600, landscapeOnly: true) is { } bitmap)
                return bitmap;
        }

        return null;
    }, token);

    private void SetBackdrop(Bitmap? image)
    {
        var previous = DetailBackdrop.Source as Bitmap;
        DetailBackdrop.Source = image;
        previous?.Dispose();
    }
}

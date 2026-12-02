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
    private (string GameId, string VndbId)? _backdropKey;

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
        (string GameId, string VndbId)? key = model?.Card.Game is { Id: var gameId, VndbId: { } vndbId }
            ? (gameId, vndbId) : null;
        if (_backdropKey == key)
            return;

        _backdropKey = key;
        _backdropRequest?.Cancel();
        _backdropRequest = null;
        SetBackdrop(null);
        if (model is not null && key is { } backdrop)
            _ = LoadBackdropAsync(model.Library, backdrop.GameId, backdrop.VndbId, model.Card.Title);
    }

    private async Task LoadBackdropAsync(MainViewModel library, string gameId, string vndbId, string title)
    {
        using var request = new CancellationTokenSource();
        _backdropRequest = request;
        try
        {
            var local = await library.ReadLocalVndbArtworkAsync(gameId, vndbId, request.Token);
            var image = await DecodeRandomArtworkAsync(local.Images, request.Token);
            bool loadedLocally = image is not null;
            if (!loadedLocally)
            {
                var downloaded = await library.ReadVndbArtworkAsync(gameId, vndbId, title).WaitAsync(request.Token);
                image = await DecodeRandomArtworkAsync(downloaded.Images, request.Token);
            }
            if (request.IsCancellationRequested)
            {
                image?.Dispose();
                return;
            }

            SetBackdrop(image);
            if (loadedLocally)
                await library.ReadVndbArtworkAsync(gameId, vndbId, title);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
#if DEBUG
            Trace.TraceInformation($"VNDB details backdrop {vndbId} request cancelled: game changed, page left, or app shutting down.");
#endif
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or JsonException
                                          or ArgumentException or InvalidOperationException or NotSupportedException or OperationCanceledException)
        {
#if DEBUG
            Trace.TraceWarning($"Failed to load VNDB details backdrop {vndbId}: {error.Message}");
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

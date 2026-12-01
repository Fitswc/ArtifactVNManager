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
using GalManager.ViewModels;

namespace GalManager.Views;

public partial class GameDetailsView : UserControl
{
    private GameDetailsViewModel? _model;
    private CancellationTokenSource? _backdropRequest;
    private string? _requestedVndbId;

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
        if (e.PropertyName == nameof(GameDetailsViewModel.Card))
            UpdateBackdrop();
    }

    private void UpdateBackdrop()
    {
        var model = _model;
        string? vndbId = model?.Card.Game is { BannerPath: null or "", VndbId: { } id } ? id : null;
        if (_requestedVndbId == vndbId)
            return;

        _requestedVndbId = vndbId;
        _backdropRequest?.Cancel();
        _backdropRequest = null;
        SetBackdrop(null);
        if (model is not null && vndbId is not null)
            _ = LoadBackdropAsync(model.Library, vndbId);
    }

    private async Task LoadBackdropAsync(MainViewModel library, string vndbId)
    {
        using var request = new CancellationTokenSource();
        _backdropRequest = request;
        try
        {
            byte[]? bytes = await library.ReadDetailsBackdropAsync(vndbId, request.Token);
            if (bytes is null || request.IsCancellationRequested)
                return;

            var image = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes, writable: false);
                return Bitmap.DecodeToWidth(stream, 1600);
            }, request.Token);
            if (request.IsCancellationRequested)
                image.Dispose();
            else
                SetBackdrop(image);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
#if DEBUG
            Trace.TraceInformation($"VNDB 详情背景 {vndbId} 的请求已取消：切换游戏、离开详情页或应用退出。");
#endif
        }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException
                                          or ArgumentException or InvalidOperationException or NotSupportedException or OperationCanceledException)
        {
#if DEBUG
            Trace.TraceWarning($"无法加载 VNDB 详情背景 {vndbId}：{error.Message}");
#endif
        }
        finally
        {
            if (_backdropRequest == request)
                _backdropRequest = null;
        }
    }

    private void SetBackdrop(Bitmap? image)
    {
        var previous = DetailBackdrop.Source as Bitmap;
        DetailBackdrop.Source = image;
        previous?.Dispose();
    }
}

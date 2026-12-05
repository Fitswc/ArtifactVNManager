using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArtifactVNManager.Infrastructure.Data;
using ArtifactVNManager.Infrastructure.Metadata;

namespace ArtifactVNManager.ViewModels;

public sealed partial class MainViewModel
{
    [ObservableProperty] public partial string TranslationApiUrlInput { get; set; } = "";
    [ObservableProperty] public partial string TranslationModelInput { get; set; } = "";
    public ObservableCollection<string> TranslationModelOptions { get; } = [];
    [ObservableProperty] public partial string TranslationApiKeyInput { get; set; } = "";
    [ObservableProperty] public partial string? TranslationNotice { get; set; }

    [RelayCommand]
    private async Task SaveTranslationSettingsAsync()
    {
        TranslationNotice = null;
        string apiUrl = TranslationApiUrlInput.Trim();
        string model = TranslationModelInput.Trim();
        try
        {
            await SaveSettingsAsync(settings => settings with
            {
                TranslationApiUrl = string.IsNullOrWhiteSpace(apiUrl) ? null : apiUrl,
                TranslationModel = string.IsNullOrWhiteSpace(model) ? null : model,
                TranslationApiKey = Key(TranslationApiKeyInput)
            });
            ApplyTranslationSettings(_settings);
            TranslationNotice = "翻译设置已保存。";
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TranslationNotice = "无法保存翻译设置。";
            ReportError("无法保存翻译设置", error);
        }
    }

    partial void OnTranslationApiUrlInputChanged(string value) => QueueTranslationModelLoad();
    partial void OnTranslationApiKeyInputChanged(string value) => QueueTranslationModelLoad();

    private CancellationTokenSource? _modelListRequest;

    // 输入地址或密钥后自动拉取模型列表，防抖 600 ms。
    private void QueueTranslationModelLoad()
    {
        var previous = _modelListRequest;
        _modelListRequest = null;
        previous?.Cancel();
        if (string.IsNullOrWhiteSpace(TranslationApiUrlInput))
            return;

        var request = new CancellationTokenSource();
        _modelListRequest = request;
        _ = LoadTranslationModelsAsync(request);
    }

    private async Task LoadTranslationModelsAsync(CancellationTokenSource request)
    {
        try
        {
            await Task.Delay(600, request.Token);
            string[] models = await DescriptionTranslator.FetchModelsAsync(TranslationApiUrlInput.Trim(),
                Key(TranslationApiKeyInput), request.Token);
            if (request.IsCancellationRequested || models.Length == 0)
                return;

            string current = TranslationModelInput;
            TranslationModelOptions.Clear();
            foreach (string model in models)
                TranslationModelOptions.Add(model);
            if (!string.IsNullOrWhiteSpace(current) && !TranslationModelOptions.Contains(current))
                TranslationModelOptions.Insert(0, current);
            if (string.IsNullOrWhiteSpace(current))
                TranslationModelInput = TranslationModelOptions[0];
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException
                                          or TaskCanceledException or ArgumentException or InvalidOperationException)
        {
            Trace.TraceWarning($"无法获取翻译模型列表：{error.Message}");
        }
        finally
        {
            if (ReferenceEquals(_modelListRequest, request))
                _modelListRequest = null;
            request.Dispose();
        }
    }

    private static string? Key(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void ApplyTranslationSettings(AppSettings settings)
    {
        TranslationApiUrlInput = settings.TranslationApiUrl ?? "";
        TranslationModelInput = settings.TranslationModel ?? "";
        if (!string.IsNullOrWhiteSpace(TranslationModelInput) && !TranslationModelOptions.Contains(TranslationModelInput))
            TranslationModelOptions.Insert(0, TranslationModelInput);
        TranslationApiKeyInput = settings.TranslationApiKey ?? "";
    }

    // Returns null when translation is not configured or failed; callers keep the original text.
    internal async Task<string?> TranslateDescriptionAsync(string? title, string text,
        CancellationToken cancellationToken)
    {
        var config = new TranslationConfig(TranslationApiUrlInput.Trim(),
            TranslationModelInput.Trim(), Key(TranslationApiKeyInput));
        if (!config.IsConfigured)
            return null;

        try
        {
            return await DescriptionTranslator.TranslateAsync(config, title, text, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException
                                          or TaskCanceledException or ArgumentException or InvalidOperationException)
        {
            Trace.TraceWarning($"简介翻译失败：{error.Message}");
            return null;
        }
    }
}

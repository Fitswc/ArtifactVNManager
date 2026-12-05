using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactVNManager.Infrastructure.Metadata;

/// <summary>翻译服务需要的最小配置；密钥为空表示未配置，调用方直接跳过。</summary>
public sealed record TranslationConfig(
    string ApiUrl,
    string Model,
    string? ApiKey)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiUrl);
}

public static class DescriptionTranslator
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };

    private const string SystemPrompt =
        "把用户给出的视觉小说简介翻译成简体中文。先根据作品名判断设定与专有名词，人名、组织名、术语按该作品语境统一译法；保留换行与已有标记，只输出译文，不要解释。";

    // 日语假名出现即视为非中文；纯汉字文本按汉字占比判断，低于 20% 当作外语。
    public static bool NeedsTranslation(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        int han = 0;
        int kana = 0;
        int visible = 0;
        foreach (char character in text)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character))
                continue;
            visible++;
            if (character is >= '\u3040' and <= '\u30FF')
                kana++;
            else if (character is >= '\u4E00' and <= '\u9FFF')
                han++;
        }

        if (visible == 0 || kana > 0)
            return visible > 0;
        return han * 5 < visible;
    }

    public static async Task<string[]> FetchModelsAsync(string apiUrl, string? apiKey, CancellationToken cancellationToken,
        HttpClient? client = null)
    {
        if (string.IsNullOrWhiteSpace(apiUrl))
            return [];

        Uri endpoint = new(apiUrl.TrimEnd('/') + "/models");
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

        using var response = await (client ?? Client).SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, default, cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return [];

        return [.. data.EnumerateArray()
            .Select(item => item.TryGetProperty("id", out var id) ? id.GetString() : null)
            .OfType<string>()];
    }

    public static async Task<string?> TranslateAsync(TranslationConfig config, string? title, string text,
        CancellationToken cancellationToken, HttpClient? client = null)
    {
        if (!config.IsConfigured)
            return null;

        string? translated = await LlmAsync(config, title, text, cancellationToken, client ?? Client).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(translated) ? null : translated.Trim();
    }

    private static async Task<string?> LlmAsync(TranslationConfig config, string? title, string text,
        CancellationToken token, HttpClient client)
    {
        Uri endpoint = new(config.ApiUrl.TrimEnd('/') + "/chat/completions");
        byte[] body = ChatBody(config.Model, title, text);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());

        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, default, token).ConfigureAwait(false);
        return document.RootElement.TryGetProperty("choices", out var choices)
               && choices.ValueKind == JsonValueKind.Array
               && choices.GetArrayLength() > 0
               && choices[0].TryGetProperty("message", out var message)
               && message.TryGetProperty("content", out var content)
            ? content.GetString()
            : null;
    }

    private static byte[] ChatBody(string model, string? title, string text)
    {
        string user = string.IsNullOrWhiteSpace(title)
            ? text
            : $"作品名：{title.Trim()}\n\n简介：\n{text}";

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("model", model);
            writer.WriteNumber("temperature", 0);
            writer.WriteStartArray("messages");
            writer.WriteStartObject();
            writer.WriteString("role", "system");
            writer.WriteString("content", SystemPrompt);
            writer.WriteEndObject();
            writer.WriteStartObject();
            writer.WriteString("role", "user");
            writer.WriteString("content", user);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }
}

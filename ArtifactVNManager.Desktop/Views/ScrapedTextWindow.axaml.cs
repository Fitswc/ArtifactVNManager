using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class ScrapedTextWindow : Window
{
    private readonly MainViewModel? _library;
    private readonly Func<ScrapedGame, IEnumerable<ScrapedTextField>>? _readFields;
    private CancellationTokenSource? _request;
    private ScrapedTextField[] _fields = [];

    public ScrapedTextWindow() => InitializeComponent();

    internal ScrapedTextWindow(MainViewModel library, string? title, string? preferredSource,
        Func<ScrapedGame, IEnumerable<ScrapedTextField>> readFields) : this()
    {
        _library = library;
        _readFields = readFields;
        Query.Text = title;
        Opened += async (_, _) => await RunAsync(async request =>
        {
            Status.Text = "正在读取刮削来源…";
            var (sources, warning) = await library.ReadScraperSourcesAsync();
            request.Token.ThrowIfCancellationRequested();
            Source.ItemsSource = sources;
            Source.SelectedItem = sources.FirstOrDefault(source => source.Id == preferredSource)
                ?? sources.FirstOrDefault();
            if (Source.SelectedItem is null)
                Status.Text = "没有可用的刮削来源。";
            else if (!string.IsNullOrWhiteSpace(Query.Text))
                await SearchAsync(request);
            else
                Status.Text = "请输入游戏标题进行搜索。";

            if (warning is not null)
                Status.Text += $" {warning}";
        });
    }

    private async void Search(object? sender, RoutedEventArgs e) => await RunAsync(SearchAsync);

    private void ChangeSource(object? sender, SelectionChangedEventArgs e)
    {
        if (_request is not null)
            return;
        Results.ItemsSource = null;
        Status.Text = "点击搜索以查询所选来源。";
    }

    private async Task SearchAsync(CancellationTokenSource request)
    {
        if (_library is null || Source.SelectedItem is not IMetadataScraper source)
            return;
        if (string.IsNullOrWhiteSpace(Query.Text))
        {
            Status.Text = "请输入游戏标题进行搜索。";
            return;
        }

        Results.ItemsSource = null;
        SetFields([]);
        Status.Text = "正在搜索…";
        var matches = await _library.SearchMetadataAsync(source, Query.Text.Trim(), request, showActivity: false);
        request.Token.ThrowIfCancellationRequested();
        Results.ItemsSource = matches.Games.Select(game => new ScraperSearchRow(source, game)).ToArray();
        Status.Text = matches.Games.Count == 0 ? "没有找到结果，可以更换搜索词或来源。" : "选择一条结果以预览可覆盖的文字。";
    }

    private async void SelectResult(object? sender, SelectionChangedEventArgs e)
    {
        if (_library is null || _readFields is null || _request is not null)
            return;
        if (Results.SelectedItem is not ScraperSearchRow row)
        {
            SetFields([]);
            ApplyButton.IsEnabled = false;
            return;
        }

        await RunAsync(async request =>
        {
            SetFields(_readFields(row.Metadata));
            Status.Text = "正在读取刮削详情…";
            if (row.LoadedDetails is null)
            {
                var details = await _library.ReadScraperDetailsAsync(row, request, showActivity: false);
                request.Token.ThrowIfCancellationRequested();
                row.ApplyDetails(details);
                SetFields(_readFields(details));
            }
            Status.Text = row.Source;
        });
    }

    private void SetFields(IEnumerable<ScrapedTextField> fields) => Fields.ItemsSource = _fields = fields.ToArray();

    private async Task RunAsync(Func<CancellationTokenSource, Task> action)
    {
        if (_request is not null)
            return;
        using var request = new CancellationTokenSource();
        _request = request;
        Source.IsEnabled = Query.IsEnabled = SearchButton.IsEnabled = Results.IsEnabled = Fields.IsEnabled = ApplyButton.IsEnabled = false;
        try
        {
            await action(request);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested)
                Status.Text = $"读取刮削信息失败。{error.Message}";
        }
        finally
        {
            _request = null;
            if (!request.IsCancellationRequested)
            {
                Source.IsEnabled = Query.IsEnabled = Results.IsEnabled = Fields.IsEnabled = true;
                SearchButton.IsEnabled = Source.ItemCount > 0;
                ApplyButton.IsEnabled = _fields.Length > 0;
            }
        }
    }

    private void Apply(object? sender, RoutedEventArgs e)
    {
        var selected = _fields.Where(field => field.Selected).ToArray();
        if (selected.Length > 0 && Results.SelectedItem is ScraperSearchRow row)
            Close(new ScrapedTextSelection(row.Metadata, selected));
        else
            Status.Text = "请至少勾选一个字段。";
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _request?.Cancel();
        base.OnClosed(e);
    }
}

internal sealed record ScrapedTextSelection(ScrapedGame Metadata, ScrapedTextField[] Fields);

public sealed class ScrapedTextField(string label, string value, Action<string> apply)
{
    public string Label { get; } = label;
    public string Value { get; } = value;
    public bool Selected { get; set; } = true;
    internal Action<string> Apply { get; } = apply;
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class GameEditorWindow : WorkWindow
{
    private readonly Func<GameDraft, GamePresentation, IReadOnlyCollection<string>, ScraperGameIds, Task>? _save;
    private readonly string? _metadataLanguage;
    private readonly string? _originalDirectory;
    private readonly string? _originalExecutable;
    private double? _displayedRating;
    private ScraperGameIds _scraperIds;
    private bool _saving;
    internal bool Saved { get; private set; }

    public GameEditorWindow()
    {
        InitializeComponent();
        BasicPage.Owner = this;
        MediaPage.Owner = this;
        CharactersPage.Owner = this;
        LocalPage.Owner = this;
    }

    internal GameEditorWindow(string title, GameDraft initial, bool local, MainViewModel library, GameCard card,
        GamePresentation stored, GamePresentation presentation, ScraperGameIds scraperIds,
        Func<GameDraft, GamePresentation, IReadOnlyCollection<string>, ScraperGameIds, Task> save) : this()
    {
        Title = title;
        _save = save;
        _metadataLanguage = initial.MetadataLanguage;
        _originalDirectory = initial.InstallDirectory;
        _originalExecutable = initial.ExecutablePath;
        BasicPage.GameTitle.Text = initial.Title;
        BasicPage.OriginalTitle.Text = initial.OriginalTitle;
        BasicPage.TranslatedTitle.Text = initial.TranslatedTitle;
        BasicPage.Developer.Text = initial.Developer;
        BasicPage.ReleaseDate.Text = initial.ReleaseDate;
        AddScraperIds(scraperIds);
        DisplayRating(initial.Rating);
        BasicPage.Rating.LostFocus += (_, _) =>
        {
            if (TryReadRating(out double? rating) && rating is null or >= 0 and <= 10)
                DisplayRating(rating);
        };
        MediaPage.CoverPath = initial.CoverPath;
        SetBanner(initial.BannerPath);
        InitializePresentation(library, card, stored, presentation);
        LocalPage.LinkLocalGame.IsChecked = local;
        LocalPage.ChooseBundleButton.IsVisible = OperatingSystem.IsMacOS();
        LocalPage.InstallDirectory.Text = initial.InstallDirectory;
        LocalPage.ExecutablePath.Text = initial.ExecutablePath;
        LocalPage.LaunchArguments.Text = initial.LaunchArguments;
        LocalPage.WalkthroughPath.Text = initial.WalkthroughPath;
        LocalPage.MonitoredProcess.Text = initial.MonitoredProcessName;
        LocalPage.ExistingProcess.IsVisible = !string.IsNullOrWhiteSpace(initial.MonitoredProcessName);

        var playState = PlayState.Options.FirstOrDefault(state => state.Id == initial.Status);
        if (playState is null)
        {
            playState = new PlayState(initial.Status, $"已有状态（{initial.Status}）");
            BasicPage.PlayStatus.ItemsSource = new[] { playState }.Concat(PlayState.Options);
        }
        else
        {
            BasicPage.PlayStatus.ItemsSource = PlayState.Options;
        }
        BasicPage.PlayStatus.SelectedItem = playState;
        Opened += (_, _) => BasicPage.GameTitle.Focus();
    }

    private async void Save(object? sender, RoutedEventArgs e)
    {
        if (_saving || _save is null)
            return;

        SaveError.IsVisible = false;
        _saving = true;
        Form.IsEnabled = CancelButton.IsEnabled = SaveButton.IsEnabled = false;
        try
        {
            await _save(ReadForm(), ReadPresentation(), ReadRemovedVndbBackdrops(), _scraperIds);
        }
        catch (Exception error)
        {
            ReportError(error.Message);
            return;
        }
        finally
        {
            _saving = false;
            Form.IsEnabled = CancelButton.IsEnabled = SaveButton.IsEnabled = true;
        }
        Saved = true;
        Close();
    }

    private GameDraft ReadForm()
    {
        if (!TryReadRating(out double? rating))
            throw new ArgumentException("请输入 0 到 10 之间的评分。");

        bool local = LocalPage.LinkLocalGame.IsChecked == true;
        if (local && string.IsNullOrWhiteSpace(LocalPage.ExecutablePath.Text) && string.IsNullOrWhiteSpace(LocalPage.InstallDirectory.Text))
            throw new ArgumentException("请选择启动文件和游戏目录。");
        if (local)
            UpdateDefaultDirectory(LocalPage.ExecutablePath.Text);

        return new GameDraft(BasicPage.GameTitle.Text ?? "", BasicPage.OriginalTitle.Text, BasicPage.TranslatedTitle.Text, BasicPage.Developer.Text,
            BasicPage.ReleaseDate.Text, rating, MediaPage.CoverPath, _bannerPath,
            local ? LocalPage.InstallDirectory.Text : null, local ? LocalPage.ExecutablePath.Text : null,
            local ? LocalPage.LaunchArguments.Text : null, ((PlayState)BasicPage.PlayStatus.SelectedItem!).Id,
            LocalPage.WalkthroughPath.Text, LocalPage.MonitoredProcess.Text, _metadataLanguage);
    }

    private static string FormatRating(double? rating) => rating?.ToString("0.0", CultureInfo.CurrentCulture) ?? "";

    private void DisplayRating(double? rating)
    {
        _displayedRating = rating;
        BasicPage.Rating.Text = FormatRating(rating);
    }

    private bool TryReadRating(out double? rating)
    {
        string? text = BasicPage.Rating.Text;
        rating = _displayedRating;
        // 显示值经过舍入，只有文本被改动时才重新解析评分。
        if (text == FormatRating(rating))
            return true;
        if (string.IsNullOrWhiteSpace(text))
        {
            rating = null;
            return true;
        }

        bool parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value);
        rating = value;
        return parsed;
    }

    internal async void FetchScrapedText(object? sender, RoutedEventArgs e)
    {
        if (_editorLibrary is null)
            return;

        var dialog = new ScrapedTextWindow(_editorLibrary, BasicPage.GameTitle.Text, _preferredScraper, ScrapedFields)
        {
            RequestedThemeVariant = ActualThemeVariant
        };
        var selected = await dialog.ShowDialog<ScrapedTextSelection?>(this);
        if (selected is null)
            return;

        foreach (var field in selected.Fields)
            field.Apply(field.Value);
        AddScraperIds(ScraperGameIds.From(selected.Metadata));
    }

    private void AddScraperIds(ScraperGameIds ids)
    {
        _scraperIds = _scraperIds.WithFallback(ids);
        (string Source, string? Id)[] entries =
        [
            ("VNDB", _scraperIds.VndbId),
            ("月幕Gal", _scraperIds.YmgalId),
            ("Bangumi", _scraperIds.BangumiId),
            ("Steam", _scraperIds.SteamAppId)
        ];
        BasicPage.ScraperIds.Text = string.Join(" ; ", entries.Where(entry => entry.Id is not null)
            .Select(entry => $"<{entry.Source}: {entry.Id}>"));
    }

    private IEnumerable<ScrapedTextField> ScrapedFields(ScrapedGame metadata)
    {
        var game = GameDraft.ForImport(metadata.Title, metadata, null, null);
        (string Label, string? Value, TextBox Target)[] fields =
        [
            ("标题", game.Title, BasicPage.GameTitle),
            ("原名", game.OriginalTitle, BasicPage.OriginalTitle),
            ("译名", game.TranslatedTitle, BasicPage.TranslatedTitle),
            ("开发商", game.Developer, BasicPage.Developer),
            ("发行日期", game.ReleaseDate, BasicPage.ReleaseDate)
        ];

        foreach (var (label, value, target) in fields)
            if (!string.IsNullOrWhiteSpace(value))
                yield return new ScrapedTextField(label, value, text => target.Text = text);

        if (game.Rating is { } rating)
            yield return new ScrapedTextField("评分", FormatRating(rating), _ => DisplayRating(rating));

        if (string.IsNullOrWhiteSpace(metadata.Description))
            yield break;

        yield return new ScrapedTextField("详情页描述", metadata.Description, text => BasicPage.DescriptionText.Text = text);
    }

    private static async Task<string> ValidateLocalImageAsync(string path)
    {
        using var preview = await Task.Run(() => LocalArtwork.Decode(path, 180));
        return preview is not null ? path : throw new InvalidDataException("无法读取所选图片。");
    }

    internal async void ChooseExecutable(object? sender, RoutedEventArgs e) => await PickAsync(async () =>
    {
        var types = new FilePickerFileType("启动文件") { Patterns = ["*.exe", "*.sh", "*.app"] };
        if (await StorageProvider.PickLocalFileAsync("选择启动文件", [types, FilePickerFileTypes.All]) is { } path)
            SetExecutable(path);
    });

    internal async void ChooseBundle(object? sender, RoutedEventArgs e) => await PickAsync(async () =>
    {
        if (await StorageProvider.PickLocalDirectoryAsync("选择 .app 应用") is not { } path)
            return;
        if (!Path.GetExtension(path).Equals(".app", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 .app 应用包。");
        SetExecutable(path);
    });

    internal async void ChooseDirectory(object? sender, RoutedEventArgs e) => await PickAsync(async () =>
    {
        if (await StorageProvider.PickLocalDirectoryAsync("选择游戏目录") is { } path)
            LocalPage.InstallDirectory.Text = path;
    });

    private void SetExecutable(string path)
    {
        LocalPage.ExecutablePath.Text = path;
        UpdateDefaultDirectory(path);
    }

    private void UpdateDefaultDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == _originalExecutable)
            return;

        var paths = LocalGameScanner.PathComparer;
        bool useNewParent = string.IsNullOrWhiteSpace(LocalPage.InstallDirectory.Text)
            || (paths.Equals(LocalPage.InstallDirectory.Text, _originalDirectory) && (!Directory.Exists(_originalDirectory)
                || paths.Equals(_originalDirectory, Path.GetDirectoryName(_originalExecutable))));
        if (useNewParent)
            LocalPage.InstallDirectory.Text = Path.GetDirectoryName(path.Trim());
    }

    internal async void ChooseWalkthrough(object? sender, RoutedEventArgs e) => await PickAsync(async () =>
    {
        var type = new FilePickerFileType("攻略文件") { Patterns = ["*.txt", "*.md", "*.pdf"] };
        if (await StorageProvider.PickLocalFileAsync("选择本地攻略文件", [type]) is { } path)
            LocalPage.WalkthroughPath.Text = path;
    });

    internal void ClearWalkthrough(object? sender, RoutedEventArgs e) => LocalPage.WalkthroughPath.Text = null;

    internal void ClearMonitor(object? sender, RoutedEventArgs e)
    {
        LocalPage.MonitoredProcess.Text = null;
        LocalPage.ExistingProcess.IsVisible = false;
    }

    private async Task PickAsync(Func<Task> pick)
    {
        try
        {
            await pick();
        }
        catch (Exception error)
        {
            ReportError(error.Message);
        }
    }

    private void ReportError(string message)
    {
        SaveError.Text = message;
        SaveError.IsVisible = true;
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    internal override bool PreventsClosing => _saving;
}

using System;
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

public partial class GameEditorWindow : Window
{
    private readonly Func<GameDraft, Task>? _save;
    private readonly string? _metadataLanguage;
    private readonly string? _originalDirectory;
    private readonly string? _originalExecutable;
    private bool _saving;
    internal bool Saved { get; private set; }

    public GameEditorWindow()
    {
        InitializeComponent();
    }

    public GameEditorWindow(string title, GameDraft initial, bool local, Func<GameDraft, Task> save) : this()
    {
        Title = title;
        _save = save;
        _metadataLanguage = initial.MetadataLanguage;
        _originalDirectory = initial.InstallDirectory;
        _originalExecutable = initial.ExecutablePath;
        GameTitle.Text = initial.Title;
        OriginalTitle.Text = initial.OriginalTitle;
        TranslatedTitle.Text = initial.TranslatedTitle;
        Developer.Text = initial.Developer;
        ReleaseDate.Text = initial.ReleaseDate;
        Rating.Text = initial.Rating?.ToString(CultureInfo.CurrentCulture);
        CoverPath.Text = initial.CoverPath;
        BannerPath.Text = initial.BannerPath;
        LinkLocalGame.IsChecked = local;
        ChooseBundleButton.IsVisible = OperatingSystem.IsMacOS();
        InstallDirectory.Text = initial.InstallDirectory;
        ExecutablePath.Text = initial.ExecutablePath;
        LaunchArguments.Text = initial.LaunchArguments;
        WalkthroughPath.Text = initial.WalkthroughPath;
        MonitoredProcess.Text = initial.MonitoredProcessName;
        ExistingProcess.IsVisible = !string.IsNullOrWhiteSpace(initial.MonitoredProcessName);

        var playState = PlayState.Options.FirstOrDefault(state => state.Id == initial.Status);
        if (playState is null)
        {
            playState = new PlayState(initial.Status, $"已有状态（{initial.Status}）");
            PlayStatus.ItemsSource = new[] { playState }.Concat(PlayState.Options);
        }
        else
        {
            PlayStatus.ItemsSource = PlayState.Options;
        }
        PlayStatus.SelectedItem = playState;
        Opened += (_, _) => GameTitle.Focus();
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
            await _save(ReadForm());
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
        double? rating = null;
        if (!string.IsNullOrWhiteSpace(Rating.Text))
        {
            if (!double.TryParse(Rating.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value))
                throw new ArgumentException("请输入 0 到 10 之间的评分。");
            rating = value;
        }

        bool local = LinkLocalGame.IsChecked == true;
        if (local && string.IsNullOrWhiteSpace(ExecutablePath.Text) && string.IsNullOrWhiteSpace(InstallDirectory.Text))
            throw new ArgumentException("请选择启动文件和游戏目录。");
        if (local)
            UpdateDefaultDirectory(ExecutablePath.Text);

        return new GameDraft(GameTitle.Text ?? "", OriginalTitle.Text, TranslatedTitle.Text, Developer.Text,
            ReleaseDate.Text, rating, CoverPath.Text, BannerPath.Text,
            local ? InstallDirectory.Text : null, local ? ExecutablePath.Text : null,
            local ? LaunchArguments.Text : null, ((PlayState)PlayStatus.SelectedItem!).Id,
            WalkthroughPath.Text, MonitoredProcess.Text, _metadataLanguage);
    }

    private async void ChooseCover(object? sender, RoutedEventArgs e) =>
        await ChooseImageAsync(CoverPath, "选择封面");

    private async void ChooseBanner(object? sender, RoutedEventArgs e) =>
        await ChooseImageAsync(BannerPath, "选择横幅");

    private Task ChooseImageAsync(TextBox field, string title) => PickAsync(async () =>
    {
        if (await PickFileAsync(title, [FilePickerFileTypes.ImageAll]) is { } path)
            field.Text = path;
    });

    private async void ChooseExecutable(object? sender, RoutedEventArgs e) => await PickAsync(async () =>
    {
        var types = new FilePickerFileType("启动文件") { Patterns = ["*.exe", "*.sh", "*.app"] };
        if (await PickFileAsync("选择启动文件", [types, FilePickerFileTypes.All]) is { } path)
            SetExecutable(path);
    });

    private async void ChooseBundle(object? sender, RoutedEventArgs e) => await PickAsync(async () =>
    {
        if (await PickDirectoryAsync("选择 .app 应用") is not { } path)
            return;
        if (!Path.GetExtension(path).Equals(".app", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 .app 应用包。");
        SetExecutable(path);
    });

    private async void ChooseDirectory(object? sender, RoutedEventArgs e) => await PickAsync(async () =>
    {
        if (await PickDirectoryAsync("选择游戏目录") is { } path)
            InstallDirectory.Text = path;
    });

    private void SetExecutable(string path)
    {
        ExecutablePath.Text = path;
        UpdateDefaultDirectory(path);
    }

    private void UpdateDefaultDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == _originalExecutable)
            return;

        var paths = LocalGameScanner.PathComparer;
        bool useNewParent = string.IsNullOrWhiteSpace(InstallDirectory.Text)
            || (paths.Equals(InstallDirectory.Text, _originalDirectory) && (!Directory.Exists(_originalDirectory)
                || paths.Equals(_originalDirectory, Path.GetDirectoryName(_originalExecutable))));
        if (useNewParent)
            InstallDirectory.Text = Path.GetDirectoryName(path.Trim());
    }

    private async void ChooseWalkthrough(object? sender, RoutedEventArgs e) => await PickAsync(async () =>
    {
        var type = new FilePickerFileType("攻略文件") { Patterns = ["*.txt", "*.md", "*.pdf"] };
        if (await PickFileAsync("选择本地攻略文件", [type]) is { } path)
            WalkthroughPath.Text = path;
    });

    private void ClearWalkthrough(object? sender, RoutedEventArgs e) => WalkthroughPath.Text = null;

    private void ClearMonitor(object? sender, RoutedEventArgs e)
    {
        MonitoredProcess.Text = null;
        ExistingProcess.IsVisible = false;
    }

    private async Task<string?> PickFileAsync(string title, FilePickerFileType[] fileTypes)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = fileTypes });
        return files.Count == 0 ? null : files[0].TryGetLocalPath() ?? throw new ArgumentException("请选择本地文件。");
    }

    private async Task<string?> PickDirectoryAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath() ?? throw new ArgumentException("请选择本地目录。");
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

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_saving)
            e.Cancel = true;
        base.OnClosing(e);
    }
}

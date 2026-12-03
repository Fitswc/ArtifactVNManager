using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.ViewModels;

namespace ArtifactVNManager.Views;

public partial class AddGameWindow
{
    private readonly BatchOpeningVideoRow[]? _batchOpeningGames;
    private BatchOpeningVideoRow? _activeBatchOpeningGame;

    internal IReadOnlyDictionary<string, OpeningVideoChoice>? BatchOpeningVideoChoices { get; private set; }

    internal AddGameWindow(MainViewModel library, IReadOnlyList<BatchMatchRow> games) : this()
    {
        _library = library;
        _batchOpeningGames = games.Select(game => new BatchOpeningVideoRow(game)).ToArray();
        Title = "批量选择片头视频";
        CancelButton.Content = "返回匹配";
        OpeningVideoResults.AddHandler(InputElement.KeyDownEvent, UseBatchOpeningVideoOnEnter, RoutingStrategies.Tunnel);
        library.PropertyChanged += OnLibraryPropertyChanged;
    }

    private void ShowBatchOpeningVideos()
    {
        ShowStep(search: true);
        BatchOpeningRail.IsVisible = BatchOpeningGameTitle.IsVisible = BatchSaveOpeningVideosButton.IsVisible = true;
        SkipOpeningVideoButton.Content = "跳过此游戏";
        OpeningVideoResults.Columns.OfType<DataGridTemplateColumn>().Single().IsVisible = true;
        BatchOpeningGameList.ItemsSource = _batchOpeningGames;
        UpdateBatchOpeningSummary();
        BatchOpeningGameList.SelectedIndex = 0;
        BatchOpeningGameList.Focus();
    }

    private void SelectBatchOpeningGame(object? sender, SelectionChangedEventArgs e)
    {
        if (_closed || !ReferenceEquals(e.Source, BatchOpeningGameList)
            || BatchOpeningGameList.SelectedItem is not BatchOpeningVideoRow row || row == _activeBatchOpeningGame)
            return;

        if (_activeBatchOpeningGame is { } previous)
        {
            var videos = (OpeningVideoResults.ItemsSource as OpeningVideoCandidate[])?.Select(candidate => candidate.Video);
            previous.Search = new BatchOpeningVideoSearch(OpeningVideoSourcePicker.SelectedIndex,
                OpeningVideoQuery.Text ?? "", videos?.ToArray(),
                (OpeningVideoResults.SelectedItem as OpeningVideoCandidate)?.Video,
                _openingVideoSearch is null && _steamTrailerCheck is null ? OpeningVideoStatus.Text : null,
                _blockedBilibiliQuery);
        }

        _activeBatchOpeningGame = row;
        BatchOpeningGameTitle.Text = row.Title;
        _ = EnterOpeningVideoStepAsync(row.Metadata, row);
    }

    private void SetBatchOpeningVideoChoice(OpeningVideoChoice? choice, bool skip = false)
    {
        if (_activeBatchOpeningGame is not { } row || _batchOpeningGames is not { } games)
            return;

        row.Decide(choice, skip);
        if (OpeningVideoResults.ItemsSource is OpeningVideoCandidate[] candidates)
            foreach (var candidate in candidates)
                candidate.IsChosen = candidate.Video == choice?.Video;
        SteamOpeningVideoCheckBox.IsChecked = choice?.Steam is not null;
        UpdateBatchOpeningSummary();
        if (!skip)
            return;

        int next = Array.FindIndex(games, BatchOpeningGameList.SelectedIndex + 1, game => game.IsPending);
        if (next < 0)
            next = Array.FindIndex(games, game => game.IsPending);
        if (next >= 0)
            BatchOpeningGameList.SelectedIndex = next;
    }

    private void ToggleBatchOpeningVideo(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: OpeningVideoCandidate candidate })
            ToggleBatchOpeningVideoCandidate(candidate);
    }

    private void ToggleBatchOpeningVideoCandidate(OpeningVideoCandidate candidate)
    {
        if (_activeBatchOpeningGame is not { } row
            || OpeningVideoResults.ItemsSource is not OpeningVideoCandidate[] candidates || !candidates.Contains(candidate))
            return;

        OpeningVideoResults.SelectedItem = candidate;
        SetBatchOpeningVideoChoice(row.Choice?.Video == candidate.Video
            ? null : new OpeningVideoChoice(row.Metadata, Video: candidate.Video));
    }

    private void ToggleSteamOpeningVideo(object? sender, RoutedEventArgs e)
    {
        if (_activeBatchOpeningGame is { } row && _steamTrailer is { } trailer && SteamOpeningVideoCheckBox.IsVisible)
            SetBatchOpeningVideoChoice(row.Choice?.Steam is not null ? null : new OpeningVideoChoice(row.Metadata, Steam: trailer));
    }

    private void UpdateBatchOpeningSummary()
    {
        if (_batchOpeningGames is not { } games)
            return;

        int chosen = games.Count(game => game.Choice is not null);
        int skipped = games.Count(game => game.IsSkipped);
        int pending = games.Length - chosen - skipped;
        StepNumber.Text = $"已选 {chosen} · 已跳过 {skipped} · 待选 {pending}";
        BatchSaveOpeningVideosButton.Content = pending > 0 ? "保存并跳过未选" : "保存并添加";
    }

    private void SaveBatchOpeningVideos(object? sender, RoutedEventArgs e)
    {
        if (_batchOpeningGames is not { } games || _library?.HomeOpeningVideoEnabled != true)
            return;

        var choices = new Dictionary<string, OpeningVideoChoice>(LocalGameScanner.PathComparer);
        foreach (var game in games)
            if (game.Choice is { } choice)
                choices[game.ExecutablePath] = choice;
        BatchOpeningVideoChoices = choices;
        Close();
    }

    private void ResizeOpeningVideoPreview(object? sender, SizeChangedEventArgs e)
    {
        if (_batchOpeningGames is not null)
            OpeningVideoPreview.IsVisible = e.NewSize.Width >= 940;
    }

    private void UseBatchOpeningVideoOnEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || OpeningVideoResults.SelectedItem is not OpeningVideoCandidate candidate)
            return;

        e.Handled = true;
        ToggleBatchOpeningVideoCandidate(candidate);
    }
}

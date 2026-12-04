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
        OpeningVideoStep.OpeningVideoResults.AddHandler(InputElement.KeyDownEvent, UseBatchOpeningVideoOnEnter, RoutingStrategies.Tunnel);
        library.PropertyChanged += OnLibraryPropertyChanged;
    }

    private void ShowBatchOpeningVideos()
    {
        ShowStep(search: true);
        OpeningVideoStep.BatchOpeningRail.IsVisible = OpeningVideoStep.BatchOpeningGameTitle.IsVisible = BatchSaveOpeningVideosButton.IsVisible = true;
        SkipOpeningVideoButton.Content = "跳过此游戏";
        OpeningVideoStep.OpeningVideoResults.Columns.OfType<DataGridTemplateColumn>().Single().IsVisible = true;
        OpeningVideoStep.BatchOpeningGameList.ItemsSource = _batchOpeningGames;
        UpdateBatchOpeningSummary();
        OpeningVideoStep.BatchOpeningGameList.SelectedIndex = 0;
        OpeningVideoStep.BatchOpeningGameList.Focus();
    }

    internal void SelectBatchOpeningGame(object? sender, SelectionChangedEventArgs e)
    {
        if (_closed || !ReferenceEquals(e.Source, OpeningVideoStep.BatchOpeningGameList)
            || OpeningVideoStep.BatchOpeningGameList.SelectedItem is not BatchOpeningVideoRow row || row == _activeBatchOpeningGame)
            return;

        if (_activeBatchOpeningGame is { } previous)
        {
            var videos = (OpeningVideoStep.OpeningVideoResults.ItemsSource as OpeningVideoCandidate[])?.Select(candidate => candidate.Video);
            previous.Search = new BatchOpeningVideoSearch(OpeningVideoStep.OpeningVideoSourcePicker.SelectedIndex,
                OpeningVideoStep.OpeningVideoQuery.Text ?? "", videos?.ToArray(),
                (OpeningVideoStep.OpeningVideoResults.SelectedItem as OpeningVideoCandidate)?.Video,
                _openingVideoSearch is null && _steamTrailerCheck is null ? OpeningVideoStep.OpeningVideoStatus.Text : null,
                _blockedBilibiliQuery);
        }

        _activeBatchOpeningGame = row;
        OpeningVideoStep.BatchOpeningGameTitle.Text = row.Title;
        _ = EnterOpeningVideoStepAsync(row.Metadata, row);
    }

    private void SetBatchOpeningVideoChoice(OpeningVideoChoice? choice, bool skip = false)
    {
        if (_activeBatchOpeningGame is not { } row || _batchOpeningGames is not { } games)
            return;

        row.Decide(choice, skip);
        if (OpeningVideoStep.OpeningVideoResults.ItemsSource is OpeningVideoCandidate[] candidates)
            foreach (var candidate in candidates)
                candidate.IsChosen = candidate.Video == choice?.Video;
        OpeningVideoStep.SteamOpeningVideoCheckBox.IsChecked = choice?.Steam is not null;
        UpdateBatchOpeningSummary();
        if (!skip)
            return;

        int next = Array.FindIndex(games, OpeningVideoStep.BatchOpeningGameList.SelectedIndex + 1, game => game.IsPending);
        if (next < 0)
            next = Array.FindIndex(games, game => game.IsPending);
        if (next >= 0)
            OpeningVideoStep.BatchOpeningGameList.SelectedIndex = next;
    }

    internal void ToggleBatchOpeningVideo(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: OpeningVideoCandidate candidate })
            ToggleBatchOpeningVideoCandidate(candidate);
    }

    private void ToggleBatchOpeningVideoCandidate(OpeningVideoCandidate candidate)
    {
        if (_activeBatchOpeningGame is not { } row
            || OpeningVideoStep.OpeningVideoResults.ItemsSource is not OpeningVideoCandidate[] candidates || !candidates.Contains(candidate))
            return;

        OpeningVideoStep.OpeningVideoResults.SelectedItem = candidate;
        SetBatchOpeningVideoChoice(row.Choice?.Video == candidate.Video
            ? null : new OpeningVideoChoice(row.Metadata, Video: candidate.Video));
    }

    internal void ToggleSteamOpeningVideo(object? sender, RoutedEventArgs e)
    {
        if (_activeBatchOpeningGame is { } row && _steamTrailer is { } trailer && OpeningVideoStep.SteamOpeningVideoCheckBox.IsVisible)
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

    internal void ResizeOpeningVideoPreview(object? sender, SizeChangedEventArgs e)
    {
        if (_batchOpeningGames is not null)
            OpeningVideoStep.OpeningVideoPreview.IsVisible = e.NewSize.Width >= 940;
    }

    private void UseBatchOpeningVideoOnEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || OpeningVideoStep.OpeningVideoResults.SelectedItem is not OpeningVideoCandidate candidate)
            return;

        e.Handled = true;
        ToggleBatchOpeningVideoCandidate(candidate);
    }
}

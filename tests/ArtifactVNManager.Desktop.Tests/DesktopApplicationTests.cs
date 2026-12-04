using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ArtifactVNManager.Core.Library;
using ArtifactVNManager.ViewModels;
using ArtifactVNManager.Views;
using Microsoft.Data.Sqlite;
using Xunit;
using static ArtifactVNManager.Desktop.Tests.TestDesktop;

namespace ArtifactVNManager.Desktop.Tests;

[Collection("Avalonia desktop")]
public sealed class DesktopApplicationTests
{
    [Fact]
    public Task HomeShowsEmptyMediaAndManualImportCreatesTheFirstGame() => RunAsync(async desktop =>
    {
        await desktop.Model.ToggleHomeOpeningVideoCommand.ExecuteAsync(null);
        var home = Assert.Single(desktop.Window.GetVisualDescendants().OfType<HomeView>());
        var prompt = Assert.Single(home.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == MainViewModel.LibraryEmptyDescription);
        Assert.True(prompt.IsEffectivelyVisible);
        Assert.Null(desktop.Model.SelectedGame);

        var wizard = await OpenAddGameAsync(desktop);
        var path = Control<TextBox>(wizard, "GamePath");
        Assert.True(path.IsEffectivelyEnabled);
        CheckNotLocal(wizard);
        Assert.False(path.IsEffectivelyEnabled);
        Click(Control<Button>(wizard, "NextButton"));

        Control<TextBox>(wizard, "SearchTitle").Text = "第一款游戏";
        var manual = Control<Button>(wizard, "ManualButton");
        await desktop.WaitUntilAsync(() => manual.IsEnabled, "manual import action");
        Click(manual);
        await desktop.WaitUntilAsync(() => !wizard.IsVisible && desktop.Model.LibraryGames.Count == 1, "manual import");

        var saved = Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
        Assert.Equal("第一款游戏", saved.Title);
        Assert.DoesNotContain(desktop.Model.Notifications, notification => notification.Severity == NotificationSeverity.Error);
        Assert.Null(saved.ExecutablePath);
        Assert.Equal("not_installed", saved.LocalStatus);
        desktop.Model.SelectedPage = desktop.Model.Pages.Single(page => page.Id == "home");
        Assert.Equal(saved.Id, desktop.Model.SelectedGame?.Game.Id);
        await desktop.WaitUntilAsync(() => !prompt.IsEffectivelyVisible, "home media after adding a game");
    });

    [Fact]
    public Task ManuallyRemovedOpeningVideoFallsBackToPosterAndCanBeSelectedAgain() => RunAsync(async desktop =>
    {
        var home = Assert.Single(desktop.Window.GetVisualDescendants().OfType<HomeView>());
        var game = Assert.Single(desktop.Model.LibraryGames, item => item.Title == "原游戏");
        var other = Assert.Single(desktop.Model.LibraryGames, item => item.Title == "其他游戏");
        await desktop.OpenLibraryAsync();
        desktop.Model.SelectedGame = other;
        string source = desktop.CreateFile("opening.mp4");
        File.WriteAllBytes(source, [1, 2, 3]);
        Assert.True(desktop.Games.TryStoreOpeningVideo(game.Game.Id, source));
        desktop.Model.SelectedGame = game;
        string video = Assert.IsType<string>(desktop.Model.HomeOpeningVideoPath);

        Assert.False(home.IsAttachedToVisualTree());
        // Finish the watcher's initial check before deleting the file.
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        Assert.Empty(desktop.Model.Notifications);
        File.Delete(video);
        await desktop.WaitUntilAsync(() => desktop.Model.ShowsWarningBadge, "OP deletion notification without playback");
        var warning = Assert.Single(desktop.Model.Notifications);
        Assert.Equal(NotificationSeverity.Warning, warning.Severity);
        Assert.Equal($"《{game.Title}》的 OP 视频文件已移动或删除。", warning.Message);
        var badge = Control<Border>(desktop.Window, "NotificationSeverityBadge");
        Assert.True(badge.IsEffectivelyVisible);
        Assert.Contains("warning", badge.Classes);

        Assert.Null(desktop.Model.HomeOpeningVideoPath);
        Assert.False(desktop.Model.HasHomeVideo);
        desktop.Model.SelectedPage = desktop.Model.Pages.Single(page => page.Id == "home");
        Assert.True(Control<Border>(home, "Poster").IsEffectivelyVisible);
        Assert.False(Control<Border>(home, "VideoBackdrop").IsVisible);

        var menu = await OpenGameMenuAsync(desktop, game.Title);
        var search = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "搜索游戏信息"));
        search.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        var dialog = await desktop.DialogAsync<AddGameWindow>();
        var results = Control<ListBox>(dialog, "SearchResults");
        await desktop.WaitUntilAsync(() => results.Items.Count == 1 && results.IsEnabled, "metadata results");
        results.SelectedIndex = 0;
        var apply = Control<Button>(dialog, "AddButton");
        await desktop.WaitUntilAsync(() => apply.IsEnabled, "apply metadata action");
        Click(apply);
        Assert.True(Control<Button>(dialog, "SkipOpeningVideoButton").IsVisible);
        Assert.Equal(game.Title, desktop.Games.ReadForEdit(game.Game.Id).Title);
        dialog.Close();
    }, seed: desktop =>
    {
        desktop.Games.Add(new GameDraft("其他游戏"));
        desktop.Games.AddScrapedGame(new GameDraft("原游戏"), new ScrapedGame("vndb", "v17", "原游戏"));
    }, reply: async (request, token) =>
    {
        Assert.Equal("/kana/vn", request.RequestUri?.AbsolutePath);
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        return payload.RootElement.GetProperty("filters")[0].GetString() == "search"
            ? Json("""{"results":[{"id":"v17","title":"原游戏"}]}""")
            : Json("""{"results":[]}""");
    });

    [Fact]
    public Task HomeArrowsWrapAndKeepTheCoverSelectionInSync() => RunAsync(async desktop =>
    {
        var home = Assert.Single(desktop.Window.GetVisualDescendants().OfType<HomeView>());
        var covers = Assert.Single(home.GetVisualDescendants().OfType<ListBox>(),
            list => AutomationProperties.GetName(list) == "游戏封面");
        await desktop.WaitUntilAsync(() => covers.SelectedIndex == 0, "first featured game");
        var initial = desktop.Model.SelectedGame;

        Click(Control<Button>(home, "PreviousGameButton"));
        await desktop.WaitUntilAsync(() => covers.SelectedIndex == 2, "previous wraps to the last game");
        Assert.Equal(desktop.Model.LibraryGames[2].Game.Id, desktop.Model.SelectedGame?.Game.Id);

        Click(Control<Button>(home, "NextGameButton"));
        await desktop.WaitUntilAsync(() => covers.SelectedIndex == 0, "next wraps to the first game");
        Assert.Same(initial, desktop.Model.SelectedGame);

        covers.SelectedIndex = 1;
        Assert.Equal(desktop.Model.LibraryGames[1].Game.Id, desktop.Model.SelectedGame?.Game.Id);
    }, seed: desktop =>
    {
        desktop.Games.Add(new GameDraft("甲"));
        desktop.Games.Add(new GameDraft("乙"));
        desktop.Games.Add(new GameDraft("丙"));
    });

    [Fact]
    public Task HomeDetailsOpensTheFeaturedGameInTheLibraryAndReturnsToHome() => RunAsync(async desktop =>
    {
        var home = Assert.Single(desktop.Window.GetVisualDescendants().OfType<HomeView>());
        Click(Control<Button>(home, "NextGameButton"));
        var featured = Assert.IsType<GameCard>(desktop.Model.SelectedGame);
        desktop.Model.SearchText = "筛选不到";
        Assert.Empty(desktop.Model.DisplayedGames);

        var detailsButton = Assert.Single(home.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "查看详情"));
        Click(detailsButton);

        var host = Control<ContentControl>(desktop.Window, "PageContentHost");
        await desktop.WaitUntilAsync(() => host.GetVisualDescendants().OfType<GameDetailsView>().Any(), "featured game details");
        var page = Assert.Single(host.GetVisualDescendants().OfType<GameDetailsView>());
        var navigation = Assert.Single(desktop.Window.GetVisualDescendants().OfType<ListBox>(),
            list => AutomationProperties.GetName(list) == "主导航");
        Assert.Equal("游戏库", desktop.Model.SelectedPage?.Title);
        Assert.Same(desktop.Model.SelectedPage, navigation.SelectedItem);
        Assert.Equal(featured.Title, Control<SelectableTextBlock>(page, "DetailTitle").Text);
        Assert.False(home.IsAttachedToVisualTree());

        var back = Control<Button>(page, "BackToLibrary");
        Assert.Equal("返回主页", AutomationProperties.GetName(back));
        Click(back);

        await desktop.WaitUntilAsync(() => home.IsAttachedToVisualTree() && !page.IsAttachedToVisualTree(), "return to home");
        Assert.Equal("主页", desktop.Model.SelectedPage?.Title);
        Assert.Same(desktop.Model.SelectedPage, navigation.SelectedItem);
        Assert.Same(featured, desktop.Model.SelectedGame);
        Assert.Equal("筛选不到", desktop.Model.SearchText);
    }, seed: desktop =>
    {
        desktop.Games.Add(new GameDraft("甲"));
        desktop.Games.Add(new GameDraft("乙"));
    });

    [Fact]
    public Task HomeSwitchKeepsCoversInTheShelfWhenNoBackgroundIsAvailable() => RunAsync(async desktop =>
    {
        var home = Assert.Single(desktop.Window.GetVisualDescendants().OfType<HomeView>());
        var featured = Assert.Single(home.GetVisualDescendants().OfType<LocalArtwork>(), artwork => artwork.PreviewDecodeWidth > 0);
        var target = Assert.Single(desktop.Model.LibraryGames, card => card != desktop.Model.SelectedGame);
        await desktop.WaitUntilAsync(() => home.GetVisualDescendants().OfType<LocalArtwork>()
                .Any(artwork => artwork.CacheThumbnail && artwork.FilePath == target.CoverPath && artwork.Source is Bitmap),
            "the other game's cover is visible in the shelf");
        Assert.Null(featured.FilePath);
        Assert.Null(featured.Source);
        desktop.Model.SelectedGame = target;
        Assert.Null(featured.FilePath);
        Assert.Null(featured.Source);
    }, seed: desktop =>
    {
        var bytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAEUlEQVR4nGP4z8DA8B+MEBQAQdMF+08zgXEAAAAASUVORK5CYII=");
        foreach (string title in new[] { "甲", "乙" })
        {
            string path = desktop.CreateFile(title + ".png");
            File.WriteAllBytes(path, bytes);
            desktop.Games.Add(new GameDraft(title, CoverPath: path));
        }
    });

    [Fact]
    public Task PlayStatusUpdatesTheCardAndKeepsOtherContainersWhenFiltered() => RunAsync(async desktop =>
    {
        var model = desktop.Model;
        await desktop.OpenLibraryAsync();
        model.ShowLibraryPlayStatus = true;
        var grid = Control<ListBox>(desktop.Window, "LibraryGrid");
        var changed = Assert.Single(model.LibraryGames, card => card.Title == "更改状态");
        var other = Assert.Single(model.LibraryGames, card => card.Title == "保留卡片");
        var displayed = model.DisplayedGames;
        model.SelectedLibraryGame = other;

        ListBoxItem? Container(GameCard card) => grid.GetVisualDescendants().OfType<ListBoxItem>()
            .SingleOrDefault(item => item.DataContext == card);

        await desktop.WaitUntilAsync(() => Container(changed) is not null && Container(other) is not null, "library cards");
        var changedContainer = Assert.IsType<ListBoxItem>(Container(changed));
        var otherContainer = Assert.IsType<ListBoxItem>(Container(other));
        await model.SetGamePlayStatusAsync(changed.Game.Id, "playing");
        await desktop.WaitUntilAsync(() => changedContainer.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Text == "在玩"), "updated play status label");

        Assert.Same(displayed, model.DisplayedGames);
        Assert.Same(changedContainer, Container(changed));
        Assert.Same(otherContainer, Container(other));
        Assert.Equal("playing", desktop.Games.ReadForEdit(changed.Game.Id).Status);

        model.SetLibraryDetailsFilter("playing", null, null);
        await desktop.WaitUntilAsync(() => Container(changed) is not null && grid.Items.Count == 1, "status filter");
        changedContainer = Assert.IsType<ListBoxItem>(Container(changed));
        await model.SetGamePlayStatusAsync(other.Game.Id, "playing");
        await desktop.WaitUntilAsync(() => Container(other) is not null, "newly matching card");
        Assert.Same(changedContainer, Container(changed));
        await model.SetGamePlayStatusAsync(other.Game.Id, "completed");
        Assert.Single(model.DisplayedGames);
        Assert.Same(changedContainer, Container(changed));
    }, seed: desktop =>
    {
        desktop.Games.Add(new GameDraft("保留卡片"));
        desktop.Games.Add(new GameDraft("更改状态"));
    });

    [Fact]
    public Task BatchSelectionResetsAfterRemovingEveryGame() => RunAsync(async desktop =>
    {
        await desktop.OpenLibraryAsync();
        var grid = Control<ListBox>(desktop.Window, "LibraryGrid");
        var count = Control<TextBlock>(desktop.Window, "LibraryBatchCount");
        var edit = Control<Button>(desktop.Window, "LibraryBatchEdit");
        var remove = Control<Button>(desktop.Window, "LibraryBatchRemove");
        var batch = Control<StackPanel>(desktop.Window, "LibraryBatchActions");
        var flyout = Assert.IsType<MenuFlyout>(desktop.Action("更多操作").Flyout);
        var manage = Assert.Single(flyout.Items.OfType<MenuItem>(), item => Equals(item.Header, "批量管理"));

        manage.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        grid.SelectAll();
        Assert.Equal("已选 3 项", count.Text);
        desktop.Model.OpenSettingsCommand.Execute(null);
        await desktop.WaitUntilAsync(() => !grid.IsAttachedToVisualTree(), "settings replaces the library");
        await desktop.OpenLibraryAsync();
        Assert.Same(grid, Control<ListBox>(desktop.Window, "LibraryGrid"));
        Assert.True(batch.IsEffectivelyVisible);
        Assert.Equal(SelectionMode.Multiple | SelectionMode.Toggle, grid.SelectionMode);
        Assert.Equal("已选 3 项", count.Text);
        Click(remove);
        Window? dialog = null;
        await desktop.WaitUntilAsync(() => (dialog = desktop.Window.OwnedWindows
            .SingleOrDefault(window => window.Title == "从库中移除游戏")) is not null, "batch removal confirmation");
        Click(Assert.Single(dialog!.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "从库中移除")));
        await desktop.WaitUntilAsync(() => grid.Items.Count == 0 && !batch.IsEffectivelyVisible,
            "library emptied and batch mode exited after removal");
        Assert.Equal("已选 0 项", count.Text);
        Assert.False(remove.IsEnabled);
        Assert.Equal(SelectionMode.Single, grid.SelectionMode);

        manage.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(batch.IsEffectivelyVisible);
        Assert.Equal("已选 0 项", count.Text);
        Assert.False(edit.IsEnabled);
        Assert.False(remove.IsEnabled);
        Click(Assert.Single(batch.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "完成")));
        Assert.False(batch.IsEffectivelyVisible);
        Assert.Equal(SelectionMode.Single, grid.SelectionMode);
    }, seed: desktop =>
    {
        desktop.Games.Add(new GameDraft("甲"));
        desktop.Games.Add(new GameDraft("乙"));
        desktop.Games.Add(new GameDraft("丙"));
    });

    [Fact]
    public Task SavingGameInformationExitsBatchSelection() => RunAsync(async desktop =>
    {
        await desktop.OpenLibraryAsync();
        var grid = Control<ListBox>(desktop.Window, "LibraryGrid");
        var batch = Control<StackPanel>(desktop.Window, "LibraryBatchActions");
        var edit = Control<Button>(desktop.Window, "LibraryBatchEdit");
        var flyout = Assert.IsType<MenuFlyout>(desktop.Action("更多操作").Flyout);
        var manage = Assert.Single(flyout.Items.OfType<MenuItem>(), item => Equals(item.Header, "批量管理"));
        manage.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        grid.SelectedIndex = 0;

        Click(edit);
        var editor = await desktop.DialogAsync<GameEditorWindow>();
        Click(Control<Button>(editor, "CancelButton"));
        await desktop.WaitUntilAsync(() => !editor.IsVisible, "editor cancelled");
        Assert.True(batch.IsEffectivelyVisible);
        Assert.Single(grid.SelectedItems!);

        Click(edit);
        editor = await desktop.DialogAsync<GameEditorWindow>();
        Control<TextBox>(editor, "GameTitle").Text = "已修改";
        Click(Control<Button>(editor, "SaveButton"));
        await desktop.WaitUntilAsync(() => !batch.IsEffectivelyVisible
            && grid.Items[0] is GameCard { Title: "已修改" }, "saved game and batch mode exited");
        Assert.Same(grid.Items[0], Assert.Single(grid.SelectedItems!));
        Assert.Equal(SelectionMode.Single, grid.SelectionMode);
    }, seed: desktop => desktop.Games.Add(new GameDraft("待修改")));

    [Fact]
    public Task DetailsShowsCharacterPortraitsWithThemeAwareCaptions() => RunAsync(async desktop =>
    {
        var game = Assert.Single(desktop.Model.LibraryGames);
        // 详情页只读本地图：先下载头像并把它记录进 metadata，再验证卡片渲染。
        using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(desktop.Cancellation))
        using (var portrait_img = await desktop.Model.LoadCharacterPortraitAsync(game.Game.Id,
                   new Uri("https://cdn.ymgal.games/character.webp"), 0, cancellation))
            Assert.NotNull(portrait_img);
        desktop.Games.SaveCharacterPortraitPaths(game.Game.Id, new Dictionary<Uri, string>
        {
            [new Uri("https://cdn.ymgal.games/character.webp")] =
                Assert.Single(Directory.GetFiles(desktop.Games.CharacterPortraitDirectory(game.Game.Id)))
        });
        await desktop.Model.OpenGameDetailsAsync(game, _ => Task.CompletedTask, _ => Task.CompletedTask);
        var host = Control<ContentControl>(desktop.Window, "PageContentHost");
        await desktop.WaitUntilAsync(() => host.GetVisualDescendants().OfType<GameDetailsView>().Any(), "game details page");
        var page = Assert.Single(host.GetVisualDescendants().OfType<GameDetailsView>());
        var tags = Control<Expander>(page, "DetailTagsExpander");
        Assert.True(tags.IsEffectivelyVisible);
        Assert.False(tags.IsExpanded);
        var tagHeader = Assert.Single(tags.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>());
        Assert.All(tagHeader.GetVisualDescendants().OfType<Border>(), border => Assert.Equal(default, border.BorderThickness));
        tags.IsExpanded = true;
        Assert.Equal(new[] { "剧情", "Drama" }, Control<ItemsControl>(page, "DetailTags").Items.OfType<string>());
        tags.IsExpanded = false;
        var section = Control<StackPanel>(page, "CharacterSection");
        var cards = Control<ItemsControl>(page, "CharacterCards");
        await desktop.WaitUntilAsync(() => section.IsEffectivelyVisible && cards.Items.Count == 2
            && cards.GetVisualDescendants().OfType<RemoteArtworkThumbnail>().Any(image => image.Source is Bitmap),
            "two character cards with a decoded portrait");

        var portrait = Assert.Single(cards.GetVisualDescendants().OfType<RemoteArtworkThumbnail>(), image => image.Source is Bitmap);
        var name = Assert.Single(cards.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "角色甲");
        var voice = Assert.Single(cards.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "声优甲");
        Assert.True(portrait.TranslatePoint(default, cards)!.Value.Y < name.TranslatePoint(default, cards)!.Value.Y);
        Assert.True(name.TranslatePoint(default, cards)!.Value.Y < voice.TranslatePoint(default, cards)!.Value.Y);
        var card = name.GetVisualAncestors().OfType<Border>().First();
        var palettes = new[]
        {
            (ThemeVariant.Dark, "#232C3A", "#F6F8FC", "#C9D2DE"),
            (ThemeVariant.Light, "#FAFBFD", "#000000", "#4A5566")
        };
        foreach (var (theme, background, nameColor, voiceColor) in palettes)
        {
            desktop.Model.Theme = theme;
            await desktop.WaitUntilAsync(() => page.ActualThemeVariant == theme, "details theme");
            Assert.Equal(Color.Parse(background), Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color);
            Assert.Equal(Color.Parse(nameColor), Assert.IsAssignableFrom<ISolidColorBrush>(name.Foreground).Color);
            Assert.Equal(Color.Parse(voiceColor), Assert.IsAssignableFrom<ISolidColorBrush>(voice.Foreground).Color);
        }
        Assert.Contains(cards.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "暂无图片" && text.IsEffectivelyVisible);
        Assert.DoesNotContain("角色甲", Control<SelectableTextBlock>(page, "DetailDescription").Text);
    }, seed: desktop =>
    {
        var details = new ScrapedGameDetails(Tags: ["Drama", "剧情"], Characters:
        [
            new GameCharacter("角色甲", "声优甲", Image: new Uri("https://cdn.ymgal.games/character.webp")),
            new GameCharacter("角色乙", null)
        ]);
        desktop.Games.AddScrapedGame(new GameDraft("角色页面"), new ScrapedGame("ymgal", "44", "角色页面",
            Description: "简介", Details: details));
    }, reply: (request, _) =>
    {
        Assert.Equal(new Uri("https://cdn.ymgal.games/character.webp"), request.RequestUri);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Convert.FromBase64String(
                "UklGRjoAAABXRUJQVlA4IC4AAADQAQCdASoEAAYAAUAmJaACdLoB+AADsAD+771X/sHf0rH0rH7JH/zYEDND50AA"))
        });
    });

    [Fact]
    public Task DetailsShowsRatingSourcesOnHoverAndEstimatedPlaytimeInHeader() => RunAsync(async desktop =>
    {
        var game = Assert.Single(desktop.Model.LibraryGames);
        await desktop.Model.OpenGameDetailsAsync(game, _ => Task.CompletedTask, _ => Task.CompletedTask);
        var host = Control<ContentControl>(desktop.Window, "PageContentHost");
        await desktop.WaitUntilAsync(() => host.GetVisualDescendants().OfType<GameDetailsView>().Any(), "game details page");
        var page = Assert.Single(host.GetVisualDescendants().OfType<GameDetailsView>());
        var rating = Control<StackPanel>(page, "DetailRating");
        var estimate = Control<TextBlock>(page, "DetailEstimatedPlaytime");

        await desktop.WaitUntilAsync(() => estimate.IsEffectivelyVisible && rating.Bounds.Width > 0, "rating and estimate");
        Assert.Same(rating.Parent, estimate.Parent);
        Assert.Equal("预计时长 10 小时", estimate.Text);
        Assert.Equal("测试游戏简介", Control<SelectableTextBlock>(page, "DetailDescription").Text);
        Assert.Equal("VNDB 8 · Bangumi 7 · 月幕 Gal 9", ToolTip.GetTip(rating));

        var pointer = rating.TranslatePoint(new Point(7, rating.Bounds.Height / 2), desktop.Window);
        desktop.Window.MouseMove(Assert.IsType<Point>(pointer));
        await desktop.WaitUntilAsync(() => ToolTip.GetIsOpen(rating), "rating sources tooltip");
    }, seed: desktop => desktop.Games.AddScrapedGame(new GameDraft("测试游戏", Rating: 8),
        new ScrapedGame("bangumi", "44", "测试游戏", Rating: 8, Description: "测试游戏简介",
            Details: new ScrapedGameDetails(LengthMinutes: 600, VndbRating: 8, BangumiRating: 7, YmgalRating: 9))));

    [Fact]
    public Task GameDetailsFillsTheLibraryPaneAndShowsMetadata() => RunAsync(async desktop =>
        {
            await desktop.OpenLibraryAsync();
            // 详情页不再自动补图：先手动下载一次图库，再验证背景铺满布局。
            var seeded = Assert.Single(desktop.Model.LibraryGames);
            await desktop.Model.ReadVndbArtworkAsync(seeded.Game.Id, "v17", seeded.Title);
            desktop.Model.SearchText = "朝露";
            var library = Control<ListBox>(desktop.Window, "LibraryGrid");
            library.SelectedIndex = 0;
            library.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

            var host = Control<ContentControl>(desktop.Window, "PageContentHost");
            GameDetailsView? details = null;
            await desktop.WaitUntilAsync(() => (details = host.GetVisualDescendants().OfType<GameDetailsView>().SingleOrDefault()) is not null,
                "game details page");
            var page = Assert.IsType<GameDetailsView>(details);
            Assert.False(library.IsAttachedToVisualTree());
            Assert.Equal(1, Grid.GetColumn(host));
            var title = Control<SelectableTextBlock>(page, "DetailTitle");
            Assert.Equal("朝露", title.Text);
            var hero = Control<Grid>(page, "DetailHero");
            var scroll = Control<ScrollViewer>(page, "DetailScroll");
            var backdrop = Control<Image>(page, "DetailBackdrop");
            await desktop.WaitUntilAsync(() => backdrop is { Source: Bitmap, Bounds.Width: > 0 }
                && Math.Abs(backdrop.Bounds.Width - hero.Bounds.Width) < 1
                && Math.Abs(backdrop.Bounds.Height - scroll.Bounds.Height) < 1, "scraped details backdrop filling the viewport");
            var game = Assert.Single(desktop.Model.LibraryGames);
            var artwork = await desktop.Model.ReadVndbArtworkAsync(game.Game.Id, "v17", game.Title);
            Assert.Equal(2, artwork.Images.Length);
            Assert.StartsWith("landscape-", Path.GetFileName(artwork.Home));
            Assert.Equal(artwork.Home, (await desktop.Model.ReadVndbArtworkAsync(game.Game.Id, "v17", game.Title)).Home);
            var titleOrigin = title.TranslatePoint(default, page)!.Value;
            Assert.True(titleOrigin.X >= 300, $"the title sits beside the poster column, was {titleOrigin.X}");
            Assert.InRange(titleOrigin.Y, 0, scroll.Bounds.Height * 0.25);
            Assert.False(Assert.IsType<Canvas>(backdrop.Parent?.Parent).IsHitTestVisible);
            Assert.Contains(desktop.Window.GetVisualDescendants().OfType<ListBox>(),
                control => control.IsEffectivelyVisible && AutomationProperties.GetName(control) == "主导航");
            Click(Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "显示原名")));
            Assert.Equal("Daybreak", title.Text);

            desktop.Window.Width = desktop.Window.MinWidth;
            foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
            {
                desktop.Model.Theme = theme;
                await desktop.WaitUntilAsync(() => page.ActualThemeVariant == theme && host.Bounds.Width > 0
                    && Math.Abs(host.Bounds.Width - page.Bounds.Width) < 1, "full-width details at minimum window size");
            }
            var description = Control<SelectableTextBlock>(page, "DetailDescription");
            await desktop.WaitUntilAsync(() => description.Text == "测试游戏简介", "stored description");
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(), box => AutomationProperties.GetName(box) == "游戏笔记");

            var back = Control<Button>(page, "BackToLibrary");
            Assert.Equal("返回游戏库", AutomationProperties.GetName(back));
            Click(back);
            await desktop.WaitUntilAsync(library.IsAttachedToVisualTree, "return to the existing library");
            Assert.Equal("朝露", desktop.Model.SearchText);
        }, seed: desktop => desktop.Games.Add(new GameDraft("朝露", OriginalTitle: "Daybreak"),
            new VndbGame("v17", "朝露", "Daybreak", null, null, null, null, "测试游戏简介")),
        reply: async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                if (request.RequestUri?.AbsolutePath == "/kana/release")
                    return Json("""{"results":[],"more":false}""");
                Assert.Equal("https://api.vndb.org/kana/vn", request.RequestUri?.AbsoluteUri);
                using var query = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("v17", query.RootElement.GetProperty("filters")[2].GetString());
                return Json("""
                            {"results":[{"screenshots":[
                                {"url":"https://t.vndb.org/sf/explicit.png","sexual":1.5,"violence":0,"votecount":2},
                                {"url":"https://t.vndb.org/sf/unrated.png","sexual":0,"violence":0,"votecount":0},
                                {"url":"https://t.vndb.org/sf/portrait.png","sexual":0,"violence":0,"votecount":2},
                                {"url":"https://t.vndb.org/sf/landscape.png","sexual":0,"violence":0,"votecount":2}
                            ]}]}
                            """);
            }

            Assert.Equal(HttpMethod.Get, request.Method);
            string? path = request.RequestUri?.AbsolutePath;
            Assert.True(path is "/sf/portrait.png" or "/sf/landscape.png");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Convert.FromBase64String(
                    path == "/sf/portrait.png"
                        ? "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAEUlEQVR4nGP4z8DA8B+MEBQAQdMF+08zgXEAAAAASUVORK5CYII="
                        : TestArtwork.LandscapePng))
            };
        });

    [Fact]
    public Task LibrarySearchFiltersByAlternateTitleAndEscapeRestoresTheResults() => RunAsync(async desktop =>
    {
        await desktop.OpenLibraryAsync();
        var searchButton = Control<Button>(desktop.Window, "LibrarySearchButton");
        Assert.Contains("quiet", searchButton.Classes);
        var input = Control<TextBox>(desktop.Window, "LibrarySearchBox");
        var grid = Control<ListBox>(desktop.Window, "LibraryGrid");

        Click(searchButton);
        await desktop.WaitUntilAsync(() => input.IsFocused && !searchButton.IsVisible, "expanded search");
        desktop.Window.KeyTextInput("daybreak");
        await desktop.WaitUntilAsync(() => grid.Items.Count == 1, "filtered library");
        Assert.Equal("朝露", Assert.IsType<GameCard>(grid.Items[0]).Title);

        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await desktop.WaitUntilAsync(() => searchButton.IsVisible && !input.IsVisible && grid.Items.Count == 2, "collapsed search");
        Assert.True(string.IsNullOrEmpty(desktop.Model.SearchText));
    }, seed: desktop =>
    {
        desktop.Games.Add(new GameDraft("朝露", TranslatedTitle: "Daybreak"));
        desktop.Games.Add(new GameDraft("纸飞机"));
    });

    [Fact]
    public Task LibraryDistinguishesMissingLaunchersAndSortsByRating() => RunAsync(desktop =>
    {
        var model = desktop.Model;
        model.OpenLibraryCommand.Execute(null);
        model.SetLibrarySortCommand.Execute(LibrarySortOrder.Rating);
        Assert.Equal(new[] { "未安装", "正常", "已移动" }, model.DisplayedGames.Select(game => game.Title));

        model.SetLibraryFilterCommand.Execute(LibraryInstallationFilter.MissingPath);
        var missing = Assert.Single(model.DisplayedGames);
        Assert.Equal("已移动", missing.Title);
        Assert.True(missing.HasMissingPath);
        Assert.False(missing.CanLaunch);

        model.SetLibraryFilterCommand.Execute(LibraryInstallationFilter.Installed);
        Assert.Equal("正常", Assert.Single(model.DisplayedGames).Title);
        model.SetLibraryFilterCommand.Execute(LibraryInstallationFilter.All);
        model.ShowNonLocalGames = false;
        Assert.Equal(new[] { "正常", "已移动" }, model.DisplayedGames.Select(game => game.Title));
        return Task.CompletedTask;
    }, seed: desktop =>
    {
        string current = desktop.CreateFile(Path.Combine("installed", "current.exe"));
        string missing = desktop.CreateFile(Path.Combine("moved", "missing.exe"));
        desktop.Games.Add(new GameDraft("正常", Rating: 8, InstallDirectory: Path.GetDirectoryName(current), ExecutablePath: current));
        desktop.Games.Add(new GameDraft("已移动", Rating: 6, InstallDirectory: Path.GetDirectoryName(missing), ExecutablePath: missing));
        desktop.Games.Add(new GameDraft("未安装", Rating: 9));
        File.Delete(missing);
    });

    [Fact]
    public Task InvalidLocalPathStaysOnStepOneAndValidPathUsesTheFileName() => RunAsync(async desktop =>
    {
        File.WriteAllText(desktop.Config.ScrapersPath, """{"sources":[{"id":"mixed","enabled":false}]}""");
        var wizard = await OpenAddGameAsync(desktop);
        var input = Control<TextBox>(wizard, "GamePath");
        var next = Control<Button>(wizard, "NextButton");
        input.Text = Path.Combine(Path.GetDirectoryName(desktop.Config.ScrapersPath)!, "missing.exe");

        Click(next);
        Assert.True(Control<TextBlock>(wizard, "PathError").IsVisible);
        Assert.True(Control<StackPanel>(wizard, "PathStep").IsVisible);

        input.Text = desktop.CreateFile(Path.Combine("fixture", "启动文件名.exe"));
        Click(next);
        Assert.Equal("启动文件名", Control<TextBox>(wizard, "SearchTitle").Text);
        await desktop.WaitUntilAsync(() => !next.IsVisible && Control<Button>(wizard, "SearchButton").IsEnabled,
            "automatic filename search");
    }, reply: (request, _) =>
    {
        Assert.Equal("/kana/vn", request.RequestUri?.AbsolutePath);
        return Task.FromResult(Json("""{"results":[],"more":false}"""));
    });

    public enum SteamOpeningScenario
    {
        NoRelease,
        NoTrailer,
        LookupFailed,
        SkipTrailer,
        DownloadTrailer,
        DownloadFailed,
        DownloadCancelled
    }

    [Theory]
    [InlineData(SteamOpeningScenario.NoRelease)]
    [InlineData(SteamOpeningScenario.NoTrailer)]
    [InlineData(SteamOpeningScenario.LookupFailed)]
    [InlineData(SteamOpeningScenario.SkipTrailer)]
    [InlineData(SteamOpeningScenario.DownloadTrailer)]
    [InlineData(SteamOpeningScenario.DownloadFailed)]
    [InlineData(SteamOpeningScenario.DownloadCancelled)]
    public Task MixedSourceIsSelectedByDefaultAndImportsTheVndbLinkAndMergedMetadata(SteamOpeningScenario scenario) => RunAsync(async desktop =>
    {
        var wizard = await OpenAddGameAsync(desktop);
        CheckNotLocal(wizard);
        Click(Control<Button>(wizard, "NextButton"));
        var sources = Control<ComboBox>(wizard, "SearchSource");
        Assert.Equal("mixed", Assert.IsAssignableFrom<IMetadataScraper>(sources.SelectedItem).Id);
        Control<TextBox>(wizard, "SearchTitle").Text = "Novel";
        var search = Control<Button>(wizard, "SearchButton");
        await desktop.WaitUntilAsync(() => search.IsEnabled, "mixed source search action");
        Click(search);

        var results = Control<ListBox>(wizard, "SearchResults");
        await desktop.WaitUntilAsync(() => results.Items.Count == 1 && results.IsEnabled, "one merged result");
        results.SelectedIndex = 0;
        var description = Control<TextBlock>(wizard, "GameDescription");
        var gallery = Control<ItemsControl>(wizard, "GalleryImages");
        var add = Control<Button>(wizard, "AddButton");
        await desktop.WaitUntilAsync(() => description.Text?.Contains("中文简介") == true && gallery.Items.Count == 1 && add.IsEnabled,
            "monthly archive and VNDB gallery on the merged result");
        Click(add);
        var skipVideo = Control<Button>(wizard, "SkipOpeningVideoButton");
        Assert.True(skipVideo.IsVisible);
        Assert.Empty(desktop.Model.LibraryGames);
        var picker = Control<ComboBox>(wizard, "OpeningVideoSourcePicker");
        var steam = Control<ComboBoxItem>(wizard, "SteamOpeningVideoSource");
        var download = Control<Button>(wizard, "DownloadOpeningVideoButton");
        bool downloadRequested = scenario is SteamOpeningScenario.DownloadTrailer or SteamOpeningScenario.DownloadFailed
            or SteamOpeningScenario.DownloadCancelled;
        bool hasTrailer = downloadRequested || scenario == SteamOpeningScenario.SkipTrailer;
        await desktop.WaitUntilAsync(() => picker.SelectedItem is not null, "Steam trailer check");
        Assert.Same(steam, picker.Items[0]);
        Assert.Equal(hasTrailer, steam.IsEnabled);
        Assert.Equal(hasTrailer, download.IsEnabled);
        var youtube = Control<ComboBoxItem>(wizard, "YouTubeOpeningVideoSource");
        Assert.Same(hasTrailer ? steam : youtube, picker.SelectedItem);
        var videoSearch = Control<Button>(wizard, "SearchOpeningVideoButton");
        picker.SelectedItem = youtube;
        Assert.True(videoSearch.IsEnabled);
        picker.SelectedItem = Control<ComboBoxItem>(wizard, "BilibiliOpeningVideoSource");
        Assert.True(videoSearch.IsEnabled);
        if (hasTrailer)
            picker.SelectedItem = steam;

        // Keep the homepage player out of the test. The assertions target the saved path and its binding.
        await desktop.OpenLibraryAsync();
        Click(downloadRequested ? download : skipVideo);
        await desktop.WaitUntilAsync(() => !wizard.IsVisible && desktop.Model.LibraryGames.Count == 1, "merged library record");
        var saved = Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
        Assert.Equal("小说", saved.Title);
        Assert.Equal("v17", saved.VndbId);
        Assert.Equal(8, saved.Rating);
        Assert.Equal("Drama", Assert.Single(saved.Tags));
        Assert.Equal("中文简介", desktop.Games.ReadDescription(saved.Id));
        Assert.DoesNotContain(desktop.Model.Notifications, notification => notification.Message.Contains("已在游戏库中"));

        if (scenario == SteamOpeningScenario.DownloadCancelled)
        {
            var downloadActivity = Assert.Single(desktop.Model.BackgroundActivities, activity => activity.Title.StartsWith("下载 Steam"));
            Assert.True(downloadActivity.CancelCommand.CanExecute(null));
            downloadActivity.CancelCommand.Execute(null);
        }

        await desktop.WaitUntilAsync(() => desktop.Model.BackgroundActivities.All(activity => !activity.Title.StartsWith("下载 Steam")),
            "Steam download completed or stopped");
        string? video = desktop.Games.FindOpeningVideo(saved.Id);
        if (scenario == SteamOpeningScenario.DownloadTrailer)
        {
            Assert.EndsWith("opening.webm", video);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(video!));
            Assert.Equal(video, desktop.Model.HomeOpeningVideoPath);
        }
        else
        {
            Assert.Null(video);
            Assert.Null(desktop.Model.HomeOpeningVideoPath);
        }

        Assert.Equal(scenario == SteamOpeningScenario.DownloadFailed,
            desktop.Model.Notifications.Any(notification => notification.Message.StartsWith("无法下载 Steam 片头视频")));
        string pending = Path.Combine(desktop.Databases.Paths.MediaDirectory, "pending");
        if (Directory.Exists(pending))
            Assert.Empty(Directory.EnumerateFiles(pending));
    }, reply: async (request, token) =>
    {
        switch (request.RequestUri?.AbsolutePath)
        {
            case "/kana/vn":
                using (var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)))
                {
                    var filters = payload.RootElement.GetProperty("filters");
                    if (filters[0].GetString() == "search")
                        return Json("""{"results":[{"id":"v17","title":"Novel","rating":90,"tags":[{"name":"Drama","spoiler":0}]}]}""");
                    if (filters[0].GetString() == "and")
                        return Json(scenario == SteamOpeningScenario.NoRelease ? """{"results":[]}""" : """{"results":[{"id":"v17"}]}""");
                    Assert.Equal("v17", filters[2].GetString());
                    return Json("""{"results":[{"screenshots":[{"thumbnail":"https://t.vndb.org/sf/cover.jpg"}]}]}""");
                }
            case "/kana/release":
                return Json("""{"results":[{"extlinks":[{"name":"steam","id":"123"}]}]}""");
            case "/api/appdetails" when scenario == SteamOpeningScenario.LookupFailed:
            case "/trailer" when scenario == SteamOpeningScenario.DownloadFailed:
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            case "/api/appdetails" when scenario == SteamOpeningScenario.NoTrailer:
                return Json("""{"123":{"success":true,"data":{}}}""");
            case "/api/appdetails" when scenario != SteamOpeningScenario.NoRelease:
                return Json("""{"123":{"success":true,"data":{"movies":[{"webm":{"max":"https://cdn.steam.example/trailer"}}]}}}""");
            case "/trailer" when scenario == SteamOpeningScenario.DownloadTrailer:
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
            case "/trailer" when scenario == SteamOpeningScenario.DownloadCancelled:
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException("Download should have been cancelled.");
            case "/v0/search/subjects":
                return Json("""{"total":1,"data":[{"id":13,"name":"Novel","type":4,"rating":{"score":7},"images":{"common":"https://lain.bgm.tv/cover.jpg"}}]}""");
            case "/oauth/token":
                return Json("""{"access_token":"test"}""");
            case "/open/archive/search-game":
                return Json("""{"success":true,"data":{"result":[{"id":44,"name":"Novel","chineseName":"小说"}]}}""");
            case "/open/archive":
                return Json("""{"success":true,"data":{"game":{"gid":44,"introduction":"中文简介"}}}""");
            case "/sf/cover.jpg":
            case "/cover.jpg":
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Convert.FromBase64String(
                        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAEUlEQVR4nGP4z8DA8B+MEBQAQdMF+08zgXEAAAAASUVORK5CYII="))
                };
            default:
                throw new InvalidOperationException($"Unexpected HTTP request: {request.RequestUri}");
        }
    });

    [Fact]
    public Task SwitchingMetadataSourcesClearsTheOldChoiceAndImportsACachedCover() => RunAsync(async desktop =>
    {
        await desktop.Model.ToggleHomeOpeningVideoCommand.ExecuteAsync(null);
        await File.WriteAllTextAsync(desktop.Config.ScrapersPath, """
                                                                  {"sources":[{"id":"catalog","name":"测试目录","searchUrl":"https://catalog.example/?q={query}"}]}
                                                                  """, desktop.Cancellation);
        var wizard = await OpenAddGameAsync(desktop);
        CheckNotLocal(wizard);
        Click(Control<Button>(wizard, "NextButton"));
        var sources = Control<ComboBox>(wizard, "SearchSource");
        var search = Control<Button>(wizard, "SearchButton");
        var results = Control<ListBox>(wizard, "SearchResults");
        var add = Control<Button>(wizard, "AddButton");
        Assert.Equal(new[] { "mixed", "vndb", "bangumi", "ymgal", "catalog" }, sources.Items.OfType<IMetadataScraper>().Select(source => source.Id));

        Control<TextBox>(wizard, "SearchTitle").Text = "海";
        sources.SelectedItem = sources.Items.OfType<IMetadataScraper>().Single(source => source.Id == "bangumi");
        await desktop.WaitUntilAsync(() => search.IsEnabled, "Bangumi search action");
        Click(search);
        await desktop.WaitUntilAsync(() => results.Items.Count == 1, "Bangumi result");
        results.SelectedIndex = 0;
        await desktop.WaitUntilAsync(() => add.IsEnabled, "Bangumi selection");

        sources.SelectedItem = sources.Items.OfType<IMetadataScraper>().Single(source => source.Id == "catalog");
        Assert.Empty(results.Items);
        Assert.False(add.IsEnabled);
        Click(search);
        await desktop.WaitUntilAsync(() => results.Items.Count == 1, "custom search result");
        await desktop.WaitUntilAsync(() => results.GetVisualDescendants().OfType<RemoteArtworkThumbnail>()
            .Any(thumbnail => thumbnail is { IsEffectivelyVisible: true, Source: Bitmap }), "cover in the search results");
        var resultCover = Assert.Single(results.GetVisualDescendants().OfType<RemoteArtworkThumbnail>());
        var resultCoverFrame = Assert.IsType<Border>(resultCover.FindAncestorOfType<Border>());
        Assert.Equal(0, Grid.GetColumn(resultCoverFrame));
        Assert.Equal(new Size(40, 52), resultCoverFrame.Bounds.Size);
        results.SelectedIndex = 0;
        var preview = Control<Image>(wizard, "CoverPreview");
        await desktop.WaitUntilAsync(() => preview.Source is Bitmap && add.IsEnabled, "custom cover and selection");

        Click(add);
        await desktop.WaitUntilAsync(() => !wizard.IsVisible && desktop.Model.LibraryGames.Count == 1, "custom source import");
        var saved = Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
        Assert.Equal("海边站台", saved.Title);
        Assert.Equal("catalog", saved.ExternalSource);
        Assert.Equal("42", saved.ExternalId);
        Assert.True(File.Exists(saved.CoverPath));
        await desktop.WaitUntilAsync(() => desktop.Window.GetVisualDescendants().OfType<LocalArtwork>()
                .Any(artwork => artwork.IsEffectivelyVisible && artwork.FilePath == saved.CoverPath && artwork.Source is Bitmap),
            "cached cover rendered in the library");
        desktop.Model.ToggleLibraryListViewCommand.Execute(null);
        var library = Control<ListBox>(desktop.Window, "LibraryGrid");
        await desktop.WaitUntilAsync(() => library.GetVisualDescendants().OfType<LocalArtwork>()
                .Any(artwork => artwork is { IsEffectivelyVisible: true, Source: Bitmap } && artwork.FilePath == saved.CoverPath),
            "cached cover in the library list");
        var listCover = Assert.Single(library.GetVisualDescendants().OfType<LocalArtwork>());
        Assert.Equal(0, Grid.GetColumn(listCover.FindAncestorOfType<Border>()!));
    }, reply: (request, _) =>
    {
        var address = request.RequestUri!;
        var response = (address.IdnHost, address.AbsolutePath) switch
        {
            ("api.bgm.tv", "/v0/search/subjects") => Json("""{"total":1,"data":[{"id":13,"type":4,"name":"Bangumi 条目"}]}"""),
            ("api.bgm.tv", "/v0/subjects/13/image") => new HttpResponseMessage(HttpStatusCode.NotFound),
            ("catalog.example", "/") => Json("""[{"id":42,"title":"海边站台","coverThumbnail":"/cover.png"}]"""),
            ("catalog.example", "/cover.png") => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAEUlEQVR4nGP4z8DA8B+MEBQAQdMF+08zgXEAAAAASUVORK5CYII="))
            },
            _ => throw new InvalidOperationException($"Unexpected HTTP request: {address}")
        };
        return Task.FromResult(response);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task YmgalSelectionPreviewsAndSavesTheGameDescriptionAndWebpCover(bool searchHasCover) => RunAsync(async desktop =>
    {
        await desktop.Model.ToggleHomeOpeningVideoCommand.ExecuteAsync(null);
        var wizard = await OpenAddGameAsync(desktop);
        CheckNotLocal(wizard);
        Click(Control<Button>(wizard, "NextButton"));
        var sources = Control<ComboBox>(wizard, "SearchSource");
        sources.SelectedItem = sources.Items.OfType<IMetadataScraper>().Single(source => source.Id == "ymgal");
        Control<TextBox>(wizard, "SearchTitle").Text = "近月少女的礼仪";
        var search = Control<Button>(wizard, "SearchButton");
        await desktop.WaitUntilAsync(() => search.IsEnabled, "月幕Gal search action");
        Click(search);
        var results = Control<ListBox>(wizard, "SearchResults");
        await desktop.WaitUntilAsync(() => results.Items.Count == 1, "月幕Gal search result");
        if (searchHasCover)
            await desktop.WaitUntilAsync(() => results.GetVisualDescendants().OfType<RemoteArtworkThumbnail>()
                .Any(thumbnail => thumbnail.Source is Bitmap), "月幕Gal search result WebP thumbnail");

        results.SelectedIndex = 0;
        var description = Control<TextBlock>(wizard, "GameDescription");
        var preview = Control<Image>(wizard, "CoverPreview");
        var add = Control<Button>(wizard, "AddButton");
        await desktop.WaitUntilAsync(() => description.Text == "游戏简介" && preview.Source is Bitmap && add.IsEnabled,
            "月幕Gal description and cover");
        await desktop.WaitUntilAsync(() => results.GetVisualDescendants().OfType<RemoteArtworkThumbnail>()
            .Any(thumbnail => thumbnail.Source is Bitmap), "月幕Gal search result reflects the archive cover");
        Click(Control<Button>(wizard, "CoverEnlargeButton"));
        await desktop.WaitUntilAsync(() => wizard.OwnedWindows.OfType<VndbImagePreviewWindow>().Any(window => window.IsVisible),
            "月幕Gal full-size preview window");
        var enlarged = Assert.Single(wizard.OwnedWindows.OfType<VndbImagePreviewWindow>());
        var original = Control<Image>(enlarged, "FullImage");
        await desktop.WaitUntilAsync(() => original.Source is Bitmap { PixelSize: { Width: 4, Height: 6 } }, "月幕Gal full-size WebP");
        enlarged.Close();

        Click(add);

        await desktop.WaitUntilAsync(() => !wizard.IsVisible && desktop.Model.LibraryGames.Count == 1, "月幕Gal import");
        var saved = Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
        Assert.Equal("近月少女的礼仪", saved.Title);
        Assert.Equal("ymgal", saved.ExternalSource);
        Assert.Equal("31147", saved.ExternalId);
        Assert.Equal("游戏简介", desktop.Games.ReadDescription(saved.Id));
        Assert.True(File.Exists(saved.CoverPath));
    }, reply: (request, _) =>
    {
        var address = request.RequestUri!;
        return Task.FromResult((address.IdnHost, address.AbsolutePath) switch
        {
            ("www.ymgal.games", "/oauth/token") => Json("""{"access_token":"public-token"}"""),
            ("www.ymgal.games", "/open/archive/search-game") => Json(searchHasCover
                ? """{"success":true,"code":0,"data":{"result":[{"id":31147,"name":"月に寄りそう乙女の作法","chineseName":"近月少女的礼仪","mainImg":"https://cdn.ymgal.games/archive/main/cover.webp"}]}}"""
                : """{"success":true,"code":0,"data":{"result":[{"id":31147,"name":"月に寄りそう乙女の作法","chineseName":"近月少女的礼仪"}]}}"""),
            ("www.ymgal.games", "/open/archive") => Json("""
                                                         {"success":true,"code":0,"data":{"game":{"gid":31147,"introduction":"游戏简介","mainImg":"http://store.dev-ymgal.com/archive/main/cover.webp"}}}
                                                         """),
            ("cdn.ymgal.games", "/archive/main/cover.webp") => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Convert.FromBase64String(
                        "UklGRjoAAABXRUJQVlA4IC4AAADQAQCdASoEAAYAAUAmJaACdLoB+AADsAD+771X/sHf0rH0rH7JH/zYEDND50AA"))
                    { Headers = { ContentType = new("image/webp") } }
            },
            _ => throw new InvalidOperationException($"Unexpected HTTP request: {address}")
        });
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task BangumiUsesTheOriginalWhenSearchCoverIsMissingOrThumbnailIsUnreadable(bool missingImages) => RunAsync(async desktop =>
    {
        await desktop.Model.ToggleHomeOpeningVideoCommand.ExecuteAsync(null);
        var wizard = await OpenAddGameAsync(desktop);
        CheckNotLocal(wizard);
        Click(Control<Button>(wizard, "NextButton"));
        var sources = Control<ComboBox>(wizard, "SearchSource");
        sources.SelectedItem = sources.Items.OfType<IMetadataScraper>().Single(source => source.Id == "bangumi");
        Control<TextBox>(wizard, "SearchTitle").Text = "CLANNAD";
        var search = Control<Button>(wizard, "SearchButton");
        await desktop.WaitUntilAsync(() => search.IsEnabled, "Bangumi search action");
        Click(search);

        var results = Control<ListBox>(wizard, "SearchResults");
        await desktop.WaitUntilAsync(() => results.GetVisualDescendants().OfType<RemoteArtworkThumbnail>()
            .Any(thumbnail => thumbnail.Source is Bitmap), "Bangumi search result cover");
        results.SelectedIndex = 0;
        var preview = Control<Image>(wizard, "CoverPreview");
        await desktop.WaitUntilAsync(() => preview.Source is Bitmap, "Bangumi selected cover");

        Click(Control<Button>(wizard, "AddButton"));
        await desktop.WaitUntilAsync(() => !wizard.IsVisible && desktop.Model.LibraryGames.Count == 1, "Bangumi import");
        var saved = Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
        Assert.Equal("bangumi", saved.ExternalSource);
        Assert.True(File.Exists(saved.CoverPath));
    }, reply: (request, _) =>
    {
        var address = request.RequestUri!;
        return Task.FromResult((address.IdnHost, address.AbsolutePath) switch
        {
            ("api.bgm.tv", "/v0/search/subjects") => Json(missingImages
                ? """{"total":1,"data":[{"id":13,"type":4,"name":"CLANNAD"}]}"""
                : """{"total":1,"data":[{"id":13,"type":4,"name":"CLANNAD","images":{"common":"https://lain.bgm.tv/bad-thumb.jpg","large":"https://lain.bgm.tv/original.jpg"}}]}"""),
            ("api.bgm.tv", "/v0/subjects/13/image") => new HttpResponseMessage(HttpStatusCode.Found)
            {
                Headers = { Location = new("https://lain.bgm.tv/original.jpg") }
            },
            ("lain.bgm.tv", "/bad-thumb.jpg") => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) },
            ("lain.bgm.tv", "/original.jpg") => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAEUlEQVR4nGP4z8DA8B+MEBQAQdMF+08zgXEAAAAASUVORK5CYII="))
            },
            _ => throw new InvalidOperationException($"Unexpected HTTP request: {address}")
        });
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task BatchScanShowsDuplicatesAndImportsOnlyTheSelectedGame(bool matchYmgal) => RunAsync(async desktop =>
    {
        string existing = desktop.CreateFile(Path.Combine("scan", "Existing", "Existing.exe"));
        string candidate = desktop.CreateFile(Path.Combine("scan", "Novel", "Novel.exe"));
        desktop.CreateFile(Path.Combine("scan", "Novel", "data.xp3"));
        desktop.CreateFile(Path.Combine("scan", "Novel", "汉化升级.exe"));
        desktop.Games.Add(new GameDraft("已入库", InstallDirectory: Path.GetDirectoryName(existing), ExecutablePath: existing));
        await desktop.Model.RefreshLibraryAsync();

        await desktop.OpenLibraryAsync();
        var more = Assert.IsType<MenuFlyout>(desktop.Action("更多操作").Flyout);
        var scan = Assert.Single(more.Items.OfType<MenuItem>(), item => Equals(item.Header, "批量扫描游戏…"));
        scan.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var dialog = await desktop.DialogAsync<LibraryScanWindow>();
        Assert.False(dialog.IsDialog);
        Control<TextBox>(dialog, "FolderPath").Text = Path.GetDirectoryName(Path.GetDirectoryName(candidate));
        var scanButton = Control<Button>(dialog, "ScanButton");
        await desktop.WaitUntilAsync(() => scanButton.IsEnabled, "scan action");
        Click(scanButton);
        var results = Control<ListBox>(dialog, "Results");
        await desktop.WaitUntilAsync(() => results.Items.Count == 4, "two folders and their launchers");
        Assert.Equal(2, results.Items.OfType<GameScanFolder>().Count());

        var rows = results.Items.OfType<GameScanRow>().ToArray();
        var duplicate = Assert.Single(rows, row => row.Candidate.ExecutablePath == existing);
        var novel = Assert.Single(rows, row => row.Candidate.ExecutablePath == candidate);
        Assert.False(duplicate.CanImport);
        Assert.False(duplicate.IsSelected);
        Assert.True(novel.IsSelected);
        var scanNext = Control<Button>(dialog, "NextButton");
        Click(scanNext);
        var matching = await desktop.DialogAsync<BatchMetadataWindow>();
        Assert.False(dialog.IsVisible);
        Assert.False(matching.IsDialog);
        if (!matchYmgal)
        {
            Click(Control<Button>(matching, "BackButton"));
            await desktop.WaitUntilAsync(() => dialog.IsVisible && scanNext.IsEnabled, "restored scan step");
            Assert.True(novel.IsSelected);
            Click(scanNext);
            matching = await desktop.DialogAsync<BatchMetadataWindow>();
            Assert.False(dialog.IsVisible);
        }
        var pending = Assert.Single(Control<ListBox>(matching, "PendingGames").Items.OfType<BatchMatchRow>());
        Assert.Equal(candidate, pending.ExecutablePath);
        var sources = Control<ComboBox>(matching, "SearchSource");
        sources.SelectedItem = sources.Items.OfType<IMetadataScraper>().Single(source => source.Id == (matchYmgal ? "ymgal" : "vndb"));
        var search = Control<Button>(matching, "SearchButton");
        await desktop.WaitUntilAsync(() => search.IsEnabled, "batch metadata search action");
        Click(search);
        var matches = Control<ListBox>(matching, "SearchResults");
        if (matchYmgal)
        {
            await desktop.WaitUntilAsync(() => matches.Items.Count == 1, "月幕Gal batch result");
            await desktop.WaitUntilAsync(() => matches.GetVisualDescendants().OfType<CheckBox>().Any(), "match checkbox");
            Click(Assert.Single(matches.GetVisualDescendants().OfType<CheckBox>()));
        }
        else
        {
            await desktop.WaitUntilAsync(() => matches.GetVisualDescendants().OfType<RemoteArtworkThumbnail>()
                .Any(thumbnail => thumbnail is { IsEffectivelyVisible: true, Source: Bitmap }), "cover in the batch search results");
            var matchCover = Assert.Single(matches.GetVisualDescendants().OfType<RemoteArtworkThumbnail>());
            var matchCoverFrame = Assert.IsType<Border>(matchCover.FindAncestorOfType<Border>());
            Assert.Equal(1, Grid.GetColumn(matchCoverFrame));
            Assert.Equal(new Size(40, 52), matchCoverFrame.Bounds.Size);
        }
        var next = Control<Button>(matching, "ImportButton");
        Assert.Equal("下一步", next.Content);
        Click(next);
        var picker = await desktop.DialogAsync<AddGameWindow>();
        Assert.False(matching.IsVisible);
        Assert.False(dialog.IsVisible);
        if (matchYmgal)
        {
            var selection = pending.Match;
            Click(Control<Button>(picker, "CancelButton"));
            await desktop.WaitUntilAsync(() => matching.IsVisible && next.IsEnabled, "restored metadata step");
            Assert.Same(selection, pending.Match);
            Assert.False(dialog.IsVisible);
            Click(next);
            picker = await desktop.DialogAsync<AddGameWindow>();
            Assert.False(matching.IsVisible);
        }

        var skip = Control<Button>(picker, "SkipOpeningVideoButton");
        await desktop.WaitUntilAsync(() => skip.IsEffectivelyVisible && skip.IsEnabled, "batch opening video step");
        Click(skip);
        var openingGames = Control<ListBox>(picker, "BatchOpeningGameList");
        Assert.Equal("已跳过", Assert.Single(openingGames.Items.OfType<BatchOpeningVideoRow>()).Status);
        Assert.True(picker.IsVisible);
        Assert.Null(matching.ImportResult);
        Click(Control<Button>(picker, "BatchSaveOpeningVideosButton"));
        await desktop.WaitUntilAsync(() => !dialog.IsVisible && desktop.Model.LibraryGames.Count == 2, "batch import");
        var saved = Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation), game => game.ExecutablePath == candidate);
        if (matchYmgal)
        {
            Assert.Equal("ymgal", saved.ExternalSource);
            Assert.Equal("31147", saved.ExternalId);
            Assert.Equal("批量匹配的简介", desktop.Games.ReadDescription(saved.Id));
            Assert.True(File.Exists(saved.CoverPath));
        }
    }, reply: (request, _) =>
    {
        var response = request.RequestUri?.AbsolutePath switch
        {
            "/kana/vn" => Json("""{"results":[{"id":"v17","title":"Novel","image":{"thumbnail":"https://t.vndb.org/cv/17/17.jpg"}}]}"""),
            "/oauth/token" => Json("""{"access_token":"public-token"}"""),
            "/open/archive/search-game" => Json("""{"success":true,"code":0,"data":{"result":[{"id":31147,"name":"Novel"}]}}"""),
            "/open/archive" => Json("""
                                    {"success":true,"code":0,"data":{"game":{"gid":31147,"introduction":"批量匹配的简介","mainImg":"https://cdn.ymgal.games/archive/main/cover.png"}}}
                                    """),
            "/cv/17/17.jpg" or "/archive/main/cover.png" => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAEUlEQVR4nGP4z8DA8B+MEBQAQdMF+08zgXEAAAAASUVORK5CYII="))
            },
            _ => throw new InvalidOperationException($"Unexpected HTTP request: {request.RequestUri}")
        };
        return Task.FromResult(response);
    });

    [Fact]
    public Task BatchMixedSearchShowsAndSavesTheCoverForTheCheckedResult() => RunAsync(async desktop =>
    {
        await desktop.Model.ToggleHomeOpeningVideoCommand.ExecuteAsync(null);
        var candidate = desktop.CreateScanCandidate("扫描文件名", Path.Combine("Scan", "start.exe"));
        var (sources, warning) = await desktop.Model.ReadScraperSourcesAsync();
        var dialog = new BatchMetadataWindow(desktop.Model, [candidate], sources, warning);
        dialog.Show(desktop.Window);
        Click(Control<Button>(dialog, "SearchButton"));

        var list = Control<ListBox>(dialog, "SearchResults");
        await desktop.WaitUntilAsync(() => list.GetVisualDescendants().OfType<RemoteArtworkThumbnail>()
            .Count(image => image.Source is Bitmap) == 2, "VNDB and Bangumi covers in mixed batch results");
        var choices = list.GetVisualDescendants().OfType<CheckBox>().ToDictionary(box => ((ScraperSearchRow)box.DataContext!).Title);
        Assert.Equal(new Uri("https://t.vndb.org/novel.png"), ((ScraperSearchRow)choices["Novel"].DataContext!).Metadata.CoverOriginal);
        var pending = Assert.Single(Control<ListBox>(dialog, "PendingGames").Items.OfType<BatchMatchRow>());
        Assert.Null(pending.Match);
        Assert.All(choices.Values, box => Assert.False(box.IsChecked));
        Assert.Null(dialog.FindControl<Button>("ApplyMatchButton"));

        Click(choices["Novel"]);
        Assert.Equal("Novel", pending.Match?.Title);
        Assert.True(choices["Novel"].IsChecked);
        Click(choices["Other"]);
        Assert.False(choices["Novel"].IsChecked);
        Assert.True(choices["Other"].IsChecked);
        Assert.Equal("Other", pending.Match?.Title);
        Click(choices["Other"]);
        Assert.Null(pending.Match);
        Assert.False(choices["Other"].IsChecked);
        Click(choices["Other"]);

        Click(Control<Button>(dialog, "ImportButton"));
        await desktop.WaitUntilAsync(() => !dialog.IsVisible && dialog.ImportResult is not null, "checked result imported");
        var saved = Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
        Assert.Equal("Other", saved.Title);
        Assert.True(File.Exists(saved.CoverPath));
        Assert.Contains("https://lain.bgm.tv/other.png", desktop.Games.ReadScrapedCoverUrls(saved.Id));
    }, reply: async (request, token) =>
    {
        switch (request.RequestUri?.AbsolutePath)
        {
            case "/kana/vn":
                using (var query = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)))
                    return Json(query.RootElement.GetProperty("filters")[2].GetString() switch
                    {
                        "Novel" => """{"results":[{"id":"v17","title":"Novel","image":{"url":"https://t.vndb.org/novel.png"}}]}""",
                        "Other" => """{"results":[{"id":"v18","title":"Other"},{"id":"v19","title":"Other","image":{"url":"https://t.vndb.org/incorrect.png"}}]}""",
                        _ => """{"results":[]}"""
                    });
            case "/v0/search/subjects":
                using (var query = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)))
                    return Json(query.RootElement.GetProperty("keyword").GetString() switch
                    {
                        "Novel" => """{"total":1,"data":[{"id":8,"type":4,"name":"Novel","images":{"large":"https://lain.bgm.tv/backup.png"}}]}""",
                        "Other" => """{"total":1,"data":[{"id":9,"type":4,"name":"Other","images":{"large":"https://lain.bgm.tv/other.png"}}]}""",
                        _ => """{"total":0,"data":[]}"""
                    });
            case "/oauth/token":
                return Json("""{"access_token":"public-token"}""");
            case "/open/archive/search-game":
                return Json("""{"success":true,"data":{"result":[{"id":31,"name":"Novel"},{"id":32,"name":"Other"}]}}""");
            case "/open/archive":
                return Json(request.RequestUri.Query.Contains("gid=31", StringComparison.Ordinal)
                    ? """{"success":true,"data":{"game":{"gid":31,"mainImg":"https://cdn.ymgal.games/not-a-mixed-cover.png"}}}"""
                    : """{"success":true,"data":{"game":{"gid":32,"mainImg":"https://cdn.ymgal.games/not-a-mixed-cover.png"}}}""");
            case "/novel.png":
            case "/other.png":
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Convert.FromBase64String(
                        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAEUlEQVR4nGP4z8DA8B+MEBQAQdMF+08zgXEAAAAASUVORK5CYII="))
                };
            default:
                throw new InvalidOperationException($"Unexpected HTTP request: {request.RequestUri}");
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RightClickSearchWritesBackToTheOriginalGame(bool downloadSucceeds) => RunAsync(async desktop =>
    {
        var original = Assert.Single(desktop.Model.LibraryGames, game => game.Title == "库内显示名").Game;
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = desktop.Databases.Paths.LibraryDatabase,
            Pooling = false
        }.ToString());
        connection.Open();
        using var writes = connection.CreateCommand();
        writes.CommandText = """
                             CREATE TABLE test_title_writes (game_id TEXT NOT NULL);
                             CREATE TRIGGER test_record_title_write AFTER UPDATE OF title ON games BEGIN
                                 INSERT INTO test_title_writes (game_id) VALUES (NEW.id);
                             END;
                             """;
        writes.ExecuteNonQuery();
        var menu = await OpenGameMenuAsync(desktop, "库内显示名");
        var search = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "搜索游戏信息"));
        Assert.True(search.IsEnabled);
        search.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();

        var dialog = await desktop.DialogAsync<AddGameWindow>();
        Assert.False(dialog.IsDialog);
        Assert.Equal("搜索游戏信息", dialog.Title);
        Assert.Equal("库内显示名", Control<TextBox>(dialog, "SearchTitle").Text);
        Assert.False(Control<StackPanel>(dialog, "PathStep").IsVisible);
        var apply = Control<Button>(dialog, "AddButton");
        Assert.True(apply.IsVisible);
        Assert.False(apply.IsEnabled);
        Assert.Equal("应用到此游戏", apply.Content);

        Click(desktop.Action("设置"));
        Assert.True(desktop.Model.IsSettings);
        Assert.True(dialog.IsVisible);
        await desktop.OpenLibraryAsync();
        desktop.Model.SelectedLibraryGame = Assert.Single(desktop.Model.LibraryGames, game => game.Title == "其他游戏");

        var results = Control<ListBox>(dialog, "SearchResults");
        await desktop.WaitUntilAsync(() => results.Items.Count == 1, "search from recorded title");
        await using var output = new StringWriter();
        using var listener = new TextWriterTraceListener(output);
        Trace.Listeners.Add(listener);
        try
        {
            results.SelectedIndex = 0;
            Assert.Equal("条目简介", Control<TextBlock>(dialog, "GameDescription").Text);
            var cover = Control<TextBlock>(dialog, "CoverStatus");
            await desktop.WaitUntilAsync(() => cover.Text == "封面暂不可用", "failed cover status");
#if DEBUG
            string stage = downloadSucceeds ? "解码" : "下载";
            Assert.Contains($"[cover preview] VNDB · v17 {stage}失败（t.vndb.org）", output.ToString());
#else
            Assert.DoesNotContain("[cover preview]", output.ToString());
#endif
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }

        Click(apply);
        Click(Control<Button>(dialog, "SkipOpeningVideoButton"));
        await desktop.WaitUntilAsync(() => !dialog.IsVisible && desktop.Model.LibraryGames.Any(game => game.Title == "匹配到的游戏"),
            "updated game in the library");
        var saved = desktop.Databases.ReadLibraryGames(desktop.Cancellation);
        Assert.Equal(2, saved.Count);
        var updated = Assert.Single(saved, game => game.Id == original.Id);
        writes.CommandText = "SELECT COUNT(*) FROM test_title_writes WHERE game_id = $id;";
        writes.Parameters.AddWithValue("$id", original.Id);
        Assert.Equal(1L, writes.ExecuteScalar());
        Assert.Equal("匹配到的游戏", updated.Title);
        Assert.Equal("v17", updated.VndbId);
        Assert.Equal("playing", updated.Status);
        Assert.Equal(original.CoverPath, updated.CoverPath);
        Assert.Equal("其他游戏", desktop.Model.SelectedLibraryGame?.Title);
        Assert.Contains(desktop.Model.Notifications, notification => notification is
            { Severity: NotificationSeverity.Warning, Message: "游戏信息已更新，封面暂不可用。" });
    }, seed: desktop =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(desktop.Config.ScrapersPath)!);
        File.WriteAllText(desktop.Config.ScrapersPath, """{"sources":[{"id":"mixed","enabled":false}]}""");
        desktop.Games.Add(new GameDraft("其他游戏"));
        desktop.Games.Add(new GameDraft("库内显示名", OriginalTitle: "原始游戏名", Status: "playing",
            CoverPath: desktop.CreateFile("original-cover.jpg")));
    }, reply: async (request, cancellationToken) =>
    {
        if (request.RequestUri?.IdnHost == "t.vndb.org")
            return downloadSucceeds
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        if (request.RequestUri?.AbsolutePath == "/kana/release")
            return Json("""{"results":[]}""");

        Assert.Equal("/kana/vn", request.RequestUri?.AbsolutePath);
        using var query = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        var filters = query.RootElement.GetProperty("filters");
        if (filters[0].GetString() == "search")
            Assert.Equal("库内显示名", filters[2].GetString());
        else if (filters[0].GetString() == "and")
            return Json("""{"results":[]}""");
        return Json("""{"results":[{"id":"v17","title":"匹配到的游戏","description":"条目简介","image":{"thumbnail":"https://t.vndb.org/cv/17/17.jpg"}}]}""");
    });

    [Fact]
    public Task GameEditorShowsAbsoluteArtworkPathsAndPreservesManagedStorage() => RunAsync(async desktop =>
    {
        var original = Assert.Single(desktop.Model.LibraryGames).Game;
        var menu = await OpenGameMenuAsync(desktop, original.Title);
        var edit = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "修改游戏信息"));
        edit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();

        var editor = await desktop.DialogAsync<GameEditorWindow>();
        var form = Control<TabControl>(editor, "Form");
        form.SelectedIndex = 1;
        var media = Control<GameEditorMediaView>(editor, "MediaPage");
        var cover = Control<LocalArtwork>(media, "CoverArtwork");
        var banner = Control<LocalArtwork>(media, "BannerArtwork");
        Assert.True(Path.IsPathFullyQualified(cover.FilePath!));
        Assert.True(Path.IsPathFullyQualified(banner.FilePath!));
        Assert.Equal(original.CoverPath, cover.FilePath);
        Assert.Equal(original.BannerPath, banner.FilePath);

        string newBanner = desktop.CreateFile("replacement-banner.jpg");
        File.WriteAllText(newBanner, "replacement");
        editor.SetBanner(newBanner);
        Click(Control<Button>(editor, "SaveButton"));
        await desktop.WaitUntilAsync(() => !editor.IsVisible, "saved artwork paths");

        var saved = desktop.Games.ReadForEdit(original.Id);
        Assert.Equal($"games/{original.Id}/cover.img", saved.CoverPath);
        Assert.Equal($"games/{original.Id}/banner.img", saved.BannerPath);
        Assert.Equal("replacement", File.ReadAllText(original.BannerPath!));
    }, seed: desktop => desktop.Games.Add(new GameDraft("本地图片",
        CoverPath: desktop.CreateFile("cover.jpg"), BannerPath: desktop.CreateFile("banner.jpg"))));

    [Fact]
    public Task BatchCheckboxesFollowSelectionInGridAndList() => RunAsync(async desktop =>
    {
        await desktop.OpenLibraryAsync();
        var grid = Control<ListBox>(desktop.Window, "LibraryGrid");
        var more = Assert.IsType<MenuFlyout>(desktop.Action("更多操作").Flyout);
        var batch = Assert.Single(more.Items.OfType<MenuItem>(), item => Equals(item.Header, "批量管理"));
        batch.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        CheckBox? check = null;
        await desktop.WaitUntilAsync(() => (check = FindBatchCheckBox())?.IsEffectivelyVisible == true, "grid batch checkbox");
        Click(check!);
        Assert.Single(grid.SelectedItems!);
        Assert.True(check!.IsChecked);

        desktop.Model.ToggleLibraryListViewCommand.Execute(null);
        await desktop.WaitUntilAsync(() => (check = FindBatchCheckBox())?.IsEffectivelyVisible == true, "list batch checkbox");
        Assert.True(check.IsChecked);
        Click(check);
        Assert.Empty(grid.SelectedItems!);

        var actions = Control<StackPanel>(desktop.Window, "LibraryBatchActions");
        Click(Assert.Single(actions.Children.OfType<Button>(), button => Equals(button.Content, "完成")));
        Assert.False(check.IsEffectivelyVisible);

        CheckBox? FindBatchCheckBox() => grid.GetVisualDescendants().OfType<CheckBox>()
            .SingleOrDefault(box => AutomationProperties.GetName(box) == "选择 甲");
    }, seed: desktop => desktop.Games.Add(new GameDraft("甲")));

    [Fact]
    public Task BackgroundStatusShowsTaskProgressAndErrorDetails() => RunAsync(async desktop =>
    {
        var button = Control<Button>(desktop.Window, "BackgroundStatusButton");
        var ring = Control<ProgressBar>(desktop.Window, "BackgroundActivityRing");
        Assert.True(button.IsEffectivelyVisible);
        Assert.True(ring.IsEffectivelyVisible);
        Assert.False(ring.IsIndeterminate);
        Click(button);

        var flyout = Assert.IsType<Flyout>(button.Flyout);
        var content = Assert.IsType<Control>(flyout.Content, exactMatch: false);
        await desktop.WaitUntilAsync(() => content.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text is { IsEffectivelyVisible: true, Text: "暂无通知或正在进行的工作" }), "idle status");

        using var activity = desktop.Model.BeginBackgroundActivity("批量搜索游戏信息", 3);
        activity.Completed = 1;
        Assert.True(button.IsEffectivelyVisible);
        Assert.True(ring.IsIndeterminate);
        ProgressBar? progress = null;
        await desktop.WaitUntilAsync(() => (progress = content.GetVisualDescendants().OfType<ProgressBar>().SingleOrDefault()) is not null,
            "background task progress");
        Assert.False(progress!.IsIndeterminate);
        Assert.Equal(3, progress.Maximum);
        Assert.Equal(1, progress.Value);
        var row = Assert.IsType<Grid>(progress.Parent);
        var header = Assert.Single(row.Children.OfType<StackPanel>(), panel => Grid.GetRow(panel) == 0);
        var title = Assert.Single(header.Children.OfType<TextBlock>(), text => text.IsEffectivelyVisible);
        Assert.Equal("批量搜索游戏信息", title.Text);
        Assert.Equal(0, Grid.GetRow(header));
        Assert.Equal(1, Grid.GetRow(progress));
        activity.Completed = 2;
        Assert.Equal(2, progress.Value);
        using var download = desktop.Model.BeginBackgroundActivity("下载封面");
        await desktop.WaitUntilAsync(() => content.GetVisualDescendants().OfType<ProgressBar>()
            .Any(bar => AutomationProperties.GetName(bar) == "下载封面" && bar.IsIndeterminate), "indeterminate progress");
        flyout.Hide();

        desktop.Model.Notify("游戏信息已更新。", NotificationSeverity.Information);
        var badge = Control<Border>(desktop.Window, "NotificationSeverityBadge");
        var dot = Control<Avalonia.Controls.Shapes.Ellipse>(desktop.Window, "NotificationInformationDot");
        Assert.True(badge.IsVisible);
        Assert.Contains("information", badge.Classes);
        Assert.True(dot.IsEffectivelyVisible);
        Assert.Equal(badge.BorderBrush, dot.Fill);
        Assert.True(ring.IsEffectivelyVisible);
        Assert.True(ring.IsIndeterminate);
        Assert.Equal(badge.BorderBrush, ring.Foreground);
        var arc = Assert.Single(ring.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>(), ellipse => ellipse.Name == "ActivityArc");
        var track = Assert.Single(ring.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>(), ellipse => ellipse.Name == "ActivityTrack");
        Assert.True(track.IsEffectivelyVisible);
        Assert.True(arc.IsEffectivelyVisible);
        Assert.Equal(default, badge.BorderThickness);
        Assert.Equal(badge.Width, ring.Width);
        Assert.Equal(badge.BorderBrush, arc.Stroke);
        var angle = Assert.IsType<Avalonia.Media.RotateTransform>(arc.RenderTransform);
        double before = angle.Angle;
        await desktop.WaitUntilAsync(() => Math.Abs(angle.Angle - before) > 1, "outer ring rotation while notification is visible");
        Assert.Equal(badge.BorderBrush, dot.Fill);
        desktop.Model.Notify("需要配置 Token", NotificationSeverity.Warning);
        Assert.True(badge.IsVisible);
        Assert.Contains("warning", badge.Classes);
        var warningBorder = badge.BorderBrush;
        Assert.NotNull(warningBorder);
        desktop.Model.Notify("网络连接中断");
        desktop.Model.Notify("另一条警告", NotificationSeverity.Warning);
        Assert.Equal(NotificationSeverity.Error, desktop.Model.HighestUnreadNotificationSeverity);
        Assert.DoesNotContain("warning", badge.Classes);
        Assert.NotEqual(warningBorder, badge.BorderBrush);
        var symbol = Assert.Single(badge.GetVisualDescendants().OfType<TextBlock>());
        Assert.Equal(badge.BorderBrush, arc.Stroke);
        Assert.Equal(arc.Stroke, symbol.Foreground);
        Assert.True(symbol.IsEffectivelyVisible);
        download.Dispose();
        activity.Dispose();
        Assert.False(ring.IsEffectivelyVisible);
        Assert.Equal(new Thickness(2), badge.BorderThickness);
        Assert.Equal(symbol.Foreground, badge.BorderBrush);
        Click(button);
        await desktop.WaitUntilAsync(() => content.GetVisualDescendants().OfType<TextBlock>()
            .Count(text => text.Text is "网络连接中断" or "需要配置 Token" or "另一条警告" or "游戏信息已更新。") == 4, "notification cards");
        Assert.All(desktop.Model.Notifications, notification => Assert.True(notification.IsRead));
        Assert.False(badge.IsVisible);
        Assert.True(ring.IsEffectivelyVisible);
        Assert.False(ring.IsIndeterminate);

        flyout.Hide();
        desktop.Model.Notify("游戏信息已更新。", NotificationSeverity.Information);
        Assert.Equal(5, desktop.Model.Notifications.Count);
        Assert.Equal(NotificationSeverity.Information, desktop.Model.HighestUnreadNotificationSeverity);
        Assert.True(dot.IsEffectivelyVisible);
        using var nextActivity = desktop.Model.BeginBackgroundActivity("读取游戏资料");
        Click(button);
        await desktop.WaitUntilAsync(() => !desktop.Model.HasUnreadNotifications, "read while working");
        Assert.All(desktop.Model.Notifications, notification => Assert.True(notification.IsRead));
        Assert.False(badge.IsVisible);
        Assert.True(ring.IsEffectivelyVisible);
        Assert.True(ring.IsIndeterminate);
        Assert.DoesNotContain("withNotification", ring.Classes);
        await desktop.WaitUntilAsync(() => content.GetVisualDescendants().OfType<TextBlock>()
            .Count(text => text.Text == "游戏信息已更新。") == 2, "read notification history on reopening");
        Click(Assert.Single(content.GetVisualDescendants().OfType<Button>(), control => Equals(control.Content, "清除通知")));
        Assert.Empty(desktop.Model.Notifications);
        Assert.True(ring.IsEffectivelyVisible);
        flyout.Hide();
    });

    [Fact]
    public Task MissingVndbTokenAppearsOnlyAsANotificationWarning() => RunAsync(async desktop =>
    {
        var menu = await OpenGameMenuAsync(desktop, "待同步");
        var sync = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "下载 VNDB 游玩状态"));
        sync.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();

        var notification = Assert.Single(desktop.Model.Notifications);
        Assert.Equal(NotificationSeverity.Warning, notification.Severity);
        Assert.Contains("listread", notification.Message);
        Assert.DoesNotContain(desktop.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == notification.Message);
        Assert.Contains("warning", Control<Border>(desktop.Window, "NotificationSeverityBadge").Classes);

        var button = Control<Button>(desktop.Window, "BackgroundStatusButton");
        Click(button);
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        var content = Assert.IsType<Control>(flyout.Content, exactMatch: false);
        await desktop.WaitUntilAsync(() => content.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.IsEffectivelyVisible && text.Text == notification.Message), "VNDB warning card");
        flyout.Hide();
    }, seed: desktop => desktop.Games.Add(new GameDraft("待同步"),
        new VndbGame("v17", "待同步", null, null, null, null, null, null)));

    [Fact]
    public async Task CancellingATaskCardStopsAnInFlightSearch()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await RunAsync(async desktop =>
        {
            var dialog = await OpenAddGameAsync(desktop);
            CheckNotLocal(dialog);
            Click(Control<Button>(dialog, "NextButton"));
            Control<TextBox>(dialog, "SearchTitle").Text = "待取消";
            var search = Control<Button>(dialog, "SearchButton");
            await desktop.WaitUntilAsync(() => search.IsEnabled, "search action");
            Click(search);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);

            var status = Control<Button>(desktop.Window, "BackgroundStatusButton");
            Click(status);
            var flyout = Assert.IsType<Flyout>(status.Flyout);
            var content = Assert.IsType<Control>(flyout.Content, exactMatch: false);
            Button? cancel = null;
            await desktop.WaitUntilAsync(() => (cancel = content.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => AutomationProperties.GetName(button) == "取消任务" && button.IsEffectivelyVisible)) is not null,
                "cancel task action");
            Click(cancel!);

            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), desktop.Cancellation);
            await desktop.WaitUntilAsync(() => desktop.Model.BackgroundActivities.Count == 0 && search.IsEnabled, "search cancellation");
            Assert.Equal("搜索已取消。", Control<TextBlock>(dialog, "SearchStatus").Text);
            Assert.Empty(desktop.Model.Notifications);
        }, reply: async (_, token) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Json("""{"results":[],"more":false}""");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                stopped.TrySetResult();
                throw;
            }
        });
    }

    [Fact]
    public Task SavingATokenEnablesReadOnlyVndbSyncFromTheGameMenu() => RunAsync(async desktop =>
        {
            Click(desktop.Action("设置"));
            TextBox? input = null;
            await desktop.WaitUntilAsync(() => (input = desktop.Window.GetVisualDescendants().OfType<TextBox>()
                .SingleOrDefault(box => AutomationProperties.GetName(box) == "VNDB API Token")) is not null, "settings form");
            Assert.NotNull(input);
            Assert.NotEqual('\0', input.PasswordChar);
            input.Text = "example-token";
            Click(Assert.Single(Assert.IsType<Grid>(input.Parent).Children.OfType<Button>(),
                button => button.IsEffectivelyVisible && Equals(button.Content, "保存")));
            await desktop.WaitUntilAsync(() => desktop.Model.VndbTokenNotice == "VNDB Token 已保存。", "save token");

            var menu = await OpenGameMenuAsync(desktop, "待同步");
            var sync = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "下载 VNDB 游玩状态"));
            Assert.True(sync.IsVisible && sync.IsEnabled);
            sync.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await desktop.WaitUntilAsync(() => desktop.Model.Notifications.Any(notification =>
                notification.Message == "已下载 VNDB 游玩状态和个人评分。"), "VNDB synchronization");

            var game = Assert.Single(desktop.Databases.ReadLibraryGames(desktop.Cancellation));
            Assert.Equal("completed", game.Status);
            Assert.Equal(7.4, game.Rating);
        }, seed: desktop => desktop.Games.Add(new GameDraft("待同步", Rating: 8.2),
            new VndbGame("v17", "待同步", null, null, null, null, null, null)),
        reply: (request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(new Uri("https://api.vndb.org/kana/ulist"), request.RequestUri);
            Assert.Equal("token", request.Headers.Authorization?.Scheme);
            Assert.Equal("example-token", request.Headers.Authorization?.Parameter);
            return Task.FromResult(Json("""{"results":[{"id":"v17","vote":74,"labels":[{"id":2}]}]}"""));
        });

    [Fact]
    public Task GameContextMenuAndFlyoutsUseRoundedAcrylicInsideTheWindow() => RunAsync(async desktop =>
    {
        var menu = await OpenGameMenuAsync(desktop, "游戏");
        AssertAcrylicSurface(menu);
        var status = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "游玩状态"));
        status.IsSubMenuOpen = true;
        var popup = Assert.IsType<Popup>(menu.Parent);
        await desktop.WaitUntilAsync(() => popup.OpenedPopups.Count == 1, "play status submenu");
        AssertAcrylicSurface(Assert.IsType<Border>(Assert.Single(popup.OpenedPopups).Child));
        menu.Close();

        foreach (string name in new[] { "过滤", "排序", "更多操作" })
        {
            var button = desktop.Action(name);
            var flyout = Assert.IsType<MenuFlyout>(button.Flyout);
            flyout.ShowAt(button);
            AssertAcrylicSurface(Assert.IsType<MenuFlyoutPresenter>(flyout.Popup.Child));
            flyout.Hide();
        }

        var notifications = Control<Button>(desktop.Window, "BackgroundStatusButton");
        var notificationFlyout = Assert.IsType<Flyout>(notifications.Flyout);
        notificationFlyout.ShowAt(notifications);
        AssertAcrylicSurface(Assert.IsType<FlyoutPresenter>(notificationFlyout.Popup.Child));

        void AssertAcrylicSurface(Control content)
        {
            Assert.Same(desktop.Window, TopLevel.GetTopLevel(content));
            var host = Assert.IsType<OverlayPopupHost>(content.FindAncestorOfType<OverlayPopupHost>());
            var clip = Assert.Single(host.GetVisualChildren().OfType<Border>());
            Assert.True(clip.ClipToBounds);
            Assert.True(clip.CornerRadius.TopLeft > 0);
            Assert.True(clip.CornerRadius.TopRight > 0);
            var surface = Assert.Single(clip.GetVisualDescendants().OfType<Border>(), border => border.BackdropEffect is BlurEffect);
            var tint = Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background);
            Assert.InRange(tint.Color.A * tint.Opacity, 1, 254);
        }
    }, seed: desktop => desktop.Games.Add(new GameDraft("游戏")),
        appBuilderType: typeof(HeadlessPopupRootAppBuilder));

    private static async Task<ContextMenu> OpenGameMenuAsync(TestDesktop desktop, string title)
    {
        await desktop.OpenLibraryAsync();
        ContextMenu? menu = null;
        using var subscription = MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((current, _) => menu = current);
        var grid = Control<ListBox>(desktop.Window, "LibraryGrid");
        ListBoxItem? card = null;
        await desktop.WaitUntilAsync(() => (card = grid.GetVisualDescendants().OfType<ListBoxItem>()
                .SingleOrDefault(item => item.DataContext is GameCard game && game.Title == title && item.Bounds.Height > 0)) is not null,
            "library card");
        Assert.NotNull(card);
        var position = card.TranslatePoint(new Rect(card.Bounds.Size).Center, desktop.Window);
        Assert.NotNull(position);
        desktop.Window.MouseDown(position.Value, MouseButton.Right);
        desktop.Window.MouseUp(position.Value, MouseButton.Right);
        await desktop.WaitUntilAsync(() => menu?.IsOpen == true, "game context menu");
        return Assert.IsType<ContextMenu>(menu);
    }

    private static async Task<AddGameWindow> OpenAddGameAsync(TestDesktop desktop)
    {
        await desktop.OpenLibraryAsync();
        Click(desktop.Action("添加游戏"));
        return await desktop.DialogAsync<AddGameWindow>();
    }

    private static void CheckNotLocal(AddGameWindow wizard) => Control<CheckBox>(wizard, "NotLocal").IsChecked = true;
}

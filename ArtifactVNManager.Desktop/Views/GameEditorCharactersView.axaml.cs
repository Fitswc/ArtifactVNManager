using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.Views;

public partial class GameEditorCharactersView : UserControl
{
    public GameEditorCharactersView()
    {
        InitializeComponent();
        CharacterList.ItemsSource = Characters;
    }

    internal ObservableCollection<EditorCharacter> Characters { get; } = [];
    internal GameEditorWindow? Owner { get; set; }

    private void SelectCharacter(object? sender, FocusChangedEventArgs e)
    {
        if (sender is Control { DataContext: EditorCharacter character })
            CharacterList.SelectedItem = character;
    }

    private void AddCharacter(object? sender, RoutedEventArgs e)
    {
        var character = new EditorCharacter(new GameCharacter("", null));
        Characters.Add(character);
        CharacterList.SelectedItem = character;
    }

    private void RemoveCharacter(object? sender, RoutedEventArgs e)
    {
        if (CharacterList.SelectedItem is EditorCharacter character)
            Characters.Remove(character);
    }

    private void FetchCharacters(object? sender, RoutedEventArgs e) => Owner?.FetchCharacters();

    private async void PickCharacterArtwork(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: EditorCharacter character } && Owner is { } editor)
        {
            CharacterList.SelectedItem = character;
            await editor.PickCharacterArtworkAsync(character);
        }
    }

    private void ChooseCharacterImage(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: EditorCharacter character } || Owner is not { } owner)
            return;

        CharacterList.SelectedItem = character;
        _ = owner.ChooseCharacterImageAsync(character);
    }
}

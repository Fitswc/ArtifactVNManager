using System.Collections.ObjectModel;
using Avalonia.Controls;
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

    private void SelectCharacter(object? sender, SelectionChangedEventArgs e)
    {
        CharacterFields.DataContext = CharacterList.SelectedItem;
        CharacterFields.IsVisible = CharacterList.SelectedItem is EditorCharacter;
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

    private void ChooseCharacterImage(object? sender, RoutedEventArgs e) => Owner?.ChooseCharacterImage(sender, e);
}

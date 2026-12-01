using Avalonia.Controls;

namespace GalManager.Views;

public partial class GameDetailsView : UserControl
{
    public GameDetailsView()
    {
        InitializeComponent();
        Loaded += (_, _) => BackToLibrary.Focus();
    }
}

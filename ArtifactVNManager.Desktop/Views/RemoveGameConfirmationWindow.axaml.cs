using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArtifactVNManager.Views;

public partial class RemoveGameConfirmationWindow : Window
{
    public RemoveGameConfirmationWindow() => InitializeComponent();

    internal RemoveGameConfirmationWindow(string subject) : this()
    {
        RemovalMessage.Text = $"将移除{subject}，并删除对应的应用数据文件夹。文件夹之外的游戏文件和游玩记录会保留。";
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        CancelButton.Focus();
    }

    private void Confirm(object? sender, RoutedEventArgs e) => Close(true);

    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);
}

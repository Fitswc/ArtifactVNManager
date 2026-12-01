using System;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace GalManager.ViewModels;

public sealed partial class BackgroundActivity(
    MainViewModel owner,
    string title,
    int? total,
    CancellationTokenSource? cancellation) : ObservableObject, IDisposable
{
    public string Title { get; } = title;
    public int Maximum { get; } = Math.Max(1, total ?? 100);
    public bool IsIndeterminate { get; } = total is null;

    [ObservableProperty] public partial int Completed { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool CanCancel { get; private set; } = cancellation?.IsCancellationRequested == false;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        CanCancel = false;
        cancellation?.Cancel();
    }

    public void Dispose()
    {
        CanCancel = false;
        owner.EndBackgroundActivity(this);
    }
}

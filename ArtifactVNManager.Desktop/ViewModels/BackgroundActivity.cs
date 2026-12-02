using System;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ArtifactVNManager.ViewModels;

public sealed partial class BackgroundActivity(
    MainViewModel owner,
    string title,
    int? total,
    CancellationTokenSource? cancellation) : ObservableObject, IDisposable
{
    private bool _disposed;

    [ObservableProperty] public partial string Title { get; internal set; } = title;
    public int Maximum { get; } = Math.Max(1, total ?? 100);
    [ObservableProperty] public partial bool IsIndeterminate { get; private set; } = total is null;

    [ObservableProperty] public partial int Completed { get; set; }

    internal void ReportProgress(int? percent)
    {
        if (_disposed)
            return;
        if (percent is { } value)
            Completed = value;
        IsIndeterminate = percent is null;
    }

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
        _disposed = true;
        CanCancel = false;
        owner.EndBackgroundActivity(this);
    }
}

using System;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ArtifactVNManager.ViewModels;

public sealed partial class BackgroundActivity(
    MainViewModel owner,
    string title,
    int? total,
    CancellationTokenSource? cancellation,
    bool isInformation = false) : ObservableObject, IDisposable
{
    private bool _disposed;

    public bool IsInformation { get; } = isInformation;
    [ObservableProperty] public partial string Title { get; internal set; } = title;
    // Grows as pipelines report how many images they will fetch, so a bar that starts indeterminate
    // turns into a real 0..N progress once the work is measured.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    public partial int Maximum { get; private set; } = Math.Max(1, total ?? 100);
    private int _declaredTotal;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    public partial bool IsIndeterminate { get; private set; } = total is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    public partial int Completed { get; set; }

    /// <summary>Empty while the total is unknown (queued or unmeasured work).</summary>
    public string ProgressText => IsIndeterminate ? string.Empty : $"{Completed} / {Maximum}";

    internal void AddTotal(int count)
    {
        if (count <= 0)
            return;

        _declaredTotal += count;
        Maximum = Math.Max(1, _declaredTotal);
        IsIndeterminate = false;
    }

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

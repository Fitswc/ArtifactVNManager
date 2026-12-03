using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace ArtifactVNManager.Views;

internal static class OwnedWindowExtensions
{
    internal static async Task ShowOwnedAsync(this Window window, Window? owner)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClosed(object? sender, EventArgs e) => closed.TrySetResult();

        window.Closed += OnClosed;
        try
        {
            if (owner is null)
                window.Show();
            else
                window.Show(owner);
            await closed.Task;
        }
        finally
        {
            window.Closed -= OnClosed;
        }
    }

    internal static async Task ShowNextStepAsync(this Window window, Window previous, Func<bool>? restorePrevious = null)
    {
        var owner = previous.Owner as Window;
        bool previousClosed = false;
        void OnPreviousClosed(object? sender, EventArgs e) => previousClosed = true;

        previous.Closed += OnPreviousClosed;
        try
        {
            previous.Hide();
            await window.ShowOwnedAsync(owner);
        }
        finally
        {
            previous.Closed -= OnPreviousClosed;
            if (!previousClosed && (restorePrevious?.Invoke() ?? true) && owner?.IsVisible != false)
            {
                if (owner is null)
                    previous.Show();
                else
                    previous.Show(owner);
                previous.Activate();
            }
        }
    }
}

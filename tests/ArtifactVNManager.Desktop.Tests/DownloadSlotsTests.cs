using System;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.ViewModels;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

public sealed class DownloadSlotsTests
{
    [Fact]
    public void LimitIsClamped()
    {
        Assert.Equal(DownloadSlots.Minimum, new DownloadSlots(0).Limit);
        Assert.Equal(DownloadSlots.Maximum, new DownloadSlots(99).Limit);
        Assert.Equal(3, new DownloadSlots(3).Limit);
    }

    [Fact]
    public async Task WaiterBlocksUntilRelease()
    {
        var slots = new DownloadSlots(1);
        await slots.WaitAsync(CancellationToken.None);

        Task second = slots.WaitAsync(TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(second.IsCompleted);

        slots.Release();
        await second;
    }

    [Fact]
    public async Task RaisingLimitAdmitsWaitingDownload()
    {
        var slots = new DownloadSlots(1);
        await slots.WaitAsync(CancellationToken.None);
        Task waiting = slots.WaitAsync(TestContext.Current.CancellationToken);

        slots.SetLimit(2);

        await waiting;
    }

    [Fact]
    public async Task CancelledWaiterDoesNotHoldSlot()
    {
        var slots = new DownloadSlots(1);
        await slots.WaitAsync(CancellationToken.None);
        using var cancellation = new CancellationTokenSource();

        Task waiting = slots.WaitAsync(cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        slots.Release();
        await slots.WaitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RunAsyncReleasesSlotAfterFailure()
    {
        var slots = new DownloadSlots(1);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            slots.RunAsync<int>(() => Task.FromException<int>(new InvalidOperationException("boom")),
                TestContext.Current.CancellationToken));

        await slots.WaitAsync(TestContext.Current.CancellationToken);
    }
}

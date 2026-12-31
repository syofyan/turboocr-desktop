using TurboOcr.Desktop.Views;
using Xunit;

namespace TurboOcr.Desktop.Tests;

public class CloseCoordinatorTests
{
    [Fact]
    public void IdleClose_IsAllowedWithoutStartingShutdown()
    {
        var coordinator = new CloseCoordinator();

        var cancel = coordinator.HandleClosing(isRunning: false, out var startShutdown);

        Assert.False(cancel);
        Assert.False(startShutdown);
        // Close idle berikutnya tetap diizinkan.
        Assert.False(coordinator.HandleClosing(isRunning: false, out var secondStart));
        Assert.False(secondStart);
    }

    [Fact]
    public void RunningJob_RepeatedCloseDuringShutdown_KeepsCancellingUntilAutoStopCompletes()
    {
        var coordinator = new CloseCoordinator();

        var firstCancel = coordinator.HandleClosing(isRunning: true, out var firstStart);
        Assert.True(firstCancel);
        Assert.True(firstStart);

        // Klik close kedua saat ShutdownAsync masih menunggu auto-stop: wajib tetap dibatalkan.
        var secondCancel = coordinator.HandleClosing(isRunning: true, out var secondStart);
        Assert.True(secondCancel);
        Assert.False(secondStart);

        // Bahkan bila IsRunning sudah false (job selesai) tapi shutdown belum ditandai selesai.
        var thirdCancel = coordinator.HandleClosing(isRunning: false, out var thirdStart);
        Assert.True(thirdCancel);
        Assert.False(thirdStart);

        coordinator.MarkShutdownComplete();

        // Close setelah shutdown selesai diizinkan.
        var finalCancel = coordinator.HandleClosing(isRunning: true, out var finalStart);
        Assert.False(finalCancel);
        Assert.False(finalStart);
    }
}

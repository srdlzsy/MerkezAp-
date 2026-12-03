using FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGoruntuleme;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.FaturaIslemleri.FaturaGoruntuleme;

public sealed class InvoiceViewingAutomaticSynchronizationScheduleTests
{
    [Fact]
    public void BuildSlots_AddsEndTimeWhenItIsNotOnInterval()
    {
        var options = new InvoiceViewingAutomaticSynchronizationOptions
        {
            StartTime = "08:30",
            EndTime = "17:30",
            IntervalMinutes = 120,
            RunAtEndTime = true
        };

        var slots = InvoiceViewingAutomaticSynchronizationSchedule.BuildSlots(options, out var invalidReason);

        Assert.Null(invalidReason);
        Assert.Equal(
            [
                new TimeSpan(8, 30, 0),
                new TimeSpan(10, 30, 0),
                new TimeSpan(12, 30, 0),
                new TimeSpan(14, 30, 0),
                new TimeSpan(16, 30, 0),
                new TimeSpan(17, 30, 0)
            ],
            slots);
    }

    [Fact]
    public void TryGetDueSlot_ReturnsCurrentWindowSlot()
    {
        var options = new InvoiceViewingAutomaticSynchronizationOptions
        {
            StartTime = "08:30",
            EndTime = "17:30",
            IntervalMinutes = 120,
            TriggerWindowMinutes = 5
        };

        var isDue = InvoiceViewingAutomaticSynchronizationSchedule.TryGetDueSlot(
            new DateTime(2026, 7, 21, 10, 32, 0),
            options,
            out var dueSlot,
            out var invalidReason);

        Assert.True(isDue);
        Assert.Null(invalidReason);
        Assert.Equal(new TimeSpan(10, 30, 0), dueSlot);
    }

    [Fact]
    public void TryGetDueSlot_DoesNotCatchUpMissedSlots()
    {
        var options = new InvoiceViewingAutomaticSynchronizationOptions
        {
            StartTime = "08:30",
            EndTime = "17:30",
            IntervalMinutes = 120,
            TriggerWindowMinutes = 5
        };

        var isDue = InvoiceViewingAutomaticSynchronizationSchedule.TryGetDueSlot(
            new DateTime(2026, 7, 21, 9, 0, 0),
            options,
            out _,
            out var invalidReason);

        Assert.False(isDue);
        Assert.Null(invalidReason);
    }

    [Fact]
    public void TryGetMissedSlot_ReturnsLatestExpiredSlot()
    {
        var options = new InvoiceViewingAutomaticSynchronizationOptions
        {
            StartTime = "08:30",
            EndTime = "17:30",
            IntervalMinutes = 120,
            TriggerWindowMinutes = 5
        };

        var hasMissedSlot = InvoiceViewingAutomaticSynchronizationSchedule.TryGetMissedSlot(
            new DateTime(2026, 7, 21, 13, 0, 0),
            options,
            out var missedSlot,
            out var invalidReason);

        Assert.True(hasMissedSlot);
        Assert.Null(invalidReason);
        Assert.Equal(new TimeSpan(12, 30, 0), missedSlot);
    }

    [Fact]
    public void TryGetCatchUpSlot_ReturnsLatestSlotWithinOneInterval()
    {
        var options = new InvoiceViewingAutomaticSynchronizationOptions
        {
            StartTime = "07:59",
            EndTime = "23:58",
            IntervalMinutes = 180,
            TriggerWindowMinutes = 5
        };

        var shouldCatchUp = InvoiceViewingAutomaticSynchronizationSchedule.TryGetCatchUpSlot(
            new DateTime(2026, 12, 3, 13, 36, 0),
            options,
            out var catchUpSlot,
            out var invalidReason);

        Assert.True(shouldCatchUp);
        Assert.Null(invalidReason);
        Assert.Equal(new TimeSpan(10, 59, 0), catchUpSlot);
    }

    [Fact]
    public void TryGetCatchUpSlot_RejectsSlotOlderThanOneInterval()
    {
        var options = new InvoiceViewingAutomaticSynchronizationOptions
        {
            StartTime = "08:00",
            EndTime = "10:00",
            IntervalMinutes = 60,
            TriggerWindowMinutes = 5
        };

        var shouldCatchUp = InvoiceViewingAutomaticSynchronizationSchedule.TryGetCatchUpSlot(
            new DateTime(2026, 12, 3, 12, 30, 0),
            options,
            out _,
            out var invalidReason);

        Assert.False(shouldCatchUp);
        Assert.Null(invalidReason);
    }

    [Fact]
    public void TryGetNextSlot_ReturnsUpcomingSlot()
    {
        var options = new InvoiceViewingAutomaticSynchronizationOptions
        {
            StartTime = "08:30",
            EndTime = "17:30",
            IntervalMinutes = 120
        };

        var hasNextSlot = InvoiceViewingAutomaticSynchronizationSchedule.TryGetNextSlot(
            new DateTime(2026, 7, 21, 13, 0, 0),
            options,
            out var nextSlot,
            out var invalidReason);

        Assert.True(hasNextSlot);
        Assert.Null(invalidReason);
        Assert.Equal(new TimeSpan(14, 30, 0), nextSlot);
    }

    [Fact]
    public void BuildSlots_AcceptsDotSeparatedTimes()
    {
        var options = new InvoiceViewingAutomaticSynchronizationOptions
        {
            StartTime = "08.00",
            EndTime = "18.00",
            IntervalMinutes = 180,
            RunAtEndTime = true
        };

        var slots = InvoiceViewingAutomaticSynchronizationSchedule.BuildSlots(options, out var invalidReason);

        Assert.Null(invalidReason);
        Assert.Equal(
            [
                new TimeSpan(8, 0, 0),
                new TimeSpan(11, 0, 0),
                new TimeSpan(14, 0, 0),
                new TimeSpan(17, 0, 0),
                new TimeSpan(18, 0, 0)
            ],
            slots);
    }
}

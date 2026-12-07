using Fintech.Notifications.Domain;
using Xunit;

namespace Fintech.Notifications.UnitTests;

public sealed class NotificationLifecycleTests
{
    [Fact]
    public void RetryStartsANewAttemptWithoutChangingTheSnapshot()
    {
        var notification = CreateNotification();
        var snapshot = notification.Snapshot;
        notification.BeginProcessing();
        notification.StartDispatch();
        Assert.Throws<InvalidOperationException>(notification.StartDispatch);

        notification.ScheduleRetry();
        Assert.Equal(NotificationStatus.RetryScheduled, notification.Status);
        Assert.False(notification.DispatchStarted);
        notification.BeginProcessing();
        Assert.Throws<InvalidOperationException>(notification.MarkSubmitted);
        notification.StartDispatch();
        notification.MarkSubmitted();

        Assert.Same(snapshot, notification.Snapshot);
        Assert.Equal(NotificationStatus.Submitted, notification.Status);
        Assert.Throws<InvalidOperationException>(notification.BeginProcessing);
    }

    [Fact]
    public void AnUncertainSendCannotBeRetriedOrCancelled()
    {
        var notification = CreateNotification();
        notification.BeginProcessing();
        notification.StartDispatch();
        notification.MarkOutcomeUnknown();

        Assert.Throws<InvalidOperationException>(notification.ScheduleRetry);
        Assert.Throws<InvalidOperationException>(notification.BeginProcessing);
        Assert.Throws<InvalidOperationException>(notification.Cancel);
        Assert.Equal(NotificationStatus.OutcomeUnknown, notification.Status);
    }

    [Fact]
    public void CancellationIsAllowedBeforeDispatchButCannotRecallAStartedSend()
    {
        var pending = CreateNotification();
        pending.BeginProcessing();
        pending.Cancel();
        Assert.Equal(NotificationStatus.Cancelled, pending.Status);
        Assert.Throws<InvalidOperationException>(pending.BeginProcessing);

        var started = CreateNotification();
        started.BeginProcessing();
        started.StartDispatch();
        Assert.Throws<InvalidOperationException>(started.Cancel);
        Assert.Equal(NotificationStatus.Processing, started.Status);
    }

    private static Notification CreateNotification()
    {
        var credit = new CreditDetails("000123", "Example", "+12025550101", 12.5m, new DateOnly(2030, 1, 15));
        var template = new NotificationTemplate(TemplateCode.Reminder, 1, "Hello {Name}, {amount} is due on {dueDate}.");
        return new Notification(TemplateRenderer.Render(template, credit));
    }
}

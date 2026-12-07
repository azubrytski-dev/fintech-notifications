namespace Fintech.Notifications.Domain;

public enum NotificationStatus
{
    Queued,
    Processing,
    Submitted,
    RetryScheduled,
    Failed,
    OutcomeUnknown,
    Cancelled
}

public sealed class Notification
{
    public Notification(NotificationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Id = Guid.NewGuid();
        Snapshot = snapshot;
    }

    public Guid Id { get; }
    public NotificationSnapshot Snapshot { get; }
    public NotificationStatus Status { get; private set; } = NotificationStatus.Queued;
    public bool DispatchStarted { get; private set; }

    public static Notification Restore(Guid id, NotificationSnapshot snapshot, NotificationStatus status, bool dispatchStarted)
    {
        if (id == Guid.Empty || !Enum.IsDefined(status)
            || (dispatchStarted && status is NotificationStatus.Queued or NotificationStatus.RetryScheduled or NotificationStatus.Cancelled)
            || (!dispatchStarted && status is NotificationStatus.Submitted or NotificationStatus.OutcomeUnknown))
        {
            throw new InvalidOperationException("Stored notification state is invalid.");
        }

        return new Notification(id, snapshot, status, dispatchStarted);
    }

    private Notification(Guid id, NotificationSnapshot snapshot, NotificationStatus status, bool dispatchStarted)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Id = id;
        Snapshot = snapshot;
        Status = status;
        DispatchStarted = dispatchStarted;
    }

    public void BeginProcessing()
    {
        if (Status is not (NotificationStatus.Queued or NotificationStatus.RetryScheduled))
        {
            throw new InvalidOperationException("Only queued or retry-scheduled notifications can start processing.");
        }

        Status = NotificationStatus.Processing;
    }

    public void StartDispatch()
    {
        RequireProcessing();
        if (DispatchStarted)
        {
            throw new InvalidOperationException("Dispatch has already started for this attempt.");
        }

        DispatchStarted = true;
    }

    public void MarkSubmitted()
    {
        RequireDispatchStarted();
        Status = NotificationStatus.Submitted;
    }

    public void ScheduleRetry()
    {
        RequireDispatchStarted();
        Status = NotificationStatus.RetryScheduled;
        DispatchStarted = false;
    }

    public void MarkFailed()
    {
        RequireProcessing();
        Status = NotificationStatus.Failed;
    }

    public void MarkOutcomeUnknown()
    {
        RequireDispatchStarted();
        Status = NotificationStatus.OutcomeUnknown;
    }

    public void Cancel()
    {
        if (Status is not (NotificationStatus.Queued or NotificationStatus.RetryScheduled or NotificationStatus.Processing)
            || DispatchStarted)
        {
            throw new InvalidOperationException("Only pending notifications whose dispatch has not started can be cancelled.");
        }

        Status = NotificationStatus.Cancelled;
    }

    private void RequireProcessing()
    {
        if (Status != NotificationStatus.Processing)
        {
            throw new InvalidOperationException("Notification must be processing.");
        }
    }

    private void RequireDispatchStarted()
    {
        RequireProcessing();
        if (!DispatchStarted)
        {
            throw new InvalidOperationException("Notification dispatch has not started.");
        }
    }
}

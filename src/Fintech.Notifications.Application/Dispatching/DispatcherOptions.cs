namespace Fintech.Notifications.Application.Dispatching;

public sealed class DispatcherOptions
{
    public bool Enabled { get; set; } = true;
    public int PollDelayMilliseconds { get; set; } = 1000;
    public int LeaseSeconds { get; set; } = 60;
    public int SendTimeoutSeconds { get; set; } = 10;
    public int MaxAttempts { get; set; } = 3;
    public int InitialRetryDelaySeconds { get; set; } = 2;
    public int MaxRetryDelaySeconds { get; set; } = 300;

    public void Validate()
    {
        if (PollDelayMilliseconds < 10 || SendTimeoutSeconds < 1 || (long)LeaseSeconds < (long)SendTimeoutSeconds + 10
            || MaxAttempts < 1 || InitialRetryDelaySeconds < 1 || MaxRetryDelaySeconds < InitialRetryDelaySeconds)
        {
            throw new InvalidOperationException("Dispatcher timing and attempt limits must be positive; lease duration must exceed the send timeout by at least 10 seconds.");
        }
    }

    public TimeSpan RetryDelay(int attemptNumber, TimeSpan? retryAfter)
    {
        var upper = Math.Min(MaxRetryDelaySeconds, InitialRetryDelaySeconds * Math.Pow(2, Math.Min(attemptNumber - 1, 30)));
        var seconds = upper * (0.5 + Random.Shared.NextDouble() * 0.5);
        return TimeSpan.FromSeconds(Math.Max(seconds, retryAfter?.TotalSeconds ?? 0));
    }
}

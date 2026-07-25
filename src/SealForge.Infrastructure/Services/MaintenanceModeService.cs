namespace SealForge.Infrastructure.Services;

/// <summary>
/// Coordinates exclusive application maintenance operations such as PostgreSQL restore.
/// A lease keeps maintenance mode enabled until the operation is complete.
/// </summary>
public sealed class MaintenanceModeService
{
    private readonly object _sync = new();
    private MaintenanceLease? _activeLease;

    public bool IsEnabled
    {
        get
        {
            lock (_sync)
                return _activeLease is not null;
        }
    }

    public string? Reason
    {
        get
        {
            lock (_sync)
                return _activeLease?.Reason;
        }
    }

    public DateTimeOffset? StartedAt
    {
        get
        {
            lock (_sync)
                return _activeLease?.StartedAt;
        }
    }

    /// <summary>
    /// Enters maintenance mode and returns an exclusive lease.
    /// </summary>
    public IDisposable Enter(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Maintenance reason is required.", nameof(reason));

        lock (_sync)
        {
            if (_activeLease is not null)
                throw new InvalidOperationException(
                    $"Maintenance mode is already active: {_activeLease.Reason}");

            var lease = new MaintenanceLease(this, reason.Trim(), DateTimeOffset.UtcNow);
            _activeLease = lease;
            return lease;
        }
    }

    private void Exit(MaintenanceLease lease)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_activeLease, lease))
                _activeLease = null;
        }
    }

    private sealed class MaintenanceLease : IDisposable
    {
        private readonly MaintenanceModeService _owner;
        private int _disposed;

        public MaintenanceLease(MaintenanceModeService owner, string reason, DateTimeOffset startedAt)
        {
            _owner = owner;
            Reason = reason;
            StartedAt = startedAt;
        }

        public string Reason { get; }
        public DateTimeOffset StartedAt { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                _owner.Exit(this);
        }
    }
}

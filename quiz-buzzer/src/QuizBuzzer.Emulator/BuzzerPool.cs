using Microsoft.Extensions.Options;

namespace QuizBuzzer.Emulator;

/// <summary>One player's right to use a buzzer. Kept in the player's encrypted cookie.</summary>
/// <param name="BuzzerId">The buzzer.</param>
/// <param name="Key">Different each time the buzzer is given to someone, so that an old right stops working.</param>
public sealed record BuzzerLease(string BuzzerId, string Key);

/// <summary>Gives each player a buzzer of their own, for as long as they need it.</summary>
public interface IBuzzerPool
{
    /// <summary>Gives a player a buzzer, or returns null if none is free.</summary>
    /// <param name="previous">The player's last lease. They keep that buzzer if possible.</param>
    BuzzerLease? Take(BuzzerLease? previous);

    /// <summary>Whether this lease still works.</summary>
    bool IsValid(BuzzerLease lease);

    /// <summary>
    /// Returns the player's buzzer when they open its page, or null if the lease no longer works. A buzzer stays with its
    /// player while a page is open, so call <see cref="Close"/> afterwards.
    /// </summary>
    IEmulatedBuzzer? Open(BuzzerLease lease);

    /// <summary>Says that the player has closed a page.</summary>
    void Close(BuzzerLease lease);

    /// <summary>Called after a buzzer is taken back from an idle player, from any thread.</summary>
    event Action<BuzzerLease>? TakenBack;
}

/// <summary>
/// Keeps every buzzer connected all the time, and remembers in memory who has which. A buzzer in a game always stays with
/// its player. Any other is taken back if its player leaves, or waits for too long, so that nobody can use up the pool.
/// </summary>
/// <remarks>
/// After a restart, players get their buzzers back by showing the lease in their cookie. So does a player who was away for
/// too long, if the buzzer is still free.
/// </remarks>
public sealed partial class BuzzerPool : BackgroundService, IBuzzerPool
{
    /// <summary>How long a buzzer that is not in a game is kept after its page was closed.</summary>
    /// <remarks>A phone that locks its screen also closes the page after a while.</remarks>
    public static readonly TimeSpan AwayLimit = TimeSpan.FromMinutes(5);

    /// <summary>How long a buzzer that is not in a game is kept, even with its page open.</summary>
    public static readonly TimeSpan WaitingLimit = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time;
    private readonly ILogger<BuzzerPool> _logger;
    private readonly SortedDictionary<string, Slot> _slots;

    // Protects the slots. Never held while waiting for anything.
    private readonly Lock _lock = new();

    public BuzzerPool(
        IEmulatedBuzzerFactory factory, IOptions<EmulatorSettings> settings, TimeProvider time, ILogger<BuzzerPool> logger)
    {
        _time = time;
        _logger = logger;
        _slots = new(
            EmulatorSettings.ParseIds(settings.Value.PlayerBuzzers).ToDictionary(id => id, id => new Slot(factory.Create(id))),
            StringComparer.Ordinal);
    }

    public event Action<BuzzerLease>? TakenBack;

    public BuzzerLease? Take(BuzzerLease? previous)
    {
        lock (_lock)
        {
            if (previous is not null && _slots.TryGetValue(previous.BuzzerId, out var own))
            {
                if (own.Lease == previous)
                {
                    return previous;
                }

                if (own.CanReturnToPlayer)
                {
                    return Give(own, previous);
                }
            }

            var free = _slots.Values.FirstOrDefault(slot => slot.IsFree);

            return free is null ? null : Give(free, new(free.Buzzer.Id, Guid.NewGuid().ToString()));
        }
    }

    public bool IsValid(BuzzerLease lease)
    {
        lock (_lock)
        {
            return Find(lease) is not null;
        }
    }

    public IEmulatedBuzzer? Open(BuzzerLease lease)
    {
        lock (_lock)
        {
            // After a restart, players open their page again without asking for a buzzer first.
            if (Find(lease) is null && _slots.TryGetValue(lease.BuzzerId, out var own) && own.CanReturnToPlayer)
            {
                Give(own, lease);
            }

            if (Find(lease) is not { } slot)
            {
                return null;
            }

            slot.OpenPages++;

            return slot.Buzzer;
        }
    }

    public void Close(BuzzerLease lease)
    {
        lock (_lock)
        {
            if (Find(lease) is { } slot)
            {
                slot.OpenPages--;
                slot.LastSeen = _time.GetUtcNow();
            }
        }
    }

    /// <summary>Takes back the buzzers of idle players. Runs regularly in the background.</summary>
    public void TakeBackIdle()
    {
        var takenBack = new List<BuzzerLease>();
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            foreach (var slot in _slots.Values)
            {
                if (slot.Lease is not { } lease)
                {
                    continue;
                }

                // Without a state, it may be in a game.
                if (!slot.Buzzer.HasState || slot.Buzzer.State.Assigned)
                {
                    slot.LastSeen = slot.WaitingSince = now;
                }
                else if (slot.OpenPages > 0)
                {
                    slot.LastSeen = now;
                }

                if (now - slot.LastSeen >= AwayLimit || now - slot.WaitingSince >= WaitingLimit)
                {
                    slot.Lease = null;
                    takenBack.Add(lease);
                }
            }
        }

        foreach (var lease in takenBack)
        {
            LogTakenBack(lease.BuzzerId);
            TakenBack?.Invoke(lease);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var running = _slots.Values.Select(slot => slot.Buzzer.RunAsync(stoppingToken)).ToList();
        using var timer = new PeriodicTimer(CheckInterval, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                TakeBackIdle();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The service is stopping.
        }

        await Task.WhenAll(running);
        foreach (var slot in _slots.Values)
        {
            await slot.Buzzer.DisposeAsync();
        }
    }

    // Find and Give need the lock.
    private Slot? Find(BuzzerLease lease) =>
        _slots.TryGetValue(lease.BuzzerId, out var slot) && slot.Lease == lease ? slot : null;

    private BuzzerLease Give(Slot slot, BuzzerLease lease)
    {
        slot.Lease = lease;
        slot.WasGiven = true;
        slot.OpenPages = 0;
        slot.LastSeen = slot.WaitingSince = _time.GetUtcNow();
        LogGiven(lease.BuzzerId);

        return lease;
    }

    private sealed class Slot(IEmulatedBuzzer buzzer)
    {
        public IEmulatedBuzzer Buzzer => buzzer;

        /// <summary>Who has the buzzer, or null if nobody does.</summary>
        public BuzzerLease? Lease { get; set; }

        /// <summary>Whether anyone has had the buzzer since the service started.</summary>
        public bool WasGiven { get; set; }

        public int OpenPages { get; set; }

        public DateTimeOffset LastSeen { get; set; }

        public DateTimeOffset WaitingSince { get; set; }

        /// <summary>
        /// Whether a new player can have the buzzer. Not if it is in a game: that place belongs to someone else.
        /// </summary>
        public bool IsFree => Lease is null && Buzzer.HasState && !Buzzer.State.Assigned;

        /// <summary>
        /// Whether a player with an old lease can have the buzzer back. After a restart they can, even if it is in a game,
        /// because the place is theirs. Otherwise it was taken back, so any game that it is in now is not theirs.
        /// </summary>
        public bool CanReturnToPlayer => IsFree || (Lease is null && !WasGiven);
    }

    [LoggerMessage(LogLevel.Information, "{BuzzerId} was given to a player")]
    private partial void LogGiven(string buzzerId);

    [LoggerMessage(LogLevel.Information, "{BuzzerId} was taken back from an idle player")]
    private partial void LogTakenBack(string buzzerId);
}

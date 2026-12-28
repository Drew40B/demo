using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace QuizBuzzer.Emulator;

/// <summary>A player without a physical buzzer.</summary>
/// <param name="BuzzerId">Their buzzer.</param>
/// <param name="Key">The secret in the link of a player who uses a browser, or null if the buzzer presses by itself.</param>
public sealed record EmulatedPlayer(string BuzzerId, string? Key);

/// <summary>The players that hosts have added.</summary>
public interface IEmulatedPlayers
{
    IReadOnlyList<EmulatedPlayer> List();

    /// <summary>Creates a buzzer and connects it. Returns null if all of them are in use.</summary>
    /// <param name="virtualPlayer">Whether it presses by itself, instead of on a web page.</param>
    EmulatedPlayer? Add(bool virtualPlayer);

    /// <summary>Returns the buzzer that a link is for, or null if the link does not work any more.</summary>
    IEmulatedBuzzer? Find(string key);

    /// <summary>Called with the key of a player who was removed, from any thread.</summary>
    event Action<string>? Removed;
}

/// <summary>Runs one buzzer for each player, and removes it soon after it has left its game.</summary>
/// <remarks>
/// A buzzer learns from its own state whether it is in a game, so nobody has to say when it is no longer needed. The players
/// are saved in a file. After a restart, their links still work and their buzzers connect again.
/// </remarks>
public sealed partial class EmulatedPlayers(
    IEmulatedBuzzerFactory factory, IOptions<EmulatorSettings> settings, TimeProvider time, ILogger<EmulatedPlayers> logger)
    : BackgroundService, IEmulatedPlayers
{
    /// <summary>How long a buzzer that is not in a game is kept. A new one is assigned to a game within this time.</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(5);

    // Protects the slots and the file.
    private readonly Lock _lock = new();
    private readonly SortedDictionary<string, Slot> _slots = new(StringComparer.Ordinal);

    public event Action<string>? Removed;

    public IReadOnlyList<EmulatedPlayer> List()
    {
        lock (_lock)
        {
            return [.. Current.Select(slot => slot.Player)];
        }
    }

    public EmulatedPlayer? Add(bool virtualPlayer)
    {
        lock (_lock)
        {
            if (factory.Ids.FirstOrDefault(id => !_slots.ContainsKey(id)) is not { } buzzerId)
            {
                return null;
            }

            var player = new EmulatedPlayer(
                buzzerId, virtualPlayer ? null : RandomNumberGenerator.GetHexString(32, lowercase: true));
            Start(player);
            Save();
            LogAdded(buzzerId, virtualPlayer);

            return player;
        }
    }

    public IEmulatedBuzzer? Find(string key)
    {
        lock (_lock)
        {
            return Current.FirstOrDefault(slot => slot.Player.Key == key)?.Buzzer;
        }
    }

    // Finishes before the pages and the API can be used, so that no buzzer is given out twice.
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            foreach (var player in Load().Where(player => factory.Ids.Contains(player.BuzzerId)))
            {
                Start(player);
            }
        }

        return base.StartAsync(cancellationToken);
    }

    /// <summary>Removes the buzzers that have not been in a game for a while. Runs regularly in the background.</summary>
    public async Task RemoveIdleAsync()
    {
        List<Slot> idle;
        lock (_lock)
        {
            var now = time.GetUtcNow();
            foreach (var slot in Current)
            {
                // Without a state, it may be in a game.
                if (!slot.Buzzer.HasState || slot.Buzzer.State.Assigned)
                {
                    slot.IdleSince = now;
                }
            }

            idle = [.. Current.Where(slot => now - slot.IdleSince >= IdleLimit)];
            idle.ForEach(slot => slot.Removing = true);
            if (idle.Count > 0)
            {
                Save();
            }
        }

        foreach (var slot in idle)
        {
            if (slot.Player.Key is { } key)
            {
                Removed?.Invoke(key);
            }

            // The ID can be used again only once this connection has closed, or the two would disconnect each other.
            await slot.StopAsync();
            lock (_lock)
            {
                _slots.Remove(slot.Player.BuzzerId);
            }

            LogRemoved(slot.Player.BuzzerId);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CheckInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RemoveIdleAsync();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The service is stopping.
        }

        List<Slot> remaining;
        lock (_lock)
        {
            remaining = [.. _slots.Values];
        }

        await Task.WhenAll(remaining.Select(slot => slot.StopAsync()));
    }

    // The members below need the lock.
    private IEnumerable<Slot> Current => _slots.Values.Where(slot => !slot.Removing);

    private void Start(EmulatedPlayer player) =>
        _slots.Add(player.BuzzerId, new(player, factory.Create(player.BuzzerId), time.GetUtcNow()));

    private EmulatedPlayer[] Load() => File.Exists(settings.Value.BuzzersFile)
        ? JsonSerializer.Deserialize<EmulatedPlayer[]>(File.ReadAllText(settings.Value.BuzzersFile)) ?? []
        : [];

    // Replaces the file in one step, so that a crash cannot leave half of it.
    private void Save()
    {
        var file = settings.Value.BuzzersFile;
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(Current.Select(slot => slot.Player)));
        File.Move(file + ".new", file, overwrite: true);
    }

    private sealed class Slot
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _running;

        public Slot(EmulatedPlayer player, IEmulatedBuzzer buzzer, DateTimeOffset now)
        {
            Player = player;
            Buzzer = buzzer;
            IdleSince = now;
            _running = Task.WhenAll(
                buzzer.RunAsync(_stop.Token),
                player.Key is null ? PressAsync(_stop.Token) : Task.CompletedTask);
        }

        public EmulatedPlayer Player { get; }

        public IEmulatedBuzzer Buzzer { get; }

        public DateTimeOffset IdleSince { get; set; }

        public bool Removing { get; set; }

        public async Task StopAsync()
        {
            await _stop.CancelAsync();
            await _running;
            await Buzzer.DisposeAsync();
            _stop.Dispose();
        }

        // Presses whenever the buzzer is open.
        private async Task PressAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // React like a person would. This also tries again if a press was lost and the round is still open.
                await Task.Delay(Random.Shared.Next(200, 1000), cancellationToken)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (!cancellationToken.IsCancellationRequested)
                {
                    await Buzzer.PressAsync();
                }
            }
        }
    }

    [LoggerMessage(LogLevel.Information, "{BuzzerId} was added (virtual: {VirtualPlayer})")]
    private partial void LogAdded(string buzzerId, bool virtualPlayer);

    [LoggerMessage(LogLevel.Information, "{BuzzerId} was removed, because it is not in a game")]
    private partial void LogRemoved(string buzzerId);
}

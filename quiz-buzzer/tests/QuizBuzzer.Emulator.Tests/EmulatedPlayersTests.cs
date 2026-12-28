using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuizBuzzer.Mqtt;
using Xunit;

namespace QuizBuzzer.Emulator.Tests;

/// <summary>Checks which buzzers exist, with a clock that the tests move and buzzers that are not connected.</summary>
public sealed class EmulatedPlayersTests : IDisposable
{
    private static readonly BuzzerState InGame = new(true);

    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private readonly Clock _clock = new();
    private readonly FakeBuzzers _buzzers = new();
    private readonly EmulatedPlayers _players;

    public EmulatedPlayersTests() => _players = New(_buzzers);

    public void Dispose()
    {
        _players.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Each_player_gets_a_different_buzzer_until_none_are_left()
    {
        Assert.Empty(_players.List());

        var web = _players.Add(virtualPlayer: false)!;
        var robot = _players.Add(virtualPlayer: true)!;

        Assert.Equal(["web-01", "web-02"], [web.BuzzerId, robot.BuzzerId]);
        Assert.Null(_players.Add(virtualPlayer: false));
        Assert.Equal([web, robot], _players.List());
    }

    [Fact]
    public void Only_the_right_link_opens_a_buzzer()
    {
        var web = _players.Add(virtualPlayer: false)!;
        var robot = _players.Add(virtualPlayer: true)!;

        Assert.Equal("web-01", _players.Find(web.Key!)!.Id);
        Assert.Null(_players.Find("guess"));
        Assert.Null(_players.Find(""));
        Assert.Null(robot.Key);
    }

    [Fact]
    public async Task Only_virtual_players_press_by_themselves()
    {
        _players.Add(virtualPlayer: false);
        _players.Add(virtualPlayer: true);

        await _buzzers["web-02"].Pressed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(_buzzers["web-01"].Pressed.IsCompleted);
    }

    [Fact]
    public async Task A_buzzer_is_removed_once_it_has_left_its_game()
    {
        var removed = new List<string>();
        _players.Removed += removed.Add;
        var player = _players.Add(virtualPlayer: false)!;
        var buzzer = _buzzers["web-01"];
        buzzer.Set(InGame);
        await PassTimeAsync(EmulatedPlayers.IdleLimit * 10);
        Assert.NotNull(_players.Find(player.Key!));

        buzzer.Set(BuzzerState.Unassigned);
        await PassTimeAsync(EmulatedPlayers.IdleLimit - TimeSpan.FromSeconds(1));
        Assert.NotNull(_players.Find(player.Key!));
        await PassTimeAsync(TimeSpan.FromSeconds(1));

        Assert.Null(_players.Find(player.Key!));
        Assert.Equal([player.Key!], removed);
        Assert.True(buzzer.Disposed);
        // The next player can have the ID, but the old link does not open it.
        Assert.Equal("web-01", _players.Add(virtualPlayer: false)!.BuzzerId);
        Assert.Null(_players.Find(player.Key!));
    }

    [Fact]
    public async Task A_buzzer_that_may_be_in_a_game_is_kept()
    {
        var player = _players.Add(virtualPlayer: false)!;

        // The gateway has not told it anything yet.
        await PassTimeAsync(EmulatedPlayers.IdleLimit * 10);

        Assert.NotNull(_players.Find(player.Key!));
    }

    [Fact]
    public async Task Players_survive_a_restart()
    {
        var web = _players.Add(virtualPlayer: false)!;
        _players.Add(virtualPlayer: true);
        _buzzers["web-02"].Set(BuzzerState.Unassigned);
        await PassTimeAsync(EmulatedPlayers.IdleLimit);

        using var restarted = New(new());
        await restarted.StartAsync(TestContext.Current.CancellationToken);

        // Not the one that was removed before.
        Assert.Equal([web], restarted.List());
        Assert.Equal("web-01", restarted.Find(web.Key!)!.Id);
        Assert.Equal("web-02", restarted.Add(virtualPlayer: true)!.BuzzerId);
        await restarted.StopAsync(TestContext.Current.CancellationToken);
    }

    private EmulatedPlayers New(FakeBuzzers buzzers) => new(
        buzzers,
        Options.Create(new EmulatorSettings { BuzzersFile = Path.Combine(_folder, "buzzers.json") }),
        _clock,
        NullLogger<EmulatedPlayers>.Instance);

    // The service checks regularly, so check before the time passes and afterwards.
    private async Task PassTimeAsync(TimeSpan time)
    {
        await _players.RemoveIdleAsync();
        _clock.Now += time;
        await _players.RemoveIdleAsync();
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeBuzzers : IEmulatedBuzzerFactory
    {
        private readonly Dictionary<string, FakeBuzzer> _latest = [];

        public FakeBuzzer this[string id] => _latest[id];

        public IReadOnlyList<string> Ids => ["web-01", "web-02"];

        public IEmulatedBuzzer Create(string buzzerId) => _latest[buzzerId] = new(buzzerId);
    }

    private sealed class FakeBuzzer(string id) : IEmulatedBuzzer
    {
        private readonly TaskCompletionSource _pressed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event Action<BuzzerState>? StateChanged;

        public string Id => id;

        public BuzzerState State { get; private set; } = BuzzerState.Unassigned;

        public bool HasState { get; private set; }

        public bool Disposed { get; private set; }

        public Task Pressed => _pressed.Task;

        public void Set(BuzzerState state)
        {
            State = state;
            HasState = true;
            StateChanged?.Invoke(state);
        }

        public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> PressAsync()
        {
            _pressed.TrySetResult();

            return Task.FromResult(true);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;

            return ValueTask.CompletedTask;
        }
    }
}

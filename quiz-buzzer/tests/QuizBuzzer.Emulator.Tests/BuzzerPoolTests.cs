using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuizBuzzer.Mqtt;
using Xunit;

namespace QuizBuzzer.Emulator.Tests;

/// <summary>Checks who gets which buzzer, with a clock that the tests move and buzzers that are not connected.</summary>
public sealed class BuzzerPoolTests : IDisposable
{
    private static readonly BuzzerState InGame = new(true);

    private readonly Clock _clock = new();
    private readonly FakeBuzzers _buzzers = new();
    private readonly BuzzerPool _pool;

    public BuzzerPoolTests()
    {
        _pool = NewPool();
        SetAll(BuzzerState.Unassigned);
    }

    public void Dispose() => _pool.Dispose();

    [Fact]
    public void Every_player_gets_a_buzzer_of_their_own_until_none_are_left()
    {
        var first = _pool.Take(null)!;
        var second = _pool.Take(null)!;

        Assert.Equal(["web-04", "web-05"], [first.BuzzerId, second.BuzzerId]);
        Assert.Null(_pool.Take(null));
        // Asking again, for example with a double click, does not use up another.
        Assert.Equal(first, _pool.Take(first));
    }

    [Fact]
    public async Task Players_who_join_at_the_same_moment_never_share_a_buzzer()
    {
        var leases = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => _pool.Take(null))));

        Assert.Equal(["web-04", "web-05"], leases.OfType<BuzzerLease>().Select(lease => lease.BuzzerId).Order());
    }

    [Fact]
    public void A_lease_works_only_for_its_own_buzzer_and_player()
    {
        var lease = _pool.Take(null)!;

        Assert.Equal("web-04", _pool.Open(lease)!.Id);
        Assert.Null(_pool.Open(lease with { Key = "guess" }));
        Assert.Null(_pool.Open(lease with { BuzzerId = "web-99" }));
        Assert.False(_pool.IsValid(lease with { Key = "guess" }));
    }

    [Fact]
    public void New_players_do_not_get_a_buzzer_that_is_or_may_be_in_a_game()
    {
        _buzzers["web-04"].Set(InGame);
        Assert.Equal("web-05", _pool.Take(null)!.BuzzerId);

        // Just started, so the buzzers have not been told their states.
        using var restarted = NewPool();
        Assert.Null(restarted.Take(null));
    }

    [Fact]
    public void A_buzzer_is_taken_back_after_its_player_leaves()
    {
        var takenBack = new List<BuzzerLease>();
        _pool.TakenBack += takenBack.Add;
        var lease = _pool.Take(null)!;
        _pool.Open(lease);
        PassTime(BuzzerPool.AwayLimit * 2);
        Assert.True(_pool.IsValid(lease));

        _pool.Close(lease);
        PassTime(BuzzerPool.AwayLimit - TimeSpan.FromSeconds(1));
        Assert.True(_pool.IsValid(lease));
        PassTime(TimeSpan.FromSeconds(1));

        Assert.False(_pool.IsValid(lease));
        Assert.Equal([lease], takenBack);
        Assert.NotEqual(lease, _pool.Take(null));
        Assert.Null(_pool.Open(lease));
    }

    [Fact]
    public void An_open_page_does_not_keep_a_buzzer_for_ever()
    {
        var lease = _pool.Take(null)!;
        _pool.Open(lease);

        PassTime(BuzzerPool.WaitingLimit);

        Assert.False(_pool.IsValid(lease));
    }

    [Fact]
    public void A_buzzer_in_a_game_stays_with_its_player()
    {
        var lease = _pool.Take(null)!;
        _buzzers["web-04"].Set(InGame);
        PassTime(BuzzerPool.WaitingLimit * 2);
        Assert.True(_pool.IsValid(lease));

        // The limits start again when the game ends.
        _buzzers["web-04"].Set(BuzzerState.Unassigned);
        PassTime(BuzzerPool.AwayLimit - TimeSpan.FromSeconds(1));
        Assert.True(_pool.IsValid(lease));
        PassTime(TimeSpan.FromSeconds(1));
        Assert.False(_pool.IsValid(lease));
    }

    [Fact]
    public void A_player_who_was_away_gets_the_same_buzzer_back_only_if_nobody_else_uses_it()
    {
        var lease = _pool.Take(null)!;
        PassTime(BuzzerPool.AwayLimit);
        Assert.Equal(lease, _pool.Take(lease));

        // The host has given its place to somebody else.
        PassTime(BuzzerPool.AwayLimit);
        _buzzers["web-04"].Set(InGame);
        Assert.Null(_pool.Open(lease));
        Assert.Equal("web-05", _pool.Take(lease)!.BuzzerId);
    }

    [Fact]
    public void Players_keep_their_buzzers_in_a_game_when_the_emulator_restarts()
    {
        var lease = _pool.Take(null)!;

        using var restarted = NewPool();
        SetAll(InGame);

        Assert.Null(restarted.Take(null));
        Assert.Equal("web-04", restarted.Open(lease)!.Id);
        Assert.True(restarted.IsValid(lease));
    }

    private BuzzerPool NewPool() => new(
        _buzzers,
        Options.Create(new EmulatorSettings { PlayerBuzzers = "web-04,web-05" }),
        _clock,
        NullLogger<BuzzerPool>.Instance);

    private void SetAll(BuzzerState state)
    {
        _buzzers["web-04"].Set(state);
        _buzzers["web-05"].Set(state);
    }

    // The pool checks regularly, so check before the time passes and afterwards.
    private void PassTime(TimeSpan time)
    {
        _pool.TakeBackIdle();
        _clock.Now += time;
        _pool.TakeBackIdle();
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

        public IEmulatedBuzzer Create(string buzzerId) => _latest[buzzerId] = new(buzzerId);
    }

    private sealed class FakeBuzzer(string id) : IEmulatedBuzzer
    {
        public event Action<BuzzerState>? StateChanged;

        public string Id => id;

        public BuzzerState State { get; private set; } = BuzzerState.Unassigned;

        public bool HasState { get; private set; }

        public void Set(BuzzerState state)
        {
            State = state;
            HasState = true;
            StateChanged?.Invoke(state);
        }

        public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> PressAsync() => Task.FromResult(true);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

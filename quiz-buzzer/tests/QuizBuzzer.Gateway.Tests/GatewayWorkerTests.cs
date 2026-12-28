using System.Threading.Channels;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using QuizBuzzer.Contracts;
using QuizBuzzer.Mqtt;
using Xunit;

namespace QuizBuzzer.Gateway.Tests;

/// <summary>Runs the gateway between a broker and a game service that are both stand-ins.</summary>
public sealed class GatewayWorkerTests : IAsyncLifetime
{
    private readonly CancellationTokenSource _timeout =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    private readonly FakeBroker _broker = new();
    private readonly FakePressService _game = new();
    private readonly FakeBuzzerService _statuses = new();
    private readonly FakeGameListener _games = new();
    private readonly GatewayWorker _gateway;

    public GatewayWorkerTests()
    {
        var states = new StatePublisher(_broker, NullLogger<StatePublisher>.Instance);
        var presses = new PressForwarder(_game, NullLogger<PressForwarder>.Instance);
        var statuses = new StatusReporter(_statuses, NullLogger<StatusReporter>.Instance);
        _games.States = states;
        _gateway = new(_broker, presses, states, statuses, _games, NullLogger<GatewayWorker>.Instance);
    }

    public async ValueTask InitializeAsync()
    {
        _timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await _gateway.StartAsync(_timeout.Token);

        // The gateway starts in the background, and would miss anything sent before it listens.
        await _broker.Listening.WaitAsync(_timeout.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _gateway.StopAsync(CancellationToken.None);
        _gateway.Dispose();
        _timeout.Dispose();
    }

    [Fact]
    public async Task Only_presses_made_just_now_reach_the_game()
    {
        _broker.Receive(BuzzerTopics.Press("a"), """{"roundId":"old","reactionMs":1}""", retained: true);
        _broker.Receive(BuzzerTopics.Press("a"), "nonsense");
        _broker.Receive(BuzzerTopics.Press("a"), """{"roundId":"r1","reactionMs":250}""");
        _broker.Receive(BuzzerTopics.Press("b"), """{"roundId":"r1","reactionMs":300}""");

        // Two arrive, in either order, because presses are sent at the same time.
        SubmitPressRequest[] received =
            [await _game.Presses.ReadAsync(_timeout.Token), await _game.Presses.ReadAsync(_timeout.Token)];

        Assert.Equal(
            [
                new SubmitPressRequest { BuzzerId = "a", RoundId = "r1", ReactionMs = 250 },
                new SubmitPressRequest { BuzzerId = "b", RoundId = "r1", ReactionMs = 300 },
            ],
            received.OrderBy(press => press.BuzzerId));

        // Stopping waits for anything still being sent, so an old press could not slip through after the others.
        await _gateway.StopAsync(_timeout.Token);
        Assert.False(_game.Presses.TryRead(out _));
    }

    [Fact]
    public async Task A_buzzer_that_reconnects_is_told_its_state_again()
    {
        var game = new GameView { GameId = "g", Round = new() { RoundId = "r1" } };
        game.Players.Add(new PlayerView { BuzzerId = "a", Open = true });
        _games.States.OnGamesChanged(new() { Snapshot = true, Games = { game } });
        var state = new BrokerMessage(BuzzerTopics.State("a"), MessageJson.Write(new BuzzerState(true, "r1", Open: true)), true);
        Assert.Equal(state, await _broker.Sent.ReadAsync(_timeout.Token));

        _broker.Receive(BuzzerTopics.Status("a"), BuzzerStatus.Offline);
        _broker.Receive(BuzzerTopics.Status("a"), BuzzerStatus.Online);

        Assert.Equal(state, await _broker.Sent.ReadAsync(_timeout.Token));
    }

    [Fact]
    public async Task A_buzzer_that_never_stops_pressing_does_not_hold_up_the_others()
    {
        // The game service does not answer, so every press stays on its way.
        _game.Answer = new TaskCompletionSource<SubmitPressResponse>().Task;
        for (var i = 0; i < 2000; i++)
        {
            _broker.Receive(BuzzerTopics.Press("faulty"), """{"roundId":"r1","reactionMs":1}""");
        }

        _broker.Receive(BuzzerTopics.Press("b"), """{"roundId":"r1","reactionMs":300}""");

        var received = new List<string>();
        while (!received.Contains("b"))
        {
            received.Add((await _game.Presses.ReadAsync(_timeout.Token)).BuzzerId);
        }

        // Presses are sent at the same time, so any of the faulty buzzer's may still follow.
        Assert.InRange(received.Count, 1, 4);
    }

    [Fact]
    public async Task A_buzzer_can_press_again_once_its_earlier_presses_were_answered()
    {
        for (var i = 0; i < 10; i++)
        {
            var round = $"r{i}";
            _broker.Receive(BuzzerTopics.Press("a"), MessageJson.Write(new PressMessage(round, 1)));

            Assert.Equal(round, (await _game.Presses.ReadAsync(_timeout.Token)).RoundId);
            // The allowance returns a moment after the answer.
            await Task.Delay(20, _timeout.Token);
        }
    }

    [Fact]
    public async Task The_game_service_learns_each_status_even_if_it_was_unavailable()
    {
        _statuses.Failures = 1;
        _broker.Receive(BuzzerTopics.Status("a"), BuzzerStatus.Online, retained: true);
        Assert.Equal(new() { BuzzerId = "a", Online = true }, await _statuses.Reports.ReadAsync(_timeout.Token));

        _broker.Receive(BuzzerTopics.Status("a"), BuzzerStatus.Offline);
        Assert.Equal(new() { BuzzerId = "a", Online = false }, await _statuses.Reports.ReadAsync(_timeout.Token));
    }

    private sealed class FakeBroker : IBrokerConnection
    {
        private readonly Channel<BrokerMessage> _sent = Channel.CreateUnbounded<BrokerMessage>();
        private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action<BrokerMessage> _onMessage = _ => { };

        /// <summary>Completes when the gateway is ready to receive messages.</summary>
        public Task Listening => _listening.Task;

        /// <summary>What the gateway has published.</summary>
        public ChannelReader<BrokerMessage> Sent => _sent.Reader;

        /// <summary>Passes a message to the gateway, as if a buzzer had sent it.</summary>
        public void Receive(string topic, string text, bool retained = false) => _onMessage(new(topic, text, retained));

        public Task RunAsync(Action<BrokerMessage> onMessage, Action onConnected, CancellationToken cancellationToken)
        {
            _onMessage = onMessage;
            _listening.SetResult();

            return UntilCancelledAsync(cancellationToken);
        }

        public async Task<bool> PublishAsync(string topic, string text, bool retain)
        {
            await _sent.Writer.WriteAsync(new(topic, text, retain));

            return true;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakePressService : PressService.PressServiceClient
    {
        private readonly Channel<SubmitPressRequest> _presses = Channel.CreateUnbounded<SubmitPressRequest>();

        public ChannelReader<SubmitPressRequest> Presses => _presses.Reader;

        public Task<SubmitPressResponse> Answer { get; set; } =
            Task.FromResult(new SubmitPressResponse { Outcome = PressOutcome.Won });

        public override AsyncUnaryCall<SubmitPressResponse> SubmitPressAsync(
            SubmitPressRequest request, Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            _presses.Writer.TryWrite(request);

            // As in a real client, cancelling ends the call.
            return Reply(Answer.WaitAsync(cancellationToken));
        }
    }

    private sealed class FakeBuzzerService : BuzzerService.BuzzerServiceClient
    {
        private readonly Channel<ReportStatusRequest> _reports = Channel.CreateUnbounded<ReportStatusRequest>();

        /// <summary>The reports that were accepted.</summary>
        public ChannelReader<ReportStatusRequest> Reports => _reports.Reader;

        /// <summary>How many reports to fail before accepting any.</summary>
        public int Failures { get; set; }

        public override AsyncUnaryCall<ReportStatusResponse> ReportStatusAsync(
            ReportStatusRequest request, Metadata? headers = null, DateTime? deadline = null, CancellationToken cancellationToken = default)
        {
            if (Failures-- > 0)
            {
                return Reply(Task.FromException<ReportStatusResponse>(new RpcException(new(StatusCode.Unavailable, ""))));
            }

            _reports.Writer.TryWrite(request);

            return Reply(Task.FromResult(new ReportStatusResponse()));
        }
    }

    private static AsyncUnaryCall<T> Reply<T>(Task<T> response) =>
        new(response, Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => [], () => { });

    // The tests report changes to the games themselves.
    private sealed class FakeGameListener : IGameListener
    {
        public IStatePublisher States { get; set; } = null!;

        public Task RunAsync(CancellationToken cancellationToken) => UntilCancelledAsync(cancellationToken);
    }

    private static async Task UntilCancelledAsync(CancellationToken cancellationToken) =>
        await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
}

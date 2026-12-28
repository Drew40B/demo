using System.Collections.Concurrent;
using System.Threading.Channels;
using Grpc.Core;
using QuizBuzzer.Contracts;
using QuizBuzzer.Mqtt;

namespace QuizBuzzer.Gateway;

/// <summary>Passes presses from buzzers to the game service.</summary>
public interface IPressForwarder
{
    /// <summary>Accepts a press and returns immediately.</summary>
    void OnPress(string buzzerId, BrokerMessage message);

    /// <summary>Sends the accepted presses until cancelled.</summary>
    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>Sends several presses at once, so that a slow one does not hold up the others.</summary>
/// <remarks>
/// The reply is only logged. Buzzers learn the result from their next state, which also reaches the losers. A press
/// that fails is not tried again: if it was not recorded, the round is still open and the player can press again.
/// Each buzzer can have only a few presses on their way, so that a faulty one cannot crowd out the others.
/// </remarks>
public sealed partial class PressForwarder(PressService.PressServiceClient game, ILogger<PressForwarder> logger)
    : IPressForwarder
{
    private const int MaxAtOnce = 32;
    // More than one, because a press can still be on its way when the next round opens.
    private const int MaxFromOneBuzzer = 3;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    // How many more presses each buzzer may have on their way.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _allowances = new();

    // Limited as a last resort. The allowances keep it far from full.
    private readonly Channel<(string BuzzerId, PressMessage Press)> _waiting =
        Channel.CreateBounded<(string, PressMessage)>(
            new BoundedChannelOptions(1000));

    public void OnPress(string buzzerId, BrokerMessage message)
    {
        // The broker repeats a retained message at every connection, so it is not a press that happened now.
        if (message.Retained)
        {
            LogIgnored(buzzerId, "it was retained");
        }
        else if (MessageJson.Read<PressMessage>(message.Text) is not { RoundId.Length: > 0 } press)
        {
            LogIgnored(buzzerId, "it is not valid");
        }
        else if (!AllowanceOf(buzzerId).Wait(0))
        {
            LogTooMany(buzzerId);
        }
        else if (!_waiting.Writer.TryWrite((buzzerId, press)))
        {
            AllowanceOf(buzzerId).Release();
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxAtOnce, CancellationToken = cancellationToken };
        try
        {
            await Parallel.ForEachAsync(_waiting.Reader.ReadAllAsync(cancellationToken), options, SendAsync);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The service is stopping.
        }
    }

    private SemaphoreSlim AllowanceOf(string buzzerId) =>
        _allowances.GetOrAdd(buzzerId, _ => new(MaxFromOneBuzzer));

    private async ValueTask SendAsync((string BuzzerId, PressMessage Press) item, CancellationToken cancellationToken)
    {
        var (buzzerId, press) = item;
        var request = new SubmitPressRequest
        {
            BuzzerId = buzzerId,
            RoundId = press.RoundId,
            ReactionMs = press.ReactionMs,
        };
        try
        {
            var response = await game.SubmitPressAsync(
                request, deadline: DateTime.UtcNow + Timeout, cancellationToken: cancellationToken);
            LogSent(buzzerId, press.RoundId, response.Outcome);
        }
        catch (RpcException e) when (!cancellationToken.IsCancellationRequested)
        {
            LogFailed(buzzerId, press.RoundId, e.Status);
        }
        finally
        {
            AllowanceOf(buzzerId).Release();
        }
    }

    [LoggerMessage(LogLevel.Information, "Press from {BuzzerId} in round {RoundId}: {Outcome}")]
    private partial void LogSent(string buzzerId, string roundId, PressOutcome outcome);

    [LoggerMessage(LogLevel.Warning, "Press from {BuzzerId} in round {RoundId} was lost: {Status}")]
    private partial void LogFailed(string buzzerId, string roundId, Status status);

    // Not shown by default, because a faulty buzzer would also fill the log.
    [LoggerMessage(LogLevel.Debug, "Press from {BuzzerId} was ignored because its earlier ones are still being sent")]
    private partial void LogTooMany(string buzzerId);

    [LoggerMessage(LogLevel.Warning, "Press from {BuzzerId} was ignored because {Reason}")]
    private partial void LogIgnored(string buzzerId, string reason);
}

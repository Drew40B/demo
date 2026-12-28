using Grpc.Core;
using Microsoft.AspNetCore.Components.Authorization;
using QuizBuzzer.Contracts;
using QuizBuzzer.Web.Login;

namespace QuizBuzzer.Web.Games;

/// <summary>Carries out the host's actions. Each throws <see cref="HostActionException"/> if it does not work.</summary>
public interface IHostActions
{
    Task<GameView> CreateGameAsync();

    Task AssignBuzzerAsync(string gameId, string buzzerId, string playerName);

    /// <summary>Creates an emulated buzzer and adds its player. Returns the buzzer.</summary>
    Task<EmulatedBuzzerView> AddEmulatedPlayerAsync(string gameId, BuzzerKind kind, string playerName);

    /// <summary>Returns the emulated buzzers of every game, by ID.</summary>
    Task<IReadOnlyDictionary<string, EmulatedBuzzerView>> ListEmulatedAsync();

    Task RemoveBuzzerAsync(string gameId, string buzzerId);

    Task OpenRoundAsync(string gameId);

    Task MarkAnswerAsync(string gameId, string roundId, bool right);

    Task SkipQuestionAsync(string gameId, string roundId);

    Task EndGameAsync(string gameId);
}

/// <summary>Why an action did not work, in words for the host.</summary>
public sealed class HostActionException(string message, bool mustSignIn = false) : Exception(message)
{
    /// <summary>Whether the login has expired.</summary>
    public bool MustSignIn { get; } = mustSignIn;
}

/// <summary>Calls the game service with the signed-in host's token. The rules are all decided there.</summary>
public sealed partial class HostActions(
    HostService.HostServiceClient client,
    EmulatorService.EmulatorServiceClient emulator,
    AuthenticationStateProvider authentication,
    ILogger<HostActions> logger) : IHostActions
{
    public Task<GameView> CreateGameAsync() =>
        CallAsync(options => client.CreateGameAsync(new(), options));

    public Task AssignBuzzerAsync(string gameId, string buzzerId, string playerName) =>
        CallAsync(options => client.AssignBuzzerAsync(
            new() { GameId = gameId, BuzzerId = buzzerId, PlayerName = playerName }, options));

    public async Task<EmulatedBuzzerView> AddEmulatedPlayerAsync(string gameId, BuzzerKind kind, string playerName)
    {
        var buzzer = await CallEmulatorAsync(options => emulator.AddBuzzerAsync(new() { Kind = kind }, options));
        // If this is refused, the emulator soon removes the buzzer again, because it is in no game.
        await AssignBuzzerAsync(gameId, buzzer.BuzzerId, playerName);

        return buzzer;
    }

    public async Task<IReadOnlyDictionary<string, EmulatedBuzzerView>> ListEmulatedAsync()
    {
        var response = await CallEmulatorAsync(options => emulator.ListBuzzersAsync(new(), options));

        return response.Buzzers.ToDictionary(buzzer => buzzer.BuzzerId);
    }

    public Task RemoveBuzzerAsync(string gameId, string buzzerId) =>
        CallAsync(options => client.RemoveBuzzerAsync(new() { GameId = gameId, BuzzerId = buzzerId }, options));

    public Task OpenRoundAsync(string gameId) =>
        CallAsync(options => client.OpenRoundAsync(new() { GameId = gameId }, options));

    public Task MarkAnswerAsync(string gameId, string roundId, bool right) =>
        CallAsync(options => client.MarkAnswerAsync(
            new() { GameId = gameId, RoundId = roundId, Verdict = right ? Verdict.Right : Verdict.Wrong }, options));

    public Task SkipQuestionAsync(string gameId, string roundId) =>
        CallAsync(options => client.SkipQuestionAsync(new() { GameId = gameId, RoundId = roundId }, options));

    public Task EndGameAsync(string gameId) =>
        CallAsync(options => client.EndGameAsync(new() { GameId = gameId }, options));

    private async Task<GameView> CallAsync(Func<CallOptions, AsyncUnaryCall<GameView>> call)
    {
        var state = await authentication.GetAuthenticationStateAsync();
        var token = state.User.FindFirst(HostLogin.TokenClaim)?.Value;
        var headers = new Metadata { { "authorization", $"Bearer {token}" } };
        try
        {
            return await call(new(headers, DateTime.UtcNow.AddSeconds(5)));
        }
        catch (RpcException e) when (e.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied)
        {
            throw new HostActionException("Your login has expired. Please sign in again.", mustSignIn: true);
        }
        catch (RpcException e)
        {
            LogFailed(e.Status);
            throw new HostActionException(Describe(e));
        }
    }

    private async Task<T> CallEmulatorAsync<T>(Func<CallOptions, AsyncUnaryCall<T>> call)
    {
        try
        {
            return await call(new(deadline: DateTime.UtcNow.AddSeconds(5)));
        }
        catch (RpcException e)
        {
            LogFailed(e.Status);
            throw new HostActionException(e.StatusCode == StatusCode.ResourceExhausted
                ? "Every web and virtual buzzer is in use. End a game that has finished, then wait a minute."
                : "The buzzer emulator cannot be reached right now. Please try again.");
        }
    }

    private static string Describe(RpcException error) => error.Trailers.GetValue(GameErrors.RefusalTrailer) switch
    {
        { } name => Describe(Enum.TryParse<Refusal>(name, out var refusal) ? refusal : Refusal.Unspecified),
        null when error.StatusCode == StatusCode.InvalidArgument => "Please check what you entered.",
        null => "The game service cannot be reached right now. Please try again.",
    };

    private static string Describe(Refusal refusal) => refusal switch
    {
        Refusal.GameNotFound => "This game no longer exists.",
        Refusal.GameEnded => "This game has already ended.",
        Refusal.QuestionInProgress => "Finish or skip the current question first.",
        Refusal.NoPlayers => "Add at least one player first.",
        Refusal.BuzzerAlreadyAssigned => "That buzzer is already in a game.",
        Refusal.BuzzerNotAssigned => "That buzzer is not in this game.",
        Refusal.RoundNotCurrent => "That round has already finished.",
        Refusal.RoundNotClaimed => "Nobody has buzzed yet.",
        // A rule that this version of the web app does not know.
        _ => "The game does not allow that right now.",
    };

    [LoggerMessage(LogLevel.Warning, "A host action failed: {Status}")]
    private partial void LogFailed(Status status);
}

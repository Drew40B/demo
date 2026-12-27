using Grpc.Core;
using QuizBuzzer.Contracts;
using static QuizBuzzer.Game.Api.Messages;

namespace QuizBuzzer.Game.Api;

/// <summary>Receives host actions from the web app.</summary>
public sealed class HostApi(IGameActions actions) : HostService.HostServiceBase
{
    public override async Task<GameView> CreateGame(CreateGameRequest request, ServerCallContext context) =>
        (await actions.CreateGameAsync()).ToView();

    public override async Task<GameView> AssignBuzzer(AssignBuzzerRequest request, ServerCallContext context) =>
        (await actions.AssignBuzzerAsync(
            Require(request.GameId, "game_id"),
            Require(request.BuzzerId, "buzzer_id"),
            Require(request.PlayerName, "player_name"))).ToView();

    public override async Task<GameView> RemoveBuzzer(RemoveBuzzerRequest request, ServerCallContext context) =>
        (await actions.RemoveBuzzerAsync(
            Require(request.GameId, "game_id"),
            Require(request.BuzzerId, "buzzer_id"))).ToView();

    public override async Task<GameView> OpenRound(OpenRoundRequest request, ServerCallContext context) =>
        (await actions.OpenRoundAsync(Require(request.GameId, "game_id"))).ToView();

    public override async Task<GameView> MarkAnswer(MarkAnswerRequest request, ServerCallContext context)
    {
        var gameId = Require(request.GameId, "game_id");
        var roundId = Require(request.RoundId, "round_id");
        var game = request.Verdict switch
        {
            Verdict.Right => await actions.MarkRightAsync(gameId, roundId),
            Verdict.Wrong => await actions.MarkWrongAsync(gameId, roundId),
            _ => throw Invalid("verdict"),
        };

        return game.ToView();
    }

    public override async Task<GameView> SkipQuestion(SkipQuestionRequest request, ServerCallContext context) =>
        (await actions.SkipQuestionAsync(
            Require(request.GameId, "game_id"),
            Require(request.RoundId, "round_id"))).ToView();

    public override async Task<GameView> EndGame(EndGameRequest request, ServerCallContext context) =>
        (await actions.EndGameAsync(Require(request.GameId, "game_id"))).ToView();
}

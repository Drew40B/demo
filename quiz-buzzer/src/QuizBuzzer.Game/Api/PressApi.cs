using Grpc.Core;
using QuizBuzzer.Contracts;
using QuizBuzzer.Game.Presses;
using static QuizBuzzer.Game.Api.Messages;

namespace QuizBuzzer.Game.Api;

/// <summary>Receives presses from the device gateway.</summary>
/// <remarks>The interface of each API class is the base class generated from game.proto.</remarks>
public sealed class PressApi(IGameActions actions) : PressService.PressServiceBase
{
    public override async Task<SubmitPressResponse> SubmitPress(SubmitPressRequest request, ServerCallContext context)
    {
        var result = await actions.SubmitPressAsync(new Press(
            Require(request.BuzzerId, "buzzer_id"),
            Require(request.RoundId, "round_id"),
            TimeSpan.FromMilliseconds(request.ReactionMs)));

        return new SubmitPressResponse { Outcome = result.ToOutcome() };
    }
}

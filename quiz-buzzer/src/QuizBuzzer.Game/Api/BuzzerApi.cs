using Grpc.Core;
using QuizBuzzer.Contracts;
using static QuizBuzzer.Game.Api.Messages;

namespace QuizBuzzer.Game.Api;

/// <summary>Learns from the device gateway which buzzers are connected.</summary>
public sealed class BuzzerApi(IGameActions actions) : BuzzerService.BuzzerServiceBase
{
    public override async Task<ReportStatusResponse> ReportStatus(ReportStatusRequest request, ServerCallContext context)
    {
        await actions.ReportStatusAsync(RequireBuzzerId(request.BuzzerId), request.Online);

        return new();
    }
}

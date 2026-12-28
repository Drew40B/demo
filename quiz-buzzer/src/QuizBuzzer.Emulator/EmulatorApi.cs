using Grpc.Core;
using QuizBuzzer.Contracts;

namespace QuizBuzzer.Emulator;

/// <summary>Lets the web app add players for a host.</summary>
public sealed class EmulatorApi(IEmulatedPlayers players) : EmulatorService.EmulatorServiceBase
{
    /// <summary>The rule for who may call this.</summary>
    public const string AccessPolicy = "AddPlayers";

    public override Task<EmulatedBuzzerView> AddBuzzer(AddBuzzerRequest request, ServerCallContext context)
    {
        if (request.Kind is not (BuzzerKind.Web or BuzzerKind.Virtual))
        {
            throw new RpcException(new(StatusCode.InvalidArgument, "A valid kind is required."));
        }

        return players.Add(virtualPlayer: request.Kind == BuzzerKind.Virtual) is { } player
            ? Task.FromResult(ToView(player))
            : throw new RpcException(new(StatusCode.ResourceExhausted, "Every emulated buzzer is in use."));
    }

    public override Task<ListBuzzersResponse> ListBuzzers(ListBuzzersRequest request, ServerCallContext context) =>
        Task.FromResult(new ListBuzzersResponse { Buzzers = { players.List().Select(ToView) } });

    private static EmulatedBuzzerView ToView(EmulatedPlayer player) => new()
    {
        BuzzerId = player.BuzzerId,
        Kind = player.Key is null ? BuzzerKind.Virtual : BuzzerKind.Web,
        Key = player.Key ?? "",
    };
}

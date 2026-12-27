using Microsoft.Extensions.Options;

namespace QuizBuzzer.Emulator;

/// <summary>Runs buzzers that press by themselves whenever they are open, for tests and demos without players.</summary>
public sealed class ScriptedPlayers(IEmulatedBuzzerFactory factory, IOptions<EmulatorSettings> settings)
    : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var ids = settings.Value.ScriptedBuzzers.Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return Task.WhenAll(ids.Select(id => PlayAsync(id, stoppingToken)));
    }

    private async Task PlayAsync(string buzzerId, CancellationToken stoppingToken)
    {
        await using var buzzer = factory.Create(buzzerId);
        var running = buzzer.RunAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            // React like a person would. This also tries again if a press was lost and the round is still open.
            await Task.Delay(Random.Shared.Next(200, 1000), stoppingToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!stoppingToken.IsCancellationRequested)
            {
                await buzzer.PressAsync();
            }
        }

        await running;
    }
}

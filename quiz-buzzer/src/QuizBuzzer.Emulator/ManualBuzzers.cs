using Microsoft.Extensions.Options;

namespace QuizBuzzer.Emulator;

/// <summary>The buzzers that people press on the web page.</summary>
public interface IManualBuzzers
{
    IReadOnlyCollection<string> Ids { get; }

    /// <summary>Returns a buzzer, or null if this page does not offer it.</summary>
    IEmulatedBuzzer? Find(string buzzerId);
}

/// <summary>Keeps these buzzers connected all the time, whether or not anyone has the page open.</summary>
/// <remarks>
/// For now, anyone who can open the page can press any of them, so it must only be reachable from this computer.
/// Phase 8 replaces this with a pool that gives each visitor a buzzer of their own.
/// </remarks>
public sealed class ManualBuzzers(IEmulatedBuzzerFactory factory, IOptions<EmulatorSettings> settings)
    : BackgroundService, IManualBuzzers
{
    private readonly SortedDictionary<string, IEmulatedBuzzer> _buzzers = new(
        EmulatorSettings.ParseIds(settings.Value.ManualBuzzers).ToDictionary(id => id, factory.Create),
        StringComparer.Ordinal);

    public IReadOnlyCollection<string> Ids => _buzzers.Keys;

    public IEmulatedBuzzer? Find(string buzzerId) => _buzzers.GetValueOrDefault(buzzerId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.WhenAll(_buzzers.Values.Select(buzzer => buzzer.RunAsync(stoppingToken)));
        foreach (var buzzer in _buzzers.Values)
        {
            await buzzer.DisposeAsync();
        }
    }
}

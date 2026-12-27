namespace QuizBuzzer.Emulator;

/// <summary>Settings for the emulator.</summary>
public sealed class EmulatorSettings
{
    public string BrokerHost { get; set; } = "";

    /// <summary>A folder with a certificate folder for each buzzer, named after its ID.</summary>
    public string CertificatesPath { get; set; } = "";

    /// <summary>IDs of the buzzers that press by themselves, separated by commas.</summary>
    public string ScriptedBuzzers { get; set; } = "";
}

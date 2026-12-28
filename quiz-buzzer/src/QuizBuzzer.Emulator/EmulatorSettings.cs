namespace QuizBuzzer.Emulator;

/// <summary>Settings for the emulator.</summary>
public sealed class EmulatorSettings
{
    public string BrokerHost { get; set; } = "";

    /// <summary>A folder with a certificate folder for each buzzer, named after its ID, such as web-01.</summary>
    public string CertificatesPath { get; set; } = "";

    /// <summary>The file that remembers the current buzzers, so that a restart does not end their games.</summary>
    public string BuzzersFile { get; set; } = "";
}

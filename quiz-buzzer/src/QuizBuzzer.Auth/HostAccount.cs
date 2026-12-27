using Microsoft.AspNetCore.Identity;
using QuizBuzzer.Hosting;

namespace QuizBuzzer.Auth;

/// <summary>The one account that can control games.</summary>
public interface IHostAccount
{
    /// <summary>Whether these are the host's username and password. Always false if there is no password.</summary>
    bool Check(string username, string password);

    /// <summary>Replaces the password. Tokens that were already issued keep working until they expire.</summary>
    void SetPassword(string password);
}

/// <summary>Keeps only a hash of the password, so that the file does not reveal it.</summary>
/// <remarks>
/// The file is read at every login, so a new password works without a restart. Until there is one, the default password
/// works, if the settings have one. Only Docker Compose does, to keep the demo simple.
/// </remarks>
public sealed partial class HostAccount(IConfiguration configuration, ILogger<HostAccount> logger) : IHostAccount
{
    private const string Username = "host";

    private static readonly PasswordHasher<string> Hasher = new();

    private readonly string _file = configuration.GetRequired("Host:PasswordFile");
    private readonly string? _defaultHash = configuration["Host:DefaultPassword"] is { Length: > 0 } password
        ? Hasher.HashPassword(Username, password)
        : null;

    public bool Check(string username, string password)
    {
        string hash;
        if (File.Exists(_file))
        {
            hash = File.ReadAllText(_file).Trim();
        }
        else if (_defaultHash is not null)
        {
            hash = _defaultHash;
            LogDefaultPassword();
        }
        else
        {
            LogNoPassword();
            return false;
        }

        // Check the password even if the username is wrong. Otherwise the quicker reply would reveal the username.
        var result = Hasher.VerifyHashedPassword(Username, hash, password);

        return result != PasswordVerificationResult.Failed && username == Username;
    }

    public void SetPassword(string password)
    {
        // Write a new file and swap it in, so that a login never reads half of it.
        var newFile = _file + ".new";
        File.WriteAllText(newFile, Hasher.HashPassword(Username, password));
        File.Move(newFile, _file, overwrite: true);
    }

    [LoggerMessage(LogLevel.Warning,
        "The host still has the default password, which is public. To change it, run: docker compose run --rm set-host-password")]
    private partial void LogDefaultPassword();

    [LoggerMessage(LogLevel.Warning,
        "Nobody can log in, because no password is set. Run: docker compose run --rm set-host-password")]
    private partial void LogNoPassword();
}

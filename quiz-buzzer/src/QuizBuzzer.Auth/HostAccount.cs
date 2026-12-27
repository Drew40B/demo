using Microsoft.AspNetCore.Identity;
using QuizBuzzer.Hosting;

namespace QuizBuzzer.Auth;

/// <summary>The one account that can control games.</summary>
public interface IHostAccount
{
    /// <summary>Whether these are the host's username and password. Always false until a password is set.</summary>
    bool Check(string username, string password);

    /// <summary>Replaces the password. Tokens that were already issued keep working until they expire.</summary>
    void SetPassword(string password);
}

/// <summary>Keeps only a hash of the password, so that the file does not reveal it.</summary>
/// <remarks>The file is read at every login, so a new password works without a restart.</remarks>
public sealed partial class HostAccount(IConfiguration configuration, ILogger<HostAccount> logger) : IHostAccount
{
    private const string Username = "host";

    private readonly string _file = configuration.GetRequired("Host:PasswordFile");
    private readonly PasswordHasher<string> _hasher = new();

    public bool Check(string username, string password)
    {
        if (!File.Exists(_file))
        {
            LogNoPassword();
            return false;
        }

        // Check the password even if the username is wrong. Otherwise the quicker reply would reveal the username.
        var result = _hasher.VerifyHashedPassword(Username, File.ReadAllText(_file).Trim(), password);

        return result != PasswordVerificationResult.Failed && username == Username;
    }

    public void SetPassword(string password)
    {
        // Write a new file and swap it in, so that a login never reads half of it.
        var newFile = _file + ".new";
        File.WriteAllText(newFile, _hasher.HashPassword(Username, password));
        File.Move(newFile, _file, overwrite: true);
    }

    [LoggerMessage(LogLevel.Warning,
        "Nobody can log in, because no password is set. Run: docker compose run --rm set-host-password")]
    private partial void LogNoPassword();
}

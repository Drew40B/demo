using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace QuizBuzzer.Auth.Tests;

/// <summary>Checks the password handling. The system tests cover the login itself.</summary>
public sealed class HostAccountTests : IDisposable
{
    private const string Password = "correct horse battery";

    private readonly string _folder = Directory.CreateTempSubdirectory("quiz-buzzer-").FullName;
    private readonly string _file;
    private readonly HostAccount _account;

    public HostAccountTests()
    {
        _file = Path.Combine(_folder, "password-hash");
        _account = Create(defaultPassword: null);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Nobody_can_log_in_until_a_password_is_set()
    {
        Assert.False(_account.Check("host", ""));
        Assert.False(_account.Check("host", Password));
    }

    [Fact]
    public void The_default_password_works_only_until_another_is_set()
    {
        var account = Create(defaultPassword: "default");
        Assert.True(account.Check("host", "default"));
        Assert.False(account.Check("host", Password));
        Assert.False(account.Check("admin", "default"));

        account.SetPassword(Password);
        Assert.False(account.Check("host", "default"));
        Assert.True(account.Check("host", Password));
    }

    [Fact]
    public void Only_the_right_username_and_password_work()
    {
        _account.SetPassword(Password);

        Assert.True(_account.Check("host", Password));
        Assert.False(_account.Check("host", Password + "x"));
        Assert.False(_account.Check("host", ""));
        Assert.False(_account.Check("admin", Password));
        Assert.DoesNotContain(Password, File.ReadAllText(_file));
    }

    [Fact]
    public void A_new_password_replaces_the_old_one()
    {
        _account.SetPassword(Password);
        _account.SetPassword("another long password");

        Assert.False(_account.Check("host", Password));
        Assert.True(_account.Check("host", "another long password"));
    }

    private HostAccount Create(string? defaultPassword)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Host:PasswordFile"] = _file,
                ["Host:DefaultPassword"] = defaultPassword,
            })
            .Build();

        return new HostAccount(configuration, NullLogger<HostAccount>.Instance);
    }
}

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using QuizBuzzer.Contracts;
using QuizBuzzer.Game.Tests;
using Xunit;

namespace QuizBuzzer.Auth.Tests;

public class TokenTests
{
    [Fact]
    public void A_token_lasts_as_long_as_the_setting_says()
    {
        var folder = TestCertificates.Trusted.IssueToFolder("host-tokens");
        try
        {
            var issuer = new TokenIssuer(
                Options.Create(new TokenSettings { SigningPath = folder, Lifetime = TimeSpan.FromMinutes(20) }));

            var (text, expiresAt) = issuer.Issue("host");

            var token = new JsonWebToken(text);
            Assert.Equal(TimeSpan.FromMinutes(20), token.ValidTo - token.ValidFrom);
            Assert.Equal(expiresAt.UtcDateTime, token.ValidTo, TimeSpan.FromSeconds(1));
            Assert.Equal("host", token.Subject);
            Assert.Equal(HostTokens.HostRole, token.GetClaim(HostTokens.RoleClaim).Value);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("00:30:00", true)]
    [InlineData("1.00:00:00", true)]
    [InlineData("00:00:00", false)]
    [InlineData("-01:00:00", false)]
    // Four days, not four hours.
    [InlineData("4", false)]
    public void Only_a_sensible_lifetime_is_accepted(string? lifetime, bool accepted)
    {
        var settings = new Dictionary<string, string?> { ["Tokens:SigningPath"] = "/unused" };
        if (lifetime is not null)
        {
            settings["Tokens:Lifetime"] = lifetime;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        using var provider = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddAuthApi()
            .BuildServiceProvider();

        var error = Record.Exception(() => provider.GetRequiredService<IOptions<TokenSettings>>().Value);

        Assert.Equal(accepted, error is null);
    }
}

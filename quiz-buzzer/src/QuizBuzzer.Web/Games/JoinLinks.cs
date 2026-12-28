using QRCoder;
using QuizBuzzer.Hosting;

namespace QuizBuzzer.Web.Games;

/// <summary>Makes the links that open a player's buzzer.</summary>
public interface IJoinLinks
{
    /// <summary>Returns the link for a player's key.</summary>
    /// <param name="hostPage">The address of the page that the host has open.</param>
    /// <param name="key">The key from the emulator.</param>
    Uri Create(Uri hostPage, string key);
}

/// <summary>
/// Uses the address in the setting "Players:Url". Without one, it assumes that players reach this computer by the same name
/// as the host does, on the port in the setting "Players:Port".
/// </summary>
public sealed class JoinLinks(IConfiguration configuration) : IJoinLinks
{
    public Uri Create(Uri hostPage, string key)
    {
        var site = configuration["Players:Url"] is { Length: > 0 } url
            ? new Uri(url)
            : new UriBuilder("https", hostPage.Host, int.Parse(configuration.GetRequired("Players:Port"))).Uri;

        return new(site, $"/play/{key}");
    }

    /// <summary>Returns the link as a picture that a phone can scan, for the src of an img element.</summary>
    public static string ToQrCode(Uri link)
    {
        using var data = QRCodeGenerator.GenerateQrCode(link.ToString(), QRCodeGenerator.ECCLevel.M);
        using var picture = new PngByteQRCode(data);

        return $"data:image/png;base64,{Convert.ToBase64String(picture.GetGraphic(8))}";
    }
}

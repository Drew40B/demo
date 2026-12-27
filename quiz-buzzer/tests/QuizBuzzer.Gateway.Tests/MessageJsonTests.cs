using QuizBuzzer.Mqtt;
using Xunit;

namespace QuizBuzzer.Gateway.Tests;

/// <summary>The exact text matters, because the Pico's firmware is not written in C#.</summary>
public class MessageJsonTests
{
    [Fact]
    public void Messages_have_a_fixed_format()
    {
        Assert.Equal("""{"roundId":"r1","reactionMs":250}""", MessageJson.Write(new PressMessage("r1", 250)));
        Assert.Equal(
            """{"assigned":true,"roundId":"r1","open":true,"led":false}""",
            MessageJson.Write(new BuzzerState(true, "r1", Open: true)));
        Assert.Equal(new PressMessage("r1", 250), MessageJson.Read<PressMessage>("""{"roundId":"r1","reactionMs":250}"""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("press")]
    [InlineData("null")]
    [InlineData("""{"reactionMs":250}""")]
    [InlineData("""{"roundId":null,"reactionMs":250}""")]
    [InlineData("""{"roundId":"r1","reactionMs":-1}""")]
    public void Invalid_presses_are_recognised(string text) => Assert.Null(MessageJson.Read<PressMessage>(text));
}

# Quiz Buzzer

A demo application that shows multi-service design, with an emphasis on security and concurrency, through a multiplayer quiz buzzer game. Every service and buzzer proves its identity with its own certificate, and when several players buzz at once, exactly one wins.

![A player's buzzer lit up, the host's controls and the scoreboard, all showing that Maya buzzed first](quiz-buzzer/docs/screenshot.png)

**[Run it and play](quiz-buzzer/README.md)** · **[Read the design](quiz-buzzer/DESIGN.md)** · **[How I built this](quiz-buzzer/README.md#how-i-built-this)**

```mermaid
flowchart LR
    Buzzers["Buzzers"] <-->|MQTT| Gateway["Device gateway"]
    Gateway <-->|gRPC| Game["Game service"]
    Web["Web app<br/>host and scoreboard"] <-->|gRPC| Game
    Web -->|gRPC| Auth["Auth service"]
    Game <--> Redis[("Redis")]
```

## Where to look

| Topic | Start here |
|---|---|
| **Concurrency:** exactly one press wins | [ClaimRound.lua](quiz-buzzer/src/QuizBuzzer.Game/Presses/ClaimRound.lua), and [the test](quiz-buzzer/tests/QuizBuzzer.Game.Tests/RedisGameTests.cs) that races 8 presses across two copies of the service, 100 times |
| **Security:** certificates, permissions and login | [Design: security](quiz-buzzer/DESIGN.md#7-security), and [the script](quiz-buzzer/scripts/check.sh) that tries to break the rules |
| **Contracts:** typed calls and live updates | [game.proto](quiz-buzzer/src/QuizBuzzer.Contracts/game.proto) |
| **Game rules:** plain C#, with no infrastructure | [GameState.cs](quiz-buzzer/src/QuizBuzzer.Game/Rules/GameState.cs) |
| **Trade-offs:** what I chose, and what it costs | [Design: decisions](quiz-buzzer/DESIGN.md#11-decisions-and-trade-offs) |

**Built with** C# and .NET 10, Blazor Server, gRPC, MQTT, Redis, Docker Compose and GitHub Actions.

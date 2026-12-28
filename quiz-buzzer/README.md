# Quiz Buzzer

A demo application that shows multi-service design, with an emphasis on security and concurrency, through a multiplayer quiz buzzer game. Every service and buzzer proves its identity with its own certificate, and when several players buzz at once, exactly one wins.

![A player's buzzer lit up, the host's controls and the scoreboard, all showing that Maya buzzed first](docs/screenshot.png)

The buzzers are web pages for now. Physical ones, built with a Raspberry Pi Pico 2 W, are planned. [DESIGN.md](DESIGN.md) explains how it works and what comes next.

**Purposely out of scope:** high availability and automated recovery. Leaving them out keeps the demo simple. Game state is saved in Redis, so a restarted service can continue a game, but no automated test covers this.

## Run it

You need [Docker](https://docs.docker.com/get-started/get-docker/) with Docker Compose, and Git. .NET is needed only to [run the tests](#test-it).

```sh
git clone https://github.com/Drew40B/demo.git
cd demo/quiz-buzzer
docker compose up
```

The first start takes a few minutes, because it downloads and builds everything and creates the certificates. Then open these pages:

| Page | Address |
|---|---|
| Host controls. Sign in as `host`, with the password `quiz-buzzer-demo`. | https://localhost:8442/host |
| Games in progress and scoreboards | https://localhost:8442 |
| Players' buzzers | The link that the host page gives you for each player |

**Default login:** the username and password above are only there to keep the demo simple. A real deployment would create its own when it is deployed. To choose your own password, run `docker compose run --rm set-host-password`. It works at once and replaces the default.

In the dev container, VS Code forwards these ports to your computer. If a page doesn't load, open the "Ports" tab next to the terminal, and add 8442 and 8443 if they are missing. If the "Forwarded Address" shows a different port, use that one, with `https://`.

**Browser warning:** the certificates come from this project's own certificate authority (CA), which browsers do not know. For these pages on `localhost`, it is fine to choose "Advanced" and continue.

<details>
<summary>Optional: remove the warning by trusting the CA</summary>

**Be careful:** your browser would then believe any website that this CA vouches for, and its private key is stored unencrypted in a Docker volume. Remove it when you have finished.

With the app running, open a terminal on your own computer, **not in the dev container**, and run this in the `quiz-buzzer` folder:

| System | Trust it | Stop trusting it |
|---|---|---|
| macOS, Linux | `scripts/trust-ca.sh` | `scripts/trust-ca.sh --remove` |
| Windows | `powershell -ExecutionPolicy Bypass -File scripts\trust-ca.ps1` | The same, followed by `-Remove` |

Then restart the browser.

`docker compose down --volumes` deletes the CA, and the next start creates a new one. Run the script again to trust that one instead.

</details>

## Play a game

You can play every part yourself, with the pages side by side.

1. **Host:** sign in and choose "New game".
2. **Host:** under "Add a player", type a name such as Maya and choose "Add web player". Type another name and choose "Add virtual player" for an opponent that presses by itself.
3. **Player:** open Maya's link, or scan its QR code. "Show link" brings it back later.
4. **Host:** read a question aloud, then choose "Open buzzers".
5. **Player:** press "Buzz". If you are first, your light comes on.
6. **Host:** choose "Right" for a point, or "Wrong" to lock that player out and let the others try.
7. **Host:** open the buzzers again for the next question, or end the game.

| Player | Buzzer |
|---|---|
| Web player | A page in their browser, opened with their own link. Whoever has the link can press it |
| Virtual player | Presses by itself at a random moment |
| Physical buzzer | Added by its ID, such as `pico-01`. Planned |

If "offline" appears beside a buzzer, nothing is connected with that ID. There can be 40 web and virtual players at once. Their buzzers are removed a minute after they leave the game or it ends.

### Play on several devices

By default, the pages open only on the computer that runs the app. To let players on the same network join with their phones:

1. Find the computer's address on the network, such as `192.168.1.20`.
2. Create a file named `.env` in the `quiz-buzzer` folder, with your address:

   ```sh
   EMULATOR_ADDRESS=0.0.0.0
   PLAYERS_URL=https://192.168.1.20:8443
   ```

3. Run `docker compose up` directly on the computer, because a dev container's ports are not reachable from other devices. Allow port 8443 if the firewall asks.
4. Add web players. They scan their QR codes, and continue past the [browser warning](#run-it).

The host page stays on your computer. To show the scoreboard on other devices too, set your own password first, then also set `WEB_ADDRESS=0.0.0.0`.

## Settings

These can be set in the environment or in a `.env` file, which git ignores.

| Setting | Default | Meaning |
|---|---|---|
| `HOST_LOGIN_LIFETIME` | `04:00:00` | How long the host stays signed in, up to a day |
| `WEB_PORT` | `8442` | Port for the host controls and scoreboards |
| `WEB_ADDRESS` | `127.0.0.1` | Who can open them: only this computer, or with `0.0.0.0` your whole network. Set your own password first |
| `EMULATOR_PORT` | `8443` | Port for the players' buzzers |
| `PLAYERS_URL` | The host page's own name, with `EMULATOR_PORT` | Start of the players' links, such as `https://192.168.1.20:8443` |
| `EMULATOR_ADDRESS` | `127.0.0.1` | Who can open them: only this computer, or with `0.0.0.0` your whole network |
| `MQTT_PORT` | `8883` | Port for physical buzzers |

`docker compose down` stops everything. Adding `--volumes` also deletes the games, the certificates and your own host password.

To connect a Pico 2 W, see [firmware/README.md](firmware/README.md).

## Test it

- `dotnet test` runs the unit and API tests. It needs the .NET 10 SDK, and Docker for Redis.
- `scripts/check.sh` starts a separate copy of the system, checks its encryption and permissions, plays full games with emulated buzzers, and runs a game in a real browser. `dotnet test` skips those games. If a check fails, the logs and screenshots are in `TestResults/check`.

The dev container has everything needed for both. Both also run on every pull request, and must pass before it can be merged.

## Code style

For C# code:

- **Interfaces:** every service class that others depend on has an interface, declared at the top of the file that implements it. For example, `GameStore.cs` contains `IGameStore`, then `GameStore`. This is a traditional C# style that many organizations still follow. I also value keeping things simple (KISS), so I'm equally happy on a team that adds interfaces only where they're needed.
- **Dependency injection:** the project's own services are registered and injected by interface. Generated gRPC clients and the certificates are the exceptions.
- **`Program.cs`:** kept short. Services are registered in extension methods, such as `AddGame()`.
- **Comments:** explain how the code works and why, not what a line already says. Describe what a method does on the interface, and how it does it in the class.
- **Warnings:** treated as errors, so the build must have none.

## How I built this

I was the architect and led the project. AI worked to my instructions. It offered feedback and suggestions, but I stayed in control and steered it towards what I wanted.

**Planning came first.** By the time coding started, the AI and I both understood what needed to be developed. There were minor corrections along the way, but never a "that's wrong, start over".

**Review.** I had 11 AI reviewers examine the project, each with a different persona, then decided what to fix, what to leave and what to cut. For example, I took recovery out of scope to keep the demo simple, and kept an interface for each service although three reviewers questioned it.

**What I would do differently.** Go a little deeper into the database and messaging schemas during planning.

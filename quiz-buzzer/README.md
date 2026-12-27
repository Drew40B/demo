# Quiz Buzzer

A live quiz game with physical and emulated buzzers. See [DESIGN.md](DESIGN.md) for how it works and the development phases.

## Run it

```sh
docker compose up
```

The first start creates the certificates. Then open these pages:

| Page | Address |
|---|---|
| Host controls. Sign in as `host`, with the password `quiz-buzzer-demo`. | https://localhost:8442/host |
| Games in progress and scoreboards | https://localhost:8442 |
| Buzzers to press: `web-04`, `web-05` and `web-06` | https://localhost:8443 |

**Default login:** the username and password above are only there to keep the demo simple. A real deployment would create its own when it is deployed. To choose your own password, run `docker compose run --rm set-host-password`. It works at once and replaces the default.

In the dev container, VS Code forwards these ports to your computer. If a page doesn't load, open the "Ports" tab next to the terminal, and add 8442 and 8443 if they are missing. If the "Forwarded Address" shows a different port, use that one, with `https://`.

The buzzers `web-01`, `web-02` and `web-03` press by themselves. Add any of these IDs to a game as players.

**Browser warning:** the certificates come from this project's own certificate authority (CA), which browsers do not know. For these pages on `localhost`, it is fine to choose "Advanced" and continue.

<details>
<summary>Optional: remove the warning by trusting the CA</summary>

**Be careful:** your browser would then believe any website that this CA vouches for, and its private key is stored unencrypted in a Docker volume. Remove it when you have finished.

1. Start the system. Then save the CA's certificate in this folder. If you use the dev container, do this there:

   ```sh
   docker compose cp web-app:/certificates/ca.crt quiz-buzzer-ca.crt
   ```

2. In a terminal on your own computer, **not in the dev container**, run this in the same folder:

   | System | Trust it | Stop trusting it |
   |---|---|---|
   | macOS, Linux | `scripts/trust-ca.sh` | `scripts/trust-ca.sh --remove` |
   | Windows | `powershell -ExecutionPolicy Bypass -File scripts\trust-ca.ps1` | The same, followed by `-Remove` |

3. Restart the browser.

`docker compose down --volumes` deletes the CA, and the next start creates a new one. Run the script again to trust that one instead.

</details>

**Settings:** these can be set in the environment or in a `.env` file, which git ignores.

| Setting | Default | Meaning |
|---|---|---|
| `HOST_LOGIN_LIFETIME` | `04:00:00` | How long the host stays signed in, up to a day |
| `WEB_PORT` | `8442` | Port for the host controls and scoreboards |
| `WEB_ADDRESS` | `127.0.0.1` | Who can open them: only this computer, or with `0.0.0.0` your whole network. Set your own password first |
| `EMULATOR_PORT` | `8443` | Port for the buzzers to press, only from this computer |
| `MQTT_PORT` | `8883` | Port for physical buzzers |

`docker compose down` stops everything. Adding `--volumes` also deletes the games, the certificates and your own host password.

To connect a Pico 2 W, see [firmware/README.md](firmware/README.md).

## Test it

- `dotnet test` runs the unit and API tests. It needs Docker, for Redis.
- `scripts/check.sh` starts a separate copy of the system, checks its encryption and permissions, plays full games with emulated buzzers, and runs a game in a real browser. `dotnet test` skips those games.

## Code style

For C# code:

- **Interfaces:** every service class has an interface, declared at the top of the file that implements it. For example, `GameStore.cs` contains `IGameStore`, then `GameStore`. Data and rules types don't need one.
- **Dependency injection:** services are registered and injected by interface.
- **`Program.cs`:** kept short. Services are registered in extension methods, such as `AddGame()`.
- **Comments:** explain how the code works and why, not what a line already says. Describe what a method does on the interface, and how it does it in the class.
- **Warnings:** treated as errors, so the build must have none.

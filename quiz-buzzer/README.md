# Quiz Buzzer

A live quiz game with physical and emulated buzzers. See [DESIGN.md](DESIGN.md) for how it works and the development phases.

## Run it

```sh
docker compose up --build
```

This creates the certificates on the first start, then runs Mosquitto, Redis, the game service, the device gateway and three emulated buzzers that press by themselves. There are no host controls yet, so games can only be played by the tests. Only the broker's port, 8883, is reachable from outside. `docker compose down` stops everything, and adding `--volumes` also deletes the games and certificates.

To connect a Pico 2 W, see [firmware/README.md](firmware/README.md).

## Test it

- `dotnet test` runs the unit and API tests. It needs Docker, for Redis.
- `tests/compose/check.sh` starts a separate copy of the system, checks its encryption and permissions, and plays full games with emulated buzzers. `dotnet test` skips those games.

## Code style

For C# code:

- **Interfaces:** every service class has an interface, declared at the top of the file that implements it. For example, `GameStore.cs` contains `IGameStore`, then `GameStore`. Data and rules types don't need one.
- **Dependency injection:** services are registered and injected by interface.
- **`Program.cs`:** kept short. Services are registered in extension methods, such as `AddGame()`.
- **Comments:** explain how the code works and why, not what a line already says. Describe what a method does on the interface, and how it does it in the class.
- **Warnings:** treated as errors, so the build must have none.

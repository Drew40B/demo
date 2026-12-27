# Quiz Buzzer

A live quiz game with physical and emulated buzzers. See [DESIGN.md](DESIGN.md) for how it works and the development phases.

## Code style

For C# code:

- **Interfaces:** every service class has an interface, declared at the top of the file that implements it. For example, `GameStore.cs` contains `IGameStore`, then `GameStore`. Data and rules types don't need one.
- **Dependency injection:** services are registered and injected by interface.
- **`Program.cs`:** kept short. Services are registered in extension methods, such as `AddGame()`.
- **Comments:** explain how the code works and why, not what a line already says. Describe what a method does on the interface, and how it does it in the class.
- **Warnings:** treated as errors, so the build must have none.

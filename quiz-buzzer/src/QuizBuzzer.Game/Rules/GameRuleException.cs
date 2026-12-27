namespace QuizBuzzer.Game.Rules;

/// <summary>Why an action was refused.</summary>
public enum GameRuleViolation
{
    GameNotFound,
    GameEnded,
    /// <summary>The action is only allowed between questions.</summary>
    QuestionInProgress,
    NoPlayers,
    /// <summary>The buzzer is already in this game or another one.</summary>
    BuzzerAlreadyAssigned,
    BuzzerNotAssigned,
    /// <summary>The action names a round that has already closed.</summary>
    RoundNotCurrent,
    /// <summary>Nobody has buzzed yet, so there is no answer to mark.</summary>
    RoundNotClaimed,
}

/// <summary>The requested action is not allowed in the game's current state.</summary>
public sealed class GameRuleException(GameRuleViolation violation) : Exception($"Not allowed: {violation}.")
{
    public GameRuleViolation Violation { get; } = violation;
}

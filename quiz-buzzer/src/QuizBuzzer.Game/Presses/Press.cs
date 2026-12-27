namespace QuizBuzzer.Game.Presses;

/// <summary>A buzzer press. It needs no ID of its own, because a buzzer can win a round only once.</summary>
public sealed record Press(string BuzzerId, string RoundId, TimeSpan ReactionTime);

/// <summary>What happened to a press. ClaimRound.lua returns these names, so rename them in both places.</summary>
public enum PressResult
{
    /// <summary>The press claimed the round. Also returned if the winner presses again in the same round.</summary>
    Won,
    /// <summary>Another buzzer claimed the round first.</summary>
    AlreadyClaimed,
    /// <summary>The press is for a round that has closed.</summary>
    RoundNotCurrent,
    /// <summary>The player has already answered this question wrongly.</summary>
    LockedOut,
    /// <summary>The buzzer is not in the game, or not in any game.</summary>
    NotAssigned,
}

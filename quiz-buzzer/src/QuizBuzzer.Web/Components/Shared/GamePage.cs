using Microsoft.AspNetCore.Components;
using QuizBuzzer.Contracts;
using QuizBuzzer.Web.Games;

namespace QuizBuzzer.Web.Components.Shared;

/// <summary>A page that shows one game and keeps it up to date.</summary>
public abstract class GamePage : ComponentBase, IDisposable
{
    private readonly CancellationTokenSource _closed = new();

    [Parameter]
    public string GameId { get; set; } = "";

    [Inject]
    protected IGameFeed Feed { get; set; } = null!;

    /// <summary>The latest state, or null if the game does not exist or could not be loaded.</summary>
    protected GameView? Game { get; private set; }

    /// <summary>Whether the first state is still being loaded.</summary>
    protected bool Loading { get; private set; } = true;

    protected override async Task OnInitializedAsync()
    {
        // Listen before loading, so that no change can fall between the two.
        Feed.Changed += OnChanged;
        await LoadAsync();
        Loading = false;
    }

    public void Dispose()
    {
        Feed.Changed -= OnChanged;
        _closed.Cancel();
        _closed.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnChanged(GameView? changed)
    {
        if (changed is null)
        {
            // The connection was lost or came back, so the game may have changed or ended meanwhile.
            _ = InvokeAsync(async () =>
            {
                await LoadAsync();
                StateHasChanged();
            });
        }
        else if (changed.GameId == GameId)
        {
            _ = InvokeAsync(() =>
            {
                Show(changed);
                StateHasChanged();
            });
        }
    }

    private async Task LoadAsync()
    {
        try
        {
            if (await Feed.FindAsync(GameId, _closed.Token) is { } game)
            {
                Show(game);
            }
        }
        catch (Exception e) when (e is Grpc.Core.RpcException or OperationCanceledException or ObjectDisposedException)
        {
            // Keep showing the last known state. The page says that it is not live.
        }
    }

    // Never goes back to an older state, if a load and a change overlap.
    private void Show(GameView game)
    {
        if (Game is null || game.Version >= Game.Version)
        {
            Game = game;
        }
    }
}

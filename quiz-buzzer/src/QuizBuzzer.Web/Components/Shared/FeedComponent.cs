using Microsoft.AspNetCore.Components;
using QuizBuzzer.Contracts;
using QuizBuzzer.Web.Games;

namespace QuizBuzzer.Web.Components.Shared;

/// <summary>Part of a page that shows the feed itself, and is drawn again whenever the feed changes.</summary>
/// <remarks>
/// It must listen for itself. When a page is drawn again, Blazor skips the components inside it whose parameters are
/// the same as before, and it cannot know that the feed has changed.
/// </remarks>
public abstract class FeedComponent : ComponentBase, IDisposable
{
    [Inject]
    protected IGameFeed Feed { get; set; } = null!;

    protected override void OnInitialized() => Feed.Changed += OnChanged;

    public void Dispose()
    {
        Feed.Changed -= OnChanged;
        GC.SuppressFinalize(this);
    }

    // Changes can come from any thread, but only the page's own thread may draw it.
    private void OnChanged(GameView? game) => _ = InvokeAsync(StateHasChanged);
}

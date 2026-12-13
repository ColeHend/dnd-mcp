namespace DndMcp.Formatting;

/// <summary>
/// Room a tool's result must leave under its ceiling for text the call filter appends after the tool returns: the
/// argument layer's "Read as:" lines (contract Stage 1, 3.1). The filter knows them before the tool runs and sets the room
/// for the call (<see cref="Reserve"/>); the formatters that cut a result to its ceiling (<c>SimulationMarkdown</c>,
/// <c>CampaignMarkdownText.Cap</c>, <c>SrdMarkdown.Cap</c>) cut to the ceiling less <see cref="Reserved"/>, so the whole
/// result, lines included, stays within it and the tool's own cut note stays true.
///
/// <para>
/// <b>Why.</b> Without it a result cut to 24,000 characters gained up to six lines after the cut: a <c>balance_simulate</c>
/// at its largest with its arguments sent as JSON strings came back at 24,236 (Stage 1 review F-H1). The filter still trims
/// any result that passes its ceiling with the lines added (<c>ToolArgumentGuard.WithReadAs</c>), for the formatters that
/// fit a ceiling by their own budgets rather than by a cut; this keeps the common case's cut note exact.
/// </para>
/// <para>
/// An <see cref="AsyncLocal{T}"/>: it flows from the filter into the tool it awaits and nowhere else, so concurrent calls
/// never see each other's room, and it is 0 for every call with no repair, whose results are unchanged.
/// </para>
/// </summary>
internal static class ResultRoom
{
    private static readonly AsyncLocal<int> Room = new();

    /// <summary>Characters the current call's result must leave free under its ceiling (0 outside a repaired call).</summary>
    public static int Reserved => Math.Max(0, Room.Value);

    /// <summary>Sets <see cref="Reserved"/> for the rest of the calling flow; dispose to put the previous value back.</summary>
    public static IDisposable Reserve(int characters)
    {
        var previous = Room.Value;
        Room.Value = Math.Max(0, characters);
        return new Restore(previous);
    }

    private sealed class Restore(int previous) : IDisposable
    {
        public void Dispose() => Room.Value = previous;
    }
}

namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// One assembled home row: a fixed heading and the ranked candidates it
/// carries. Pure data — no Jellyfin types; the plugin layer maps Rows onto
/// whatever rendering the home screen uses.
/// </summary>
/// <remarks>
/// Headings are fixed strings, not user-editable: the For You row always
/// reads <see cref="ForYouHeading"/>, and a Because You Watched row always
/// reads <see cref="BecauseYouWatchedHeading"/> for its Seed title. Keeping
/// the format in one place means the rendering layer never has to guess at
/// it, and ticket #10's row toggles can filter Rows without renaming them.
/// </remarks>
/// <param name="Heading">The row's fixed heading.</param>
/// <param name="Candidates">The row's ranked candidates: never empty — the assembler suppresses empty rows.</param>
public sealed record Row(string Heading, IReadOnlyList<CandidateSnapshot> Candidates)
{
    /// <summary>
    /// The fixed heading of the For You row: the first row of every home
    /// page, whether it came from the planner's ranking or its cold start.
    /// </summary>
    public const string ForYouHeading = "For You";

    /// <summary>
    /// Formats a Because You Watched heading for a Seed title:
    /// "Because You Watched — {seedTitle}", with an em dash (U+2014) and a
    /// space on either side. The Seed title is used verbatim.
    /// </summary>
    /// <param name="seedTitle">The Seed title the row is grounded in.</param>
    /// <returns>The row's heading.</returns>
    public static string BecauseYouWatchedHeading(string seedTitle) =>
        $"Because You Watched — {seedTitle}";
}

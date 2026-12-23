namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// A plain snapshot of the recommendation engine's configuration knobs, as
/// consumed by the pure engine (Seam A). Contains no Jellyfin types; the
/// plugin configuration layer maps its own settings onto this shape.
/// </summary>
/// <param name="LookbackDays">Size of the lookback window, in days: only playback within the window shapes the Taste profile.</param>
/// <param name="RatingBar">The community rating a Candidate must reach to appear in a For You row; unrated Candidates never clear an active bar.</param>
/// <param name="CandidatesPerRow">The most ranked For You Candidates the engine returns for one user.</param>
/// <param name="SeedsPerGenreCap">The most Seed titles one genre may supply to the Because You Watched rows; carried here for the row-assembly engine (ticket #6), unused by the For You planner.</param>
public sealed record EngineSettings(
    int LookbackDays,
    float RatingBar,
    int CandidatesPerRow,
    int SeedsPerGenreCap)
{
    /// <summary>
    /// The default lookback window: the last 30 days (spec #1, story 18).
    /// </summary>
    public const int DefaultLookbackDays = 30;

    /// <summary>
    /// The default rating bar: community rating 7.0 (spec #1, story 19).
    /// </summary>
    public const float DefaultRatingBar = 7.0f;

    /// <summary>
    /// The default candidates per row: 8 (spec #1, story 20; ported from
    /// v3's RecommendationMemberCap).
    /// </summary>
    public const int DefaultCandidatesPerRow = 8;

    /// <summary>
    /// The default seeds-per-genre cap: at most one Seed title per genre
    /// (spec #1, story 17).
    /// </summary>
    public const int DefaultSeedsPerGenreCap = 1;

    /// <summary>
    /// Gets the default settings: the spec's pinned numbers, one place.
    /// </summary>
    public static EngineSettings Default { get; } = new(
        DefaultLookbackDays,
        DefaultRatingBar,
        DefaultCandidatesPerRow,
        DefaultSeedsPerGenreCap);
}
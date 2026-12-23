using Jellyfin.Plugin.Watchwise.Engine;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Watchwise.Configuration;

/// <summary>
/// Watchwise plugin configuration. The row knobs carry the spec's pinned
/// defaults (spec #1, stories 15–20) — the defaults live with the engine
/// (<see cref="EngineSettings"/>) and are referenced here, never restated.
/// The config-page UI that edits these knobs is ticket #10; this class owns
/// the plugin-side flags and their defaults.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the lookback window, in days: only playback within the
    /// window shapes the Taste profile and supplies Because You Watched Seed
    /// titles (spec #1, story 18; default 30).
    /// </summary>
    public int LookbackDays { get; set; } = EngineSettings.DefaultLookbackDays;

    /// <summary>
    /// Gets or sets the community rating a Candidate must reach to appear in
    /// a row (spec #1, story 19; default 7.0).
    /// </summary>
    public float RatingBar { get; set; } = EngineSettings.DefaultRatingBar;

    /// <summary>
    /// Gets or sets the most ranked Candidates per row (spec #1, story 20;
    /// default 8).
    /// </summary>
    public int CandidatesPerRow { get; set; } = EngineSettings.DefaultCandidatesPerRow;

    /// <summary>
    /// Gets or sets the most Seed titles one genre may supply to the Because
    /// You Watched rows (spec #1, story 17; default 1).
    /// </summary>
    public int SeedsPerGenreCap { get; set; } = EngineSettings.DefaultSeedsPerGenreCap;

    /// <summary>
    /// Gets or sets the most Because You Watched rows per page load (spec #1,
    /// story 16; default 3).
    /// </summary>
    public int MaxBecauseYouWatchedRows { get; set; } = EngineSettings.DefaultMaxBecauseYouWatchedRows;

    /// <summary>
    /// Gets or sets a value indicating whether rows refresh immediately after
    /// playback finishes (spec #1, story 22). Opt-in: <see langword="false"/>
    /// by default — without it, rows refresh on cache miss and nightly only.
    /// </summary>
    public bool EnablePostPlaybackRefresh { get; set; }
}
using Jellyfin.Plugin.Watchwise.Engine;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Watchwise.Configuration;

/// <summary>
/// Watchwise plugin configuration. The row knobs carry the spec's pinned
/// defaults (spec #1, stories 15–20) — the defaults live with the engine
/// (<see cref="EngineSettings"/>) and are referenced here, never restated.
/// The config-page UI that edits these knobs is ticket #10's
/// <c>Configuration/configPage.html</c>; this class owns the plugin-side
/// flags and their defaults. All settings are server-wide — rows are always
/// computed per user from that user's own watch history (no per-user
/// settings, spec #1 story 23).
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
    /// Gets or sets a value indicating whether the For You row is assembled
    /// at all (spec #1, story 15; ticket #10). Opt-out: <see
    /// langword="true"/> by default — the admin can suppress the row
    /// without code, and the engine skips the block entirely when off.
    /// </summary>
    public bool EnableForYou { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether Because You Watched rows are
    /// assembled at all (spec #1, story 15; ticket #10). Opt-out: <see
    /// langword="true"/> by default — when off, the engine skips the seed
    /// loop and no Because You Watched row shows.
    /// </summary>
    public bool EnableBecauseYouWatched { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether rows refresh immediately after
    /// playback finishes (spec #1, story 22). Opt-in: <see langword="false"/>
    /// by default — without it, rows refresh on cache miss and nightly only.
    /// </summary>
    public bool EnablePostPlaybackRefresh { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the optional hide-stock-rows
    /// Branding-CSS snippet is active (issue #11; ADR-0001's additive default).
    /// Opt-in: <see langword="false"/> by default — stock sections stay visible.
    /// When on, <see cref="Branding.BrandingSyncService"/> writes the
    /// <see cref="Branding.BrandingCssBlock"/> marker block into the server's
    /// branding CustomCss; when off, it removes only that block.
    /// </summary>
    public bool HideStockHomeRows { get; set; }

    /// <summary>
    /// Gets or sets the stock section headings the injected widget hides on
    /// the home screen (spec #14, ticket #16; ADR-0002's heading match).
    /// Server-wide and admin-only, edited on the configuration page one
    /// heading per line; matching is the widget's job (ticket #17), and the
    /// hide-all toggle keeps precedence when it is on. Default
    /// ["My Media"] — the shipped experience the spec pins.
    /// </summary>
    /// <remarks>
    /// The type is deliberately a string array: the server's
    /// config store serializes with the classic
    /// <see cref="System.Xml.Serialization.XmlSerializer"/>, which merges
    /// into an initialized <see cref="List{T}"/> on every load (duplicates
    /// accumulate) and cannot represent an empty list, while arrays are
    /// replaced wholesale and a config file written before this property
    /// existed keeps the default; the test suite pins that round-trip.
    /// </remarks>
    public string[] HiddenStockSectionHeadings { get; set; } = ["My Media"];
}
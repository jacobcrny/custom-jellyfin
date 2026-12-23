using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Characterization of the engine configuration defaults — the one source of
/// truth the settings page reflects and the engine clamps through. The pinned
/// numbers are spec #1's (stories 16–20): a 30-day lookback window, a 7.0
/// rating bar, 8 candidates per row, a seeds-per-genre cap of 1, and a maximum
/// of 3 Because You Watched rows (the last two are consumed by the Because You
/// Watched seed walk and row assembly, ticket #6). Both row toggles default to
/// enabled (spec #1, story 15; ticket #10). Changing one here is a tuning
/// change and must be decided deliberately.
/// </summary>
public class EngineSettingsTests
{
    [Fact]
    public void Defaults_MatchTheSpec()
    {
        Assert.Equal(30, EngineSettings.DefaultLookbackDays);
        Assert.Equal(7.0f, EngineSettings.DefaultRatingBar);
        Assert.Equal(8, EngineSettings.DefaultCandidatesPerRow);
        Assert.Equal(1, EngineSettings.DefaultSeedsPerGenreCap);
        Assert.Equal(3, EngineSettings.DefaultMaxBecauseYouWatchedRows);
    }

    [Fact]
    public void Default_SettingsCarriesTheSpecValues()
    {
        var settings = EngineSettings.Default;

        Assert.Equal(EngineSettings.DefaultLookbackDays, settings.LookbackDays);
        Assert.Equal(EngineSettings.DefaultRatingBar, settings.RatingBar);
        Assert.Equal(EngineSettings.DefaultCandidatesPerRow, settings.CandidatesPerRow);
        Assert.Equal(EngineSettings.DefaultSeedsPerGenreCap, settings.SeedsPerGenreCap);
        Assert.Equal(EngineSettings.DefaultMaxBecauseYouWatchedRows, settings.MaxBecauseYouWatchedRows);
        Assert.True(settings.EnableForYou);
        Assert.True(settings.EnableBecauseYouWatched);
    }

    [Fact]
    public void Toggles_default_to_enabled_when_construction_omits_them()
    {
        var settings = new EngineSettings(30, 7.0f, 8, 1, 3);

        Assert.True(settings.EnableForYou);
        Assert.True(settings.EnableBecauseYouWatched);
    }
}
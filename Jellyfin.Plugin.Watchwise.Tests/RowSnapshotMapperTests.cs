using Jellyfin.Plugin.Watchwise.Adapter;
using Jellyfin.Plugin.Watchwise.Configuration;
using Jellyfin.Plugin.Watchwise.Engine;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Seam: the adapter's item-to-snapshot mapping. The mapper is pure — it maps
/// Jellyfin types onto the engine's plain snapshots — so these tests build
/// synthetic Jellyfin entities (the same types the server loads) and assert
/// the mapping semantics the engine consumes: movies and series only, series
/// never as episodes, playback facts carried verbatim, configuration mapped
/// onto <see cref="EngineSettings"/>.
/// </summary>
public class RowSnapshotMapperTests
{
    private static T Synthetic<T>() where T : BaseItem =>
        (T)Activator.CreateInstance(typeof(T), nonPublic: true)!;

    // The helpers set SortName explicitly, the way the server's metadata
    // import does: real items carry the persisted sort name, so the stock
    // lazy getter never computes one (it would need the server
    // configuration, which synthetic items do not carry).
    private static Movie Movie(string name, params string[] genres)
    {
        var item = Synthetic<Movie>();
        item.Id = Guid.NewGuid();
        item.Name = name;
        item.SortName = name;
        item.Genres = genres;
        return item;
    }

    private static Series Series(string name, params string[] genres)
    {
        var item = Synthetic<Series>();
        item.Id = Guid.NewGuid();
        item.Name = name;
        item.SortName = name;
        item.Genres = genres;
        return item;
    }

    private static Episode Episode(string name, Guid seriesId)
    {
        var item = Synthetic<Episode>();
        item.Id = Guid.NewGuid();
        item.Name = name;
        item.SeriesId = seriesId;
        return item;
    }

    [Fact]
    public void Movie_maps_to_a_movie_candidate_carrying_name_genres_and_rating()
    {
        var item = Movie("Arrival", "Sci-Fi", "Drama");
        item.CommunityRating = 8.5f;

        var candidate = RowSnapshotMapper.ToCandidate(item, null);

        Assert.NotNull(candidate);
        Assert.Equal(item.Id, candidate!.Id);
        Assert.Equal(ItemKind.Movie, candidate.Kind);
        Assert.Equal("Arrival", candidate.Name);
        Assert.Equal(["Sci-Fi", "Drama"], candidate.Genres);
        Assert.Equal(8.5f, candidate.CommunityRating);
    }

    [Fact]
    public void Series_maps_to_a_series_candidate_so_it_renders_as_itself()
    {
        var item = Series("The Expanse", "Sci-Fi");
        item.CommunityRating = 9.1f;

        var candidate = RowSnapshotMapper.ToCandidate(item, null);

        Assert.NotNull(candidate);
        Assert.Equal(ItemKind.Series, candidate!.Kind);
        Assert.Equal("The Expanse", candidate.Name);
    }

    [Fact]
    public void Movie_candidate_carries_production_year_and_sort_name()
    {
        // Spec #14 story 13: cards show "title and year". The year rides
        // ProductionYear; SortName feeds the widget's data-prefix derivation
        // (contract §1.1/§5.2: prefix = first 3 chars of SortName || Name).
        // The synthetic item gets its sort name explicitly, the way the
        // server's metadata import does for real items (BaseItem's lazy
        // SortName getter computes from Name via the server configuration,
        // which synthetic items do not carry).
        var item = Movie("Arrival", "Sci-Fi");
        item.ProductionYear = 2016;
        item.SortName = "Arrival";

        var candidate = RowSnapshotMapper.ToCandidate(item, null);

        Assert.NotNull(candidate);
        Assert.Equal(2016, candidate!.Year);
        Assert.Equal("Arrival", candidate.SortName);
    }

    [Fact]
    public void Series_candidate_carries_production_year_and_sort_name()
    {
        var item = Series("Severance");
        item.ProductionYear = 2024;
        item.SortName = "Severance";

        var candidate = RowSnapshotMapper.ToCandidate(item, null);

        Assert.NotNull(candidate);
        Assert.Equal(2024, candidate!.Year);
        Assert.Equal("Severance", candidate.SortName);
    }

    [Fact]
    public void Item_without_a_production_year_maps_to_null_year()
    {
        // ProductionYear is a plain nullable property: an item with no
        // year maps to a null Year, and the DTO omits it on the wire
        // (RowDtoMapperTests). SortName is deliberately not asserted null
        // here: the stock getter computes it from Name lazily, which needs
        // the server configuration a synthetic item does not carry, and a
        // production item always carries a persisted sort name — so a null
        // SortName on the wire is only reachable for a nameless item, whose
        // omission the DTO contract test already pins. The widget's prefix
        // falls back to Name when SortName is absent (A2 tests).
        var item = Movie("No Year", "Sci-Fi");

        var candidate = RowSnapshotMapper.ToCandidate(item, null);

        Assert.NotNull(candidate);
        Assert.Null(candidate!.Year);
    }

    [Fact]
    public void Episode_never_maps_to_a_candidate()
    {
        var series = Series("Severance");
        var episode = Episode("Severance S01E01", series.Id);

        Assert.Null(RowSnapshotMapper.ToCandidate(episode, null));
    }

    [Fact]
    public void Item_with_null_genres_maps_to_an_empty_genre_list()
    {
        var item = Synthetic<Movie>();
        item.Id = Guid.NewGuid();
        item.Name = "No Genres";
        item.SortName = "No Genres";
        item.Genres = null!;

        var candidate = RowSnapshotMapper.ToCandidate(item, null);

        Assert.NotNull(candidate);
        Assert.Empty(candidate!.Genres);
    }

    [Fact]
    public void Credited_persons_attach_to_the_candidate_when_the_lookup_has_them()
    {
        var item = Movie("Inception", "Sci-Fi");
        var personNames = new Dictionary<Guid, IReadOnlyList<string>>
        {
            [item.Id] = ["Christopher Nolan", "Leonardo DiCaprio"],
        };

        var candidate = RowSnapshotMapper.ToCandidate(item, personNames);

        Assert.NotNull(candidate);
        Assert.Equal(["Christopher Nolan", "Leonardo DiCaprio"], candidate!.Persons);
    }

    [Fact]
    public void Item_without_credits_maps_to_null_persons()
    {
        var item = Movie("Uncredited", "Sci-Fi");

        var candidate = RowSnapshotMapper.ToCandidate(item, new Dictionary<Guid, IReadOnlyList<string>>());

        Assert.NotNull(candidate);
        Assert.Null(candidate!.Persons);
    }

    [Fact]
    public void User_item_data_maps_to_a_playback_record_carrying_the_facts_verbatim()
    {
        var lastPlayed = new DateTime(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
        var itemId = Guid.NewGuid();
        var userData = new UserItemData
        {
            Key = itemId.ToString(),
            Played = true,
            PlayCount = 3,
            PlaybackPositionTicks = 123456789L,
            LastPlayedDate = lastPlayed,
        };

        var record = RowSnapshotMapper.ToPlaybackRecord(itemId, userData);

        Assert.Equal(itemId, record.ItemId);
        Assert.True(record.Played);
        Assert.Equal(3, record.PlayCount);
        Assert.Equal(123456789L, record.PlaybackPositionTicks);
        Assert.Equal(lastPlayed, record.LastPlayedDate);
    }

    [Fact]
    public void Episode_maps_to_a_series_rollup_entry()
    {
        var series = Series("Dark");
        var episode = Episode("Dark S01E01", series.Id);

        var rollup = RowSnapshotMapper.ToEpisodeRollup(episode);

        Assert.Equal(episode.Id, rollup.EpisodeId);
        Assert.Equal(series.Id, rollup.SeriesId);
    }

    [Fact]
    public void Default_configuration_maps_to_the_engine_default_settings()
    {
        var settings = RowSnapshotMapper.ToEngineSettings(new PluginConfiguration());

        Assert.Equal(EngineSettings.Default, settings);
        Assert.Equal(30, settings.LookbackDays);
        Assert.Equal(7.0f, settings.RatingBar);
        Assert.Equal(8, settings.CandidatesPerRow);
        Assert.Equal(1, settings.SeedsPerGenreCap);
        Assert.Equal(3, settings.MaxBecauseYouWatchedRows);
        Assert.True(settings.EnableForYou);
        Assert.True(settings.EnableBecauseYouWatched);
    }

    [Fact]
    public void Row_toggles_default_to_enabled_on_the_plugin_configuration()
    {
        // Spec #1, story 15 (ticket #10): both rows are on out of the box —
        // the admin opt-out is the exception, not the default.
        var configuration = new PluginConfiguration();

        Assert.True(configuration.EnableForYou);
        Assert.True(configuration.EnableBecauseYouWatched);
    }

    [Fact]
    public void Changed_configuration_maps_every_knob_onto_the_engine_settings()
    {
        var configuration = new PluginConfiguration
        {
            LookbackDays = 14,
            RatingBar = 6.5f,
            CandidatesPerRow = 5,
            SeedsPerGenreCap = 2,
            MaxBecauseYouWatchedRows = 4,
            EnableForYou = false,
            EnableBecauseYouWatched = false,
        };

        var settings = RowSnapshotMapper.ToEngineSettings(configuration);

        Assert.Equal(14, settings.LookbackDays);
        Assert.Equal(6.5f, settings.RatingBar);
        Assert.Equal(5, settings.CandidatesPerRow);
        Assert.Equal(2, settings.SeedsPerGenreCap);
        Assert.Equal(4, settings.MaxBecauseYouWatchedRows);
        Assert.False(settings.EnableForYou);
        Assert.False(settings.EnableBecauseYouWatched);
    }
}
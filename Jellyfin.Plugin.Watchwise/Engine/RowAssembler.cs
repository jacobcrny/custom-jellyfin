namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// The row assembler: one run's inputs in, assembled home Rows out. Pure —
/// no Jellyfin types. The For You row leads, then one Because You Watched
/// row per Seed title from <see cref="SeedWalk"/>, in seed-recency order
/// (newest seed first).
/// </summary>
/// <remarks>
/// <para>
/// Because You Watched candidates are scored against their Seed with engine
/// A's overlap shape — 3 points per shared genre + 2 points per shared
/// person, matched case-insensitively — and only candidates scoring above
/// zero that clear the rating bar show (unrated never clear an active bar).
/// Ordering is deterministic: score descending, then rating descending
/// (unrated last), then name ascending case-insensitively, then id
/// ascending; each row is capped at the configured candidates per row.
/// </para>
/// <para>
/// Cross-row dedup is strict: a title appears in at most one Row, and the
/// For You row wins ties because it is placed first. Watched titles never
/// become candidates. A Because You Watched Seed that grounds no candidate
/// produces no row — empty rows are suppressed, with no backfill, per the
/// v3 ADR-0001 spirit carried into the plan.
/// </para>
/// <para>
/// The row toggles gate the two blocks independently (ticket #10):
/// <see cref="EngineSettings.EnableForYou"/> skips the For You block
/// entirely — including its contribution to the placed set, so its titles
/// stay eligible for the Because You Watched rows — and
/// <see cref="EngineSettings.EnableBecauseYouWatched"/> skips the seed
/// loop. Disabling both yields no rows; the assembly itself never reshapes.
/// </para>
/// </remarks>
public static class RowAssembler
{
    /// <summary>
    /// Assembles one user's home rows: the For You row first, then Because
    /// You Watched rows in seed-recency order.
    /// </summary>
    /// <param name="inputs">The run's inputs; all knobs are consumed across the planner, seed walk, and row ranking.</param>
    /// <returns>The assembled Rows: For You first (when non-empty), then Because You Watched rows.</returns>
    public static IReadOnlyList<Row> Assemble(EngineInputs inputs)
    {
        // The watch facts are derived once per assembly and shared by the
        // planner, the seed walk, and the row ranking.
        var run = EngineRun.For(inputs);
        var placed = new HashSet<Guid>();
        var rows = new List<Row>();

        // For You leads the page — unless the toggle disables it. The
        // planner already excludes watched titles and applies its own cap;
        // its result joins the placed set so no Because You Watched row can
        // duplicate it. When the toggle is off, the block — and with it the
        // placed-set contribution — is skipped entirely, leaving the titles
        // eligible for the seed rows.
        if (inputs.Settings.EnableForYou)
        {
            var forYou = ForYouPlanner.Plan(inputs, run);
            if (forYou.Count > 0)
            {
                rows.Add(new Row(Row.ForYouHeading, forYou));
                foreach (var item in forYou)
                {
                    placed.Add(item.Id);
                }
            }
        }

        // Because You Watched rows follow, in seed-recency order — unless
        // the toggle disables them. A Seed that grounds nothing shows no
        // row — suppression, not backfill.
        if (inputs.Settings.EnableBecauseYouWatched)
        {
            foreach (var seed in SeedWalk.Select(run, inputs.Settings))
            {
                var candidates = RankAgainstSeed(seed, inputs.Library, run.Watched, placed, inputs.Settings);
                if (candidates.Count == 0)
                {
                    continue;
                }

                rows.Add(new Row(Row.BecauseYouWatchedHeading(seed.Name), candidates));
                foreach (var item in candidates)
                {
                    placed.Add(item.Id);
                }
            }
        }

        return rows;
    }

    /// <summary>
    /// Ranks the Seed's Because You Watched candidates: the library minus
    /// watched and already-placed titles, scored against the Seed, keeping
    /// only positive scorers that clear the rating bar, ordered
    /// deterministically and capped at the configured candidates per row.
    /// </summary>
    private static List<CandidateSnapshot> RankAgainstSeed(
        CandidateSnapshot seed,
        IReadOnlyCollection<CandidateSnapshot> library,
        WatchedState watched,
        IReadOnlyCollection<Guid> placed,
        EngineSettings settings)
    {
        var perRow = Math.Max(settings.CandidatesPerRow, 1);
        var seedGenres = seed.Genres.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seedPersons = (seed.Persons ?? Array.Empty<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return library
            .Where(item => !watched.WatchedIds.Contains(item.Id) && !placed.Contains(item.Id))
            .Select(item => new RankedCandidate(item, Score(seedGenres, seedPersons, item), item.CommunityRating))
            .Where(candidate => candidate.Score > 0 && candidate.Rating >= settings.RatingBar)
            .OrderDescending()
            .Select(candidate => candidate.Item)
            .Take(perRow)
            .ToList();
    }

    /// <summary>
    /// Scores one candidate against its Seed: 3 per shared genre plus 2 per
    /// shared person, matched case-insensitively — engine A's overlap shape,
    /// grounded in the Seed rather than the Taste profile.
    /// </summary>
    private static int Score(HashSet<string> seedGenres, HashSet<string> seedPersons, CandidateSnapshot item)
    {
        var sharedGenres = item.Genres.Count(genre => seedGenres.Contains(genre));
        var sharedPersons = (item.Persons ?? Array.Empty<string>()).Count(person => seedPersons.Contains(person));

        return RowRanking.GenreWeight * sharedGenres + RowRanking.PersonWeight * sharedPersons;
    }
}

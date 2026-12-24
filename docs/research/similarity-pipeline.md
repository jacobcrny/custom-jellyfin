# Similarity pipeline — server-side similar-items/recommendation surface (Jellyfin 12)

All facts from `jellyfin/jellyfin` @ branch `release-12.z` (fetched via `gh api`).
Confidence: **high** for anything cited to a file+line below; marked otherwise.

## Core interfaces

### `ISimilarItemsManager` — `MediaBrowser.Controller/Library/ISimilarItemsManager.cs`

Injectable service (registered in `Emby.Server.Implementations/ApplicationHost.cs`;
providers populated via `MediaBrowser.Providers/Manager/ProviderManager.cs` →
`AddParts`). Surface:

```csharp
void AddParts(IEnumerable<ISimilarItemsProvider> providers);
IReadOnlyList<ISimilarItemsProvider> GetSimilarItemsProviders<T>() where T : BaseItem;
Task<IReadOnlyList<BaseItem>> GetSimilarItemsAsync(
    BaseItem item, IReadOnlyList<Guid> excludeArtistIds, User? user,
    DtoOptions dtoOptions, int? limit, CancellationToken cancellationToken);
Task<IReadOnlyList<SimilarItemsRecommendation>> GetMovieRecommendationsAsync(
    User? user, Guid parentId, int categoryLimit, int itemLimit,
    DtoOptions dtoOptions, CancellationToken cancellationToken);
```

Note: `parentId` localization — pass `Guid.Empty` to use the root folder
(doc comment in interface). **Movies-only** recommendation entry point today.

### `ISimilarItemsProvider` — `MediaBrowser.Controller/Library/ISimilarItemsProvider.cs`

Marker/base interface: `string Name`, `MetadataPluginType Type`,
`TimeSpan? CacheDuration => null` (null = not cached).
Related provider kinds (same folder): `ILocalSimilarItemsProvider`,
`IRemoteSimilarItemsProvider`, `IBatchLocalSimilarItemsProvider`.
A Watchwise plugin *could* register a custom `ISimilarItemsProvider`, but note
`MetadataPluginType.Type` ties providers to metadata-plugin lifecycle — for Watchwise's
own ranking the engine port (`v3-engine-port.md`) is simpler than hooking this pipeline.

### `RecommendationType` — `MediaBrowser.Model/Dto/RecommendationType.cs`

```csharp
SimilarToRecentlyPlayed = 0, SimilarToLikedItem = 1,
HasDirectorFromRecentlyPlayed = 2, HasActorFromRecentlyPlayed = 3,
HasLikedDirector = 4, HasLikedActor = 5
```

`#pragma warning disable CS1591` (no doc comments). Mirrored into API responses via
`RecommendationDto` (`MediaBrowser.Model/Dto/RecommendationDto.cs`).

## Implementation behavior — `SimilarItemsManager.GetMovieRecommendationsAsync`

`Emby.Server.Implementations/Library/SimilarItems/SimilarItemsManager.cs` (line ~306):

1. **Recently played seeds**: `InternalItemsQuery(user)` with
   `IncludeItemTypes=[Movie]`, `OrderBy=[DatePlayed desc, Random desc]`, `Limit=7`,
   `ParentId=parentId`, `Recursive=true`, `IsPlayed=true`, `EnableGroupByMetadataKey=true`.
   If `EnableExternalContentInSuggestions`, item types expand to include `Trailer` and
   `LiveTvProgram` (line ~328).
2. **Liked baseline**: movies with `IsFavoriteOrLiked=true`, excluding the recently-played
   ids (line ~335-342).
3. **People extraction**: `mostRecentMovies = recentlyPlayedMovies.Take(min(count, 6))`;
   `recentDirectors = GetPeopleNames(mostRecentMovies, [PersonType.Director])`;
   `recentActors = GetPeopleNames(mostRecentMovies, [PersonType.Actor, PersonType.GuestStar])`.
4. **Category baselines**: `recentlyPlayedBaseline = count > categoryLimit ? Take(categoryLimit) : all`
   (same for liked) — i.e. `categoryLimit` caps how many seeds feed each recommendation
   category.
5. Results tagged with `RecommendationType` per category.

**Comparison with Watchwise v3 engine**: v3 uses genre weight 3 / person weight 2,
min community rating 7.0 (with per-user waiver), member cap 8, seed count 5 default /
50 max, lookback 30/365 days. The server pipeline is hardcoded (limit 7 played seeds,
6 for people, no rating filter, no genre weighting). Conclusion: **do not reuse
`GetMovieRecommendationsAsync` for Watchwise ranking** — port the v3 engine and use
`ILibraryManager` queries for facts. The server pipeline is useful only as (a) a
data-source for "similar to X" detail-page style features and (b) a reference for
query shapes (`EnableGroupByMetadataKey`, `IsFavoriteOrLiked`, people extraction).

## REST endpoints (already public API — usable by injected JS without new endpoints)

### `GET /Movies/Recommendations` — `Jellyfin.Api/Controllers/MoviesController.cs` (line 59)

`[HttpGet("Recommendations")] GetMovieRecommendations(...)` → calls
`_similarItemsManager.GetMovieRecommendationsAsync(user, parentId ?? Guid.Empty,
categoryLimit, itemLimit, dtoOptions, ct)` → returns `IEnumerable<RecommendationDto>`
with `RecommendationType` per item. User resolution via `RequestHelpers.GetUserId`
(admin-only cross-user, else authenticated user).

### `GET .../{itemId}/Similar` — `Jellyfin.Api/Controllers/LibraryController.cs` (line ~803)

Routes: `Artists/{itemId}/Similar`, `Items/{itemId}/Similar`,
`Albums/{itemId}/Similar`, `Shows/{itemId}/Similar`, `Movies/{itemId}/Similar`,
`Trailers/{itemId}/Similar` (named operations `GetSimilarArtists/Albums/Shows/Movies/Trailers`).
Query params: `excludeArtistIds` (comma-delimited), `userId`, `limit`, `fields`.
Behavior notes (line ~823-845):
- `userId` resolved via `RequestHelpers.GetUserId(User, userId)`; `itemId` empty →
  user root folder (or global root when anonymous).
- **Episodes and `IItemByName` items (except MusicArtist) return empty results** —
  Watchwise series rows must query at series level, matching custom-jellyfin ADR-0001
  ("series render as themselves, no episode grouping").
- Delegates to `GetSimilarItemsAsync(item, excludeArtistIds, user, dtoOptions, limit, ct)`.

## User-scoping reminder (ties to jellyfin-12-plugin-api.md)

Both endpoints resolve the user from claims (`RequestHelpers.GetUserId`,
`Jellyfin.Api/Helpers/RequestHelpers.cs` line 67: authenticated user by default;
other users require Administrator else `SecurityException`). LibraryManager applies
user filtering when `User` is passed into `InternalItemsQuery`
(`Emby.Server.Implementations/Library/LibraryManager.cs` ~line 1806). Watchwise's own
endpoints must follow the same pattern for per-user household scoping.

## What Watchwise should actually use

| Need | Source |
|---|---|
| Playback facts (played items, dates, counts) | `ILibraryManager.GetItemList(InternalItemsQuery(user){...})` — port v3 `FetchPlaybackFacts` adapter |
| Seeds (recent watches) | same query, `IsPlayed=true`, order by `DatePlayed desc` |
| Candidate ranking | ported v3 engine (genre/person weights, rating waiver, caps) |
| "Similar to seed" supplemental row (optional) | existing `GET /Movies/{id}/Similar` or `ISimilarItemsManager.GetSimilarItemsAsync` |
| Liked/favorites baseline | query `IsFavoriteOrLiked=true` scoped to user |

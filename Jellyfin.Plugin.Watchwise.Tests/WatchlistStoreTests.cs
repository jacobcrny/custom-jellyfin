using Jellyfin.Plugin.Watchwise.Services;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Seam: watchlist persistence (ticket #8, issue #8). The store is pure
/// file state — a JSON object mapping user id to item ids in add order — so
/// the tests drive it against temp directories: a missing or corrupt file
/// degrades to an empty watchlist, adds keep add order, toggles are
/// idempotent, users are isolated from each other, and the file survives a
/// new store instance over the same directory (server restart).
/// </summary>
public sealed class WatchlistStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "watchwise-tests-" + Guid.NewGuid().ToString("N"));

    private WatchlistStore CreateStore() => new(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Missing_file_reads_as_an_empty_watchlist()
    {
        var store = CreateStore();

        Assert.Empty(store.Get(Guid.NewGuid().ToString()));
    }

    [Fact]
    public void Add_keeps_add_order_and_Get_returns_it()
    {
        var store = CreateStore();
        var user = Guid.NewGuid().ToString();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();

        Assert.True(store.Add(user, first));
        Assert.True(store.Add(user, second));
        Assert.True(store.Add(user, third));

        Assert.Equal([first, second, third], store.Get(user));
    }

    [Fact]
    public void Adding_an_existing_id_is_idempotent()
    {
        var store = CreateStore();
        var user = Guid.NewGuid().ToString();
        var item = Guid.NewGuid();

        Assert.True(store.Add(user, item));
        Assert.False(store.Add(user, item));
        Assert.Equal([item], store.Get(user));
    }

    [Fact]
    public void Removing_an_absent_id_is_idempotent()
    {
        var store = CreateStore();
        var user = Guid.NewGuid().ToString();

        Assert.False(store.Remove(user, Guid.NewGuid()));

        var item = Guid.NewGuid();
        store.Add(user, item);
        Assert.True(store.Remove(user, item));
        Assert.False(store.Remove(user, item));
        Assert.Empty(store.Get(user));
    }

    [Fact]
    public void Users_do_not_see_each_others_watchlists()
    {
        var store = CreateStore();
        var alice = Guid.NewGuid().ToString();
        var bob = Guid.NewGuid().ToString();
        var aliceItem = Guid.NewGuid();
        var bobItem = Guid.NewGuid();

        store.Add(alice, aliceItem);
        store.Add(bob, bobItem);

        Assert.Equal([aliceItem], store.Get(alice));
        Assert.Equal([bobItem], store.Get(bob));
    }

    [Fact]
    public void Watchlists_survive_a_new_store_instance()
    {
        var user = Guid.NewGuid().ToString();
        var item = Guid.NewGuid();
        CreateStore().Add(user, item);

        // A fresh store over the same directory (server restart) reads the
        // persisted list, add order included.
        var reopened = CreateStore();
        Assert.Equal([item], reopened.Get(user));

        var second = Guid.NewGuid();
        reopened.Add(user, second);
        Assert.Equal([item, second], CreateStore().Get(user));
    }

    [Fact]
    public void Corrupt_file_degrades_to_an_empty_watchlist()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, WatchlistStore.WatchlistFileName), "{not json");

        var store = CreateStore();
        Assert.Empty(store.Get(Guid.NewGuid().ToString()));

        // The store still works: a fresh add writes a valid file.
        var user = Guid.NewGuid().ToString();
        var item = Guid.NewGuid();
        store.Add(user, item);
        Assert.Equal([item], CreateStore().Get(user));
    }

    [Fact]
    public void Concurrent_adds_do_not_lose_entries()
    {
        var store = CreateStore();
        var user = Guid.NewGuid().ToString();
        var items = Enumerable.Range(0, 64).Select(_ => Guid.NewGuid()).ToArray();

        Parallel.For(0, items.Length, i => store.Add(user, items[i]));

        var stored = store.Get(user);
        Assert.Equal(items.Length, stored.Count);
        Assert.Equal(items.OrderBy(id => id), stored.OrderBy(id => id));
    }
}
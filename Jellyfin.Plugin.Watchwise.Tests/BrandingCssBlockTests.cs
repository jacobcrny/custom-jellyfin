using Jellyfin.Plugin.Watchwise.Branding;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Seam A (pure): the marker-block logic that keeps Watchwise's hide-stock-rows
/// snippet inside the server's branding CustomCss (issue #11). Pins the
/// guarantees the sync depends on: adding and removing the block is
/// idempotent, admin-authored CSS outside the markers is never touched, the
/// toggle transitions round-trip, and the served snippet stays the canonical
/// bytes. Vocabulary per GLOSSARY.md: the widget's horizontal lists are Rows;
/// the hidden stock home units are Jellyfin's own sections.
/// </summary>
public class BrandingCssBlockTests
{
    [Fact]
    public void Block_is_the_markers_around_the_rules_exactly_once()
    {
        var block = BrandingCssBlock.Block;

        Assert.StartsWith(BrandingCssBlock.BeginMarker + "\n", block, StringComparison.Ordinal);
        Assert.EndsWith(BrandingCssBlock.EndMarker + "\n", block, StringComparison.Ordinal);
        Assert.Contains(BrandingCssBlock.Rules, block, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(block, BrandingCssBlock.BeginMarker));
        Assert.Equal(1, CountOccurrences(block, BrandingCssBlock.EndMarker));
    }

    [Fact]
    public void Rules_hide_every_container_child_except_the_band_gated_on_rows_active()
    {
        // The selector must target the home tab's sections container, spare
        // only the widget band (.watchwiseRow), and stay gated on the class
        // the widget adds while it renders rows — an empty or logged-out home
        // must never go blank.
        Assert.Contains(
            "#homeTab .sections.homeSectionsContainer.watchwise-rows-active > *:not(.watchwiseRow)",
            BrandingCssBlock.Rules,
            StringComparison.Ordinal);
        Assert.Contains("display: none !important", BrandingCssBlock.Rules, StringComparison.Ordinal);
    }

    [Fact]
    public void Sync_adds_the_block_to_empty_css()
    {
        Assert.Equal(BrandingCssBlock.Block, BrandingCssBlock.Sync(string.Empty, true));
    }

    [Fact]
    public void Sync_treats_null_current_css_as_empty()
    {
        Assert.Equal(BrandingCssBlock.Block, BrandingCssBlock.Sync(null, true));
    }

    [Fact]
    public void Sync_appends_after_admin_css_and_a_second_pass_is_byte_identical()
    {
        const string admin = ":root { --brand: teal; }\n.card { border-radius: 8px; }\n";

        var once = BrandingCssBlock.Sync(admin, true);
        var twice = BrandingCssBlock.Sync(once, true);

        Assert.Equal(once, twice); // idempotent: the block is never duplicated
        Assert.StartsWith(admin.TrimEnd('\r', '\n') + "\n\n", once, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(once, BrandingCssBlock.BeginMarker));
    }

    [Fact]
    public void Sync_removal_preserves_admin_css_before_and_after_the_block()
    {
        const string before = "body { background: #101014; }\n";
        const string after = "/* admin's own rules below */\n";
        var css = before + "\n" + BrandingCssBlock.Block + after;

        var removed = BrandingCssBlock.Sync(css, false);

        Assert.DoesNotContain(BrandingCssBlock.BeginMarker, removed, StringComparison.Ordinal);
        Assert.DoesNotContain(BrandingCssBlock.EndMarker, removed, StringComparison.Ordinal);
        Assert.StartsWith(before, removed, StringComparison.Ordinal);
        Assert.EndsWith(after, removed, StringComparison.Ordinal);
    }

    [Fact]
    public void Sync_off_without_a_block_is_a_strict_noop()
    {
        const string admin = ".x { color: red; }";

        Assert.Equal(admin, BrandingCssBlock.Sync(admin, false));
        Assert.Equal(string.Empty, BrandingCssBlock.Sync(null, false));
    }

    [Fact]
    public void Sync_on_off_on_round_trip_returns_to_the_added_state()
    {
        const string admin = "@media (max-width: 600px) { .hero { padding: 8px; } }\n";

        var on = BrandingCssBlock.Sync(admin, true);
        var off = BrandingCssBlock.Sync(on, false);
        var onAgain = BrandingCssBlock.Sync(off, true);

        Assert.Equal(admin, off); // removal restores the admin CSS exactly
        Assert.Equal(on, onAgain); // re-adding lands on the same bytes
    }

    [Fact]
    public void Sync_removes_every_duplicate_block()
    {
        var doubled = BrandingCssBlock.Block + BrandingCssBlock.Block;

        var removed = BrandingCssBlock.Sync(doubled, false);

        Assert.Equal(string.Empty, removed);
        Assert.Equal(BrandingCssBlock.Block, BrandingCssBlock.Sync(removed, true));
    }

    [Fact]
    public void Sync_repairs_an_unterminated_begin_marker()
    {
        // A hand-corrupted document (BEGIN without END): by the marker scheme
        // everything from the marker onward is inside the block.
        const string admin = ".kept { margin: 0; }\n";
        var corrupted = admin + BrandingCssBlock.BeginMarker + "\n#homeTab { display: none }\n";

        var removed = BrandingCssBlock.Sync(corrupted, false);

        Assert.Equal(admin, removed);
    }

    [Fact]
    public void Sync_consumes_the_single_newline_seam_after_removal()
    {
        var lf = BrandingCssBlock.Block + "/* after */\n";
        Assert.Equal("/* after */\n", BrandingCssBlock.Sync(lf, false));

        // A whole-file CRLF conversion (an admin pasting the snippet into a
        // CRLF editor): the seam newline is consumed, and TrimRemainder
        // normalizes the admin's trailing CRLF to a single LF — the one
        // documented seam normalization.
        var crlf = "body { color: white; }\r\n" + BrandingCssBlock.Block.Replace("\n", "\r\n");
        Assert.Equal("body { color: white; }\n", BrandingCssBlock.Sync(crlf, false));
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}

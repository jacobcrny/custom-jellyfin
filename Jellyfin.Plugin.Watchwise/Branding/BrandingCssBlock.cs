namespace Jellyfin.Plugin.Watchwise.Branding;

/// <summary>
/// The marker-delimited CSS block Watchwise maintains inside the server's
/// branding CustomCss (issue #11): it hides Jellyfin's stock home sections
/// while the home-screen widget is rendering Rows, giving admins an opt-in
/// rows-only home screen. Pure string logic (Seam A): adding and removing the
/// block is idempotent, and admin-authored CSS outside the markers is never
/// touched.
/// </summary>
public static class BrandingCssBlock
{
    /// <summary>The opening marker comment of the Watchwise block.</summary>
    public const string BeginMarker = "/* BEGIN Watchwise hide-stock-rows */";

    /// <summary>The closing marker comment of the Watchwise block.</summary>
    public const string EndMarker = "/* END Watchwise hide-stock-rows */";

    /// <summary>
    /// The rules between the markers: hide every direct child of the home
    /// sections container except the widget band. The selector is gated on
    /// .watchwise-rows-active — the widget adds that class to the container
    /// only while it renders at least one Row — so a cold start, a logged-out
    /// visitor, or both row toggles off never leaves a blank home screen.
    /// The !important keeps the hiding in effect against jellyfin-web's own
    /// section styling.
    /// </summary>
    public const string Rules =
        "/* Hides Jellyfin's stock home sections while the Watchwise widget\n" +
        "   renders rows. Gated on .watchwise-rows-active (added by the widget\n" +
        "   only when it renders at least one Row), so an empty or logged-out\n" +
        "   home never goes blank. The Watchwise band (.watchwiseRow) stays. */\n" +
        "#homeTab .sections.homeSectionsContainer.watchwise-rows-active > *:not(.watchwiseRow) {\n" +
        "    display: none !important;\n" +
        "}\n";

    /// <summary>
    /// Gets the canonical block: the markers around <see cref="Rules"/>, with a
    /// trailing newline. Served verbatim at GET /Watchwise/BrandingSnippet.css
    /// so an admin can paste it into the branding CSS by hand — the same bytes
    /// the plugin's own sync writes.
    /// </summary>
    public static string Block => $"{BeginMarker}\n{Rules}{EndMarker}\n";

    /// <summary>
    /// Converges a branding CSS document toward the wanted block state.
    /// </summary>
    /// <param name="currentCss">The current CustomCss; null is treated as empty.</param>
    /// <param name="hideEnabled">True to keep the block present, false to keep it out.</param>
    /// <returns>
    /// The converged CSS. When the wanted state already holds, the result is
    /// byte-identical to the input, so callers can skip the write. Admin-authored
    /// CSS outside the markers is preserved verbatim; only whitespace at the
    /// block seam may normalize (a removed block leaves at most one trailing
    /// newline behind).
    /// </returns>
    public static string Sync(string? currentCss, bool hideEnabled)
    {
        var css = currentCss ?? string.Empty;
        var remainder = StripBlock(css, out var removedBlock);

        if (!removedBlock && !hideEnabled)
        {
            return css; // strict no-op: no block to remove, nothing to add
        }

        return hideEnabled ? Join(remainder, Block) : TrimRemainder(remainder);
    }

    /// <summary>
    /// Removes every Watchwise block from a CSS document: a well-formed block
    /// (BeginMarker ... EndMarker) plus the single newline that follows it, or
    /// — for a hand-corrupted unterminated BeginMarker — everything from the
    /// marker to the end of the document (by the marker scheme, everything
    /// after an unterminated BEGIN is inside the block).
    /// </summary>
    /// <param name="css">The document to clean.</param>
    /// <param name="removedBlock">True when at least one block or fragment was removed.</param>
    /// <returns>The document without any Watchwise block.</returns>
    private static string StripBlock(string css, out bool removedBlock)
    {
        var result = css;
        removedBlock = false;

        while (true)
        {
            var begin = result.IndexOf(BeginMarker, StringComparison.Ordinal);
            if (begin < 0)
            {
                return result;
            }

            removedBlock = true;
            var end = result.IndexOf(EndMarker, begin + BeginMarker.Length, StringComparison.Ordinal);
            if (end < 0)
            {
                // Unterminated fragment: everything from BEGIN onward is block.
                result = result[..begin];
                continue;
            }

            var blockEnd = end + EndMarker.Length;

            // Consume the single newline the block was appended with, so the
            // seam between the surrounding admin CSS stays clean.
            if (blockEnd < result.Length)
            {
                if (result[blockEnd] == '\r' && blockEnd + 1 < result.Length && result[blockEnd + 1] == '\n')
                {
                    blockEnd += 2;
                }
                else if (result[blockEnd] == '\n')
                {
                    blockEnd += 1;
                }
            }

            result = string.Concat(result.AsSpan(0, begin), result.AsSpan(blockEnd));
        }
    }

    /// <summary>
    /// Appends the block after existing admin CSS, separated by a blank line.
    /// </summary>
    private static string Join(string existing, string block)
    {
        if (string.IsNullOrWhiteSpace(existing))
        {
            return block;
        }

        return string.Concat(existing.TrimEnd('\r', '\n'), "\n\n", block);
    }

    /// <summary>
    /// Normalizes the seam left by a removal: the remainder keeps at most one
    /// trailing newline; an empty remainder stays empty.
    /// </summary>
    private static string TrimRemainder(string remainder)
    {
        if (remainder.Length == 0)
        {
            return string.Empty;
        }

        var trimmed = remainder.TrimEnd('\r', '\n');
        return trimmed.Length < remainder.Length ? trimmed + "\n" : remainder;
    }
}

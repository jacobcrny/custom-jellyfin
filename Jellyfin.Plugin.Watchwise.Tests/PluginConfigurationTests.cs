using Jellyfin.Plugin.Watchwise.Configuration;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Seam: the plugin configuration's hide-list (spec #14, ticket #16). The
/// list is server-wide and admin-only; its default is the spec's pinned
/// ["My Media"]. Persistence goes through the server's XML config store —
/// <c>MyXmlSerializer</c>, a thin wrapper around
/// <see cref="System.Xml.Serialization.XmlSerializer"/> — so the round-trip
/// tests pin that mechanism directly: the list survives save/load, an
/// upgraded server's pre-existing config file (no element) keeps the
/// default, and an admin-cleared list round-trips as empty. The property
/// must stay a <see cref="string array"/>: the classic XmlSerializer merges
/// into an initialized <see cref="List{T}"/> on every load (duplicates
/// accumulate) and cannot represent an empty list, while arrays are
/// replaced wholesale and an absent element leaves the default in place.
/// </summary>
public class PluginConfigurationTests
{
    /// <summary>
    /// Round-trips a configuration through the server's XML serialization
    /// mechanism (the classic XmlSerializer MyXmlSerializer wraps).
    /// </summary>
    private static PluginConfiguration RoundTrip(PluginConfiguration config)
    {
        var serializer = new System.Xml.Serialization.XmlSerializer(typeof(PluginConfiguration));
        using var stream = new MemoryStream();
        serializer.Serialize(stream, config);
        stream.Position = 0;
        return Assert.IsType<PluginConfiguration>(serializer.Deserialize(stream));
    }

    [Fact]
    public void The_hide_list_defaults_to_My_Media()
    {
        Assert.Equal(["My Media"], new PluginConfiguration().HiddenStockSectionHeadings);
    }

    [Fact]
    public void A_custom_hide_list_round_trips_through_the_xml_config_store()
    {
        var config = new PluginConfiguration
        {
            HiddenStockSectionHeadings = ["My Media", "Next Up", "Guid localized heading"],
        };

        var loaded = RoundTrip(config);

        Assert.Equal(["My Media", "Next Up", "Guid localized heading"], loaded.HiddenStockSectionHeadings);
    }

    [Fact]
    public void An_upgraded_config_file_without_the_element_keeps_the_default()
    {
        // A v0.1.0 config file has no hide-list element; loading it must not
        // wipe the shipped default.
        var xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <PluginConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <LookbackDays>45</LookbackDays>
            </PluginConfiguration>
            """;

        var serializer = new System.Xml.Serialization.XmlSerializer(typeof(PluginConfiguration));
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        var loaded = Assert.IsType<PluginConfiguration>(serializer.Deserialize(stream));

        Assert.Equal(["My Media"], loaded.HiddenStockSectionHeadings);
        Assert.Equal(45, loaded.LookbackDays);
    }

    [Fact]
    public void An_admin_cleared_hide_list_round_trips_as_empty()
    {
        var config = new PluginConfiguration { HiddenStockSectionHeadings = [] };

        var loaded = RoundTrip(config);

        Assert.Empty(loaded.HiddenStockSectionHeadings);
    }

    [Fact]
    public void Repeated_loads_never_duplicate_the_hide_list()
    {
        // The merge trap: a list-typed property with an initializer would
        // accumulate the default on every load. Load the same saved state
        // twice and assert the list is identical both times.
        var saved = RoundTrip(new PluginConfiguration { HiddenStockSectionHeadings = ["Next Up"] });

        var first = RoundTrip(saved);
        var second = RoundTrip(saved);

        Assert.Equal(["Next Up"], first.HiddenStockSectionHeadings);
        Assert.Equal(first.HiddenStockSectionHeadings, second.HiddenStockSectionHeadings);
    }
}
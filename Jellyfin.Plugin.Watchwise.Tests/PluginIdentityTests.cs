using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Watchwise;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Smoke tests for the Watchwise plugin scaffold (ticket #3): plugin identity
/// invariants and catalog consistency. Loading the plugin into a live Jellyfin
/// 12.4 instance is verified on the throwaway instance (ticket #1), not here.
/// </summary>
// Constructs Plugin, which mutates the static Plugin.Instance: serialized with
// every other test class that touches the plugin's statics (xunit runs
// collections in parallel by default).
[Collection("WatchwisePluginStatic")]
public class PluginIdentityTests
{
    // netflix-for-jellyfin v3's plugin GUID, from its manifest.json — the
    // identity Watchwise must never reuse (spec #1: fresh GUID, clean slate).
    private const string V3PluginGuid = "f5ea0a45-7a8b-4ec2-91d9-4b0ac1fb9656";

    [Fact]
    public void PluginId_is_fresh_and_distinct_from_v3()
    {
        Assert.NotEqual(Guid.Empty, Plugin.PluginId);
        Assert.NotEqual(Guid.Parse(V3PluginGuid), Plugin.PluginId);
    }

    [Fact]
    public void Manifest_declares_watchwise_identity()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoFile("manifest.json")));
        var entry = Assert.Single(doc.RootElement.EnumerateArray());

        Assert.Equal("Watchwise", entry.GetProperty("name").GetString());
        Assert.Equal(Plugin.PluginId.ToString(), entry.GetProperty("guid").GetString());
        Assert.Equal("jacobcrny", entry.GetProperty("owner").GetString());
    }

    [Fact]
    public void Scaffold_version_is_0_2_0_and_build_yaml_agrees()
    {
        var assemblyVersion = typeof(Plugin).Assembly.GetName().Version;
        Assert.Equal(new Version(0, 2, 0, 0), assemblyVersion);

        var buildYaml = File.ReadAllText(RepoFile("build.yaml"));
        var declared = buildYaml
            .Split('\n')
            .Select(line => line.Trim())
            .First(line => line.StartsWith("version:", StringComparison.Ordinal))["version:".Length..].Trim();
        Assert.Equal(assemblyVersion?.ToString(), declared);
    }

    [Fact]
    public void Instance_exposes_watchwise_identity_and_wired_config_page()
    {
        var plugin = new Plugin(new StubApplicationPaths(), new StubXmlSerializer());

        Assert.Equal("Watchwise", plugin.Name);
        Assert.Equal(Plugin.PluginId, plugin.Id);
        Assert.Same(plugin, Plugin.Instance);

        var page = Assert.Single(plugin.GetPages());
        Assert.Equal("Watchwise", page.Name);
        Assert.Equal("Jellyfin.Plugin.Watchwise.Configuration.configPage.html", page.EmbeddedResourcePath);
    }

    [Fact]
    public void Config_page_guid_literal_matches_plugin_id()
    {
        // The config page hard-codes the plugin GUID to fetch and save its
        // configuration; a literal that drifts from Plugin.PluginId would
        // make the page silently query the wrong plugin. Pin the served
        // artifact — the embedded resource, not a source copy.
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.Watchwise.Configuration.configPage.html");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        var html = reader.ReadToEnd();

        var match = Regex.Match(html, @"pluginId\s*=\s*'([0-9a-fA-F-]+)'");
        Assert.True(match.Success, "the config page must declare the plugin GUID as a literal");

        Assert.Equal(Plugin.PluginId, Guid.Parse(match.Groups[1].Value));
    }

    [Fact]
    public void Widget_heading_literal_matches_row_for_you_heading()
    {
        // widget.js mirrors the engine's row heading as a literal; if the two
        // drift, the widget renders a heading the API contract no longer uses.
        // Pin the served artifact — the embedded resource, not a source copy.
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.Watchwise.Web.widget.js");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        var widget = reader.ReadToEnd();

        var match = Regex.Match(widget, @"var\s+FOR_YOU_HEADING\s*=\s*""([^""]*)""");
        Assert.True(match.Success, "widget.js must declare FOR_YOU_HEADING as a literal");

        Assert.Equal(Engine.Row.ForYouHeading, match.Groups[1].Value);
    }

    /// <summary>
    /// Minimal <see cref="IApplicationPaths"/> for constructing the plugin in a
    /// unit test; every path points at a throwaway temp directory.
    /// </summary>
    private sealed class StubApplicationPaths : IApplicationPaths
    {
        private static string Temp => Path.Combine(Path.GetTempPath(), "watchwise-plugin-tests");

        public string ProgramDataPath => Temp;

        public string WebPath => Temp;

        public string ProgramSystemPath => Temp;

        public string DataPath => Temp;

        public string ImageCachePath => Temp;

        public string PluginsPath => Temp;

        public string PluginConfigurationsPath => Temp;

        public string LogDirectoryPath => Temp;

        public string ConfigurationDirectoryPath => Temp;

        public string SystemConfigurationFilePath => Path.Combine(Temp, "system.xml");

        public string CachePath => Temp;

        public string TempDirectory => Temp;

        public string VirtualDataPath => Temp;

        public string TrickplayPath => Temp;

        public string BackupPath => Temp;

        public void MakeSanityCheckOrThrow()
        {
        }

        public void CreateAndCheckMarker(string fileName, string expectedMarker, bool overwrite)
        {
        }
    }

    /// <summary>
    /// Minimal <see cref="IXmlSerializer"/>; the scaffold never serializes in a
    /// unit test, so every member throws.
    /// </summary>
    private sealed class StubXmlSerializer : IXmlSerializer
    {
        public object? DeserializeFromStream(Type returnType, Stream stream) => throw new NotImplementedException();

        public void SerializeToStream(object? value, Stream stream) => throw new NotImplementedException();

        public void SerializeToFile(object? value, string file) => throw new NotImplementedException();

        public object? DeserializeFromFile(Type returnType, string file) => throw new NotImplementedException();

        public object? DeserializeFromBytes(Type returnType, byte[] bytes) => throw new NotImplementedException();
    }

    private static string RepoFile(string name)
    {
        // The repo-root files are linked into the test output directory by the
        // test project file.
        return Path.Combine(AppContext.BaseDirectory, name);
    }
}

using System.Reflection;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Watchwise.Injection;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Tests for the injection fallback chain (issue #9): the pure decision logic
/// (Seam A — every FT/JSI load-state combination), the File Transformation
/// callback contract (insertion point, idempotence, the reflection shape FT
/// invokes, the Newtonsoft <c>{"contents": ...}</c> binding), the community
/// plugin registration payload shapes, the FT pattern's anchoring, the
/// floor-patch script's literal constants, and the delivery service's
/// floor-patch management against throwaway temp directories.
/// </summary>
public class InjectionDeliveryTests
{
    private const string SampleIndex =
        "<html><head><title>jellyfin</title></head><body><div id=\"simple-app\"></div></body></html>";

    private static readonly CommunityPluginLoadState[] AllStates =
    [
        CommunityPluginLoadState.NotInstalled,
        CommunityPluginLoadState.Loaded,
        CommunityPluginLoadState.Failed,
        CommunityPluginLoadState.Disabled,
    ];

    // ------------------------------------------------------------------
    // Decision matrix (Seam A)
    // ------------------------------------------------------------------

    [Fact]
    public void Loaded_file_transformation_wins_regardless_of_jsi()
    {
        foreach (var jsi in AllStates)
        {
            var result = DeliveryDecision.Decide(new DeliveryObservations(CommunityPluginLoadState.Loaded, jsi));
            Assert.Equal(DeliveryPath.FileTransformation, result.Path);
            Assert.Null(result.IncompatibleFileTransformationWarning);
            Assert.Contains("File Transformation plugin is loaded", result.Reason, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Failed_file_transformation_is_reported_and_falls_through()
    {
        foreach (var jsi in AllStates)
        {
            var result = DeliveryDecision.Decide(new DeliveryObservations(CommunityPluginLoadState.Failed, jsi));

            // Issue #9: never silently ignored.
            Assert.NotNull(result.IncompatibleFileTransformationWarning);
            Assert.Contains("failed to load", result.IncompatibleFileTransformationWarning, StringComparison.Ordinal);

            Assert.Equal(
                jsi == CommunityPluginLoadState.Loaded ? DeliveryPath.JavaScriptInjector : DeliveryPath.DirectPatch,
                result.Path);
        }
    }

    [Fact]
    public void Disabled_file_transformation_is_skipped_without_warning()
    {
        foreach (var jsi in AllStates)
        {
            var result = DeliveryDecision.Decide(new DeliveryObservations(CommunityPluginLoadState.Disabled, jsi));
            Assert.Null(result.IncompatibleFileTransformationWarning);
            Assert.Equal(
                jsi == CommunityPluginLoadState.Loaded ? DeliveryPath.JavaScriptInjector : DeliveryPath.DirectPatch,
                result.Path);
        }
    }

    [Fact]
    public void Not_installed_file_transformation_moves_to_jsi_or_floor()
    {
        foreach (var jsi in AllStates)
        {
            var result = DeliveryDecision.Decide(new DeliveryObservations(CommunityPluginLoadState.NotInstalled, jsi));
            Assert.Null(result.IncompatibleFileTransformationWarning);
            Assert.Equal(
                jsi == CommunityPluginLoadState.Loaded ? DeliveryPath.JavaScriptInjector : DeliveryPath.DirectPatch,
                result.Path);
        }
    }

    [Fact]
    public void Floor_reason_explains_both_plugins()
    {
        var result = DeliveryDecision.Decide(new DeliveryObservations(CommunityPluginLoadState.NotInstalled, CommunityPluginLoadState.NotInstalled));
        Assert.Equal(DeliveryPath.DirectPatch, result.Path);
        Assert.Contains("File Transformation is not installed", result.Reason, StringComparison.Ordinal);
        Assert.Contains("JavaScript Injector is not installed", result.Reason, StringComparison.Ordinal);
        Assert.Contains("direct index.html patch floor", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Floor_reason_distinguishes_failed_from_disabled()
    {
        var result = DeliveryDecision.Decide(new DeliveryObservations(CommunityPluginLoadState.Failed, CommunityPluginLoadState.Disabled));
        Assert.Contains("File Transformation is present but failed to load", result.Reason, StringComparison.Ordinal);
        Assert.Contains("JavaScript Injector is disabled by the administrator", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Jsi_reason_mentions_skipped_file_transformation()
    {
        var failed = DeliveryDecision.Decide(new DeliveryObservations(CommunityPluginLoadState.Failed, CommunityPluginLoadState.Loaded));
        Assert.Equal(DeliveryPath.JavaScriptInjector, failed.Path);
        Assert.Contains("File Transformation was skipped because it failed to load", failed.Reason, StringComparison.Ordinal);

        var disabled = DeliveryDecision.Decide(new DeliveryObservations(CommunityPluginLoadState.Disabled, CommunityPluginLoadState.Loaded));
        Assert.Equal(DeliveryPath.JavaScriptInjector, disabled.Path);
        Assert.Contains("File Transformation is disabled by the administrator", disabled.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_rejects_null_observations()
    {
        Assert.Throws<ArgumentNullException>(() => DeliveryDecision.Decide(null!));
    }

    // ------------------------------------------------------------------
    // File Transformation callback contract
    // ------------------------------------------------------------------

    [Fact]
    public void TransformIndexHtml_inserts_block_before_first_close_body()
    {
        var result = FtRowInjector.TransformIndexHtml(new FtTransformationRequest { Contents = SampleIndex });
        Assert.Equal(
            "<html><head><title>jellyfin</title></head><body><div id=\"simple-app\"></div>"
            + FtRowInjector.InjectionBlock
            + "</body></html>",
            result);
    }

    [Fact]
    public void TransformIndexHtml_inserts_before_first_of_multiple_close_body_tags()
    {
        var result = FtRowInjector.TransformIndexHtml(new FtTransformationRequest { Contents = "<body>one</body><body>two</body>" });
        Assert.NotNull(result);
        Assert.Equal(1, CountOccurrences(result!, FtRowInjector.BeginMarker));
        var blockIndex = result!.IndexOf(FtRowInjector.InjectionBlock, StringComparison.Ordinal);
        var firstClose = result.IndexOf(FtRowInjector.CloseBody, StringComparison.Ordinal);
        Assert.InRange(blockIndex, 0, firstClose - 1);
    }

    [Fact]
    public void TransformIndexHtml_is_idempotent_on_patched_content()
    {
        var once = FtRowInjector.TransformIndexHtml(new FtTransformationRequest { Contents = SampleIndex });
        var twice = FtRowInjector.TransformIndexHtml(new FtTransformationRequest { Contents = once });
        Assert.Equal(once, twice);
        Assert.Equal(1, CountOccurrences(twice!, FtRowInjector.BeginMarker));
    }

    [Fact]
    public void TransformIndexHtml_leaves_a_bare_widget_tag_alone()
    {
        // The chain never double-injects: even a hand-edited bare tag (no
        // markers) makes the transform a no-op.
        var html = "<body><div id=\"x\"></div>" + FtRowInjector.WidgetScriptTag + "</body>";
        var result = FtRowInjector.TransformIndexHtml(new FtTransformationRequest { Contents = html });
        Assert.Equal(html, result);
        Assert.Equal(1, CountOccurrences(result!, FtRowInjector.WidgetScriptTag));
    }

    [Fact]
    public void TransformIndexHtml_returns_unchanged_without_close_body_anchor()
    {
        var html = "<html><body><div>no anchor here";
        Assert.Equal(html, FtRowInjector.TransformIndexHtml(new FtTransformationRequest { Contents = html }));
    }

    [Fact]
    public void TransformIndexHtml_returns_null_for_null_request_or_contents()
    {
        Assert.Null(FtRowInjector.TransformIndexHtml(null));
        Assert.Null(FtRowInjector.TransformIndexHtml(new FtTransformationRequest()));
    }

    [Fact]
    public void Ft_request_binds_from_file_transformation_contents_json()
    {
        // File Transformation builds JObject { "contents": <file text> } and
        // deserializes it into the callback's first parameter (Newtonsoft).
        var json = "{\"contents\": \"" + SampleIndex.Replace("\"", "\\\"") + "\"}";
        var request = JObject.Parse(json).ToObject<FtTransformationRequest>();
        Assert.Equal(SampleIndex, request?.Contents);
    }

    [Fact]
    public void TransformIndexHtml_signature_matches_file_transformation_reflection_contract()
    {
        // FT resolves the callback with type.GetMethod(name) (public only) and
        // invokes it statically with one deserialized parameter, expecting a
        // string result (null => serve the original).
        var method = typeof(FtRowInjector).GetMethod(nameof(FtRowInjector.TransformIndexHtml));
        Assert.NotNull(method);
        Assert.True(method!.IsPublic);
        Assert.True(method.IsStatic);
        var parameters = method.GetParameters();
        Assert.Single(parameters);
        Assert.Equal(typeof(FtTransformationRequest), parameters[0].ParameterType);
        Assert.Equal(typeof(string), method.ReturnType);
    }

    [Fact]
    public void TransformIndexHtml_works_through_fts_exact_invocation_shape()
    {
        // Mirrors TransformationHelper.ApplyTransformation: resolve by name,
        // deserialize {"contents": ...} into the first parameter, invoke.
        var method = typeof(FtRowInjector).GetMethod(nameof(FtRowInjector.TransformIndexHtml), BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        var paramObj = JObject.Parse("{\"contents\": \"<html><body></body></html>\"}").ToObject(method!.GetParameters()[0].ParameterType);
        var result = method.Invoke(null, [paramObj]) as string;
        Assert.Contains(FtRowInjector.WidgetScriptTag, result, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = haystack.IndexOf(needle, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = haystack.IndexOf(needle, index + needle.Length, StringComparison.Ordinal);
        }

        return count;
    }

    // ------------------------------------------------------------------
    // Registration payload shapes (pinned to the community plugins' models)
    // ------------------------------------------------------------------

    [Fact]
    public void File_transformation_payload_pins_the_keys_ft_expects()
    {
        var payload = InjectionPayloads.BuildFileTransformationPayload();
        Assert.Equal(
            new[] { "callbackAssembly", "callbackClass", "callbackMethod", "fileNamePattern", "id" },
            payload.Properties().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(InjectionPayloads.FileTransformationId.ToString(), payload["id"]!.ToString());
        Assert.Equal(@"^index\.html$", payload["fileNamePattern"]!.ToString());
        Assert.Equal(typeof(FtRowInjector).Assembly.FullName, payload["callbackAssembly"]!.ToString());
        Assert.Equal(typeof(FtRowInjector).FullName, payload["callbackClass"]!.ToString());
        Assert.Equal("TransformIndexHtml", payload["callbackMethod"]!.ToString());
    }

    [Fact]
    public void File_transformation_payload_deserializes_into_fts_payload_model_shape()
    {
        // Mirrors TransformationRegistrationPayload (FT v12 branch): Newtonsoft
        // binds the camelCase keys case-insensitively to the CLR properties.
        var mirror = Assert.IsType<FtPayloadMirror>(InjectionPayloads.BuildFileTransformationPayload().ToObject<FtPayloadMirror>());
        Assert.Equal(InjectionPayloads.FileTransformationId, mirror.Id);
        Assert.Equal(@"^index\.html$", mirror.FileNamePattern);
        Assert.Equal(string.Empty, mirror.TransformationEndpoint);
        Assert.Null(mirror.TransformationPipe);
        Assert.Equal(typeof(FtRowInjector).Assembly.FullName, mirror.CallbackAssembly);
        Assert.Equal(typeof(FtRowInjector).FullName, mirror.CallbackClass);
        Assert.Equal("TransformIndexHtml", mirror.CallbackMethod);
    }

    [Fact]
    public void JavaScript_injector_payload_pins_the_keys_jsi_expects()
    {
        var payload = InjectionPayloads.BuildJavaScriptInjectorPayload();
        Assert.Equal(
            new[] { "enabled", "id", "module", "name", "pluginId", "pluginName", "pluginVersion", "requiresAuthentication", "src" },
            payload.Properties().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal("watchwise-rows", payload["id"]!.ToString());
        Assert.Equal("Watchwise Rows Widget", payload["name"]!.ToString());
        Assert.Equal("/Watchwise/widget.js", payload["src"]!.ToString());
        Assert.False((bool)payload["module"]!);
        Assert.True((bool)payload["enabled"]!);

        // JSI validation: src must be root-relative or http(s), never
        // protocol-relative ("//...") — "/Watchwise/widget.js" passes.
        var src = payload["src"]!.ToString();
        Assert.StartsWith("/", src, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"^//|^/\\", src);

        Assert.Equal(Plugin.PluginId.ToString(), payload["pluginId"]!.ToString());
        Assert.Equal("Watchwise", payload["pluginName"]!.ToString());
        Assert.False(string.IsNullOrWhiteSpace(payload["pluginVersion"]!.ToString()));
    }

    [Fact]
    public void JavaScript_injector_payload_deserializes_into_jsis_payload_model_shape()
    {
        // Mirrors JavaScriptRegistrationPayload (JSI main branch).
        var mirror = Assert.IsType<JsiPayloadMirror>(InjectionPayloads.BuildJavaScriptInjectorPayload().ToObject<JsiPayloadMirror>());
        Assert.Equal("watchwise-rows", mirror.Id);
        Assert.Equal("Watchwise Rows Widget", mirror.Name);
        Assert.Equal(string.Empty, mirror.Script);
        Assert.Equal("/Watchwise/widget.js", mirror.Src);
        Assert.False(mirror.Module);
        Assert.True(mirror.Enabled);

        // requiresAuthentication stays false by the ticket #8 decision (see
        // InjectionPayloads.BuildJavaScriptInjectorPayload): the widget gates
        // its own rendering on the auth state it reads from localStorage and
        // sends the MediaBrowser auth header itself, so every delivery path
        // behaves identically.
        Assert.False(mirror.RequiresAuthentication);

        Assert.Equal(Plugin.PluginId.ToString(), mirror.PluginId);
        Assert.Equal("Watchwise", mirror.PluginName);
        Assert.False(string.IsNullOrWhiteSpace(mirror.PluginVersion));
    }

    /// <summary>Mirrors FT's TransformationRegistrationPayload (v12 branch).</summary>
    private sealed class FtPayloadMirror
    {
        public Guid Id { get; set; }

        public string FileNamePattern { get; set; } = string.Empty;

        public string TransformationEndpoint { get; set; } = string.Empty;

        public string? TransformationPipe { get; set; }

        public string? CallbackAssembly { get; set; }

        public string? CallbackClass { get; set; }

        public string? CallbackMethod { get; set; }
    }

    /// <summary>Mirrors JSI's JavaScriptRegistrationPayload (main branch).</summary>
    private sealed class JsiPayloadMirror
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Script { get; set; } = string.Empty;

        public string? Src { get; set; }

        public bool Module { get; set; }

        public bool Enabled { get; set; } = true;

        public bool RequiresAuthentication { get; set; }

        public string PluginId { get; set; } = string.Empty;

        public string PluginName { get; set; } = string.Empty;

        public string? PluginVersion { get; set; }
    }

    // ------------------------------------------------------------------
    // FT pattern anchoring (FT #86: unanchored patterns collide)
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("index.html", true)]
    [InlineData("index.htmlx", false)]
    [InlineData("xindex.html", false)]
    [InlineData("sub/index.html", false)]
    [InlineData("static/index.html", false)]
    [InlineData("INDEX.HTML", false)]
    [InlineData("index.htm", false)]
    [InlineData("index.html/", false)]
    public void File_transformation_pattern_matches_only_index_html(string relativePath, bool expected)
    {
        // File Transformation matches the pattern against the path relative to
        // /web/ (after TrimStart('/')), case-sensitively.
        Assert.Equal(expected, Regex.IsMatch(relativePath, InjectionPayloads.FileTransformationPattern));
    }

    // ------------------------------------------------------------------
    // Floor-patch script literal sync
    // ------------------------------------------------------------------

    [Fact]
    public void Apply_patch_script_constants_match_the_csharp_injection_block()
    {
        var script = File.ReadAllText(FindRepoFile("scripts", "injection", "apply_patch.py"));

        AssertScriptDeclaresConstants(script, "apply_patch.py",
            ("BEGIN_MARKER", FtRowInjector.BeginMarker),
            ("END_MARKER", FtRowInjector.EndMarker),
            ("WIDGET_SCRIPT_TAG", FtRowInjector.WidgetScriptTag),
            ("CLOSE_BODY", FtRowInjector.CloseBody));

        // The block formula: leading newline, begin marker, script tag, end
        // marker, trailing newline — the same bytes FtRowInjector.InjectionBlock
        // produces, so the floor patch and the FT path serve identical HTML.
        Assert.Matches(@"block\s*=\s*f""\\n\{BEGIN_MARKER\}\\n\{WIDGET_SCRIPT_TAG\}\\n\{END_MARKER\}\\n""", script);
    }

    [Fact]
    public void Delivery_matrix_script_constants_match_the_csharp_injection_block()
    {
        // delivery_matrix.py claims its markers stay byte-identical to
        // FtRowInjector / apply_patch.py; pin them here so drift fails the
        // build instead of the live delivery matrix.
        var script = File.ReadAllText(FindRepoFile("scripts", "injection", "delivery_matrix.py"));

        AssertScriptDeclaresConstants(script, "delivery_matrix.py",
            ("BEGIN_MARKER", FtRowInjector.BeginMarker),
            ("WIDGET_SCRIPT_TAG", FtRowInjector.WidgetScriptTag));
    }

    private static void AssertScriptDeclaresConstants(
        string script, string fileName, params (string Name, string Value)[] constants)
    {
        foreach (var (constantName, expected) in constants)
        {
            var match = Regex.Match(script, constantName + @"\s*=\s*(['""])(.*?)\1");
            Assert.True(match.Success, $"{fileName} must declare {constantName}");
            Assert.Equal(expected, match.Groups[2].Value);
        }
    }

    private static string FindRepoFile(params string[] relativeParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, Path.Combine(relativeParts));
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"could not locate {Path.Combine(relativeParts)} above {AppContext.BaseDirectory}");
    }

    // ------------------------------------------------------------------
    // Delivery service: floor-patch management against temp web roots
    // ------------------------------------------------------------------

    [Fact]
    public async Task Service_without_community_plugins_applies_the_floor_patch_idempotently()
    {
        var webRoot = CreateTempWebRoot(SampleIndex);
        try
        {
            var service = new WatchwiseDeliveryService(
                new StubPluginManager(),
                new StubApplicationPaths(webRoot),
                NullLogger<WatchwiseDeliveryService>.Instance);

            await service.StartAsync(CancellationToken.None);

            Assert.NotNull(service.Status);
            Assert.Equal(DeliveryPath.DirectPatch, service.Status!.Path);
            Assert.Equal(CommunityPluginLoadState.NotInstalled, service.Status.FileTransformationState);
            Assert.Equal(CommunityPluginLoadState.NotInstalled, service.Status.JavaScriptInjectorState);
            Assert.Equal(FloorPatchState.Applied, service.Status.FloorPatch);

            var indexPath = Path.Combine(webRoot, "index.html");
            var patched = File.ReadAllText(indexPath);
            Assert.Equal(1, CountOccurrences(patched, FtRowInjector.BeginMarker));
            Assert.EndsWith(FtRowInjector.InjectionBlock + "</body></html>", patched, StringComparison.Ordinal);

            // A second start changes nothing: already applied.
            await service.StartAsync(CancellationToken.None);
            Assert.Equal(FloorPatchState.AlreadyApplied, service.Status!.FloorPatch);
            Assert.Equal(patched, File.ReadAllText(indexPath));
        }
        finally
        {
            Directory.Delete(webRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Service_with_unusable_community_plugin_still_falls_back_to_the_floor()
    {
        var webRoot = CreateTempWebRoot(SampleIndex);
        try
        {
            // A File Transformation entry the manager lists as loaded, but
            // whose PluginInterface cannot be resolved in a unit test (no real
            // instance/assembly): registration must fail gracefully and the
            // chain must still deliver via the floor — never crash (FT #10).
            var fileTransformation = new LocalPlugin(
                Path.Combine(webRoot, "plugins", "FileTransformation"),
                isSupported: true,
                new PluginManifest { Name = "File Transformation", Status = PluginStatus.Active })
            {
                DllFiles = [Path.Combine(webRoot, "plugins", "FileTransformation", "Jellyfin.Plugin.FileTransformation.dll")],
            };

            var service = new WatchwiseDeliveryService(
                new StubPluginManager(fileTransformation),
                new StubApplicationPaths(webRoot),
                NullLogger<WatchwiseDeliveryService>.Instance);

            await service.StartAsync(CancellationToken.None);

            Assert.NotNull(service.Status);
            Assert.Equal(CommunityPluginLoadState.Loaded, service.Status!.FileTransformationState);
            Assert.Equal(DeliveryPath.DirectPatch, service.Status.Path);
            Assert.Equal(FloorPatchState.Applied, service.Status.FloorPatch);
            Assert.Contains("registration failed", service.Status.Reason, StringComparison.Ordinal);
            Assert.Equal(1, CountOccurrences(File.ReadAllText(Path.Combine(webRoot, "index.html")), FtRowInjector.BeginMarker));
        }
        finally
        {
            Directory.Delete(webRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Service_without_web_root_still_reports_status()
    {
        var service = new WatchwiseDeliveryService(
            new StubPluginManager(),
            new StubApplicationPaths(Path.Combine(Path.GetTempPath(), "watchwise-missing-web-root-" + Guid.NewGuid().ToString("N"))),
            NullLogger<WatchwiseDeliveryService>.Instance);

        await service.StartAsync(CancellationToken.None);

        Assert.NotNull(service.Status);
        Assert.Equal(DeliveryPath.DirectPatch, service.Status!.Path);
        Assert.Equal(FloorPatchState.SkippedNoWebRoot, service.Status.FloorPatch);
    }

    private static string CreateTempWebRoot(string indexHtml)
    {
        var webRoot = Path.Combine(Path.GetTempPath(), "watchwise-injection-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(webRoot);
        File.WriteAllText(Path.Combine(webRoot, "index.html"), indexHtml);
        return webRoot;
    }

    /// <summary>
    /// Minimal <see cref="IPluginManager"/>: only the plugin list is real; the
    /// rest throws (the delivery service never mutates plugin state).
    /// </summary>
    private sealed class StubPluginManager(params LocalPlugin[] plugins) : IPluginManager
    {
        public IReadOnlyList<LocalPlugin> Plugins { get; } = plugins;

        public void CreatePlugins() => throw new NotSupportedException();

        public IEnumerable<Assembly> LoadAssemblies() => throw new NotSupportedException();

        public void RegisterServices(IServiceCollection serviceCollection) => throw new NotSupportedException();

        public bool SaveManifest(PluginManifest manifest, string path) => throw new NotSupportedException();

        public Task<bool> PopulateManifest(PackageInfo packageInfo, Version version, string path, PluginStatus status) => throw new NotSupportedException();

        public void ImportPluginFrom(string folder) => throw new NotSupportedException();

        public void FailPlugin(Assembly assembly) => throw new NotSupportedException();

        public void DisablePlugin(LocalPlugin plugin) => throw new NotSupportedException();

        public void EnablePlugin(LocalPlugin plugin) => throw new NotSupportedException();

        public LocalPlugin? GetPlugin(Guid id, Version? version = null) => throw new NotSupportedException();

        public bool RemovePlugin(LocalPlugin plugin) => throw new NotSupportedException();
    }

    /// <summary>
    /// Minimal <see cref="IApplicationPaths"/> with a caller-chosen web root;
    /// every other path points at a throwaway temp directory.
    /// </summary>
    private sealed class StubApplicationPaths(string webPath) : IApplicationPaths
    {
        private static string Temp => Path.Combine(Path.GetTempPath(), "watchwise-injection-tests-stub");

        public string ProgramDataPath => Temp;

        public string WebPath => webPath;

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
}
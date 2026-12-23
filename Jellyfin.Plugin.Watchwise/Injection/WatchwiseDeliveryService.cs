using System.Reflection;
using System.Runtime.Loader;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchwise.Injection;

/// <summary>
/// Runs Watchwise's injection fallback chain at startup (issue #9): probe the
/// community plugins (File Transformation first, JavaScript Injector second),
/// decide the delivery path (<see cref="DeliveryDecision"/>, pure logic),
/// register the widget with the chosen plugin through its
/// <c>PluginInterface</c>, and manage the direct index.html patch floor
/// (apply it when no community plugin can deliver; remove a leftover patch so
/// the widget script loads exactly once when a community path is active).
/// <para>
/// The service is an <see cref="IHostedService"/>: plugin instances are created
/// before any hosted service starts, so both community plugins' interfaces are
/// reachable here, and plugin hosted services start before the web host
/// begins listening, so no request can observe a half-set-up chain.
/// </para>
/// <para>
/// Lesson from File Transformation #10 ("Unable to start Jellyfin with plugin
/// installed"): nothing in this chain may crash the host. Every phase is
/// wrapped; a failure degrades to the next chain link or to a logged error,
/// never to a dead server.
/// </para>
/// </summary>
public sealed class WatchwiseDeliveryService : IHostedService
{
    /// <summary>The File Transformation plugin's main assembly file name.</summary>
    private const string FileTransformationDllName = "Jellyfin.Plugin.FileTransformation.dll";

    /// <summary>The File Transformation plugin's assembly simple name.</summary>
    private const string FileTransformationAssemblyName = "Jellyfin.Plugin.FileTransformation";

    /// <summary>The File Transformation plugin's display name (manifest/instance).</summary>
    private const string FileTransformationDisplayName = "File Transformation";

    /// <summary>The File Transformation plugin's interface type for registrations.</summary>
    private const string FileTransformationInterfaceName = "Jellyfin.Plugin.FileTransformation.PluginInterface";

    /// <summary>The JavaScript Injector plugin's main assembly file name.</summary>
    private const string JavaScriptInjectorDllName = "Jellyfin.Plugin.JavaScriptInjector.dll";

    /// <summary>The JavaScript Injector plugin's assembly simple name.</summary>
    private const string JavaScriptInjectorAssemblyName = "Jellyfin.Plugin.JavaScriptInjector";

    /// <summary>The JavaScript Injector plugin's display name (manifest/instance).</summary>
    private const string JavaScriptInjectorDisplayName = "JavaScript Injector";

    /// <summary>The JavaScript Injector plugin's interface type for registrations.</summary>
    private const string JavaScriptInjectorInterfaceName = "Jellyfin.Plugin.JavaScriptInjector.PluginInterface";

    /// <summary>The File Transformation interface's registration method name.</summary>
    private const string RegisterTransformationMethodName = "RegisterTransformation";

    /// <summary>The JavaScript Injector interface's registration method name.</summary>
    private const string RegisterScriptMethodName = "RegisterScript";

    private readonly IPluginManager _pluginManager;
    private readonly IApplicationPaths _applicationPaths;
    private readonly ILogger<WatchwiseDeliveryService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="WatchwiseDeliveryService"/> class.
    /// </summary>
    /// <param name="pluginManager">The Jellyfin plugin manager, for probing community plugins.</param>
    /// <param name="applicationPaths">The application paths, for the web root the floor patch targets.</param>
    /// <param name="logger">The plugin logger.</param>
    public WatchwiseDeliveryService(
        IPluginManager pluginManager,
        IApplicationPaths applicationPaths,
        ILogger<WatchwiseDeliveryService> logger)
    {
        _pluginManager = pluginManager;
        _applicationPaths = applicationPaths;
        _logger = logger;
    }

    /// <summary>
    /// Gets the delivery status once <see cref="StartAsync"/> has run, or
    /// <see langword="null"/> while the status is undetermined (server still
    /// starting, or the setup failed). Served at
    /// <c>GET /Watchwise/DeliveryStatus</c> (admin-only).
    /// </summary>
    public DeliveryStatusInfo? Status { get; private set; }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var fileTransformation = ProbeCommunityPlugin(
                FileTransformationDllName,
                FileTransformationAssemblyName,
                FileTransformationDisplayName);
            var javaScriptInjector = ProbeCommunityPlugin(
                JavaScriptInjectorDllName,
                JavaScriptInjectorAssemblyName,
                JavaScriptInjectorDisplayName);

            var decision = DeliveryDecision.Decide(new DeliveryObservations(fileTransformation.State, javaScriptInjector.State));

            _logger.LogInformation("[Watchwise] Delivery path: {Path}. {Reason}", decision.Path, decision.Reason);
            if (decision.IncompatibleFileTransformationWarning is string incompatibleWarning)
            {
                // Issue #9: a leftover/incompatible File Transformation build is
                // reported, never silently ignored.
                _logger.LogWarning("[Watchwise] {Warning}", incompatibleWarning);
            }

            var effectivePath = decision.Path;
            var reason = decision.Reason;

            if (decision.Path != DeliveryPath.DirectPatch)
            {
                var communityRegistered = false;

                if (decision.Path == DeliveryPath.FileTransformation)
                {
                    communityRegistered = TryRegisterFileTransformation(fileTransformation);
                    if (!communityRegistered)
                    {
                        reason += " File Transformation registration failed.";
                        if (javaScriptInjector.State == CommunityPluginLoadState.Loaded
                            && TryRegisterJavaScriptInjector(javaScriptInjector))
                        {
                            effectivePath = DeliveryPath.JavaScriptInjector;
                            communityRegistered = true;
                            reason += " JavaScript Injector took over the registration.";
                        }
                    }
                }
                else if (TryRegisterJavaScriptInjector(javaScriptInjector))
                {
                    communityRegistered = true;
                }

                if (!communityRegistered)
                {
                    effectivePath = DeliveryPath.DirectPatch;
                    reason += " All community registrations failed; using the direct index.html patch floor.";
                }
            }

            var floorPatch = ManageFloorPatch(effectivePath == DeliveryPath.DirectPatch);

            Status = new DeliveryStatusInfo(
                effectivePath,
                reason,
                decision.IncompatibleFileTransformationWarning,
                fileTransformation.State,
                javaScriptInjector.State,
                floorPatch);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
        {
            // File Transformation #10 lesson: a delivery-chain bug must never
            // take the Jellyfin host down with it.
            _logger.LogError(ex, "[Watchwise] Delivery setup failed; the widget may not render until the next restart.");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Probes one community plugin: finds it in the plugin manager list by
    /// dll file name, loaded assembly name, or (normalized) manifest name, in
    /// that order, and maps its load state. A plugin the manager does not list
    /// at all but whose assembly is loaded still counts as loaded (defensive;
    /// the manager list is authoritative otherwise).
    /// </summary>
    /// <param name="dllFileName">The plugin's main dll file name.</param>
    /// <param name="assemblyName">The plugin assembly's simple name.</param>
    /// <param name="displayName">The plugin's display name (manifest or instance).</param>
    /// <returns>The probe result: the manager entry (if any) and the load state.</returns>
    private CommunityPluginProbe ProbeCommunityPlugin(string dllFileName, string assemblyName, string displayName)
    {
        LocalPlugin? found = null;
        foreach (var plugin in SafePlugins())
        {
            if (MatchesIdentity(plugin, dllFileName, assemblyName, displayName))
            {
                found = plugin;
                break;
            }
        }

        if (found is not null)
        {
            return new CommunityPluginProbe(found, LoadStateOf(found));
        }

        if (FindLoadedAssembly(assemblyName) is not null)
        {
            _logger.LogDebug("[Watchwise] {Assembly} is loaded but not listed by the plugin manager; treating it as loaded.", assemblyName);
            return new CommunityPluginProbe(null, CommunityPluginLoadState.Loaded);
        }

        return new CommunityPluginProbe(null, CommunityPluginLoadState.NotInstalled);
    }

    /// <summary>
    /// Gets the plugin manager's list, or an empty list when enumeration fails
    /// (the probe then degrades to "not installed" rather than throwing).
    /// </summary>
    /// <returns>The registered plugins.</returns>
    private IReadOnlyList<LocalPlugin> SafePlugins()
    {
        try
        {
            return _pluginManager.Plugins;
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
        {
            _logger.LogError(ex, "[Watchwise] Could not enumerate the plugin manager list.");
            return Array.Empty<LocalPlugin>();
        }
    }

    /// <summary>
    /// Matches a manager entry against the plugin's identity markers.
    /// </summary>
    /// <param name="plugin">The manager entry.</param>
    /// <param name="dllFileName">The plugin's main dll file name.</param>
    /// <param name="assemblyName">The plugin assembly's simple name.</param>
    /// <param name="displayName">The plugin's display name.</param>
    /// <returns>True when the entry is the plugin.</returns>
    private static bool MatchesIdentity(LocalPlugin plugin, string dllFileName, string assemblyName, string displayName)
    {
        foreach (var dll in plugin.DllFiles)
        {
            if (string.Equals(Path.GetFileName(dll), dllFileName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (string.Equals(plugin.Instance?.GetType().Assembly.GetName().Name, assemblyName, StringComparison.Ordinal))
        {
            return true;
        }

        return string.Equals(NormalizeName(plugin.Manifest.Name), NormalizeName(displayName), StringComparison.Ordinal);
    }

    /// <summary>
    /// Reduces a name to its letters and digits, lower-cased, so
    /// "File Transformation", "FileTransformation" and "file-transformation"
    /// all compare equal.
    /// </summary>
    /// <param name="name">The name to normalize.</param>
    /// <returns>The normalized name.</returns>
    private static string NormalizeName(string name) =>
        string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>
    /// Maps a manager entry to a load state: a manifest marked Disabled is a
    /// deliberate admin choice; IsEnabledAndSupported means loaded; anything
    /// else (NotSupported — wrong target ABI — or Malfunctioned) is a failure
    /// that must be reported (issue #9).
    /// </summary>
    /// <param name="plugin">The manager entry.</param>
    /// <returns>The load state.</returns>
    private static CommunityPluginLoadState LoadStateOf(LocalPlugin plugin)
    {
        if (plugin.Manifest.Status == PluginStatus.Disabled)
        {
            return CommunityPluginLoadState.Disabled;
        }

        return plugin.IsEnabledAndSupported ? CommunityPluginLoadState.Loaded : CommunityPluginLoadState.Failed;
    }

    /// <summary>
    /// Searches every load context for a loaded assembly with the given simple
    /// name (defensive fallback for assemblies the plugin manager does not list).
    /// </summary>
    /// <param name="assemblyName">The assembly's simple name.</param>
    /// <returns>The assembly, or null.</returns>
    private static Assembly? FindLoadedAssembly(string assemblyName)
    {
        try
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(assembly.GetName().Name, assemblyName, StringComparison.Ordinal))
                {
                    return assembly;
                }
            }

            foreach (var context in AssemblyLoadContext.All)
            {
                foreach (var assembly in context.Assemblies)
                {
                    if (string.Equals(assembly.GetName().Name, assemblyName, StringComparison.Ordinal))
                    {
                        return assembly;
                    }
                }
            }
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
        {
            // Defensive scan only; failure to scan just means "not found".
            System.Diagnostics.Debug.WriteLine(ex);
        }

        return null;
    }

    /// <summary>
    /// Registers the index.html transformation with the File Transformation
    /// plugin through its <c>PluginInterface.RegisterTransformation</c>
    /// (reflection — the plugin is an optional dependency). File Transformation
    /// resolves services eagerly at registration time, so this must run while
    /// the plugin's captured service provider is alive (it is: plugin instances
    /// are created before any hosted service starts).
    /// </summary>
    /// <param name="probe">The File Transformation probe result.</param>
    /// <returns>True when the registration succeeded.</returns>
    private bool TryRegisterFileTransformation(CommunityPluginProbe probe)
    {
        try
        {
            var register = ResolveStaticMethod(
                probe,
                FileTransformationInterfaceName,
                RegisterTransformationMethodName,
                "File Transformation");
            if (register is null)
            {
                return false;
            }

            register.Invoke(null, [InjectionPayloads.BuildFileTransformationPayload()]);
            _logger.LogInformation(
                "[Watchwise] Registered an index.html transformation with the File Transformation plugin (id {Id}, pattern {Pattern}).",
                InjectionPayloads.FileTransformationId,
                InjectionPayloads.FileTransformationPattern);
            return true;
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
        {
            _logger.LogError(ex, "[Watchwise] Registration with the File Transformation plugin failed; falling back to the next chain link.");
            return false;
        }
    }

    /// <summary>
    /// Registers the widget script with the JavaScript Injector plugin through
    /// its <c>PluginInterface.RegisterScript</c> (reflection — the plugin is an
    /// optional dependency). JSI persists registrations in its configuration
    /// and updates them in place on a re-registration with the same id.
    /// </summary>
    /// <param name="probe">The JavaScript Injector probe result.</param>
    /// <returns>True when the registration succeeded.</returns>
    private bool TryRegisterJavaScriptInjector(CommunityPluginProbe probe)
    {
        try
        {
            var register = ResolveStaticMethod(
                probe,
                JavaScriptInjectorInterfaceName,
                RegisterScriptMethodName,
                "JavaScript Injector");
            if (register is null)
            {
                return false;
            }

            if (register.Invoke(null, [InjectionPayloads.BuildJavaScriptInjectorPayload()]) is not true)
            {
                _logger.LogWarning("[Watchwise] The JavaScript Injector plugin rejected the registration; falling back to the next chain link.");
                return false;
            }

            _logger.LogInformation(
                "[Watchwise] Registered {Url} with the JavaScript Injector plugin (id {Id}).",
                InjectionPayloads.WidgetUrl,
                InjectionPayloads.JavaScriptInjectorScriptId);
            return true;
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
        {
            _logger.LogError(ex, "[Watchwise] Registration with the JavaScript Injector plugin failed; falling back to the next chain link.");
            return false;
        }
    }

    /// <summary>
    /// Resolves a static registration method on a community plugin's interface
    /// type by reflection. Returns null (with a warning) when the plugin
    /// instance, the interface type, or the method is unavailable — e.g. a
    /// plugin version whose interface changed.
    /// </summary>
    /// <param name="probe">The community plugin probe result.</param>
    /// <param name="interfaceTypeName">The interface type's full name.</param>
    /// <param name="methodName">The static method to resolve.</param>
    /// <param name="pluginLabel">The plugin's display name, for log messages.</param>
    /// <returns>The method, or null.</returns>
    private MethodInfo? ResolveStaticMethod(CommunityPluginProbe probe, string interfaceTypeName, string methodName, string pluginLabel)
    {
        var assembly = probe.Plugin?.Instance?.GetType().Assembly;
        if (assembly is null)
        {
            _logger.LogWarning("[Watchwise] The {Plugin} plugin instance is not available; cannot register.", pluginLabel);
            return null;
        }

        var type = assembly.GetType(interfaceTypeName);
        if (type is null)
        {
            _logger.LogWarning("[Watchwise] {Type} was not found in the {Plugin} assembly; cannot register.", interfaceTypeName, pluginLabel);
            return null;
        }

        var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
        if (method is null)
        {
            _logger.LogWarning("[Watchwise] {Method} was not found on {Type}; cannot register.", methodName, interfaceTypeName);
            return null;
        }

        return method;
    }

    /// <summary>
    /// Manages the direct index.html patch floor: applies the canonical
    /// injection block when the floor path is chosen (and it is missing), or
    /// removes a leftover patch when a community path is active so the widget
    /// script loads exactly once — the chain never double-injects (issue #9).
    /// </summary>
    /// <param name="apply">True when the floor path was chosen.</param>
    /// <returns>What was done to index.html.</returns>
    private FloorPatchState ManageFloorPatch(bool apply)
    {
        try
        {
            var webRoot = _applicationPaths.WebPath;
            if (string.IsNullOrWhiteSpace(webRoot) || !Directory.Exists(webRoot))
            {
                _logger.LogWarning("[Watchwise] Web root '{WebRoot}' was not found; the direct patch floor was skipped.", webRoot);
                return FloorPatchState.SkippedNoWebRoot;
            }

            var indexPath = Path.Combine(webRoot, "index.html");
            if (!File.Exists(indexPath))
            {
                _logger.LogWarning("[Watchwise] '{IndexPath}' was not found; the direct patch floor was skipped.", indexPath);
                return FloorPatchState.SkippedNoIndexHtml;
            }

            var html = File.ReadAllText(indexPath);

            if (apply)
            {
                if (html.Contains(FtRowInjector.BeginMarker, StringComparison.Ordinal)
                    || html.Contains(FtRowInjector.WidgetScriptTag, StringComparison.Ordinal))
                {
                    return FloorPatchState.AlreadyApplied;
                }

                var closeIndex = html.IndexOf(FtRowInjector.CloseBody, StringComparison.Ordinal);
                if (closeIndex < 0)
                {
                    _logger.LogWarning("[Watchwise] '{IndexPath}' has no {CloseBody} anchor; the direct patch floor was skipped.", indexPath, FtRowInjector.CloseBody);
                    return FloorPatchState.SkippedNoCloseBody;
                }

                var patched = string.Concat(html.AsSpan(0, closeIndex), FtRowInjector.InjectionBlock, html.AsSpan(closeIndex));
                File.WriteAllText(indexPath, patched);
                _logger.LogInformation("[Watchwise] Inserted the widget injection block into '{IndexPath}' (direct patch floor).", indexPath);
                return FloorPatchState.Applied;
            }

            var cleaned = RemoveInjectionBlock(html);
            if (cleaned is null)
            {
                return FloorPatchState.NotNeeded;
            }

            File.WriteAllText(indexPath, cleaned);
            _logger.LogInformation("[Watchwise] Removed a leftover widget injection block from '{IndexPath}' so the widget loads exactly once.", indexPath);
            return FloorPatchState.RemovedLeftoverPatch;
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
        {
            _logger.LogError(ex, "[Watchwise] Managing the direct patch floor failed; the widget may not render.");
            return FloorPatchState.Failed;
        }
    }

    /// <summary>
    /// Removes the canonical injection block from index.html, or — when only a
    /// bare widget script tag remains (hand-edited) — that tag's whole line.
    /// </summary>
    /// <param name="html">The current index.html content.</param>
    /// <returns>The cleaned content, or null when nothing was removed.</returns>
    private static string? RemoveInjectionBlock(string html)
    {
        var blockIndex = html.IndexOf(FtRowInjector.InjectionBlock, StringComparison.Ordinal);
        if (blockIndex >= 0)
        {
            return string.Concat(
                html.AsSpan(0, blockIndex),
                html.AsSpan(blockIndex + FtRowInjector.InjectionBlock.Length));
        }

        var tagIndex = html.IndexOf(FtRowInjector.WidgetScriptTag, StringComparison.Ordinal);
        if (tagIndex < 0)
        {
            return null;
        }

        var lineStart = html.LastIndexOf('\n', tagIndex);
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        var lineEnd = html.IndexOf('\n', tagIndex);
        lineEnd = lineEnd < 0 ? html.Length : lineEnd + 1;
        return string.Concat(html.AsSpan(0, lineStart), html.AsSpan(lineEnd));
    }

    /// <summary>
    /// The result of probing one community plugin.
    /// </summary>
    /// <param name="Plugin">The plugin manager entry, or null when the manager does not list the plugin.</param>
    /// <param name="State">The observed load state.</param>
    private sealed record CommunityPluginProbe(LocalPlugin? Plugin, CommunityPluginLoadState State);
}
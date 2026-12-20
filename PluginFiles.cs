namespace SE2SubspaceDrive;

/// <summary>
/// Where the plugin's runtime files are. Pulsar (SE2 Plugin Loader) copies them from the repository as named assets
/// and passes their paths to <see cref="SubspaceDrivePlugin.LoadAssets"/>; it loads the DLL from a different folder.
/// A direct <c>-plugins:</c> launch (release ZIP, development deployment) has them beside the DLL under the same names.
/// Names: <c>Mod</c> (block content project), <c>audio</c>, <c>voice</c>, <c>subspace.json</c>, <c>warp.json</c>.
/// </summary>
internal static class PluginFiles
{
    private static IReadOnlyDictionary<string, string>? _assets;

    /// <summary>The DLL's folder: development opt-in files (dev-subspace.txt, autotest.json) are looked up only here.</summary>
    public static string BesideDll { get; } =
        Path.GetDirectoryName(typeof(PluginFiles).Assembly.Location) is { Length: > 0 } dir ? dir : AppContext.BaseDirectory;

    /// <summary>The plugin's own data folder: logs, diagnostics, and the player's configuration overrides.</summary>
    public static string UserDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "SubspaceDrive");

    public static void SetAssets(IReadOnlyDictionary<string, string> assets) => _assets = assets;

    /// <summary>A shipped file or folder: the loader's asset of that name, else beside the DLL.</summary>
    public static string Get(string name) =>
        _assets != null && _assets.TryGetValue(name, out var path) ? path : Path.Combine(BesideDll, name);

    /// <summary>A configuration file: the player's copy in <see cref="UserDir"/> wins over the shipped default.</summary>
    public static string Config(string name)
    {
        string user = Path.Combine(UserDir, name);
        return File.Exists(user) ? user : Get(name);
    }
}

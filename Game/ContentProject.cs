using Keen.Game2.Game.Helpers;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Core.Project;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Loads the Subspace Generator block content (Mod\SubspaceDrive.vrgproj, the SDK export) with the game's own content, through
/// the native plugin event <see cref="PluginHost.OnBeforeProjectsLoaded"/>: the game raises it with the project list built from
/// <c>-projectPaths</c> (or the vanilla default) before the projects are mounted. So no launch argument and no separate mod are
/// needed, under Pulsar or a direct <c>-plugins:</c> launch. A launch that already lists the project (a development launcher)
/// keeps its entry: projects are equal by ProjectID. The project ID never changes, so worlds that use the blocks keep loading.
/// </summary>
internal static class ContentProject
{
    public const string File = "SubspaceDrive.vrgproj";

    public static void Register(PluginHost host) => host.OnBeforeProjectsLoaded += Add;

    private static void Add(List<VRageProject> projects)
    {
        string path = Path.Combine(PluginFiles.Get("Mod"), File);
        try
        {
            if (!System.IO.File.Exists(path))
            {
                Log.Write($"Block content NOT loaded: {path} is missing. Subspace Generators will be unavailable.");
                return;
            }
            var project = GameContent.GetProjectByPath(path);
            if (projects.Contains(project))
            {
                Log.Write("Block content already listed by the launch arguments.");
                return;
            }
            projects.Add(project);
            Log.Write($"Block content registered: {path}");
        }
        catch (Exception ex) { Log.Write($"Block content NOT loaded from {path}: {ex}"); }
    }
}

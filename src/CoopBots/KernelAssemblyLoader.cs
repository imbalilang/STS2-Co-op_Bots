using System.Reflection;
using System.Runtime.Loader;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Logging;

namespace CoopBots;

// No kernel types in this method's signature/body: load the sibling dependency
// before Harmony discovers runtime methods whose signatures reference it.
internal static class KernelAssemblyLoader
{
    internal static void Load()
    {
        var assembly = typeof(ModEntry).Assembly;
        var directory = Path.GetDirectoryName(assembly.Location)!;
        var path = Path.Combine(directory, "CoopBots.Kernel.dll");
        // Crucial: load into the SAME load context as this mod. Loading into the
        // default context instead gives the kernel its own copy of the game
        // assemblies, so its CombatState/CardModel are a different type identity
        // than the ones the mod passes in. Every kernel call then fails at JIT
        // time with MissingMethodException before any try/catch can run, which
        // aborts the whole bot tick and leaves the bots idle for the fight.
        var context = AssemblyLoadContext.GetLoadContext(assembly) ?? AssemblyLoadContext.Default;
        // The host context has no sibling-dependency resolver. Load the v1.0.6
        // library explicitly before the kernel so its types can resolve; without
        // this, live startup reported "Could not load file or assembly
        // CoopBots.CombatSolver106" and every migration entry point would throw.
        LoadSibling(context, directory, "CoopBots.CombatSolver106.dll");
        Assembly kernel;
        try
        {
            kernel = context.Assemblies.FirstOrDefault(a => a.GetName().Name == "CoopBots.Kernel")
                ?? context.LoadFromAssemblyPath(path);
            Log.Info($"CoopBots kernel loaded into '{context.Name ?? "default"}': {path}");
        }
        catch (Exception error)
        {
            // Degraded but alive: the runtime wraps Poll in a try/catch, so a
            // mismatched kernel only costs the kernel planner, not the mod.
            Log.Warn($"CoopBots kernel load into '{context.Name ?? "default"}' failed; using default: {error.GetBaseException()}");
            kernel = AssemblyLoadContext.Default.Assemblies.FirstOrDefault(a => a.GetName().Name == "CoopBots.Kernel")
                ?? AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        }
        // Diagnostic only: the exact signature the planner calls must exist. A
        // mismatch is logged here instead of surfacing as a mid-combat JIT crash.
        var session = kernel.GetType("CoopBots.Kernel.KernelSession");
        if (session?.GetMethod("CaptureLiveStamp", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(CombatState) }, null) is null)
            Log.Warn("CoopBots kernel is missing KernelSession.CaptureLiveStamp(CombatState); "
                + "the kernel planner will be skipped and the legacy planner used.");
    }

    private static void LoadSibling(AssemblyLoadContext context, string directory, string name)
    {
        if (context.Assemblies.Any(candidate => candidate.GetName().Name == Path.GetFileNameWithoutExtension(name)))
            return;
        var path = Path.Combine(directory, name);
        if (!File.Exists(path)) return;
        try
        {
            context.LoadFromAssemblyPath(path);
            Log.Info($"CoopBots sibling assembly loaded into '{context.Name ?? "default"}': {path}");
        }
        catch (Exception error)
        {
            // Same degradation policy as the kernel: a missing migration bridge
            // only costs the experimental v1.0.6 path.
            Log.Warn($"CoopBots sibling assembly '{name}' failed to load into '{context.Name ?? "default"}': {error.GetBaseException()}");
        }
    }
}

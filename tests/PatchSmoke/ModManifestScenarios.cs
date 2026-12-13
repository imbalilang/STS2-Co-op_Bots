using System.Reflection;
using CoopBots;
using CoopBots.Kernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;

internal static class ModManifestScenarios
{
    internal static void Run()
    {
        using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "mod_manifest.json"));
        var manifest = ModManifest.ReadFromStream(input, out var errors);
        if (manifest is null || errors is { Count: > 0 } || manifest.version != ModEntry.Version)
            throw new InvalidOperationException($"CoopBots version mismatch: code reports {ModEntry.Version}, manifest says {manifest?.version}.");

        // The loader enumerates dependency types before it calls the host initializer.
        // Check the actual runtime assemblies, keeping the isolated TypeLoadCheck separate.
        List<Assembly> extras = [typeof(CombatSolver.Entry).Assembly, typeof(KernelSession).Assembly];
        // RED with the 0.114 manifest: System.InvalidOperationException: Missing or unordered extra_dlls.
        if (manifest.extraDlls is null
            || !manifest.extraDlls.SequenceEqual(extras.Select(a => Path.GetFileName(a.Location))))
            throw new InvalidOperationException("Missing or unordered extra_dlls.");
        AccessTools.Method(typeof(ModManager), "LoadExtraDllTypes").Invoke(null, [extras]);
        var initializers = extras.Append(typeof(ModEntry).Assembly).SelectMany(a => a.GetTypes())
            .Where(t => t.IsDefined(typeof(ModInitializerAttribute), false)).ToArray();
        // RED restoring the upstream initializer: System.InvalidOperationException: Only CoopBots.ModEntry may initialize the mod.
        if (initializers is not [var entry] || entry != typeof(ModEntry))
            throw new InvalidOperationException("Only CoopBots.ModEntry may initialize the mod.");
        Console.WriteLine("PASS: game manifest loads both solver dependencies with CoopBots as sole initializer.");
    }
}

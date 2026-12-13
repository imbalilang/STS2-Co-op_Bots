using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace CoopBots;

[ModInitializer("Initialize")]
public static class ModEntry
{
    /// <summary>
    /// Read from the manifest that ships next to this assembly, so the version in
    /// the log cannot drift from the version of the package. The compiled
    /// fallback only applies where no manifest is present (the test harness), and
    /// a regression keeps it equal to the manifest.
    /// </summary>
    public static readonly string Version = ResolveVersion();

    internal const string FallbackVersion = "0.41.2";

    private static string ResolveVersion()
    {
        try
        {
            if (ModStorage.For("CoopBots").ReadModFolderText("mod_manifest.json") is { } manifest)
            {
                using var document = System.Text.Json.JsonDocument.Parse(manifest);
                if (document.RootElement.TryGetProperty("version", out var value)
                    && value.GetString() is { Length: > 0 } version)
                    return version;
            }
        }
        catch
        {
            // A manifest we cannot read is not a reason to fail to load.
        }
        return FallbackVersion;
    }

    public static void Initialize()
    {
        try
        {
            RegisterKernelHooks();
            LobbyBotService.ValidateRuntimeSchema();
            var harmony = new Harmony("cn.xiwa.sts2.coopbots");
            harmony.PatchAll(typeof(ModEntry).Assembly);
            var parserMethod = SmartFormatParserConcurrencyPatch.TargetMethod();
            Log.Info($"CoopBots SmartFormat parser guard: target={parserMethod.DeclaringType!.FullName}.{parserMethod.Name} "
                + $"assembly={parserMethod.Module.Assembly.GetName().Version} mvid={parserMethod.Module.ModuleVersionId}");
            Log.Info($"CoopBots native lifetime: scoped node-pool signal cleanup enabled; "
                + $"mvid={typeof(ModEntry).Module.ModuleVersionId}");
            // 无人值守实机测试的开局入口。没设哨兵文件时 Attach 立刻返回，正式包零行为。
            // 放在 PatchAll 之后：它只挂一个 Godot 定时器，不依赖任何补丁。
            LiveTestMenuTicker.Attach();
            Log.Info($"CoopBots {Version} loaded.");
        }
        catch (Exception exception)
        {
            Log.Error($"CoopBots failed to initialize: {exception}");
            throw;
        }
    }

    /// <summary>
    /// Bind the gameplay hooks after the game has loaded both manifest dependencies.
    /// </summary>
    /// <remarks>
    /// Keep the host initializer independently JIT-able for loader diagnostics.
    ///
    /// Registering the rule here also keeps the dependency one-way: the gold multiplier
    /// lives in BotRegistry (CoopBots), which the kernel must not reference, so the kernel
    /// exposes a resolver the CoopBots layer fills in.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RegisterKernelHooks()
    {
        // The live game triples a Cheated bot's gold inside PlayerCmd.GainGold
        // (BotGoldCheatPatch). The simulator pays gold through its own ledger and never
        // passes that command, so it needs the same rule to predict the same numbers —
        // otherwise a Cheated seat's gold-gain card drifts on `field=gold` the instant it
        // resolves.
        CoopBots.Kernel.Vendor.SimulatedGoldGain.MultiplierResolver =
            static netId => BotRegistry.IsCheated(netId) ? 3 : 1;
    }
}



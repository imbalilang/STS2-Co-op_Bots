using System.Reflection;
using MegaCrit.Sts2.Core.Models.Relics;

namespace CoopBots.Kernel;

/// <summary>
/// Reads VelvetChoker's per-turn card count across the game 0.114 API change.
/// The relic used to expose the count as a field; 0.114 derives it from combat
/// history behind a private method. The prediction only needs the live count as
/// the starting value of its own counter, so call the native method instead of
/// duplicating the history query.
/// </summary>
internal static class VelvetChokerCompat
{
    private static readonly MethodInfo CardsPlayedThisTurnMethod = typeof(VelvetChoker)
        .GetMethod("GetCardsPlayedThisTurn", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingMethodException(
            typeof(VelvetChoker).FullName, "GetCardsPlayedThisTurn");

    public static int GetCardsPlayedThisTurn(VelvetChoker relic)
        => (int)CardsPlayedThisTurnMethod.Invoke(relic, null)!;
}

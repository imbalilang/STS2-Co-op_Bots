using System.Numerics;
using System.Text;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace CoopBots.Kernel.Vendor;

internal sealed partial class SimulatedCombatState
{
    private ForkableDictionary<Creature, int>? _melodiesThisTurn;

    internal int MelodyCount(Player player) => BitOperations.PopCount((uint)MelodyMask(player));

    internal void LoseMelodies(Player player) => (_melodiesThisTurn ??= [])[player.Creature] = 0;

    private int MelodyMask(Player player)
    {
        if (_melodiesThisTurn?.TryGetValue(player.Creature, out var mask) == true) return mask;
        mask = CaptureMelodies(_rootHistory.MelodyEntries, this, player);
        (_melodiesThisTurn ??= [])[player.Creature] = mask;
        return mask;
    }

    private static int CaptureMelodies(IEnumerable<CombatHistoryEntry> history, ICombatState combat, Player player)
    {
        var mask = 0;
        foreach (var entry in history)
        {
            if (entry is MelodiesLostEntry && entry.Actor == player.Creature && entry.HappenedThisTurn(combat))
                mask = 0;
            else if (entry is CardPlayStartedEntry play && play.CardPlay.Player == player && entry.HappenedThisTurn(combat))
                mask |= MelodyTags(play.CardPlay.Card);
        }
        return mask;
    }

    private static int MelodyTags(CardModel card)
    {
        var mask = 0;
        foreach (var tag in card.Tags)
            mask |= tag switch { CardTag.Wah => 1, CardTag.Cho => 2, CardTag.Ki => 4, _ => 0 };
        return mask;
    }

    private void RecordMelodies(Player player, CardModel card)
    {
        var tags = MelodyTags(card);
        if (tags != 0) (_melodiesThisTurn ??= [])[player.Creature] = MelodyMask(player) | tags;
    }

    private static void AppendMelodies(StringBuilder text, int mask)
    {
        if (mask != 0) text.Append(";Melodies=").Append(mask);
    }
}

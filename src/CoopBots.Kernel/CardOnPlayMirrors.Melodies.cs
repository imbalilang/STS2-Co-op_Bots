using CoopBots.Kernel.Vendor.Engine.Common;
using CoopBots.Kernel.Vendor.Engine.InCombat.Simulation;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models.Cards;

namespace CoopBots.Kernel.Vendor.Engine.InCombat.Mirrors.Cards.OnPlay;

internal static partial class CardOnPlayMirrors
{
    private static void PlayHarmonicShield(HarmonicShield card, CardOnPlayMirrorContext context)
    {
        int gains = (int)context.Calculate(card.DynamicVars["CalculatedBlockGains"]);
        GainShieldBlocks(context.Simulator, context.Card, context.CardPlay, gains);
    }

    private static void GainShieldBlocks(CombatPredictionSimulator simulator, PredictedCard card, CardPlay play, int gains)
    {
        // Each gain passes through Dexterity, Frail, Stretch and block hooks separately.
        for (int i = 0; i < gains; i++)
        {
            simulator.GainBlock(play.Player.Creature, card.Preview.DynamicVars.Block, card, play);
            if (!simulator.HasPendingChoice) continue;
            if (i + 1 < gains)
                simulator.AppendExecutionContinuation(new ShieldFrame(card, play, gains - i - 1));
            return;
        }
    }

    private sealed record ShieldFrame(PredictedCard Card, CardPlay Play, int Remaining) : ICombatPredictionExecutionFrame
    {
        public ICombatPredictionExecutionFrame Fork(PredictionForkContext context)
            => this with { Card = context.RequireRemap(Card) };

        public bool Resume(CombatPredictionSimulator simulator)
        {
            GainShieldBlocks(simulator, Card, Play, Remaining);
            return !simulator.HasPendingChoice;
        }
    }

    private static void PlaySteadyCadence(SteadyCadence card, CardOnPlayMirrorContext context)
    {
        var count = context.Calculate(card.DynamicVars["CalculatedCards"]);
        context.Simulator.Draw(card.Owner, count);
        if (context.Simulator.HasPendingChoice)
            context.Simulator.AppendExecutionContinuation(new LoseMelodiesFrame(card.Owner));
        else
            ((SimulatedCombatState)context.CombatState).LoseMelodies(card.Owner);
    }

    private sealed record LoseMelodiesFrame(Player Owner) : ICombatPredictionExecutionFrame
    {
        public ICombatPredictionExecutionFrame Fork(PredictionForkContext context) => this;

        public bool Resume(CombatPredictionSimulator simulator)
        {
            ((SimulatedCombatState)simulator.State.CombatState).LoseMelodies(Owner);
            return true;
        }
    }
}

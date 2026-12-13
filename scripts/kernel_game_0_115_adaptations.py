"""Apply v0.115 game contracts after the pinned 0.41 multiplayer adaptations."""

_EDITS = {
    "Engine/InCombat/Simulation/CombatPredictionSimulator.Attack.cs": [
        ("attackCommand._singleTarget!", "attackCommand.SingleTarget!", 1),
    ],
    "Engine/InCombat/Mirrors/Hooks/Attack/AfterAttackMirrors.cs": [
        ("""            var petOwners = hitResults
                .Where(result => result.Receiver.IsPet)
                .Select(result => result.Receiver.PetOwner?.Creature)
                .OfType<Creature>()
                .ToHashSet();

            if (hitResults.Any(result => result.UnblockedDamage > 0 && !petOwners.Contains(result.Receiver)))""",
         "            if (hitResults.Any(result => result.UnblockedDamage > 0 && !result.Receiver.IsPet))", 1),
    ],
    "Engine/InCombat/Mirrors/Cards/OnPlay/CardOnPlayMirrors.cs": [
        ("        registry.Register<AstralPulse>(BespokeCardMirrors.AstralPulseOnPlay);",
         "        registry.Register<HarmonicShield>(PlayHarmonicShield);\n"
         "        registry.Register<SteadyCadence>(PlaySteadyCadence);\n"
         "        registry.Register<AstralPulse>(BespokeCardMirrors.AstralPulseOnPlay);", 1),
    ],
    "Engine/InCombat/Mirrors/Hooks/Damage/ModifyHpLostMirrors.cs": [
        ("        typeof(CardModel)\n", "        typeof(CardModel),\n        typeof(DamagePreviewTiming)\n", 1),
        # These hooks resolve damage in the branch, including poison ticks.
        # The game's preview-only timings skip or delay some defensive effects.
        ("context.CardSource?.Preview);", "context.CardSource?.Preview,\n            DamagePreviewTiming.None);", 4),
    ],
    "Search/CardChoiceSupport.cs": [
        ("SculptingStrike => Spec(owner, PlanChoiceEffect.ApplyEthereal, PileType.Hand, 1,",
         "SculptingStrike => Spec(owner, PlanChoiceEffect.ApplyEthereal, PileType.Hand, card.DynamicVars.Cards.IntValue,", 1),
    ],
    "Prediction/MonsterMoveEffects.cs": [
        ("        int previous = combat.GetFabricatorLastSpawn(source);",
         "        if (simulator.State.GetCreature(source).IsDead) return;\n"
         "        int previous = combat.GetFabricatorLastSpawn(source);", 1),
    ],
    "Prediction/EndTurnPowerSupport.cs": [
        ("                case TaintedPower when side == CombatSide.Enemy:\n"
         "                    combat.SetAmount<TaintedPower>(owner, 0);\n"
         "                    break;\n", "", 1),
    ],
    "Prediction/TurnStartPowerSupport.cs": [
        ("            if (aggressionPowers[powerIndex] is not AggressionPower aggression)",
         "            if (aggressionPowers[powerIndex] is TaintedPower tainted && participants.Contains(tainted.Owner))\n"
         "                combat.SetPowerAmount(tainted, 0);\n"
         "            if (aggressionPowers[powerIndex] is not AggressionPower aggression)", 1),
    ],
    "Search/RootCombatHistorySnapshot.cs": [
        ("    CardPlayStartedEntry[] CardPlaysStarted,",
         "    MegaCrit.Sts2.Core.Combat.History.CombatHistoryEntry[] MelodyEntries,\n"
         "    CardPlayStartedEntry[] CardPlaysStarted,", 1),
        ("            history.CardPlaysStarted.ToArray(),",
         "            history.Entries.Where(entry => entry is CardPlayStartedEntry or MelodiesLostEntry).ToArray(),\n"
         "            history.CardPlaysStarted.ToArray(),", 1),
    ],
    "Search/SimulatedCombatState.CardEventHistory.cs": [
        ("CaptureMelodies(CombatManager.Instance.History.CardPlaysStarted,",
         "CaptureMelodies(CombatManager.Instance.History.Entries,", 1),
    ],
    "Prediction/CalculatedVarSpecRegistry.cs": [
        ("typeof(HarmonicShield), typeof(RhythmStrike)", "typeof(HarmonicShield), typeof(SteadyCadence), typeof(RhythmStrike)", 1),
        ("HarmonicShield or RhythmStrike", "HarmonicShield or SteadyCadence or RhythmStrike", 2),
    ],
}


def apply_game_0_115_adaptations(relative, text):
    for original, replacement, expected in _EDITS.get(relative, ()):
        if text.count(original) != expected:
            raise ValueError(f"v0.115 predecessor changed in {relative}: {original!r}")
        text = text.replace(original, replacement)
    return text

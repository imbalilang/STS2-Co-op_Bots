"""Model the six new v0.114 calculated-variable cards branch-locally.

Anguish, HarmonicShield, MyShinies, RhythmStrike, TheTower and WahSymphony
declare CalculatedDamage/Block/HitCount vars whose multipliers are delegates
bound to the live combat graph. The vendored 0.41 registry did not know them,
so prediction threw NotSupportedException and recorded COVERAGE BROKEN rows.

Multipliers:
  Anguish        generated Sadness cards by the owner (combat history)
  HarmonicShield melodies played this turn (Wah/Cho/Ki, each once)
  RhythmStrike   same melody count
  MyShinies      owner gold / 25
  TheTower       run TotalFloor
  WahSymphony    owned cards carrying Cho or Ki

Full-file predecessor/target hashes keep a silent miss impossible. The 0.41
import checkout is absent, so this is applied to the already-imported Vendor
text in place.
"""
import hashlib

RELATIVE = 'Prediction/CalculatedVarSpecRegistry.cs'
BASE_SHA256 = '9f40a667bc9a5cf1753e664be94b3f4fe6cbcf5f88e0b55b9940dd1517542a73'
TARGET_SHA256 = 'e60f3ba1c0bea8fca00d59dc44fc7f5218ad2d5c4eedd59a85bb1660e868831c'

_CHANGES = [
    (
        '        typeof(DemonicShield), typeof(Barrage), typeof(CrescentSpear), typeof(BodySlam), typeof(AshenStrike),\n',
        '        typeof(DemonicShield), typeof(Barrage), typeof(CrescentSpear), typeof(BodySlam), typeof(AshenStrike),\n'
        '        typeof(Anguish), typeof(HarmonicShield), typeof(RhythmStrike), typeof(MyShinies),\n'
        '        typeof(TheTower), typeof(WahSymphony),\n',
    ),
    (
        '            AshenStrike => playerState.ExhaustPile.Cards.Count,\n'
        '            _ => 0m,\n',
        '            AshenStrike => playerState.ExhaustPile.Cards.Count,\n'
        '            Anguish => CountGeneratedSadness(simulator, model.Owner),\n'
        '            HarmonicShield or RhythmStrike => MelodiesThisTurn(simulator, model.Owner),\n'
        '            MyShinies => (decimal)model.Owner.Gold / model.DynamicVars.Gold.BaseValue,\n'
        '            TheTower => model.Owner.RunState.TotalFloor,\n'
        '            WahSymphony => playerState.AllCards.Count(candidate =>\n'
        '                candidate.Preview.Tags.Contains(CardTag.Cho) || candidate.Preview.Tags.Contains(CardTag.Ki)),\n'
        '            _ => 0m,\n',
    ),
    (
        '            or DeathMarch or DemonicShield or Barrage or CrescentSpear or BodySlam or AshenStrike;\n',
        '            or DeathMarch or DemonicShield or Barrage or CrescentSpear or BodySlam or AshenStrike\n'
        '            or Anguish or HarmonicShield or RhythmStrike or MyShinies or TheTower or WahSymphony;\n',
    ),
    (
        '    private static int CountGeneratedCards(CombatPredictionSimulator simulator, Player player)\n',
        '    private static int CountGeneratedSadness(CombatPredictionSimulator simulator, Player player)\n'
        '        => CombatManager.Instance.History.Entries.OfType<CardGeneratedEntry>()\n'
        '               .Count(entry => entry.Creator == player && entry.Card is Sadness)\n'
        '           + simulator.History.OfType<CombatPredictionCardGeneratedEntry>()\n'
        '               .Count(entry => entry.Creator == player && entry.Card.Original is Sadness);\n'
        '\n'
        '    private static int MelodiesThisTurn(CombatPredictionSimulator simulator, Player player)\n'
        '    {\n'
        '        return (Played(CardTag.Wah) ? 1 : 0) + (Played(CardTag.Cho) ? 1 : 0) + (Played(CardTag.Ki) ? 1 : 0);\n'
        '\n'
        '        bool Played(CardTag tag)\n'
        '            => CombatManager.Instance.History.CardPlaysStarted.Any(entry =>\n'
        '                   entry.HappenedThisTurn(player.Creature.CombatState)\n'
        '                   && entry.CardPlay.Player == player\n'
        '                   && entry.CardPlay.Card.Tags.Contains(tag))\n'
        '               || simulator.History.OfType<CombatPredictionCardPlayStartedEntry>().Any(entry =>\n'
        '                   entry.CardPlay.Player == player\n'
        '                   && entry.CardPlay.Card.Tags.Contains(tag));\n'
        '    }\n'
        '\n'
        '    private static int CountGeneratedCards(CombatPredictionSimulator simulator, Player player)\n',
    ),
]


def apply_game_0_114_calculated_var_adaptations(relative, text):
    if relative != RELATIVE:
        return text
    if hashlib.sha256(text.encode()).hexdigest() != BASE_SHA256:
        raise RuntimeError('0.114 calculated-var predecessor changed: ' + relative)
    for old, new in _CHANGES:
        if text.count(old) != 1:
            raise RuntimeError('0.114 calculated-var seam changed: ' + old[:60])
        text = text.replace(old, new)
    if hashlib.sha256(text.encode()).hexdigest() != TARGET_SHA256:
        raise RuntimeError('0.114 calculated-var target differs: ' + relative)
    return text

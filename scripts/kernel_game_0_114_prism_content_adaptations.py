"""Follow game v0.114's InfestedPrism move rework.

0.111: JAB_MOVE, RADIATE_MOVE (single attack + defend), WHIRLWIND_MOVE,
PULSATE_MOVE (single attack + buff + defend).
0.114: JAB_MOVE, JAB_MOVE_2, WHIRLWIND_MOVE, PULSATE_MOVE (single attack +
Vulnerable to the party + VitalSpark to itself).

The vendored prediction surfaces must move with it: RADIATE_MOVE no longer
exists, PULSATE no longer grants block and now applies Vulnerable, and the
stable-attack list gains JAB_MOVE_2. Full-file predecessor/target hashes keep a
silent miss impossible. The 0.41 import checkout is absent, so this is applied
to the already-imported Vendor text in place.
"""
import hashlib

_FILES = {
    'Prediction/MonsterMoveEffects.cs':
        '338e0384fb68f1df27816bbbb1e868b3771bfdfd33c1332c4cc729495efaffa2',
    'Prediction/MonsterMoveEffects.StaticValues.cs':
        '2e4f1317d8db967c64f40e634d4c9ceda6cf77f54d384e05577e0bfcb05758f9',
    'Prediction/IntentForecaster.cs':
        'e98fb72d2fcbeac1b99571facd45529748027c66628be32e2bc781a5afea5911',
}

_TARGET = {
    'Prediction/MonsterMoveEffects.cs':
        'acf631526d9e66358859b7996d4a72e0c5faf9cdcd4d51cae56107eb967d1ac7',
    'Prediction/MonsterMoveEffects.StaticValues.cs':
        'd3b3c21b1884799c139f48976fb62bc44df989c5caa861052835e906eda065f2',
    'Prediction/IntentForecaster.cs':
        'bae747e1973de14edb5766f5b66b25e62adc58b4bc35c1092c72482d7d69f81c',
}

_CHANGES = {
    'Prediction/MonsterMoveEffects.cs': [
        ('            ("InfestedPrism", "RADIATE_MOVE") or\n', ''),
        (
            '            case ("InfestedPrism", "RADIATE_MOVE"):\n'
            '                GainBlock(simulator, move.Owner, combat.GetMonsterStaticInt(move.Owner, "RadiateBlock"));\n'
            '                return true;\n'
            '            case ("InfestedPrism", "PULSATE_MOVE"):\n'
            '                GainBlock(simulator, move.Owner, combat.GetMonsterStaticInt(move.Owner, "PulsateBlock"));\n',
            '            case ("InfestedPrism", "PULSATE_MOVE"):\n'
            '                foreach (var partyTarget in targets)\n'
            '                    Debuff<VulnerablePower>(combat, partyTarget, 1, move.Owner);\n',
        ),
    ],
    'Prediction/MonsterMoveEffects.StaticValues.cs': [
        ('["InfestedPrism"] = ["RadiateBlock", "PulsateBlock", "VitalSparkAmount"],',
         '["InfestedPrism"] = ["VitalSparkAmount"],'),
    ],
    'Prediction/IntentForecaster.cs': [
        ('("InfestedPrism", "JAB_MOVE" or "RADIATE_MOVE" or "WHIRLWIND_MOVE" or "PULSATE_MOVE") or',
         '("InfestedPrism", "JAB_MOVE" or "JAB_MOVE_2" or "WHIRLWIND_MOVE" or "PULSATE_MOVE") or'),
    ],
}


def apply_game_0_114_prism_content_adaptations(relative, text):
    if relative not in _FILES:
        return text
    if hashlib.sha256(text.encode()).hexdigest() != _FILES[relative]:
        raise RuntimeError('0.114 InfestedPrism predecessor changed: ' + relative)
    for old, new in _CHANGES[relative]:
        if text.count(old) != 1:
            raise RuntimeError('0.114 InfestedPrism seam changed: ' + old[:60])
        text = text.replace(old, new)
    if hashlib.sha256(text.encode()).hexdigest() != _TARGET[relative]:
        raise RuntimeError('0.114 InfestedPrism target differs: ' + relative)
    return text

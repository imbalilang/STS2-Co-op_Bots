"""Follow game v0.114's Repeat -> HitCount rename on multi-hit attacks.

Ricochet, SwordBoomerang and SovereignBlade now declare a HitCount dynamic var
and call WithHitCount(HitCount), while the vendored 0.41 mirrors still read the
removed Repeat key (KeyNotFoundException during prediction/autoplay). The orb
and potion Repeat users are unchanged.

Full-file predecessor/target hashes keep a silent miss impossible. The 0.41
import checkout is absent, so this is applied to the already-imported Vendor
text in place.
"""
import hashlib

_FILES = {
    'Engine/InCombat/Mirrors/Cards/OnPlay/BespokeCardMirrors.cs':
        'fe2048cbc73061c10168b513b5a36d39d3252ce41792d6629a435afd76a9d41f',
    'Engine/InCombat/Mirrors/Cards/OnPlay/RandomTargetAttackCardMirrors.cs':
        '2c3bbe8f3c0fc42d8836c029d37565bc00f6d35d896e9d233e3f8103c6893136',
}

_TARGET = {
    'Engine/InCombat/Mirrors/Cards/OnPlay/BespokeCardMirrors.cs':
        '22fbf42dee879ba5d40b23c29f6dfa4089b1c8001e0cccdebdaa56f59aa09dcf',
    'Engine/InCombat/Mirrors/Cards/OnPlay/RandomTargetAttackCardMirrors.cs':
        'e62b33c1c9e053daca8ae528eb7a2afa307b7db86d4064ab1bf5b3764e394f5d',
}

_CHANGES = {
    'Engine/InCombat/Mirrors/Cards/OnPlay/BespokeCardMirrors.cs': [
        ('            .WithHitCount(card.DynamicVars.Repeat.IntValue)\n',
         '            .WithHitCount(card.DynamicVars.HitCount.IntValue)\n'),
    ],
    'Engine/InCombat/Mirrors/Cards/OnPlay/RandomTargetAttackCardMirrors.cs': [
        ('        context.AttackRandomOpponents(card.DynamicVars.Repeat.IntValue);\n',
         '        context.AttackRandomOpponents(card.DynamicVars.HitCount.IntValue);\n'),
    ],
}


def apply_game_0_114_hitcount_adaptations(relative, text):
    if relative not in _FILES:
        return text
    if hashlib.sha256(text.encode()).hexdigest() != _FILES[relative]:
        raise RuntimeError('0.114 HitCount predecessor changed: ' + relative)
    for old, new in _CHANGES[relative]:
        if text.count(old) != (2 if relative.endswith('RandomTargetAttackCardMirrors.cs') else 1):
            raise RuntimeError('0.114 HitCount seam changed: ' + old)
        text = text.replace(old, new)
    if hashlib.sha256(text.encode()).hexdigest() != _TARGET[relative]:
        raise RuntimeError('0.114 HitCount target differs: ' + relative)
    return text

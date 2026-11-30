"""Follow game v0.114's move of RunModel's run/combat back-references.

MultiplayerScalingModel used to declare `_runState` and `_combatState` itself;
0.114 moved both private fields onto the RunModel base class. The simulated
state detaches its cloned scaling model by clearing those two fields, so the
reflection lookup must walk to the declaring type. Full-file predecessor and
target hashes keep a silent miss impossible; the 0.41 import checkout is
absent, so this is applied to the already-imported Vendor text in place.
"""
import hashlib

RELATIVE = 'Search/SimulatedCombatState.cs'
BASE_SHA256 = '38a5a3c91a5f8998ea8afefd31c3592fbce46d27715b0aa1a10f627557762a30'
TARGET_SHA256 = '725acd6ab515ab737b21be1597038df90e65c9bafc9ce90a195799b75a866dbf'

_CHANGES = [
    ('typeof(MultiplayerScalingModel).GetField("_runState", BindingFlags.Instance | BindingFlags.NonPublic)',
     'typeof(RunModel).GetField("_runState", BindingFlags.Instance | BindingFlags.NonPublic)'),
    ('typeof(MultiplayerScalingModel).GetField("_combatState", BindingFlags.Instance | BindingFlags.NonPublic)',
     'typeof(RunModel).GetField("_combatState", BindingFlags.Instance | BindingFlags.NonPublic)'),
]


def apply_game_0_114_runmodel_field_adaptations(relative, text):
    if relative != RELATIVE:
        return text
    if hashlib.sha256(text.encode()).hexdigest() != BASE_SHA256:
        raise RuntimeError('0.114 RunModel field adaptation predecessor changed: ' + relative)
    for old, new in _CHANGES:
        if text.count(old) != 1:
            raise RuntimeError('0.114 RunModel field seam changed: ' + old)
        text = text.replace(old, new)
    if hashlib.sha256(text.encode()).hexdigest() != TARGET_SHA256:
        raise RuntimeError('0.114 RunModel field adaptation target differs: ' + relative)
    return text

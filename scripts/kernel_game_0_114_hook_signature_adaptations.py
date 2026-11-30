"""Follow game v0.114's added parameter on AbstractModel.AfterDeath.

0.114 changed the hook from
`AfterDeath(PlayerChoiceContext, Creature, bool, float)` to
`AfterDeath(PlayerChoiceContext, Creature, CardModel source, bool, float)`.
The mirror spec resolves the base method by exact parameter types, so the
missing source type threw MissingMethodException at registry initialization.
Handlers never invoke the base method; the spec only validates/locates the
override, so no context field is needed.

Full-file predecessor/target hashes keep a silent miss impossible. The 0.41
import checkout is absent, so this is applied to the already-imported Vendor
text in place.
"""
import hashlib

RELATIVE = 'Engine/InCombat/Mirrors/Hooks/Death/AfterDeathMirrors.cs'
BASE_SHA256 = 'a961b97c22c5cd868b8717be5cc10a773f9978d4252fe6fc0ef6182d3c87b1b4'
TARGET_SHA256 = '0bb2e00ca12def1837f711e34da6f1dc4ec70c5c87043fbb4e1461b0e04a541e'

_CHANGE_OLD = (
    '            typeof(PlayerChoiceContext),\n'
    '            typeof(Creature),\n'
    '            typeof(bool),\n'
    '            typeof(float)\n'
)
_CHANGE_NEW = (
    '            typeof(PlayerChoiceContext),\n'
    '            typeof(Creature),\n'
    '            typeof(CardModel),\n'
    '            typeof(bool),\n'
    '            typeof(float)\n'
)


def apply_game_0_114_hook_signature_adaptations(relative, text):
    if relative != RELATIVE:
        return text
    if hashlib.sha256(text.encode()).hexdigest() != BASE_SHA256:
        raise RuntimeError('0.114 hook signature predecessor changed: ' + relative)
    if text.count(_CHANGE_OLD) != 1:
        raise RuntimeError('0.114 AfterDeath signature seam changed: ' + relative)
    text = text.replace(_CHANGE_OLD, _CHANGE_NEW)
    if hashlib.sha256(text.encode()).hexdigest() != TARGET_SHA256:
        raise RuntimeError('0.114 hook signature target differs: ' + relative)
    return text

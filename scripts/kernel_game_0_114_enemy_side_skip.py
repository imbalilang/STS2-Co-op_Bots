"""Mirror v0.114's CurrentSide gate on the generic PowerCmd.Apply skip flag.

0.111 set SkipNextDurationTick for any player debuff applied by PowerCmd.Apply.
0.114 additionally requires combatState.CurrentSide == Enemy, so a debuff
reapplied during the player's side no longer skips its first duration tick.
The simulated Apply kept the old unconditional rule, producing a /skip
difference during a player-side remove/reapply.

Full-file predecessor/target hashes keep a silent miss impossible. The 0.41
import checkout is absent, so this is applied to the already-imported Vendor
text in place.
"""
import hashlib

RELATIVE = 'Search/SimulatedCombatState.cs'
BASE_SHA256 = '98869fc2f03bc6ffaa24536d9f5fa0e587c99b66814ce7d446c89553fe5bba2a'
TARGET_SHA256 = '566559eb6fd17d1a1a54f63cee901f5a3f0769bd250aa04ae1722fff3413bf42'

_OLD = (
    '        // Native PowerCmd.Apply marks a newly applied player debuff, even\n'
    '        // when that Power does not consume duration ticks (temporary stat wrappers).\n'
    '        // Stacking never renews the marker; TickDuration\'s consumer set is unchanged.\n'
    '        if (previousAmount == 0 && simulated._amount != 0 && target.Side == CombatSide.Player\n'
    '            && simulated.Type == PowerType.Debuff)\n'
    '            simulated.SkipNextDurationTick = true;\n'
)
_NEW = (
    '        // Native PowerCmd.Apply marks a newly applied player debuff only while\n'
    '        // the enemy side is acting (v0.114 gates on combatState.CurrentSide),\n'
    '        // even when that Power does not consume duration ticks (temporary stat\n'
    '        // wrappers). Stacking never renews the marker; TickDuration\'s consumer\n'
    '        // set is unchanged.\n'
    '        if (previousAmount == 0 && simulated._amount != 0 && target.Side == CombatSide.Player\n'
    '            && CurrentSide == CombatSide.Enemy && simulated.Type == PowerType.Debuff)\n'
    '            simulated.SkipNextDurationTick = true;\n'
)


def apply_game_0_114_enemy_side_skip(relative, text):
    if relative != RELATIVE:
        return text
    if hashlib.sha256(text.encode()).hexdigest() != BASE_SHA256:
        raise RuntimeError('0.114 enemy-side skip predecessor changed: ' + relative)
    if text.count(_OLD) != 1:
        raise RuntimeError('0.114 enemy-side skip seam changed: ' + relative)
    text = text.replace(_OLD, _NEW)
    if hashlib.sha256(text.encode()).hexdigest() != TARGET_SHA256:
        raise RuntimeError('0.114 enemy-side skip target differs: ' + relative)
    return text

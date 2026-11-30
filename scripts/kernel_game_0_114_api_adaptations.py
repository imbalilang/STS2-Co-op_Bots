"""Adapt the vendored CombatSolver 0.41 kernel to the game v0.114 managed API.

Game v0.114.0 removed the `MegaCrit.Sts2.Core.Models.Singleton` namespace
(`RunModel` moved to `MegaCrit.Sts2.Core.Models`) and added
`ICombatState.RunModels` (`IReadOnlyList<RunModel>`). The vendored 0.41 source
predates both, so two files fail to compile against the installed assembly.

The 0.41 import checkout (`work/combatsolver-sync-latest`) is not present in
this workspace; the same adversarial guard used by the other adaptation
modules (full-file predecessor hash, unique seam, final target hash) is
therefore also applied to the already-imported Vendor text in place. This
record does not claim end-to-end re-import equality.
"""
import hashlib

SIMULATED_COMBAT_STATE = 'Search/SimulatedCombatState.cs'
MODIFY_BLOCK_MULTIPLICATIVE = (
    'Engine/InCombat/Mirrors/Hooks/Block/ModifyBlockMultiplicativeMirrors.cs')

_SINGLETON_USING = 'using MegaCrit.Sts2.Core.Models.Singleton;\n'
_RUN_STATE_ANCHOR = '    public IRunState RunState => _runState;\n'
_RUN_MODELS_ADDITION = (
    '    // Game 0.114 added ICombatState.RunModels: native CombatState exposes the\n'
    '    // run-scope models (multiplayer scaling, Blitz/Dread) from the same\n'
    '    // IRunState this snapshot already holds. Vendored 0.41 predates the member,\n'
    '    // so the simulated state could not implement the interface without it.\n'
    '    public IReadOnlyList<RunModel> RunModels => _runState.RunModels;\n')

_BASE_SHA256 = {
    SIMULATED_COMBAT_STATE:
        '55e979fa95dd962485f12d9e93047687c94eb8993a3eb9f8e09bbbe0379cd419',
    MODIFY_BLOCK_MULTIPLICATIVE:
        'e8a60372d6a3b63eccc77489503cb2dbe2760312db0db33e03ed15f30893d03b',
}

_TARGET_SHA256 = {
    SIMULATED_COMBAT_STATE:
        'fe185a559fa6a8e818597fb4d9bcb934de15c46ef0d551b2184f3fbdf11f0132',
    MODIFY_BLOCK_MULTIPLICATIVE:
        '839667858236cfe2fadba3c3e5148b5d77d4e39d6fab128fba01ad5f3442c89f',
}


def apply_game_0_114_api_adaptations(relative, text):
    base = _BASE_SHA256.get(relative)
    if base is None:
        return text
    if hashlib.sha256(text.encode()).hexdigest() != base:
        raise RuntimeError('0.114 API adaptation predecessor changed: ' + relative)
    if text.count(_SINGLETON_USING) != 1:
        raise RuntimeError('0.114 Singleton using seam changed: ' + relative)
    text = text.replace(_SINGLETON_USING, '')
    if relative == SIMULATED_COMBAT_STATE:
        if text.count(_RUN_STATE_ANCHOR) != 1:
            raise RuntimeError('0.114 RunModels seam changed: ' + relative)
        text = text.replace(_RUN_STATE_ANCHOR, _RUN_STATE_ANCHOR + _RUN_MODELS_ADDITION)
    if hashlib.sha256(text.encode()).hexdigest() != _TARGET_SHA256[relative]:
        raise RuntimeError('0.114 API adaptation target differs: ' + relative)
    return text

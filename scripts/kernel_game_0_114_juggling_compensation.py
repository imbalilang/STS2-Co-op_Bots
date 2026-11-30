"""Mark JugglingPower.AfterCardPlayed as compensated by its before-played mirror.

Native JugglingPower creates the copies in AfterCardPlayed when the third
attack of the turn matches its captured card. The vendored simulation already
creates that clone in BeforeCardPlayedMirrors.HandleJugglingPower at the third
attack, so the after-played native hook must be treated as compensated rather
than unmodeled; otherwise the live capture qualifies the fresh hidden state as
environmental-risk while the simulated branch stays available.

Full-file predecessor/target hashes keep a silent miss impossible. The 0.41
import checkout is absent, so this is applied to the already-imported Vendor
text in place.
"""
import hashlib

RELATIVE = 'Engine/InCombat/Mirrors/Hooks/Card/AfterCardPlayedMirrors.cs'
BASE_SHA256 = '32e45b3d1a0751c40b1414d7ae03f0449352d145128d4959b9b408cdb9fcadf1'
TARGET_SHA256 = '56cd752c145005e7254d53f542b4f0637576fe91939e9cd984c901946a540faf'

_OLD = '        registry.RegisterIgnored<EchoFormPower>();\n'
_NEW = (
    '        // JugglingPower.AfterCardPlayed creates its copies after the third attack;\n'
    '        // BeforeCardPlayedMirrors.HandleJugglingPower already creates that clone\n'
    '        // at the third attack, so the after-played hook is compensated and must\n'
    '        // not run a second time.\n'
    '        registry.RegisterIgnored<JugglingPower>();\n'
    '        registry.RegisterIgnored<EchoFormPower>();\n'
)


def apply_game_0_114_juggling_compensation(relative, text):
    if relative != RELATIVE:
        return text
    if hashlib.sha256(text.encode()).hexdigest() != BASE_SHA256:
        raise RuntimeError('0.114 Juggling compensation predecessor changed: ' + relative)
    if text.count(_OLD) != 1:
        raise RuntimeError('0.114 Juggling compensation seam changed: ' + relative)
    text = text.replace(_OLD, _NEW)
    if hashlib.sha256(text.encode()).hexdigest() != TARGET_SHA256:
        raise RuntimeError('0.114 Juggling compensation target differs: ' + relative)
    return text

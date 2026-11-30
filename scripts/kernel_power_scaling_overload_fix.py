"""Disambiguate PowerModel.GetScaledAmountForMultiplayer's two overloads.

PlatingPower (and its siblings) expose both the five-argument PowerModel hook
and a two-argument (playerCount, amount) helper. A bare GetMethod(name) throws
AmbiguousMatchException on those types, which aborted the native scaling
family fixture. The prediction only ever means the hook overload, so select it
by exact parameter types.

Full-file predecessor/target hashes keep a silent miss impossible. The 0.41
import checkout is absent, so this is applied to the already-imported Vendor
text in place.
"""
import hashlib

RELATIVE = 'Search/SimulatedCombatState.cs'
BASE_SHA256 = '725acd6ab515ab737b21be1597038df90e65c9bafc9ce90a195799b75a866dbf'
TARGET_SHA256 = '98869fc2f03bc6ffaa24536d9f5fa0e587c99b66814ce7d446c89553fe5bba2a'

_OLD = (
    '        bool usesDefault = UsesDefaultPowerScaling.GetOrAdd(power.GetType(), static type =>\n'
    '            type.GetMethod(nameof(PowerModel.GetScaledAmountForMultiplayer))!.DeclaringType == typeof(PowerModel));'
)
_NEW = (
    '        bool usesDefault = UsesDefaultPowerScaling.GetOrAdd(power.GetType(), static type =>\n'
    '            type.GetMethod(\n'
    '                nameof(PowerModel.GetScaledAmountForMultiplayer),\n'
    '                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,\n'
    '                binder: null,\n'
    '                types: [typeof(ICombatState), typeof(Creature), typeof(decimal), typeof(Creature), typeof(CardModel)],\n'
    '                modifiers: null)!.DeclaringType == typeof(PowerModel));'
)


def apply_power_scaling_overload_fix(relative, text):
    if relative != RELATIVE:
        return text
    if hashlib.sha256(text.encode()).hexdigest() != BASE_SHA256:
        raise RuntimeError('Power scaling overload fix predecessor changed: ' + relative)
    if text.count(_OLD) != 1:
        raise RuntimeError('Power scaling overload fix seam changed: ' + relative)
    text = text.replace(_OLD, _NEW)
    if hashlib.sha256(text.encode()).hexdigest() != TARGET_SHA256:
        raise RuntimeError('Power scaling overload fix target differs: ' + relative)
    return text

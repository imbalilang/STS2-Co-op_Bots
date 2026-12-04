"""Keep Fool melody counters in the multiplayer prediction branch across forks."""

_START = '    private static int MelodiesThisTurn(CombatPredictionSimulator simulator, Player player)\n'
_END = '    private static int CountGeneratedCards('
_EDITS = {
    'Search/SimulatedCombatState.CardLifecycle.cs': [
        ('        (_cardPlayStartsThisTurn ??= [])[owner] = GetCardPlayStartsThisTurn(owner) + 1;',
         '        RecordMelodies(cardPlay.Player, card.Preview);\n')],
    'Search/SimulatedCombatState.Fork.cs': [
        ('            _cardPlayStartsThisTurn = _cardPlayStartsThisTurn?.Fork(),',
         '            _melodiesThisTurn = _melodiesThisTurn?.Fork(),\n')],
    'Search/SimulatedCombatState.cs': [
        ('        ResetTurnCounter(ref _cardPlayStartsThisTurn, owner);',
         '        ResetTurnCounter(ref _melodiesThisTurn, owner);\n'),
        ('            _ = GetCardPlayStartsThisTurn(creature);',
         '            if (creature.Player is { } melodyOwner) _ = MelodyMask(melodyOwner);\n'),
        ("        AddCreatureIntMap(ref fingerprint, 'J', _cardPlayStartsThisTurn);",
         "        AddCreatureIntMap(ref fingerprint, 'M', _melodiesThisTurn);\n")],
    'Search/SimulatedCombatState.CardEventHistory.cs': [
        ('        text.Append(";FlameHp=").Append(CaptureBrightestFlameMaxHpSpent(',
         '        AppendMelodies(text, CaptureMelodies(CombatManager.Instance.History.CardPlaysStarted, combatState, player));\n'),
        ('        text.Append(";FlameHp=").Append(_brightestFlameMaxHpSpent);',
         '        AppendMelodies(text, MelodyMask(player));\n')],
}


def apply_game_0_114_melodies(relative, text):
    if relative == 'Prediction/CalculatedVarSpecRegistry.cs':
        old = 'HarmonicShield or RhythmStrike => MelodiesThisTurn(simulator, model.Owner),'
        if text.count(old) != 1 or text.count(_START) != 1 or text.count(_END) != 1:
            raise ValueError('v0.114 melody multiplier changed: ' + relative)
        text = text.replace(old, 'HarmonicShield or RhythmStrike => combat.MelodyCount(model.Owner),')
        return text[:text.index(_START)] + text[text.index(_END, text.index(_START)):]
    for anchor, insertion in _EDITS.get(relative, ()):
        if text.count(anchor) != 1:
            raise ValueError('v0.114 melody lifecycle changed: ' + relative)
        text = text.replace(anchor, insertion + anchor)
    return text

"""Adapt vendored CombatSolver 0.41 members removed or reshaped by game v0.114.

These are compile/runtime seams in the out-of-combat and combat mirrors:

* HoverTip.Id / IsInstanced became get-only (unique prediction ids and the
  instanced marker now have to be written through the backing fields).
* CardFactory.FilterForPlayerCount became FilterForRun.
* Rng.Shuffle was removed; restore the old Fisher-Yates loop verbatim.
* VelvetChoker's private per-turn counter field became a private method.
* Glam's `_usedThisCombat` field was removed; Status alone carries the use.
* AmbergrisPower was renamed/replaced by ExtraTurnPower.
* CombatState.MultiplayerScalingModel was removed in favour of RunModels.
* CardModel.AfterTransformedFrom/To became
  AfterThisWasTransformedInto/From(CardModel).

OutOfCombat/** is not part of the 0.41 importer's source scope (the importer
walks Engine/Prediction/Search), so those files are adapted in place with the
same full-file hash guards. The 0.41 import checkout is absent; this record
does not claim end-to-end re-import equality.
"""
import hashlib

_FILES = {
    'OutOfCombat/Common/HoverTips/PredictionHoverTipFactory.cs':
        'e7604fc23728710f779408535a850709ea40870128bfbf82df947871ce46f458',
    'OutOfCombat/OutOfCombat/CardRewardPrediction.cs':
        '3f6fa9b2d5275bfcdc8f3f7263f5ef3e74ddcb00000ba970aa7a5cfd1d55a35b',
    'OutOfCombat/OutOfCombat/RelicPickupPrediction.cs':
        '4b3a861b56054df32cc758e817992fdf347bdd4c6635875e7b2bba647b91c946',
    'Engine/InCombat/Mirrors/Hooks/Card/ShouldPlayMirrors.cs':
        'f60667bf32e400416f0ffd9a62f5175756b757e17c2aa96adc29772d0a7ddb3f',
    'Engine/InCombat/Mirrors/Hooks/Card/AfterCardPlayedMirrors.cs':
        'dba0e226cefaa1ab7c2886c543d9777ca08cf92a034168fc095a712471fc196d',
    'Prediction/RelicPredictionStateSupport.cs':
        'a3ebae9e14b7af9a785c15c6a1ce570d26b8250c781075c049f411fd61b26489',
    'Prediction/PotionOnUseSupport.cs':
        '2d2eb1d35a3f80f8e290e64df2ccb5078fb9130f78688d570a75bc6e52e8e040',
    'Search/SimulatedCombatState.ReactiveRelics.cs':
        '8ac0258d6a9056376ecfe4c99483f10349e2bfbeae0874e0381ab83f963b117c',
    'Search/SimulatedCombatState.cs':
        'fe185a559fa6a8e818597fb4d9bcb934de15c46ef0d551b2184f3fbdf11f0132',
    'Search/CardChoiceResolution.cs':
        'aa7db83a5c264c0253f5e9dc5ad0aa51fdd1e3652cd6e7d1a65449807de34073',
}

_TARGET = {
    'OutOfCombat/Common/HoverTips/PredictionHoverTipFactory.cs':
        '8543fd2b2f1856b811cb3aa23f043d3c44c8641ee76465f82607ed864a0e10ac',
    'OutOfCombat/OutOfCombat/CardRewardPrediction.cs':
        'f9fbbfd7f44ad59a3ff49a1e8cc2382101cedd8e7f529725baae206d35f5ed05',
    'OutOfCombat/OutOfCombat/RelicPickupPrediction.cs':
        'd6c8d7012a11205b157f683ff51b00d95ae8097989f584c987f6bec2c9ecd953',
    'Engine/InCombat/Mirrors/Hooks/Card/ShouldPlayMirrors.cs':
        '7ddff69f9b9c4a1c0aaa1c9bc0faa8b7644ea854b2d08fc41021a083d17a9432',
    'Engine/InCombat/Mirrors/Hooks/Card/AfterCardPlayedMirrors.cs':
        '32e45b3d1a0751c40b1414d7ae03f0449352d145128d4959b9b408cdb9fcadf1',
    'Prediction/RelicPredictionStateSupport.cs':
        '0cb12a47e8de6388a6faa84b119b1342fdbc83d29c0bc8702486010598ed844e',
    'Prediction/PotionOnUseSupport.cs':
        '83178f9ea9eda4678b3bd04adf1a95cf461f46fafabedcf8eb07a1424e21fb63',
    'Search/SimulatedCombatState.ReactiveRelics.cs':
        'c0ccb1ace84a308323feead57d1cee6f79c24d894c365dc59ad01f023b3e8000',
    'Search/SimulatedCombatState.cs':
        '38a5a3c91a5f8998ea8afefd31c3592fbce46d27715b0aa1a10f627557762a30',
    'Search/CardChoiceResolution.cs':
        '94054ea6b43f51be8d5a62691d753bfa32d84bbb9f011b831f700a1884435f93',
}

_CHANGES = {
    'OutOfCombat/Common/HoverTips/PredictionHoverTipFactory.cs': [
        ('using System.Runtime.CompilerServices;\n',
         'using System.Reflection;\nusing System.Runtime.CompilerServices;\n', 1),
        ('    private static readonly ConditionalWeakTable<IHoverTip, AbstractModel> PredictedModels = [];\n',
         '    private static readonly ConditionalWeakTable<IHoverTip, AbstractModel> PredictedModels = [];\n'
         '\n'
         '    // Game 0.114 made HoverTip.Id and HoverTip.IsInstanced get-only. The\n'
         '    // prediction tips still need their unique ids and the instanced marker:\n'
         '    // a canonical tip is matched by `Id == tip.Id && !IsInstanced`, and the\n'
         '    // id prefix keeps prediction text out of the discovered-model lookup.\n'
         '    // Write the same compiler-generated backing fields the old initializers\n'
         '    // targeted; a missing field throws instead of silently losing identity.\n'
         '    private static readonly FieldInfo HoverTipIdField = typeof(HoverTip)\n'
         '        .GetField("<Id>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)\n'
         '        ?? throw new MissingFieldException(typeof(HoverTip).FullName, "<Id>k__BackingField");\n'
         '    private static readonly FieldInfo HoverTipInstancedField = typeof(HoverTip)\n'
         '        .GetField("<IsInstanced>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)\n'
         '        ?? throw new MissingFieldException(typeof(HoverTip).FullName, "<IsInstanced>k__BackingField");\n'
         '\n'
         '    private static HoverTip MarkInstanced(HoverTip tip, string id)\n'
         '    {\n'
         '        object boxed = tip;\n'
         '        HoverTipIdField.SetValue(boxed, id);\n'
         '        HoverTipInstancedField.SetValue(boxed, true);\n'
         '        return (HoverTip)boxed;\n'
         '    }\n', 1),
        ('        var tip = new HoverTip(title, description)\n'
         '        {\n'
         '            Id = $"{HoverTipIdPrefix}:{key}",\n'
         '            IsInstanced = true\n'
         '        };\n'
         '        return tip;\n',
         '        return MarkInstanced(new HoverTip(title, description), $"{HoverTipIdPrefix}:{key}");\n', 1),
        ('        tip.Id = $"{Entry.ModId}:Prediction:{tip.Id}";\n'
         '        tip.IsInstanced = true;\n',
         '        tip = MarkInstanced(tip, $"{Entry.ModId}:Prediction:{tip.Id}");\n', 1),
    ],
    'OutOfCombat/OutOfCombat/CardRewardPrediction.cs': [
        ('CardFactory.FilterForPlayerCount(player.RunState, possibleCards)',
         'CardFactory.FilterForRun(player.RunState, possibleCards)', 1),
    ],
    'OutOfCombat/OutOfCombat/RelicPickupPrediction.cs': [
        ('        context.Rng.Rewards.Shuffle(validRelics);\n',
         '        // Game 0.114 removed Rng.Shuffle<T>(IList<T>). The 0.111 implementation\n'
         '        // was a plain top-down Fisher-Yates on NextInt, so reimplement it here\n'
         '        // to keep the rewards RNG sequence identical.\n'
         '        for (int index = validRelics.Count - 1; index > 0; index--)\n'
         '        {\n'
         '            int swap = context.Rng.Rewards.NextInt(index + 1);\n'
         '            (validRelics[index], validRelics[swap]) = (validRelics[swap], validRelics[index]);\n'
         '        }\n', 1),
    ],
    'Engine/InCombat/Mirrors/Hooks/Card/ShouldPlayMirrors.cs': [
        ('    private static bool HandleVelvetChoker(VelvetChoker relic, ShouldPlayMirrorContext context)\n'
         '    {\n'
         '        return context.Card.Preview.Owner != relic.Owner ||\n'
         '            context.StateStore.Get(relic, static value => new CounterPredictionState(value._cardsPlayedThisTurn)).Value <\n',
         '    private static bool HandleVelvetChoker(VelvetChoker relic, ShouldPlayMirrorContext context)\n'
         '    {\n'
         '        return context.Card.Preview.Owner != relic.Owner ||\n'
         '            context.StateStore.Get(relic, static value => new CounterPredictionState(\n'
         '                CoopBots.Kernel.VelvetChokerCompat.GetCardsPlayedThisTurn(value))).Value <\n', 1),
    ],
    'Engine/InCombat/Mirrors/Hooks/Card/AfterCardPlayedMirrors.cs': [
        ('    private static void HandleVelvetChoker(VelvetChoker relic, AfterCardPlayedMirrorContext context)\n'
         '    {\n'
         '        if (context.PreviewCard.Owner == relic.Owner)\n'
         '        {\n'
         '            var state = context.StateStore.Get(relic, () => new CounterPredictionState(relic._cardsPlayedThisTurn));\n',
         '    private static void HandleVelvetChoker(VelvetChoker relic, AfterCardPlayedMirrorContext context)\n'
         '    {\n'
         '        if (context.PreviewCard.Owner == relic.Owner)\n'
         '        {\n'
         '            var state = context.StateStore.Get(relic, () => new CounterPredictionState(\n'
         '                CoopBots.Kernel.VelvetChokerCompat.GetCardsPlayedThisTurn(relic)));\n', 1),
        ('            preview._usedThisCombat = true;\n'
         '            preview._status = EnchantmentStatus.Disabled;\n',
         '            // Game 0.114 Glam tracks its single use through Status alone; the\n'
         '            // old _usedThisCombat field no longer exists.\n'
         '            preview._status = EnchantmentStatus.Disabled;\n', 1),
    ],
    'Prediction/RelicPredictionStateSupport.cs': [
        ('            case (VelvetChoker target, VelvetChoker source):\n'
         '                CaptureCounter(target, source._cardsPlayedThisTurn);\n',
         '            case (VelvetChoker target, VelvetChoker source):\n'
         '                CaptureCounter(target,\n'
         '                    CoopBots.Kernel.VelvetChokerCompat.GetCardsPlayedThisTurn(source));\n', 1),
        ('            case VelvetChoker value:\n'
         '                Counter(simulator, value, value._cardsPlayedThisTurn).Value = 0;\n',
         '            case VelvetChoker value:\n'
         '                Counter(simulator, value,\n'
         '                    CoopBots.Kernel.VelvetChokerCompat.GetCardsPlayedThisTurn(value)).Value = 0;\n', 1),
        ('            case VelvetChoker value:\n'
         '                fingerprint.Add(CounterValueReadOnly(simulator, value, value._cardsPlayedThisTurn));\n',
         '            case VelvetChoker value:\n'
         '                fingerprint.Add(CounterValueReadOnly(simulator, value,\n'
         '                    CoopBots.Kernel.VelvetChokerCompat.GetCardsPlayedThisTurn(value)));\n', 1),
        ('            VelvetChoker value => value._cardsPlayedThisTurn.ToString(),\n',
         '            VelvetChoker value =>\n'
         '                CoopBots.Kernel.VelvetChokerCompat.GetCardsPlayedThisTurn(value).ToString(),\n', 1),
        ('            VelvetChoker value => CounterValueReadOnly(simulator, value, value._cardsPlayedThisTurn).ToString(),\n',
         '            VelvetChoker value => CounterValueReadOnly(simulator, value,\n'
         '                CoopBots.Kernel.VelvetChokerCompat.GetCardsPlayedThisTurn(value)).ToString(),\n', 1),
    ],
    'Prediction/PotionOnUseSupport.cs': [
        ('combat.Apply<AmbergrisPower>(playerTarget, 1, owner);',
         'combat.Apply<ExtraTurnPower>(playerTarget, 1, owner);', 1),
    ],
    'Search/SimulatedCombatState.ReactiveRelics.cs': [
        ('AmbergrisPower', 'ExtraTurnPower', 4),
    ],
    'Search/SimulatedCombatState.cs': [
        ('        if (inner.MultiplayerScalingModel is { } liveMultiplayerScaling)\n',
         '        if (inner.RunModels.OfType<MultiplayerScalingModel>().FirstOrDefault()\n'
         '            is { } liveMultiplayerScaling)\n', 1),
    ],
    'Search/CardChoiceResolution.cs': [
        ('        original.MutablePreview.AfterTransformedFrom();\n'
         '        replacement.MutablePreview.AfterTransformedTo();\n',
         '        // Game 0.114 renamed the transform notifications and made them carry\n'
         '        // the counterpart card.\n'
         '        original.MutablePreview.AfterThisWasTransformedInto(replacement.MutablePreview);\n'
         '        replacement.MutablePreview.AfterThisWasTransformedFrom(original.MutablePreview);\n', 1),
    ],
}


def _transform(relative, text):
    changes = _CHANGES.get(relative)
    if changes is None:
        return text
    for old, new, expected in changes:
        actual = text.count(old)
        if actual != expected:
            raise RuntimeError(
                f'0.114 member seam changed: {relative}: {old[:60]!r} '
                f'(expected {expected}, found {actual})')
        text = text.replace(old, new)
    return text


def apply_game_0_114_member_api_adaptations(relative, text):
    base = _FILES.get(relative)
    if base is None:
        return text
    if hashlib.sha256(text.encode()).hexdigest() != base:
        raise RuntimeError('0.114 member adaptation predecessor changed: ' + relative)
    text = _transform(relative, text)
    target = _TARGET.get(relative)
    if target is not None and hashlib.sha256(text.encode()).hexdigest() != target:
        raise RuntimeError('0.114 member adaptation target differs: ' + relative)
    return text

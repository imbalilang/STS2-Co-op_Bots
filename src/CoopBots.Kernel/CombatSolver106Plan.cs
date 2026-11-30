using CombatSolver;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace CoopBots.Kernel;

internal readonly record struct CombatSolver106ResolvedAction(
    PlanActionKind Kind,
    int Turn,
    CardModel? Card,
    Creature? Target,
    int PotionSlot,
    string PotionId,
    bool HasChoices,
    IReadOnlyList<PlanCardChoice>? PlanChoices);

/// <summary>
/// Resolves the next executable action of an upstream v1.0.6 plan against the
/// live seat. CoopBots re-plans after every action (teammates change the board),
/// so the driver only ever needs the first action of the captured turn; later
/// actions may reference cards generated during the plan and are intentionally
/// re-solved instead of pre-resolved.
///
/// Choice menus are NOT translated into KernelChoice: the two engines encode
/// choice card state keys differently (v1.0.6 FormatLiveChoiceCardKey vs the
/// 0.41 Vendor key), so a translated token can never match. Menus must be
/// answered by CombatSolver106ChoicePlan, which speaks the v1.0.6 key format.
/// </summary>
internal static class CombatSolver106Plan
{
    internal static CombatSolver106ResolvedAction ResolveFirstAction(
        CombatState combat, Player seat, SolverResult result)
    {
        ArgumentNullException.ThrowIfNull(combat);
        ArgumentNullException.ThrowIfNull(seat);
        ArgumentNullException.ThrowIfNull(result);
        var firstTurn = result.BestNode.Actions.Select(action => action.Turn).DefaultIfEmpty().Min();
        var action = result.BestNode.Actions.FirstOrDefault(item => item.Turn == firstTurn)
            ?? throw new InvalidOperationException("计划里没有任何动作。");
        return Resolve(combat, seat, action);
    }

    private static CombatSolver106ResolvedAction Resolve(
        CombatState combat, Player seat, PlanAction action)
    {
        var planChoices = action.GetActionChoicesInExecutionOrder();
        var hasChoices = planChoices.Count > 0;
        switch (action.Kind)
        {
            case PlanActionKind.PlayCard:
            {
                var hand = seat.PlayerCombatState?.Hand.Cards
                    ?? throw new InvalidOperationException("席位没有战斗状态，无法解析手牌。");
                // Upstream's own deployment resolution: exact state key when
                // present, otherwise card id + occurrence in the live hand.
                var card = SolverController.FindCardForDeployment(hand, action);
                return new(action.Kind, action.Turn, card,
                    action.TargetCombatId is { } targetId ? combat.GetCreature(targetId) : null,
                    -1, "", hasChoices, hasChoices ? planChoices : null);
            }
            case PlanActionKind.UsePotion:
                return new(action.Kind, action.Turn, null,
                    action.TargetCombatId is { } potionTargetId ? combat.GetCreature(potionTargetId) : null,
                    action.PotionSlot, action.PotionId, hasChoices,
                    hasChoices ? planChoices : null);
            case PlanActionKind.EndTurn:
                return new(action.Kind, action.Turn, null, null, -1, "", hasChoices, null);
            default:
                throw new InvalidOperationException("未知的计划动作类型：" + action.Kind);
        }
    }
}

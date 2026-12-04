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
    IReadOnlyList<PlanCardChoice>? PlanChoices,
    bool RequiresPhaseChoices);

/// <summary>
/// Resolves the next executable action of an upstream v1.0.6 plan against the
/// live seat. CoopBots re-plans after every action (teammates change the board),
/// so the driver only ever needs the first action of the captured turn; later
/// actions may reference cards generated during the plan and are intentionally
/// re-solved instead of pre-resolved.
///
/// Immediate menus keep their v1.0.6 tokens. A move which crosses a planned
/// phase menu needs the party solver's complete participant/round contract.
/// </summary>
internal static class CombatSolver106Plan
{
    internal static CombatSolver106ResolvedAction? ResolveFirstAction(
        CombatState combat, Player seat, int capturedTurn, IReadOnlyList<PlanAction> actions)
    {
        ArgumentNullException.ThrowIfNull(combat);
        ArgumentNullException.ThrowIfNull(seat);
        ArgumentNullException.ThrowIfNull(actions);
        // DeployCurrentTurn requests a new search on plan exhaustion. A
        // bounded seat result may contain no action at all, even on turn one.
        if (seat.PlayerCombatState?.TurnNumber != capturedTurn) return null;
        var action = actions.FirstOrDefault(item => item.Turn == capturedTurn);
        return action is null ? null : Resolve(combat, seat, action);
    }

    internal static CombatSolver106ResolvedAction Resolve(
        CombatState combat, Player seat, PlanAction action)
    {
        var planChoices = action.GetActionChoicesInExecutionOrder();
        var hasChoices = planChoices.Count > 0;
        var phaseChoices = action.TurnStartChoices is { Count: > 0 };
        var target = action.TargetCombatId is { } id
            ? combat.GetCreature(id) ?? throw new InvalidOperationException($"目标 {id} 已离开战斗。")
            : null;
        switch (action.Kind)
        {
            case PlanActionKind.PlayCard:
            {
                var hand = seat.PlayerCombatState?.Hand.Cards
                    ?? throw new InvalidOperationException("席位没有战斗状态，无法解析手牌。");
                // Upstream's own deployment resolution: exact state key when
                // present, otherwise card id + occurrence in the live hand.
                var card = SolverController.FindCardForDeployment(hand, action);
                return new(action.Kind, action.Turn, card, target,
                    -1, "", hasChoices, hasChoices ? planChoices : null, phaseChoices);
            }
            case PlanActionKind.UsePotion:
                return new(action.Kind, action.Turn, null, target,
                    action.PotionSlot, action.PotionId, hasChoices,
                    hasChoices ? planChoices : null, phaseChoices);
            case PlanActionKind.EndTurn:
                return new(action.Kind, action.Turn, null, null, -1, "", hasChoices, null, phaseChoices || hasChoices);
            default:
                throw new InvalidOperationException("未知的计划动作类型：" + action.Kind);
        }
    }
}

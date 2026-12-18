using System.Diagnostics.CodeAnalysis;
using Content.Shared._Starlight.Medical.Components;
using Content.Shared._Starlight.Medical.ConditionalHealing;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.DoAfter;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Medical.Healing;
using Content.Shared.Popups;
using Content.Shared.Stacks;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Starlight.Medical.Systems;

public sealed partial class HealingPackSolutionRefillSystem : EntitySystem
{
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedStackSystem _stacks = default!;

    [SubscribeLocalEvent]
    private void OnPackAfterInteract(Entity<HealingPackSolutionRefillComponent> pack, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target ||
            !TryGetTreatmentDelay(pack.Owner, out var treatmentDelay) ||
            !TryComp<StackComponent>(pack.Owner, out var stack) ||
            stack.Count <= 0 ||
            !TryGetRefillableTarget(
                target,
                pack.Comp.Reagent,
                args.User,
                out var refillable,
                out _,
                out var solution))
        {
            return;
        }

        var amount = GetTransferAmount(pack.Comp.Amount, refillable, solution);
        if (amount <= FixedPoint2.Zero)
        {
            _popup.PopupClient(
                Loc.GetString("comp-solution-transfer-is-full", ("target", target)),
                target,
                args.User);
            args.Handled = true;
            return;
        }

        var doAfter = new DoAfterArgs(
            EntityManager,
            args.User,
            treatmentDelay + refillable.RefillTime,
            new HealingPackSolutionRefillDoAfterEvent(),
            pack.Owner,
            target: target,
            used: pack.Owner)
        {
            BreakOnMove = true,
            NeedHand = true,
        };

        if (_doAfter.TryStartDoAfter(doAfter))
            args.Handled = true;
    }

    [SubscribeLocalEvent]
    private void OnPackRefillDoAfter(
        Entity<HealingPackSolutionRefillComponent> pack,
        ref HealingPackSolutionRefillDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || args.Args.Target is not { } target ||
            !TryGetTreatmentDelay(pack.Owner, out _) ||
            !TryComp<StackComponent>(pack.Owner, out var stack) ||
            stack.Count <= 0 ||
            !TryGetRefillableTarget(
                target,
                pack.Comp.Reagent,
                args.User,
                out var refillable,
                out var solutionEntity,
                out var solution))
        {
            return;
        }

        var amount = GetTransferAmount(pack.Comp.Amount, refillable, solution);
        if (amount <= FixedPoint2.Zero)
        {
            _popup.PopupClient(
                Loc.GetString("comp-solution-transfer-is-full", ("target", target)),
                target,
                args.User);
            return;
        }

        _solutions.TryAddReagent(
            solutionEntity.Value,
            pack.Comp.Reagent.Id,
            amount,
            out var transferred);
        if (transferred <= FixedPoint2.Zero)
        {
            _popup.PopupClient(
                Loc.GetString("comp-solution-transfer-is-full", ("target", target)),
                target,
                args.User);
            return;
        }

        _stacks.ReduceCount((pack.Owner, stack), 1);

        var message = Loc.GetString(
            solution.AvailableVolume == FixedPoint2.Zero
                ? "comp-solution-transfer-fill-fully"
                : "comp-solution-transfer-fill-normal",
            ("owner", pack.Owner),
            ("amount", transferred),
            ("target", target));
        _popup.PopupClient(message, target, args.User);

        var transferredEvent = new SolutionTransferredEvent(pack.Owner, target, args.User, transferred);
        RaiseLocalEvent(target, ref transferredEvent);
        args.Handled = true;
    }

    private bool TryGetTreatmentDelay(EntityUid pack, out TimeSpan delay)
    {
        if (TryComp<ConditionalHealingComponent>(pack, out var conditional))
        {
            if (conditional.HealingDefinitions.Count == 1)
            {
                delay = conditional.HealingDefinitions[0].Healing.Delay;
                return true;
            }

            delay = default;
            return false;
        }

        if (TryComp<HealingComponent>(pack, out var healing))
        {
            delay = healing.Delay;
            return true;
        }

        delay = default;
        return false;
    }

    private bool TryGetRefillableTarget(
        EntityUid target,
        ProtoId<ReagentPrototype> reagent,
        EntityUid user,
        [NotNullWhen(true)] out RefillableSolutionComponent? refillable,
        [NotNullWhen(true)] out Entity<SolutionComponent>? solutionEntity,
        [NotNullWhen(true)] out Solution? solution)
    {
        if (!TryComp<RefillableSolutionComponent>(target, out refillable) ||
            !_solutions.TryGetRefillableSolution(target, out var foundSolutionEntity, out var foundSolution) ||
            foundSolutionEntity is not { } resolvedSolutionEntity ||
            foundSolution is not { } resolvedSolution)
        {
            solutionEntity = null;
            solution = null;
            return false;
        }

        if (refillable.ReagentWhitelist is { } whitelist && !whitelist.Contains(reagent))
        {
            _popup.PopupClient(
                Loc.GetString("comp-solution-transfer-reagent-not-allowed"),
                target,
                user);
            solutionEntity = null;
            solution = null;
            return false;
        }

        solutionEntity = resolvedSolutionEntity;
        solution = resolvedSolution;
        return true;
    }

    private static FixedPoint2 GetTransferAmount(
        FixedPoint2 amount,
        RefillableSolutionComponent refillable,
        Solution solution)
    {
        amount = FixedPoint2.Min(amount, solution.AvailableVolume);
        if (refillable.MaxRefill is { } maxRefill)
            amount = FixedPoint2.Min(amount, maxRefill);

        return amount;
    }

    [Serializable, NetSerializable]
    public sealed partial class HealingPackSolutionRefillDoAfterEvent : SimpleDoAfterEvent;
}

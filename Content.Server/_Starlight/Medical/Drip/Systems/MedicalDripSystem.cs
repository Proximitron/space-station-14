using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared._Starlight.Medical.Body.Events;
using Content.Shared._Starlight.Medical.Drip;
using Content.Shared._Starlight.Medical.Drip.Components;
using Content.Shared._Starlight.Medical.Drip.Events;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DoAfter;
using Content.Shared.DragDrop;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Localizations;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server._Starlight.Medical.Drip.Systems;

public sealed partial class MedicalDripSystem : EntitySystem
{
    private static readonly FixedPoint2 TargetFluidVolume = FixedPoint2.New(1);
    private const float PatientDripRange = SharedInteractionSystem.InteractionRange / 2f;

    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ItemSlotsSystem _itemSlots = default!;
    [Dependency] private SharedSolutionContainerSystem _solution = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly Dictionary<EntityUid, EntityUid> _connectedDripsByPatient = new();
    private readonly HashSet<EntityUid> _pendingConnections = new();
    private readonly HashSet<ProtoId<ReagentPrototype>> _sourceReagentPrototypes = new();

    [SubscribeLocalEvent]
    private void OnDripMapInit(Entity<MedicalDripComponent> ent, ref MapInitEvent args) => UpdateAppearance(ent);

    [SubscribeLocalEvent]
    private void OnContainerInserted(Entity<MedicalDripComponent> ent, ref EntInsertedIntoContainerMessage args) => UpdateAppearance(ent);

    [SubscribeLocalEvent]
    private void OnContainerRemoved(Entity<MedicalDripComponent> ent, ref EntRemovedFromContainerMessage args) => UpdateAppearance(ent);

    [SubscribeLocalEvent]
    private void OnContainerSolutionChanged(Entity<MedicalDripComponent> ent, ref SolutionChangedEvent args) => UpdateAppearance(ent);

    [SubscribeLocalEvent]
    private void OnDripShutdown(Entity<MedicalDripComponent> ent, ref ComponentShutdown args)
    {
        _pendingConnections.Remove(ent.Owner);

        if (ent.Comp.ConnectedPatient is not { } patient)
            return;

        if (_connectedDripsByPatient.TryGetValue(patient, out var drip) && drip == ent.Owner)
            _connectedDripsByPatient.Remove(patient);
    }

    [SubscribeLocalEvent]
    private void OnBloodstreamShutdown(Entity<BloodstreamComponent> ent, ref ComponentShutdown args)
    {
        if (_connectedDripsByPatient.TryGetValue(ent.Owner, out var drip))
            Disconnect(drip);
    }

    [SubscribeLocalEvent]
    private void OnMove(Entity<TransformComponent> ent, ref MoveEvent args)
    {
        if (_connectedDripsByPatient.TryGetValue(ent.Owner, out var connectedDrip) &&
            TryComp<MedicalDripComponent>(connectedDrip, out var connectedDripComp) &&
            connectedDripComp.ConnectedPatient is { } patient)
        {
            DisconnectIfOutOfRange(connectedDrip, patient);
        }

        if (TryComp<MedicalDripComponent>(ent.Owner, out var movingDripComp) &&
            movingDripComp.ConnectedPatient is { } target)
        {
            DisconnectIfOutOfRange(ent.Owner, target);
        }
    }

    [SubscribeLocalEvent]
    private void OnAfterMetabolizerTick(Entity<BloodstreamComponent> patient, ref AfterMetabolizerTickEvent args)
    {
        if (!_connectedDripsByPatient.TryGetValue(patient.Owner, out var drip) ||
            !TryComp<MedicalDripComponent>(drip, out var dripComp) ||
            dripComp.ConnectedPatient != patient.Owner)
        {
            return;
        }

        if (!IsInConnectionRange(drip, patient.Owner))
        {
            Disconnect(drip);
            return;
        }

        TopUpBlood((drip, dripComp), patient);
    }

    [SubscribeLocalEvent]
    private void OnPatientGetVerbs(GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !HasComp<BloodstreamComponent>(args.Target))
            return;

        if (_connectedDripsByPatient.TryGetValue(args.Target, out var connectedDrip))
        {
            if (!TryComp<MedicalDripComponent>(connectedDrip, out _) ||
                !IsInRange(args.User, connectedDrip))
            {
                return;
            }

            AddDisconnectVerb(args, args.User, connectedDrip);
            return;
        }

        var user = args.User;
        var patient = args.Target;
        var query = EntityQueryEnumerator<MedicalDripComponent>();

        while (query.MoveNext(out var drip, out var component))
        {
            if (component.ConnectedPatient != null ||
                _pendingConnections.Contains(drip) ||
                !IsInRange(user, drip) ||
            !IsInConnectionRange(drip, patient))
            {
                continue;
            }

            args.Verbs.Add(new Verb
            {
                Text = Loc.GetString("medical-drip-connect-verb", ("drip", Identity.Entity(drip, EntityManager))),
                Act = () => TryStartConnection(user, patient, drip),
            });
        }
    }

    [SubscribeLocalEvent]
    private void OnDripGetVerbs(Entity<MedicalDripComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess || !args.CanInteract || ent.Comp.ConnectedPatient == null ||
            !IsInRange(args.User, ent.Owner))
        {
            return;
        }

        AddDisconnectVerb(args, args.User, ent.Owner);
    }

    [SubscribeLocalEvent]
    private void OnDripDragDrop(Entity<MedicalDripComponent> ent, ref DragDropDraggedEvent args)
    {
        if (args.Handled || !HasComp<BloodstreamComponent>(args.Target))
            return;

        args.Handled = TryStartConnection(args.User, args.Target, ent.Owner);
    }

    [SubscribeLocalEvent]
    private void OnDripExamined(Entity<MedicalDripComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        using (args.PushGroup(nameof(MedicalDripComponent)))
        {
            var container = _itemSlots.GetItemOrNull(ent.Owner, MedicalDripComponent.ReagentContainerSlotId);
            if (container is not { } containerEntity)
            {
                args.PushMarkup(Loc.GetString("medical-drip-examine-no-container"));
                return;
            }

            args.PushMarkup(Loc.GetString("medical-drip-examine-container", ("container", Name(containerEntity))));

            if (!_solution.TryGetFitsInDispenser(containerEntity, out _, out var solution) ||
                !TryComp<ExaminableSolutionComponent>(containerEntity, out var examinable))
                return;

            ExamineContainerSolution(containerEntity, examinable, solution, args);
        }
    }

    private void ExamineContainerSolution(
        EntityUid container,
        ExaminableSolutionComponent examinable,
        Solution solution,
        ExaminedEvent args)
    {
        var primaryReagent = solution.GetPrimaryReagentId();
        if (string.IsNullOrEmpty(primaryReagent?.Prototype) ||
            !_prototypes.Resolve<ReagentPrototype>(primaryReagent.Value.Prototype, out var primary))
        {
            args.PushMarkup(Loc.GetString(examinable.LocVolume, ("fillLevel", ExaminedVolumeDisplay.Empty)));
            return;
        }

        args.PushMarkup(Loc.GetString(examinable.LocVolume,
            ("fillLevel", _solution.ExaminedVolume((container, examinable), solution, args.Examiner)),
            ("current", solution.Volume),
            ("max", solution.MaxVolume)));

        var color = solution.GetColor(_prototypes).ToHexNoAlpha();
        args.PushMarkup(Loc.GetString(examinable.LocPhysicalQuality,
            ("color", color),
            ("desc", primary.LocalizedPhysicalDescription),
            ("chemCount", solution.Contents.Count)));

        var recognized = new List<string>();
        foreach (var (prototype, _) in solution.GetReagentPrototypes(_prototypes)
                     .OrderByDescending(pair => pair.Value.Value)
                     .ThenBy(pair => pair.Key.LocalizedName))
        {
            if (!prototype.Recognizable)
                continue;

            recognized.Add(Loc.GetString("examinable-solution-recognized",
                ("color", solution.GetColorWithOnly(_prototypes, prototype.ID).ToHexNoAlpha()),
                ("chemical", prototype.LocalizedName)));
        }

        if (recognized.Count > 0)
        {
            args.PushMarkup(Loc.GetString(examinable.LocRecognizableReagents,
                ("recognizedString", ContentLocalizationManager.FormatList(recognized))));
        }
    }

    [SubscribeLocalEvent]
    private void OnDripDisconnectRequested(Entity<MedicalDripComponent> ent, ref MedicalDripDisconnectEvent args)
    {
        if (ent.Comp.ConnectedPatient == null || !IsInRange(args.User, ent.Owner))
            return;

        Disconnect(ent.Owner);
    }

    [SubscribeLocalEvent]
    private void OnConnectDoAfter(Entity<MedicalDripComponent> ent, ref MedicalDripConnectDoAfterEvent args)
    {
        _pendingConnections.Remove(ent.Owner);

        if (args.Cancelled || args.Handled || args.Args.Target is not { } patient ||
            !CanConnect(args.User, patient, ent.Owner))
        {
            return;
        }

        ent.Comp.ConnectedPatient = patient;
        _connectedDripsByPatient[patient] = ent.Owner;
        Dirty(ent);
        UpdateAppearance(ent);
        args.Handled = true;
    }

    public bool TryStartConnection(EntityUid user, EntityUid patient, EntityUid drip)
    {
        if (!CanConnect(user, patient, drip))
            return false;

        var doAfter = new DoAfterArgs(
            EntityManager,
            user,
            TimeSpan.FromSeconds(4),
            new MedicalDripConnectDoAfterEvent(),
            drip,
            target: patient,
            used: drip)
        {
            BreakOnDamage = true,
            BreakOnMove = true,
            BreakOnWeightlessMove = true,
            NeedHand = false,
        };

        if (!_doAfter.TryStartDoAfter(doAfter))
            return false;

        _pendingConnections.Add(drip);
        return true;
    }

    public void Disconnect(EntityUid drip)
    {
        if (!TryComp<MedicalDripComponent>(drip, out var component) ||
            component.ConnectedPatient is not { } patient)
        {
            return;
        }

        if (_connectedDripsByPatient.TryGetValue(patient, out var connectedDrip) && connectedDrip == drip)
            _connectedDripsByPatient.Remove(patient);

        component.ConnectedPatient = null;
        Dirty(drip, component);
        UpdateAppearance((drip, component));
    }

    private bool CanConnect(EntityUid user, EntityUid patient, EntityUid drip)
    {
        return Exists(user) &&
               Exists(patient) &&
               Exists(drip) &&
               HasComp<BloodstreamComponent>(patient) &&
               TryComp<MedicalDripComponent>(drip, out var component) &&
               component.ConnectedPatient == null &&
               !_pendingConnections.Contains(drip) &&
               !_connectedDripsByPatient.ContainsKey(patient) &&
               IsInRange(user, patient) &&
               IsInRange(user, drip) &&
               IsInConnectionRange(drip, patient);
    }

    private bool IsInRange(EntityUid first, EntityUid second) => _interaction.InRangeUnobstructed(first, second);

    private bool IsInConnectionRange(EntityUid drip, EntityUid patient) =>
        _interaction.InRangeUnobstructed(drip, patient, range: PatientDripRange);

    private void DisconnectIfOutOfRange(EntityUid drip, EntityUid patient)
    {
        if (!IsInConnectionRange(drip, patient))
            Disconnect(drip);
    }

    private void AddDisconnectVerb(GetVerbsEvent<Verb> args, EntityUid user, EntityUid drip) =>
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString("medical-drip-disconnect-verb", ("drip", Identity.Entity(drip, EntityManager))),
            Act = () =>
            {
                if (IsInRange(user, drip))
                    Disconnect(drip);
            },
        });

    private void TopUpBlood(Entity<MedicalDripComponent> drip, Entity<BloodstreamComponent> patient)
    {
        if (!TryGetContainerSolution(drip.Owner, out var sourceSolutionEntity, out var sourceSolution) ||
            sourceSolution.Volume <= FixedPoint2.Zero ||
            !_solution.ResolveSolution(
                patient.Owner,
                patient.Comp.BloodSolutionName,
                ref patient.Comp.BloodSolution,
                out var bloodSolution))
            return;

        _sourceReagentPrototypes.Clear();
        var currentFluidVolume = FixedPoint2.Zero;

        foreach (var (reagent, _) in sourceSolution.Contents)
            if (_sourceReagentPrototypes.Add(reagent.Prototype))
                currentFluidVolume += bloodSolution.GetTotalPrototypeQuantity(reagent.Prototype);

        var deficit = FixedPoint2.Max(FixedPoint2.Zero, TargetFluidVolume - currentFluidVolume);
        var transferAmount = FixedPoint2.Min(deficit, FixedPoint2.Min(sourceSolution.Volume, bloodSolution.AvailableVolume));
        if (transferAmount <= FixedPoint2.Zero)
            return;

        var aliquot = _solution.SplitSolution(sourceSolutionEntity, transferAmount);
        _solution.AddSolution(patient.Comp.BloodSolution!.Value, aliquot);
    }

    private bool TryGetContainerSolution(
        EntityUid drip,
        out Entity<SolutionComponent> solutionEntity,
        out Solution solution)
    {
        var container = _itemSlots.GetItemOrNull(drip, MedicalDripComponent.ReagentContainerSlotId);
        if (container is { } containerEntity &&
            _solution.TryGetFitsInDispenser(containerEntity, out var foundEntity, out var foundSolution))
        {
            solutionEntity = foundEntity.Value;
            solution = foundSolution;
            return true;
        }

        solutionEntity = default;
        solution = default!;
        return false;
    }

    private void UpdateAppearance(Entity<MedicalDripComponent> ent)
    {
        _appearance.SetData(
            ent.Owner,
            MedicalDripVisuals.BagPresent,
            _itemSlots.GetItemOrNull(ent.Owner, MedicalDripComponent.ReagentContainerSlotId) != null);
        _appearance.SetData(ent.Owner, MedicalDripVisuals.Connected, ent.Comp.ConnectedPatient != null);

        if (!TryGetContainerSolution(ent.Owner, out _, out var solution))
        {
            _appearance.SetData(ent.Owner, SolutionContainerVisuals.FillFraction, 0f);
            _appearance.SetData(ent.Owner, SolutionContainerVisuals.Color, Color.White);
            return;
        }

        _appearance.SetData(ent.Owner, SolutionContainerVisuals.FillFraction, (float) solution.FillFraction);
        _appearance.SetData(ent.Owner, SolutionContainerVisuals.Color, solution.GetColor(_prototypes));
    }
}

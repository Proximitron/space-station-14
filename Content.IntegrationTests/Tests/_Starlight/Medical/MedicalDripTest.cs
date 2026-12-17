using System;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.IntegrationTests.Pair;
using Content.Server.Interaction;
using Content.Server._Starlight.Medical.Drip.Systems;
using Content.Shared._Starlight.Medical.Drip.Components;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Construction.Components;
using Content.Shared.DragDrop;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._Starlight.Medical;

[TestFixture]
[TestOf(typeof(MedicalDripSystem))]
public sealed class MedicalDripTest : GameTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: MedicalDripTestPatient
  parent: MobBloodstream
  components:
  - type: MobState
    allowedStates:
    - Alive
  - type: Damageable
  - type: Metabolizer
    stages: []

- type: entity
  id: MedicalDripTestOperator
  components:
  - type: DoAfter

- type: reagent
  id: MedicalDripTestA
  name: reagent-name-water
  desc: reagent-desc-nothing
  physicalDesc: reagent-physical-desc-opaque
  recognizable: false

- type: reagent
  id: MedicalDripTestB
  name: reagent-name-nothing
  desc: reagent-desc-nothing
  physicalDesc: reagent-physical-desc-nothing
";

    private const string ReagentA = "MedicalDripTestA";
    private const string ReagentB = "MedicalDripTestB";

    [SidedDependency(Side.Server)]
    private SharedSolutionContainerSystem _solutionContainer = default!;

    [SidedDependency(Side.Server)]
    private ItemSlotsSystem _itemSlots = default!;

    [SidedDependency(Side.Server)]
    private MedicalDripSystem _dripSystem = default!;

    [Test]
    public async Task ExaminingDripShowsAttachedContainerContents()
    {
        var (_, _, user, drip) = await SpawnTestEntities();

        await Server.WaitAssertion(() =>
        {
            AddReagent(GetContainerSolution(drip), ReagentA, FixedPoint2.New(10));

            var examined = new ExaminedEvent(new FormattedMessage(), drip, user, true, false);
            SEntMan.EventBus.RaiseLocalEvent(drip, examined);
            var text = examined.GetTotalMessage().ToString();

            Assert.That(text, Does.Contain("intravenous bag"));
            Assert.That(text, Does.Contain("10/100u"));
            Assert.That(text, Does.Contain("opaque"));
            Assert.That(text, Does.Not.Contain("water"));
        });
    }

    [Test]
    public async Task DraggingDripOntoPatientStartsConnection()
    {
        var (_, patient, user, drip) = await SpawnTestEntities();

        await Server.WaitAssertion(() =>
        {
            var canDrag = new CanDragEvent();
            SEntMan.EventBus.RaiseLocalEvent(drip, ref canDrag);
            Assert.That(canDrag.Handled, Is.True);

            var canDrop = new CanDropDraggedEvent(user, patient);
            SEntMan.EventBus.RaiseLocalEvent(drip, ref canDrop);
            Assert.That(canDrop.Handled && canDrop.CanDrop, Is.True);

            Assert.That(SEntMan.System<DragDropSystem>().TryPerformDragDrop(user, drip, patient), Is.True);
            Assert.That(SEntMan.GetComponent<MedicalDripComponent>(drip).ConnectedPatient, Is.Null);
        });

        await RunSeconds(4.1f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<MedicalDripComponent>(drip).ConnectedPatient, Is.EqualTo(patient));
            var canDrop = new CanDropDraggedEvent(user, patient);
            SEntMan.EventBus.RaiseLocalEvent(drip, ref canDrop);
            Assert.That(canDrop.Handled && !canDrop.CanDrop, Is.True);
        });
    }

    [Test]
    public async Task ConnectionRequiresPatientWithinHalfInteractionRange()
    {
        var (map, patient, user, drip) = await SpawnTestEntities();

        await Server.WaitAssertion(() =>
        {
            var transform = SEntMan.System<SharedTransformSystem>();
            transform.SetCoordinates(patient, map.GridCoords.Offset(new Vector2(2.8f, 0.5f)));
            transform.SetCoordinates(user, map.GridCoords.Offset(new Vector2(1.6f, 0.5f)));

            Assert.That(_dripSystem.TryStartConnection(user, patient, drip), Is.False);
        });
    }

    [Test]
    public async Task AltClickingConnectedDripDisconnectsPatient()
    {
        var (_, patient, user, drip) = await SpawnTestEntities();
        NetEntity netUser = default;
        NetEntity netDrip = default;

        await Server.WaitAssertion(() =>
        {
            Assert.That(_dripSystem.TryStartConnection(user, patient, drip), Is.True);
            netUser = SEntMan.GetNetEntity(user);
            netDrip = SEntMan.GetNetEntity(drip);
        });

        await RunSeconds(4.1f);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<MedicalDripComponent>(drip).ConnectedPatient, Is.EqualTo(patient));

        await Client.WaitAssertion(() =>
        {
            var clientUser = CEntMan.GetEntity(netUser);
            var clientDrip = CEntMan.GetEntity(netDrip);
            var verbs = CEntMan.System<Content.Client.Verbs.VerbSystem>()
                .GetLocalVerbs(clientDrip, clientUser, typeof(AlternativeVerb));
            var disconnect = Loc.GetString("medical-drip-disconnect-verb",
                ("drip", Identity.Entity(clientDrip, CEntMan)));

            Assert.That(verbs, Is.Not.Empty);
            Assert.That(verbs.First().Text, Is.EqualTo(disconnect));
        });

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<SharedInteractionSystem>().AltInteract(user, drip), Is.True);
            Assert.That(SEntMan.GetComponent<MedicalDripComponent>(drip).ConnectedPatient, Is.Null);
            Assert.That(_itemSlots.GetItemOrNull(drip, MedicalDripComponent.ReagentContainerSlotId), Is.Not.Null);
        });
    }

    [Test]
    public async Task ConnectionWaitsFourSecondsAndRefillsTheAggregateMixture()
    {
        var (map, patient, user, drip) = await SpawnTestEntities();

        await Server.WaitAssertion(() =>
        {
            var source = GetContainerSolution(drip);
            AddReagent(source, ReagentA, FixedPoint2.New(30));
            AddReagent(source, ReagentB, FixedPoint2.New(10));

            var blood = GetBloodSolution(patient);
            AddReagent(blood, ReagentA, FixedPoint2.New(0.2f));

            Assert.That(_dripSystem.TryStartConnection(user, patient, drip), Is.True);
            Assert.That(SEntMan.GetComponent<MedicalDripComponent>(drip).ConnectedPatient, Is.Null);
        });

        await RunSeconds(3.9f);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<MedicalDripComponent>(drip).ConnectedPatient, Is.Null));

        await RunSeconds(0.2f);
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<MedicalDripComponent>(drip).ConnectedPatient, Is.EqualTo(patient)));

        await RunSeconds(1.1f);
        await Server.WaitAssertion(() =>
        {
            var blood = GetBloodSolution(patient).Comp.Solution;
            var source = GetContainerSolution(drip).Comp.Solution;

            Assert.Multiple(() =>
            {
                Assert.That(blood.GetTotalPrototypeQuantity(ReagentA), Is.EqualTo(FixedPoint2.New(0.8f)));
                Assert.That(blood.GetTotalPrototypeQuantity(ReagentB), Is.EqualTo(FixedPoint2.New(0.2f)));
                Assert.That(blood.GetTotalPrototypeQuantity(ReagentA) + blood.GetTotalPrototypeQuantity(ReagentB),
                    Is.EqualTo(FixedPoint2.New(1)));
                Assert.That(source.Volume, Is.EqualTo(FixedPoint2.New(39.2f)));
            });

            _dripSystem.Disconnect(drip);
            Assert.That(SEntMan.GetComponent<MedicalDripComponent>(drip).ConnectedPatient, Is.Null);
        });
    }

    [Test]
    public async Task PartialSourceVolumeIsNotInvented()
    {
        var (_, patient, user, drip) = await SpawnTestEntities();

        await Server.WaitAssertion(() =>
        {
            var source = GetContainerSolution(drip);
            AddReagent(source, ReagentA, FixedPoint2.New(0.1f));
            AddReagent(source, ReagentB, FixedPoint2.New(0.1f));
            Assert.That(_dripSystem.TryStartConnection(user, patient, drip), Is.True);
        });

        await RunSeconds(5.2f);
        await Server.WaitAssertion(() =>
        {
            var blood = GetBloodSolution(patient).Comp.Solution;
            var source = GetContainerSolution(drip).Comp.Solution;

            Assert.Multiple(() =>
            {
                Assert.That(blood.GetTotalPrototypeQuantity(ReagentA), Is.EqualTo(FixedPoint2.New(0.1f)));
                Assert.That(blood.GetTotalPrototypeQuantity(ReagentB), Is.EqualTo(FixedPoint2.New(0.1f)));
                Assert.That(source.Volume, Is.EqualTo(FixedPoint2.Zero));
            });
        });

        await RunSeconds(1.1f);
        await Server.WaitAssertion(() =>
        {
            var blood = GetBloodSolution(patient).Comp.Solution;

            Assert.Multiple(() =>
            {
                Assert.That(blood.GetTotalPrototypeQuantity(ReagentA), Is.EqualTo(FixedPoint2.New(0.1f)));
                Assert.That(blood.GetTotalPrototypeQuantity(ReagentB), Is.EqualTo(FixedPoint2.New(0.1f)));
            });
        });
    }

    [Test]
    public async Task MovingPatientOutOfRangeDisconnectsWithoutMovingDrip()
    {
        var (map, patient, user, drip) = await SpawnTestEntities();
        EntityCoordinates dripCoordinates = default;

        await Server.WaitAssertion(() =>
        {
            dripCoordinates = SEntMan.GetComponent<TransformComponent>(drip).Coordinates;
            Assert.That(_dripSystem.TryStartConnection(user, patient, drip), Is.True);
        });

        await RunSeconds(4.1f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<MedicalDripComponent>(drip).ConnectedPatient, Is.EqualTo(patient));
            Assert.That(SEntMan.TryGetComponent<AnchorableComponent>(drip, out _), Is.True);
            Assert.That(SEntMan.TryGetComponent<PullableComponent>(drip, out _), Is.True);
            Assert.That(SEntMan.GetComponent<TransformComponent>(drip).Anchored, Is.False);

            SEntMan.System<SharedTransformSystem>().SetCoordinates(
                patient,
                map.GridCoords.Offset(new Vector2(10.5f, 0.5f)));

            Assert.Multiple(() =>
            {
                Assert.That(SEntMan.GetComponent<MedicalDripComponent>(drip).ConnectedPatient, Is.Null);
                Assert.That(SEntMan.GetComponent<TransformComponent>(drip).Coordinates, Is.EqualTo(dripCoordinates));
                Assert.That(_dripSystem.TryStartConnection(user, patient, drip), Is.False);
            });
        });
    }

    private async Task<(TestMapData Map, EntityUid Patient, EntityUid User, EntityUid Drip)> SpawnTestEntities()
    {
        var map = await Pair.CreateTestMap();
        var coordinates = map.GridCoords.Offset(new Vector2(0.5f, 0.5f));

        EntityUid patient = default;
        EntityUid user = default;
        EntityUid drip = default;

        await Server.WaitAssertion(() =>
        {
            patient = SSpawnAtPosition("MedicalDripTestPatient", coordinates);
            user = SSpawnAtPosition("MedicalDripTestOperator", coordinates);
            drip = SSpawnAtPosition("StarlightMedicalDrip", coordinates);
        });

        await Server.WaitIdleAsync();
        return (map, patient, user, drip);
    }

    private Entity<SolutionComponent> GetContainerSolution(EntityUid drip)
    {
        var container = _itemSlots.GetItemOrNull(drip, MedicalDripComponent.ReagentContainerSlotId);
        if (container is not { } containerEntity ||
            !_solutionContainer.TryGetFitsInDispenser(containerEntity, out var solution, out _))
        {
            throw new InvalidOperationException("The medical drip has no reagent container solution.");
        }

        return solution.Value;
    }

    private Entity<SolutionComponent> GetBloodSolution(EntityUid patient)
    {
        var bloodstream = SEntMan.GetComponent<BloodstreamComponent>(patient);
        if (!_solutionContainer.ResolveSolution(
                patient,
                bloodstream.BloodSolutionName,
                ref bloodstream.BloodSolution))
        {
            throw new InvalidOperationException("The test patient has no blood solution.");
        }

        return bloodstream.BloodSolution!.Value;
    }

    private void AddReagent(Entity<SolutionComponent> solution, string reagent, FixedPoint2 quantity)
    {
        Assert.That(_solutionContainer.TryAddReagent(solution, reagent, quantity), Is.True);
    }
}

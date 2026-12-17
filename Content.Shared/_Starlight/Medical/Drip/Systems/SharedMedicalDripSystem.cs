using Content.Shared._Starlight.Medical.Drip.Components;
using Content.Shared._Starlight.Medical.Drip.Events;
using Content.Shared.Body.Components;
using Content.Shared.DragDrop;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Verbs;

namespace Content.Shared._Starlight.Medical.Drip.Systems;

public sealed partial class SharedMedicalDripSystem : EntitySystem
{
    [Dependency] private SharedInteractionSystem _interaction = default!;

    [SubscribeLocalEvent]
    private void OnCanDragDrip(Entity<MedicalDripComponent> ent, ref CanDragEvent args) => args.Handled = true;

    [SubscribeLocalEvent]
    private void OnCanDropDrip(Entity<MedicalDripComponent> ent, ref CanDropDraggedEvent args)
    {
        if (args.Handled || !HasComp<BloodstreamComponent>(args.Target))
            return;

        args.Handled = true;
        args.CanDrop = ent.Comp.ConnectedPatient == null;
    }

    [SubscribeLocalEvent]
    private void OnDripGetAlternativeVerbs(
        Entity<MedicalDripComponent> ent,
        ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || ent.Comp.ConnectedPatient == null ||
            !_interaction.InRangeUnobstructed(args.User, ent.Owner))
        {
            return;
        }

        var user = args.User;
        var drip = ent.Owner;
        args.Verbs.Add(new AlternativeVerb
        {
            Act = () =>
            {
                var ev = new MedicalDripDisconnectEvent(user);
                RaiseLocalEvent(drip, ref ev);
            },
            Text = Loc.GetString("medical-drip-disconnect-verb", ("drip", Identity.Entity(drip, EntityManager))),
            Priority = 1,
        });
    }
}

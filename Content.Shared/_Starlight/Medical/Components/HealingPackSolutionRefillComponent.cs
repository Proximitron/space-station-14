using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Starlight.Medical.Components;

[RegisterComponent, NetworkedComponent]
public sealed partial class HealingPackSolutionRefillComponent : Component
{
    [DataField(required: true)]
    public ProtoId<ReagentPrototype> Reagent = default!;

    [DataField]
    public FixedPoint2 Amount = FixedPoint2.New(15);
}

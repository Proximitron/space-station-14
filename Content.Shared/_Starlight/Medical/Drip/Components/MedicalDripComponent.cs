using Robust.Shared.GameStates;

namespace Content.Shared._Starlight.Medical.Drip.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MedicalDripComponent : Component
{
    public const string ReagentContainerSlotId = "medical-drip-container";

    [AutoNetworkedField]
    public EntityUid? ConnectedPatient;
}

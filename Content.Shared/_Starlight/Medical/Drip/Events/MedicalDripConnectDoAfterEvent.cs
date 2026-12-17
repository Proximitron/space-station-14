using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared._Starlight.Medical.Drip.Events;

[Serializable, NetSerializable]
public sealed partial class MedicalDripConnectDoAfterEvent : DoAfterEvent
{
    public override DoAfterEvent Clone() => this;
}

using Robust.Shared.Serialization;

namespace Content.Shared._Starlight.Medical.Drip;

[Serializable, NetSerializable]
public enum MedicalDripVisuals : byte
{
    BagPresent,
    Connected,
}

public enum MedicalDripVisualLayers : byte
{
    Bag,
    Hooked,
}

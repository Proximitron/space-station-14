namespace Content.Shared._Starlight.Medical.Drip.Events;

[ByRefEvent]
public record struct MedicalDripDisconnectEvent(EntityUid User);

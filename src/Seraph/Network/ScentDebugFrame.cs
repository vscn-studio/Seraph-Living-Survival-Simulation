using ProtoBuf;

namespace Seraph.Network;

[ProtoContract]
public sealed class ScentDebugFrame
{
    [ProtoMember(1)] public int Dimension { get; set; }
    [ProtoMember(2)] public ScentMarker[] Markers { get; set; } = [];
    [ProtoMember(3)] public string Status { get; set; } = "";
}

[ProtoContract]
public sealed class ScentMarker
{
    [ProtoMember(1)] public double X { get; set; }
    [ProtoMember(2)] public double Y { get; set; }
    [ProtoMember(3)] public double Z { get; set; }
    [ProtoMember(4)] public string Detail { get; set; } = "";
    [ProtoMember(5)] public int Color { get; set; }
    [ProtoMember(6)] public long AnimalId { get; set; }
    [ProtoMember(7)] public int Previous { get; set; }
    [ProtoMember(8)] public double Range { get; set; }
    [ProtoMember(9)] public double WindX { get; set; }
    [ProtoMember(10)] public double WindZ { get; set; }
    [ProtoMember(11)] public bool Self { get; set; }
    // Source kind is carried explicitly so the client can keep trail geometry
    // visible even when a frame contains only one node and no segment link.
    [ProtoMember(12)] public string Kind { get; set; } = "";
    // Direction and half-angle are used by the administrator-only perception
    // overlay. They remain optional so older clients can still read frames.
    [ProtoMember(13)] public double DirectionX { get; set; }
    [ProtoMember(14)] public double DirectionZ { get; set; }
    [ProtoMember(15)] public double HalfAngle { get; set; }
    [ProtoMember(16)] public double EndX { get; set; }
    [ProtoMember(17)] public double EndY { get; set; }
    [ProtoMember(18)] public double EndZ { get; set; }
    [ProtoMember(19)] public bool Blocked { get; set; }
    [ProtoMember(20)] public long TargetId { get; set; }
}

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
}

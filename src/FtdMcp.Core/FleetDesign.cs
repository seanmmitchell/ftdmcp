using System.Runtime.Serialization;

namespace FtdMcp.Core;

// Dimensions are metres. X=0 is the centreline, Z=0 the stern, Y=0 the weather deck.
[DataContract]
public sealed class FleetDesign
{
    [DataMember(Name = "id")]
    public string Id { get; set; } = "";
    [DataMember(Name = "name")]
    public string Name { get; set; } = "";
    [DataMember(Name = "style")]
    public string Style { get; set; } = "";
    [DataMember(Name = "class")]
    public string Class { get; set; } = "";
    internal bool IsSubmarine => Class == "submarine";
    [DataMember(Name = "length")]
    public int Length { get; set; }
    [DataMember(Name = "beam")]
    public int Beam { get; set; }
    [DataMember(Name = "depth")]
    public int Depth { get; set; }
    [DataMember(Name = "material")]
    public string Material { get; set; } = "alloy";
    [DataMember(Name = "widths")]
    public double[] Widths { get; set; } = Array.Empty<double>();
    [DataMember(Name = "bridge")]
    public int Bridge { get; set; }
    [DataMember(Name = "bridgeLength")]
    public int BridgeLength { get; set; }
    [DataMember(Name = "bridgeWidth")]
    public int BridgeWidth { get; set; }
    [DataMember(Name = "bridgeHeight")]
    public int BridgeHeight { get; set; }
    [DataMember(Name = "mounts")]
    public FleetMount[] Mounts { get; set; } = Array.Empty<FleetMount>();
    [DataMember(Name = "role")]
    public string Role { get; set; } = "";
    [DataMember(Name = "notes")]
    public string Notes { get; set; } = "";

    internal FleetDesign Copy()
    {
        var copy = (FleetDesign)MemberwiseClone();
        copy.Widths = Widths.ToArray();
        copy.Mounts = Mounts.Select(m => new FleetMount { Z = m.Z, Diameter = m.Diameter }).ToArray();
        return copy;
    }
}

[DataContract]
public sealed class FleetMount
{
    [DataMember(Name = "z")]
    public int Z { get; set; }
    [DataMember(Name = "diameter")]
    public int Diameter { get; set; }
}

public readonly struct FleetBlock(int x, int y, int z, int length, Guid item, int rotation = 0)
{
    public int X { get; } = x;
    public int Y { get; } = y;
    public int Z { get; } = z;
    public int Length { get; } = length;
    public Guid Item { get; } = item;
    public int Rotation { get; } = rotation; // Structural beams use identity and extend toward +Z.

    public IEnumerable<(int X, int Y, int Z)> Cells()
    {
        var delta = Fairing.IsSlope(Item) ? Fairing.Axes(Rotation).Forward : (X: 0, Y: 0, Z: 1);
        for (int i = 0; i < Length; ++i) yield return (X + i * delta.X, Y + i * delta.Y, Z + i * delta.Z);
        if (Item == Propulsion.Rudder) yield return (X,Y - 1,Z);
    }
}

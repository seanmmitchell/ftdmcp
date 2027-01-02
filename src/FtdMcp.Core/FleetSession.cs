namespace FtdMcp.Core;

public sealed class ShipOrder
{
    public ShipRequirements? Requirements { get; set; }
    public string DesignId { get; set; } = "";
    public string? ShipId { get; set; }
    public string? FileId { get; set; }
    public string? Name { get; set; }
    public int Length { get; set; }
    public int Beam { get; set; }

    public static string ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 40 ||
            name.Any(c => !char.IsLetterOrDigit(c) && " -_".IndexOf(c) < 0))
            throw new ArgumentException("Use up to 40 letters, numbers, spaces, hyphens or underscores for the ship name.");
        return name.Trim();
    }
}

// The ship the player is working on, chosen the way FtD's own save screen chooses it.
public sealed class CurrentShip
{
    public string ShipId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed partial class Reply { public CurrentShip? CurrentShip { get; set; } }

public sealed class ShipReading
{
    public string? FileId { get; set; }
    public string ShipId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Selected { get; set; }
    public int Blocks { get; set; }
    public string? Status { get; set; }
    public int[]? Min { get; set; }
    public int[]? Max { get; set; }
    public double? RollDegrees { get; set; }
    public double? PitchDegrees { get; set; }
    public double? SpeedMps { get; set; }
    public double? MaxPower { get; set; }
    public double? Materials { get; set; }
    public int? Engines { get; set; }
    public int? Propulsion { get; set; }
    public int? TrialSamples { get; set; }
    public string? Advice { get; set; }

    public static Reply Page(IEnumerable<ShipReading> ships, int offset, string? query = null)
    {
        const int pageSize = 6;
        if (offset < 0) return Reply.Fail("Offset cannot be negative.");
        if (!string.IsNullOrWhiteSpace(query))
            ships = ships.Where(s => s.Name.IndexOf(query.Trim(),StringComparison.OrdinalIgnoreCase) >= 0);
        var page = ships.Skip(offset).Take(pageSize + 1).ToArray();
        var result = Reply.Success("Use the ship ID to target a particular copy.");
        result.Ships = page.Take(pageSize).ToArray();
        if (page.Length > pageSize) result.NextOffset = offset + pageSize;
        return result;
    }
}

// Axis-aligned in the preview's camera frame, including projected bounds of rotated live ships.
public readonly struct Berth(float across, float ahead, float halfLength, float halfBeam)
{
    public float Across { get; } = across;
    public float Ahead { get; } = ahead;
    public float HalfLength { get; } = halfLength;
    public float HalfBeam { get; } = halfBeam;
    public bool Overlaps(Berth other) => Math.Abs(Across-other.Across) < HalfLength+other.HalfLength+8f &&
                                        Math.Abs(Ahead-other.Ahead) < HalfBeam+other.HalfBeam+8f;
    public static Berth Find(IReadOnlyList<Berth> occupied, float near, float length, float beam)
    {
        float distance = near;
        for (int i = 0; i <= occupied.Count && distance <= near+600; i++)
        {
            var candidate = new Berth(0,distance,length/2,beam/2);
            foreach (var obstacle in occupied)
                if (candidate.Overlaps(obstacle))
                    distance = Math.Max(distance,obstacle.Ahead + obstacle.HalfBeam + beam/2 + 15f);
            if (candidate.Ahead == distance) return candidate;
        }
        throw new ArgumentException("No room ahead. Face a clearer stretch of water.");
    }
}

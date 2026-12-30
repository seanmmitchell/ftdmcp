using FtdMcp.Core;

internal static class FleetChecks
{
    private static readonly Guid Pump = new("8331c71c-5725-472d-ad2e-65e4110982b7");
    private static readonly (int x, int y, int z)[] Faces =
        [(1,0,0), (-1,0,0), (0,1,0), (0,-1,0), (0,0,1), (0,0,-1)];

    public static void Verify(FleetDesign[] designs)
    {
        var expected = from style in new[] { "sleek", "armored", "fast" }
                       from type in new[] { "corvette", "frigate", "destroyer", "cruiser", "battleship" }
                       select $"{style}-{type}";
        if (designs.Length != 15 || !expected.ToHashSet().SetEquals(designs.Select(d => d.Id)))
            throw new Exception("Expected one hull of each class and style.");
        foreach (var d in designs)
        {
            var blocks = FleetBuilder.Blocks(d);
            CheckHull(d, blocks);
            var larger = FleetBuilder.Resize(d, d.Length + 10, d.Beam + 2);
            CheckHull(larger, FleetBuilder.Blocks(larger));
            if (!blocks.SequenceEqual(FleetBuilder.Blocks(d)))
                throw new Exception($"Resizing changed source geometry for {d.Id}.");
        }
    }

    private static void CheckHull(FleetDesign d, List<FleetBlock> blocks)
    {
        void Require(bool ok, string reason)
        {
            if (!ok) throw new Exception($"{d.Id}, {d.Length} x {d.Beam}: {reason}");
        }
        var occupied = new Dictionary<(int x, int y, int z), Guid>();
        foreach (var b in blocks)
        {
            Require(b.Length is >= 1 and <= 4 && b.Item != Guid.Empty && b.Rotation == 0, "invalid beam");
            for (int i = 0; i < b.Length; i++)
                Require(occupied.TryAdd((b.X, b.Y, b.Z + i), b.Item), "overlap");
        }
        Require(occupied.Keys.Min(p => p.x) == -d.Beam/2 && occupied.Keys.Max(p => p.x) == d.Beam/2 &&
                occupied.Keys.Min(p => p.z) == 0 && occupied.Keys.Max(p => p.z) == d.Length-1 &&
                occupied.Keys.Min(p => p.y) == -d.Depth, "hull outside declared envelope");
        foreach (var (x, y, z) in occupied.Keys)
            Require(occupied.GetValueOrDefault((-x, y, z)) == occupied[(x, y, z)], "asymmetric hull");
        foreach (var mount in d.Mounts)
        {
            int r = mount.Diameter / 2;
            for (int z = mount.Z - r; z <= mount.Z + r; z++)
            for (int x = -r; x <= r; x++)
                Require(occupied.ContainsKey((x, 0, z)) && !occupied.ContainsKey((x, 1, z)), "blocked pad");
        }
        var pump = blocks.Single(b => b.Item == Pump);
        Require(occupied.ContainsKey((pump.X, pump.Y-1, pump.Z)), "unsupported pump");
        // Regression for excessive roll in the original Mistral. FtD 4.4.5 mass per cell, including beams.
        // Only a weight-distribution check. The game determines trim, waves and pump effectiveness.
        var belowDeck = FtdMcp.Host.ShipChecks.MassCenterDepth(blocks);
        Require(belowDeck >= d.Depth * (d.Style == "armored" ? .36 : .43), $"top-heavy, mass centre {belowDeck:0.00} m under deck");
        // The pump itself is never required for structural continuity. Treat it as air for the leak check.
        occupied.Remove((pump.X,pump.Y,pump.Z));
        int Flood((int x, int y, int z) start, bool solid)
        {
            var seen = new HashSet<(int, int, int)> { start };
            var queue = new Queue<(int, int, int)>();
            queue.Enqueue(start);
            while (queue.TryDequeue(out var current))
            {
                var (x,y,z) = current;
                if (!solid)
                    Require(Math.Abs(x) <= d.Beam/2 && y < 0 && y >= -d.Depth && z >= 0 && z < d.Length, "hull leak");
                foreach (var (dx,dy,dz) in Faces)
                {
                    var neighbor = (x+dx,y+dy,z+dz);
                    if (occupied.ContainsKey(neighbor) == solid && seen.Add(neighbor)) queue.Enqueue(neighbor);
                }
            }
            return seen.Count;
        }
        Require(Flood(occupied.Keys.First(), true) == occupied.Count, "disconnected block");
        Require(Flood((pump.X,pump.Y,pump.Z), false) > d.Length, "no usable cavity");
    }
}

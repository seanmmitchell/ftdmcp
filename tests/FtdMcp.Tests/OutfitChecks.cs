using FtdMcp.Core;
using Cell = (int x, int y, int z);

public static class OutfitChecks
{
    private static readonly Guid Pump = new("8331c71c-5725-472d-ad2e-65e4110982b7");
    private static readonly Cell[] Faces = [(1,0,0),(-1,0,0),(0,1,0),(0,-1,0),(0,0,1),(0,0,-1)];

    public static void Verify(FleetDesign[] designs)
    {
        foreach (var design in designs)
        {
            Check(design);
            Check(FleetBuilder.Resize(design, design.Length + 10, design.Beam + 2));
            if (design.Class == "submarine")
                Check(FleetBuilder.Resize(design, design.Length - 10, design.Beam - 2));
        }
        // The tapered deck can be narrower than the nominal beam alongside the bridge.
        foreach (int length in new[] { 35,48,51,61,70,71 })
            Check(FleetBuilder.Resize(Catalog.Find("armored-frigate"),length,7));
        foreach (int length in new[] { 69,70,79,89 })
            Check(FleetBuilder.Resize(Catalog.Find("sleek-destroyer"),length,7));
        foreach (int length in new[] { 99,109,119 })
            Check(FleetBuilder.Resize(Catalog.Find("sleek-cruiser"),length,7));
    }

    private static void Check(FleetDesign d)
    {
        void Require(bool ok, string reason)
        {
            if (!ok) throw new Exception($"{d.Id} {d.Length}×{d.Beam}: {reason}");
        }

        var blocks = Outfit.Build(d);
        var map = new Dictionary<Cell, FleetBlock>();
        void Add(Cell c, FleetBlock b)
        {
            if (!map.TryAdd(c,b)) Require(false, $"overlap at {c} between {b.Item} and {map[c].Item}");
        }
        foreach (var b in blocks)
        {
            Require(b.Length is >= 1 and <= 4 && b.Item != Guid.Empty, "invalid block");
            Require(b.Length == 1 || b.Rotation == 0 || Fairing.IsSlope(b.Item), "unexpected beam orientation");
            foreach (var p in b.Cells()) Add(p, b);
        }
        var slopes = blocks.Where(b => Fairing.IsSlope(b.Item)).ToArray();
        Require(slopes.Any(b => b.Rotation == 16 && b.Y == 0) && slopes.Any(b => b.Rotation == 18 && b.Y == 0),
            "missing mirrored bow tapers");
        Require(slopes.Any(b => b.Rotation is 5 or 13), "missing bilge curves");
        foreach (var b in slopes)
        {
            var u = Fairing.Axes(b.Rotation).Up;
            Require(b.Y <= 0 && Fairing.IsMetal(b.Item) == (d.Material == "metal"), "incorrect slope plating");
            foreach (var (x,y,z) in b.Cells())
            {
                Require(z >= 0 && z < d.Length && Math.Abs(x) <= d.Beam/2 && y >= -d.Depth, "slope outside hull limits");
                Require(map.TryGetValue((x-u.X,y-u.Y,z-u.Z),out var backing) && !Fairing.IsSlope(backing.Item), "unsupported slope");
                Require(map.TryGetValue((-x,y,z),out var mirror) && mirror.Item == b.Item, "unpaired fairing");
            }
        }
        Guid At(int x, int y, int z) => map.GetValueOrDefault((x,y,z)).Item;
        FleetBlock Single(Guid item)
        {
            var matches = blocks.Where(b => b.Item == item).ToArray();
            Require(matches.Length == 1, $"expected one {item} but found {matches.Length}");
            return matches[0];
        }

        // Check attachment and wash along each drive's native axis.
        bool submarine = d.Class == "submarine";
        var rudder = Single(Propulsion.Rudder);
        int rudderY = submarine ? -d.Depth/2 : 1-d.Depth;
        Require(rudder.X == 0 && rudder.Y == rudderY && rudder.Rotation == 0, "rudder misaligned");
        var props = blocks.Where(b => b.Item == Propulsion.Propeller).ToArray();
        Require(props.Length == Propulsion.PropellerCount(d), "unexpected propeller count");
        if (submarine)
        {
            var vertical = props.Where(b => b.Rotation == 8).ToArray();
            Require(props.Length == 6 && vertical.Length == 4 && vertical.Count(b => b.Z < d.Length/2) == 2 &&
                vertical.Count(b => b.Z > d.Length/2) == 2, "expected two stern screws and two pairs of depth drives");
        }
        foreach (var b in props.Append(rudder))
        {
            Require(At(-b.X,b.Y,b.Z) == b.Item, "asymmetric propellers");
            if (submarine && b.Rotation == 8)
            {
                Require(b.X != 0 && map[(-b.X,b.Y,b.Z)].Rotation == 8 && b.Y >= -d.Depth, "misaligned depth drive");
                Require(At(b.X,b.Y+1,b.Z) != Guid.Empty, "unsupported depth drive");
                for (int i = 1; i <= 8; i++) Require(At(b.X,b.Y-i,b.Z) == Guid.Empty, "vertical wash obstructed");
                continue;
            }
            Require(b.Rotation == 0 && b.Y >= rudderY-1 && b.Y <= rudderY, "misaligned stern propulsion");
            Require(At(b.X,b.Y,b.Z+1) != Guid.Empty, "missing forward support");
            for (int i = 1; i <= 8; i++) Require(At(b.X,b.Y,b.Z-i) == Guid.Empty, "aft wash obstructed");
        }

        // A sealed volume check uses air at the pump and through the entire ladder, but a closed hatch.
        var pump = Single(Pump);
        bool Solid(Cell cell) => map.TryGetValue(cell, out var b) && b.Item != Outfit.Ladder && b.Item != Pump;
        HashSet<Cell> Flood(Cell start, bool air)
        {
            var visited = new HashSet<Cell> { start };
            var queue = new Queue<Cell>();
            queue.Enqueue(start);
            while (queue.TryDequeue(out var pos))
            {
                if (air && (Math.Abs(pos.x) > d.Beam / 2 || pos.y < -d.Depth || pos.y >= 0 || pos.z < 0 || pos.z >= d.Length))
                    Require(false, $"hull leak near {pos}");
                foreach (var (dx,dy,dz) in Faces)
                {
                    Cell next = (pos.x+dx,pos.y+dy,pos.z+dz);
                    if ((air ? !Solid(next) : map.ContainsKey(next)) && visited.Add(next)) queue.Enqueue(next);
                }
            }
            return visited;
        }
        Require(Flood(map.Keys.First(), false).Count == map.Count, "disconnected equipment or hull");
        var cavity = Flood((pump.X,pump.Y,pump.Z), true);
        Require(cavity.Count > d.Length, "air pump has no usable compartment");

        var hatch = Single(Outfit.Hatch);
        Require(hatch.Rotation == 8 && hatch.X == 0 && hatch.Y == 0, "hatch orientation");
        var generators = blocks.Where(b => b.Item == Outfit.Generator).OrderBy(b => b.X).ToArray();
        Require(generators.Length == 2, "expected two engines");
        int floor = generators[0].Y - 1;
        Require(generators[0].X == -generators[1].X && generators[1].X is 1 or 2, "engine spacing");
        foreach (var g in generators)
        {
            Require(g.Y == floor + 1 && g.Z == hatch.Z - 4, "engine bay offset");
            Require(At(g.X,g.Y,g.Z-1) == Outfit.Fuel, "missing fuel storage");
            Require(At(g.X,g.Y,g.Z+1) == Outfit.Cylinder && map[(g.X,g.Y,g.Z+1)].Rotation == 4, "cylinder alignment");
            Require(At(g.X,g.Y+1,g.Z+1) == Outfit.Injector && map[(g.X,g.Y+1,g.Z+1)].Rotation == 2, "injector alignment");
            for (int y = g.Y; y <= g.Y + 1; y++)
                Require(At(g.X,y,g.Z+2) == Outfit.Radiator && map[(g.X,y,g.Z+2)].Rotation == 0, "radiator alignment");
        }
        Require(floor <= -3 && Solid((0,floor,hatch.Z)), "missing ladder landing");
        Require(cavity.Contains((0,floor+1,hatch.Z-4)), "engines isolated from pump compartment");
        for (int y = floor+1; y < 0; y++)
        {
            Require(At(0,y,hatch.Z) == Outfit.Ladder, "missing ladder rung");
            Require(Solid((0,y,hatch.Z+1)), "unsupported ladder");
        }
        for (int z = hatch.Z-5; z < hatch.Z; z++)
        {
            Require(Solid((0,floor,z)), "gap in engine room floor");
            Require(At(0,floor+1,z) == Guid.Empty && At(0,floor+2,z) == Guid.Empty, "engine aisle obstructed");
        }

        var seat = Single(Outfit.Chair);
        var controls = Single(Outfit.Controller);
        Require(seat.Rotation == 0 && seat.X == 0 && seat.Y == 1, "helm orientation");
        Require(controls.X == seat.X && controls.Y == seat.Y && controls.Z == seat.Z+1, "controls not in front of helm");
        Require(Solid((controls.X,controls.Y-1,controls.Z)), "missing controller support");
        Require(Solid((0,0,seat.Z)) && At(0,2,seat.Z) == Guid.Empty, "missing seat support or headroom");
        int aft = d.Bridge - d.BridgeLength / 2;
        bool Walkable(int x, int z) => Solid((x,0,z)) && At(x,1,z) == Guid.Empty && At(x,2,z) == Guid.Empty;
        for (int z = aft - 1; z < seat.Z; z++)
        {
            Require(Walkable(0,z), "helm entrance or aft exit blocked");
        }
        // Reach the closed hatch via the deck and either side passage from the aft doorway.
        Require(Walkable(hatch.X,hatch.Z), "hatch has no headroom");
        var walk = new Queue<(int x,int z)>();
        var reached = new HashSet<(int x,int z)> { (0,aft-1) };
        walk.Enqueue((0,aft-1));
        while (walk.TryDequeue(out var p))
            foreach (var (dx,dy,dz) in Faces)
                if (dy == 0 && Walkable(p.x+dx,p.z+dz) && reached.Add((p.x+dx,p.z+dz)))
                    walk.Enqueue((p.x+dx,p.z+dz));
        Require(reached.Contains((hatch.X,hatch.Z)), "no deck route between helm and machinery hatch");
    }
}

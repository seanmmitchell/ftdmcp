using System.Text.Json;
using FtdMcp.Core;

namespace FtdMcp.Host;

public static class ShipChecks
{
    public static string Review(string designId, int length, int beam, ShipRequirements? requirements)
    {
        try
        {
            var draft = new ShipDraft(designId, length, beam);
            requirements?.Check(draft);
            var d = draft.Design;
            var depth = MassCenterDepth(draft.Blocks);
            var engines = draft.Blocks.Where(b => b.Item == Outfit.Generator).ToArray();
            var props = draft.Blocks.Count(b => b.Item == Propulsion.Propeller);
            return JsonSerializer.Serialize(new
            {
                Ok = true, d.Id, d.Name, d.Length, d.Beam, d.Depth, d.Mounts,
                Blocks = draft.Blocks.Count, AirPumps = draft.Blocks.Count(b => b.Item == ShipRequirements.Pump),
                HullSlopes = draft.Blocks.Count(b => Fairing.IsSlope(b.Item)),
                OverallLength = d.Length - Math.Min(0, draft.Blocks.Min(b => b.Z)),
                Engines = engines.Length, FuelBoxes = draft.Blocks.Count(b => b.Item == Outfit.Fuel),
                Propellers = props, EstimatedPropellerPowerAtFullDrive = props * Propulsion.PowerPerPropeller,
                HelmStation = draft.Blocks.Single(b => b.Item == Outfit.Chair).Z,
                MachineryHatchStation = draft.Blocks.Single(b => b.Item == Outfit.Hatch).Z,
                EngineRoomFloor = engines[0].Y - 1,
                EstimatedMassCenterBelowDeckMeters = Math.Round(depth, 2),
                Requirements = requirements,
                Guidance = d.Class == "submarine"
                    ? "Two stern screws and four vertical propellers. Review the submarine profile with configure_vehicle, trim the pump and test diving and surfacing in Designer. No automatic depth hold."
                    : "Test roll and trim in Designer after fitting equipment. For excessive roll, move heavy components lower and keep port and starboard loads balanced. Check flooding before adding pumps."
            });
        }
        catch (ArgumentException e) { return JsonSerializer.Serialize(Reply.Fail(e.Message)); }
    }

    public static double MassCenterDepth(IReadOnlyList<FleetBlock> blocks)
    {
        double total = 0, moment = 0;
        foreach (var b in blocks)
        {
            double y = b.Y, mass;
            if (Fairing.IsSlope(b.Item))
            {
                var (f,u) = Fairing.Axes(b.Rotation);
                y += f.Y * (b.Length / 3d - .5) - u.Y / 6d;
                mass = (Fairing.IsMetal(b.Item) ? .4 : .05) * .5 * b.Length;
            }
            else
            {
                mass = Weights[b.Item] * b.Length;
                if (b.Item == Propulsion.Rudder) y -= .5;
            }
            total += mass;
            moment -= y * mass;
        }
        return moment / total;
    }

    // Per-cell weights from the installed 4.4.5 structural items. A beam spans Length cells.
    private static readonly Dictionary<Guid, double> Weights = LoadWeights();
    private static Dictionary<Guid, double> LoadWeights()
    {
        var table = new Dictionary<Guid, double>
        {
            [Propulsion.Propeller] = .3, [Propulsion.Rudder] = .5,
            [Outfit.Ladder] = .03, [Outfit.Hatch] = .05, [Outfit.Controller] = .2,
            [Outfit.Chair] = .05, [Outfit.Generator] = .3, [Outfit.Cylinder] = .3,
            [Outfit.Injector] = .3, [Outfit.Radiator] = .8, [Outfit.Fuel] = .45,
            [ShipRequirements.Pump] = .1, [new("2d519ca8-1f12-4a8e-9340-aa6648b5e799")] = .1,
            [new("6c0bab88-aa88-4825-9cf5-55df36aa12b8")] = .2
        };
        foreach (var (material, weight) in new[] { ("wood", .1), ("metal", .4), ("alloy", .05) })
            for (int n = 1; n <= 4; n++) table[new Deck(n,1,material).Blocks().Single().Item] = weight;
        foreach (var id in new[] { "e71e6f97-fbe8-4bf5-9645-d15179ba0c17", "d5e50322-fbc0-4e09-bfab-050f431146a9",
                                   "19ee2ba3-9443-4a44-97fd-bad9b1443895", "f5d2db25-114e-473a-8313-96831ccd011e" })
            table[new Guid(id)] = 2;
        return table;
    }
}

namespace FtdMcp.Core;

// A brief is scoped to one live ship. Only explicit player saves carry it across sessions.
public sealed partial class Request
{
    public DesignBrief? Brief { get; set; }
    public bool ConfirmSnapshot { get; set; }
    public string? SnapshotId { get; set; }
}

public sealed partial class Reply
{
    public DesignBrief? ActiveBrief { get; set; }
    public string[]? EngineeringWarnings { get; set; }
}

public sealed class DesignBrief
{
    public DriveTarget[] LockedDrives { get; set; } = Array.Empty<DriveTarget>();
    public string? VehicleProfile { get; set; }
    public string? VesselClass { get; set; }
    public bool RoundedHull { get; set; }
    public bool Walkable { get; set; }
    public bool PreserveSymmetry { get; set; }
    public bool ProtectedMainframe { get; set; }
    public double? TargetFreeboard { get; set; }
    public double? MinimumPowerReservePercent { get; set; }
    public int? RepairBots { get; set; }
    public int? PrimaryWeaponSlot { get; set; }
    public int DeckY { get; set; }
    public int[][] ClearCells { get; set; } = Array.Empty<int[]>();
    public ShipRequirements? Limits { get; set; }

    public void Validate()
    {
        if (LockedDrives==null || LockedDrives.Length>256) throw new ArgumentException("Use up to 256 locked drive roots.");
        foreach (var target in LockedDrives) (target??throw new ArgumentException("Missing locked drive.")).Validate();
        if (VehicleProfile!=null) VehicleProfiles.Get(VehicleProfile);
        foreach (var s in new[]{VehicleProfile,VesselClass})
            if (s!=null && (s.Length>48 || s.Any(char.IsControl))) throw new ArgumentException("Use short vehicle profile and class names.");
        if (!(MinimumPowerReservePercent is null or >=0 and <=100) ||
            !(TargetFreeboard is null or >=-1000 and <=1000) ||
            DeckY is <-4096 or >4096 || RepairBots is <0 or >200000 || PrimaryWeaponSlot is <1 or >4)
            throw new ArgumentException("Check reserve percent, target freeboard, deck height, repair count and weapon slot (1–4).");
        if (Limits?.FixedLength<1 || Limits?.FixedBeam<1 || Limits?.MaxPumps<0 || Limits?.MinPadDiameter!=null)
            throw new ArgumentException("Live limits support positive overall length and beam, and a nonnegative pump limit. Pad sizing is preset-only.");
        if (ClearCells==null || ClearCells.Length>256 ||
            ClearCells.Any(c=>c==null || c.Length!=3 || c.Any(v=>v is <-4096 or >4096)))
            throw new ArgumentException("Supply up to 256 valid main-grid passage cells.");
    }

    public bool Obstructs(EditOp op,int[][] footprint) =>
        op.IsMainGrid() && op.Action is "place" or "replace" or "prefab" &&
        ClearCells.Length>0 && footprint.Any(p=>ClearCells.Any(c=>c.SequenceEqual(p)));

    public IEnumerable<string> Review(IEnumerable<EditOp> edits)
    {
        var ops=edits.Where(o=>o!=null && o.Cell?.Length==3).ToArray();
        if (PreserveSymmetry)
        {
            var anchors=ops.Where(o=>o.IsMainGrid() && o.Action!="configure" && o.Cell[0]!=0)
                .Select(o=>(o.Action,x:o.Cell[0],y:o.Cell[1],z:o.Cell[2])).ToHashSet();
            if (anchors.Any(a=>!anchors.Contains((a.Action,-a.x,a.y,a.z))))
                yield return "Unpaired main-grid anchors. Inspect asymmetric footprints with inspect_geometry or use mirror_edit.";
        }
        if (RoundedHull && ops.Any(o=>o.Action!="configure")) yield return "Check exposed transitions with inspect_geometry before accepting the finish.";
        if (Walkable && ops.Any(o=>o.Action!="configure")) yield return "Review headroom and access routes. Only explicit clearCells are enforced.";
        if (ProtectedMainframe && ops.Any(o=>o.Action is "remove" or "replace")) yield return "Recheck mainframe coverage after removing or replacing blocks.";
        if (TargetFreeboard.HasValue && ops.Any(o=>o.Action!="configure")) yield return "Recheck freeboard after the mass change with commission_ship.";
        if (PrimaryWeaponSlot is int slot && ops.Any(o=>o.Settings!=null &&
            o.Settings.TryGetValue("weaponSlotMask",out var value) && int.TryParse(value,out var mask) && (mask&(1<<slot))==0))
            yield return $"A weapon will not respond to the preferred slot {slot}.";
    }
}

public static class EngineeringPolicy
{
    public static string Condition(bool present,bool alive,double health,double maximum,bool knownRemoval)
    {
        if (!present) return knownRemoval ? "edited_out" : "missing_unknown";
        return !alive ? "destroyed" : health+.001<maximum ? "damaged" : "intact";
    }

    public static string[] Changes(Dictionary<string,string>? before,Dictionary<string,string> current) =>
        current.Where(p=>before==null || !before.TryGetValue(p.Key,out var old) || p.Value!=old)
            .Select(p=>p.Key).Concat(before?.Keys.Where(k=>!current.ContainsKey(k)) ?? Array.Empty<string>()).ToArray();

}

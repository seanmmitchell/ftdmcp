using System.Globalization;
using System.Runtime.Serialization.Json;

namespace FtdMcp.Core;

// Store positions relative to the lower corner of the capture. No live IDs, file paths or edit rights.
public sealed class AssemblyPiece
{
    public Guid Item { get; set; }
    public int[] Cell { get; set; } = Array.Empty<int>();
    public int Rotation { get; set; }
    public int Color { get; set; }
    public Dictionary<string,string> Settings { get; set; } = new();

    public void Validate()
    {
        if (Item == Guid.Empty || Rotation is <0 or >23 || Color is <0 or >31 ||
            VesselPlans.Cell(Cell).Any(n=>n < -4096 || n > 4096) ||
            Settings==null || Settings.Count>32 || Settings.Any(kv=>string.IsNullOrWhiteSpace(kv.Key) ||
                kv.Key.Length>64 || kv.Value==null || kv.Value.Length>256 ||
                kv.Key is "newShellName" or "shellModules" or "ownerCell" or "missileRecipe" or "shellIndex"))
            throw new ArgumentException("Invalid assembly block, orientation, colour or nonportable configuration.");
    }

    public AssemblyPiece At(int[] cell) => new()
    {
        Cell=cell, Item=Item, Rotation=Rotation, Color=Color, Settings=new Dictionary<string,string>(Settings)
    };
}

public static class AssemblyPlan
{
    public const int Limit=80;
    public static int[] Translate(int[] cell,int[] origin,int[] target)
    {
        VesselPlans.Cell(cell);
        VesselPlans.Cell(origin);
        VesselPlans.Cell(target);
        return new[]{cell[0]-origin[0]+target[0],cell[1]-origin[1]+target[1],cell[2]-origin[2]+target[2]};
    }

    public static int TwicePlane(double plane)
    {
        if (double.IsNaN(plane) || Math.Abs(plane)>4096 || plane*2!=Math.Round(plane*2))
            throw new ArgumentException("Choose a whole or half-metre mirror plane within ±4096.");
        return (int)(2*plane);
    }

    // Mirror manual drive coefficients relative to the construct's port/starboard axis.
    public static void MirrorSettings(Dictionary<string,string> settings)
    {
        foreach (var key in new[]{"idleAzimuth","yawScale","rollScale","rightScale"})
            if (settings.TryGetValue(key,out var value))
            {
                if (!float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float v) ||
                    float.IsInfinity(v) || float.IsNaN(v))
                    throw new ArgumentException("Invalid mirrored control value for "+key+".");
                settings[key]=(-v).ToString("R",CultureInfo.InvariantCulture);
            }
        if (settings.TryGetValue("preferredSide",out var side))
            settings["preferredSide"]=side=="Left" ? "Right" : side=="Right" ? "Left" : side;
    }

    // Input order is support-first. Explicitly chain steps so prioritisation or a skipped configuration
    // cannot delete the working original before every part at the new position has been verified.
    public static EditOp[] Steps(string grid,AssemblyPiece[] build,EditOp[] remove,bool clearFirst)
    {
        if (build.Length is <1 or >Limit || remove.Length>Limit)
            throw new ArgumentException($"Choose between 1 and {Limit} blocks in each assembly.");
        var result=new List<EditOp>();
        string[] After() => result.Count==0 ? Array.Empty<string>() : new[]{result[result.Count-1].Key};
        void Remove()
        {
            foreach (var op in remove)
            {
                if (op.Action!="remove" || string.IsNullOrEmpty(op.ExpectedBlock))
                    throw new ArgumentException("Assembly removals must be bound to an inspected live block.");
                result.Add(new EditOp { Key="clear-"+result.Count, Action="remove", Grid=grid, Block=op.Block,
                    Cell=(int[])op.Cell.Clone(), ExpectedBlock=op.ExpectedBlock, DependsOn=After() });
            }
        }
        if (clearFirst) Remove();
        foreach (var piece in build)
        {
            piece.Validate();
            string id="fit-"+result.Count;
            result.Add(new EditOp { Key=id, Grid=grid, Cell=(int[])piece.Cell.Clone(), Block=piece.Item.ToString(),
                Color=piece.Color, Rotation=piece.Rotation, DependsOn=After() });
            if (piece.Settings.Count>0)
                result.Add(new EditOp { Key="tune-"+result.Count, Action="configure", Grid=grid,
                    Cell=(int[])piece.Cell.Clone(), Block=piece.Item.ToString(),
                    Settings=new Dictionary<string,string>(piece.Settings), DependsOn=new[]{id} });
        }
        if (!clearFirst) Remove();
        return result.ToArray();
    }
}

public static class AssemblyLibrary
{
    private const string Ext=".ftdassembly";
    private const int MaxBytes=131072;

    private static string DirectoryPath(string root,bool create)
    {
        var path=Path.Combine(root,"assemblies");
        if (create) Directory.CreateDirectory(path);
        if (Directory.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new ArgumentException("The assembly directory is redirected.");
        return path;
    }

    private static string FilePath(string root,string name,bool create)
    {
        name=CombatRules.BlueprintName(name);
        return Path.Combine(DirectoryPath(root,create),name+Ext);
    }

    public static string[] Names(string root)
    {
        var folder=DirectoryPath(root,false);
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        return Directory.EnumerateFiles(folder,"*"+Ext).Where(f=>(File.GetAttributes(f)&FileAttributes.ReparsePoint)==0)
            .Select(f=>Path.GetFileNameWithoutExtension(f)!).OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void Validate(AssemblyPiece[] pieces)
    {
        if (pieces==null || pieces.Length is <1 or >AssemblyPlan.Limit)
            throw new ArgumentException("Invalid assembly size.");
        foreach (var p in pieces)
        {
            if (p==null || VesselPlans.Cell(p.Cell).Any(v=>v<0))
                throw new ArgumentException("Invalid assembly offset.");
            p.Validate();
        }
        if (pieces.Select(p=>string.Join(",",p.Cell)).Distinct().Count()!=pieces.Length)
            throw new ArgumentException("Duplicate assembly anchor.");
    }

    public static void Save(string root,string name,AssemblyPiece[] pieces)
    {
        Validate(pieces);
        string path=FilePath(root,name,true);
        using var buffer=new MemoryStream();
        new DataContractJsonSerializer(typeof(AssemblyPiece[])).WriteObject(buffer,pieces);
        if (buffer.Length>MaxBytes) throw new ArgumentException("Split this assembly into smaller pieces.");
        var stage=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using (var output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write))
                buffer.WriteTo(output);
            File.Move(stage,path);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }

    public static AssemblyPiece[] Load(string root,string name)
    {
        var path=FilePath(root,name,false);
        if (!File.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new ArgumentException("Select an existing local assembly by name.");
        using var stream=File.OpenRead(path);
        if (stream.Length>MaxBytes) throw new ArgumentException("Oversized assembly.");
        var pieces=(AssemblyPiece[])new DataContractJsonSerializer(typeof(AssemblyPiece[])).ReadObject(stream)!;
        Validate(pieces);
        return pieces;
    }
}

using FtdMcp.Core;
using Newtonsoft.Json;

namespace FtdMcp.Mod;

internal sealed partial class FleetDirectory
{
    private readonly Dictionary<string,DesignBrief> briefs=new();

    internal DesignBrief? ActiveBrief(string id) => briefs.TryGetValue(id,out var v) ? v : null;

    // The key comes from an enumerated player vehicle, never from a caller path or ship name.
    private static string BriefPath(string path,DateTime stamp)
    {
        var key=path.ToUpperInvariant()+"|"+stamp.Ticks+"|"+new FileInfo(path).Length;
        using var hash=System.Security.Cryptography.SHA256.Create();
        var id=BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key))).Replace("-","");
        return Path.Combine(Path.GetDirectoryName(Wire.Endpoint)!,"briefs",id+".json");
    }

    private string ExportBrief(MainConstruct ship,string path)
    {
        if (!ids.TryGetValue(ship,out var id) || !briefs.TryGetValue(id,out var brief)) return "";
        try
        {
            var file=BriefPath(path,File.GetLastWriteTimeUtc(path));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var writer=new StreamWriter(new FileStream(file,FileMode.CreateNew,FileAccess.Write));
            writer.Write(JsonConvert.SerializeObject(brief));
            return " Design brief saved. Use design_brief with mode=load and the FileId to attach it to a live copy.";
        }
        catch (Exception) { return " The blueprint was saved but its local brief could not be written."; }
    }

    internal Reply Brief(MainConstruct ship,Request r)
    {
        var id=r.ShipId!;
        var plan=r.Plan??"read";
        var brief=ActiveBrief(id);
        if (plan!="read")
        {
            if (Authority.DeniedForShip(ship) is string denied) return Reply.Fail(denied);
            if (plan=="set") brief=r.Brief??throw new ArgumentException("Supply a complete brief.");
            else if (plan=="clear") brief=null;
            else if (plan=="copy")
            {
                if (string.IsNullOrEmpty(r.Target)) return Reply.Fail("Supply sourceShipId.");
                Resolve(r.Target!);
                var source=ActiveBrief(r.Target!);
                if (source==null) return Reply.Fail("That live ship has no brief.");
                brief=JsonConvert.DeserializeObject<DesignBrief>(JsonConvert.SerializeObject(source));
            }
            else if (plan=="load")
            {
                var entry=files.FirstOrDefault(p=>p.Value.id==r.Query);
                if (entry.Key==null || !Allowed(entry.Key,Root) || File.GetLastWriteTimeUtc(entry.Key)!=entry.Value.modified)
                    return Reply.Fail("List personal blueprints and use the current FileId.");
                var file=BriefPath(entry.Key,entry.Value.modified);
                if (!File.Exists(file) || new FileInfo(file).Length>65536 || (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                    return Reply.Fail("No matching local design brief for that blueprint version.");
                brief=JsonConvert.DeserializeObject<DesignBrief>(File.ReadAllText(file))??throw new ArgumentException("Invalid saved brief.");
            }
            else return Reply.Fail("Choose read, set, clear, copy or load.");
            brief?.Validate();
            if (brief==null) briefs.Remove(id);
            else briefs[id]=brief;
        }
        return new Reply { Ok=true,ActiveBrief=brief,Message=brief==null?"No live design brief.":
            "This ship's main-grid envelope, pump limits and reserved cells are checked at dispatch. Other goals are advisory. Save a fresh blueprint to persist." };
    }
}

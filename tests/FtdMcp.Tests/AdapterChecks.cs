using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Runtime.Loader;

internal static class AdapterChecks
{
    // The embedded portable mod is built with an offline fixture. Exercise the actual configure
    // delegates without ever loading the player's assemblies or starting Unity.
    internal static void Run(byte[] fixture,byte[] mod,IEnumerable<string> files)
    {
        var context=new AssemblyLoadContext("CombatFixture",true);
        try
        {
            // Unity's compile-time reference assemblies contain engine-only internal calls.
            // Supply inert fields and a manually stepped frame number in this separate test context.
            const string fields="""
                namespace UnityEngine
                {
                    public struct Vector3 : System.IEquatable<Vector3>
                    {
                        public bool Equals(Vector3 other)=>x==other.x && y==other.y && z==other.z;
                        public float x,y,z;
                        public Vector3(float a,float b,float c) { x=a; y=b; z=c; }
                        public float sqrMagnitude=>0f;
                        public static Vector3 zero=>default;
                        public static float Distance(Vector3 a,Vector3 b)=>42f;
                    }
                    public static class Time { public static int frameCount {get;set;} public static float time=>0; }
                    public struct Quaternion {}
                    public struct Color {}
                    public class Object {}
                    public class Component : Object { public Transform transform=>new Transform(); }
                    public class Behaviour : Component {}
                    public class Camera : Behaviour { public static Camera main=>new Camera(); }
                    public class Transform : Component { public Vector3 position {get;set;} }
                }
                """;
            var types=CSharpCompilation.Create("UnityEngine.CoreModule",[CSharpSyntaxTree.ParseText(fields)],
                files.Where(x=>!Path.GetFileName(x).StartsWith("UnityEngine.")).Select(x=>MetadataReference.CreateFromFile(x)),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var fieldsImage=new MemoryStream();
            var emitted=types.Emit(fieldsImage);
            if (!emitted.Success) throw new Exception(string.Join("\n",emitted.Diagnostics));
            fieldsImage.Position=0;
            var unity=context.LoadFromStream(fieldsImage);
            var native=context.LoadFromStream(new MemoryStream(fixture));
            var adapter=context.LoadFromStream(new MemoryStream(mod)).GetType("FtdMcp.Mod.NativeEditor",true)!;
            StartupChecks.PackedMod(adapter.Assembly);
            CheckFleet(native,adapter.Assembly);
            CheckSave(native,adapter.Assembly);
            CheckRemoval(native,adapter.Assembly);
            CheckDesignEdits(native,adapter.Assembly);
            CheckRoutineBinding(native,adapter);
            CheckNativeGroups(native,adapter);
            CheckSpreadGroups(native,adapter);
            CheckGroupSettlement(unity,native,adapter);
            ClientReliabilityChecks.Region(native,adapter.Assembly);
            SelectionChecks.Run(native,adapter.Assembly);
            SelectionChecks.RegionMaps(native,adapter.Assembly);
            VehicleChecks.Adapter(native,adapter);
            var configure=adapter.GetMethod("Configure",BindingFlags.Static|BindingFlags.NonPublic)!;
            var read=adapter.GetMethod("CombatSettings",BindingFlags.Static|BindingFlags.NonPublic)!;
            object Instance(string type)=>Activator.CreateInstance(native.GetType(type,true)!)!;
            var gun=Instance("AdvCannonFiringPiece");
            var data=Instance("AdvCannonData");
            gun.GetType().GetField("Data")!.SetValue(gun,data);
            foreach (var f in data.GetType().GetFields()) f.SetValue(data,Activator.CreateInstance(f.FieldType));
            void Put(string field,string prop,object value)
            {
                var v=data.GetType().GetField(field)!.GetValue(data)!;
                v.GetType().GetField(prop)!.SetValue(v,value);
            }
            Put("BarrelSpacing","Max",.5f);
            Put("BarrelCount","Us",1);
            Put("DesiredGauge","Us",.06f);
            Put("MaxFireRatePerMinute","Us",120f);
            Dictionary<string,string> Snapshot()=> (Dictionary<string,string>)read.Invoke(null,[gun,null,null])!;
            object[] Plan(Dictionary<string,string> settings)=>
                ((System.Collections.IEnumerable)configure.Invoke(null,[gun,settings])!).Cast<object>().ToArray();
            void Invalid(string key,string value)
            {
                try { Plan(new() { [key]=value }); }
                catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { return; }
                throw new Exception("Accepted invalid setting "+key);
            }
            var initial=Snapshot();
            var changes=Plan(new()
            {
                ["desiredGauge"]="0.03", ["forceDesiredGauge"]="true", ["barrelCount"]="6",
                ["allowBarrelSpin"]="true", ["barrelSpacing"]="0.09", ["maxFireRatePerMinute"]="2400"
            });
            if (!initial.SequenceEqual(Snapshot())) throw new Exception("Preview mutated the gun.");
            Invalid("desiredGauge","30");
            Invalid("desiredGauge","NaN");
            Invalid("barrelCount","7");
            Invalid("barrelSpacing","0.6");
            Invalid("maxFireRatePerMinute","2401");
            Put("BarrelCount","Locked",true);
            Invalid("barrelCount","2");
            Put("BarrelCount","Locked",false);
            void Execute(object change,string name,string check)
            {
                ((Action)change.GetType().GetField(name)!.GetValue(change)!)();
                if (!((Func<bool>)change.GetType().GetField(check)!.GetValue(change)!)()) throw new Exception(check);
            }
            foreach (var change in changes) Execute(change,"Apply","IsApplied");
            var after=Snapshot();
            if (after["desiredGauge"]!="0.03" || after["barrelCount"]!="6" || after["barrelSpacing"]!="0.09" ||
                after["maxFireRatePerMinute"]!="2400" || after["forceDesiredGauge"]!="True" || after["allowBarrelSpin"]!="True")
                throw new Exception("Incorrect rotary gun readback.");
            foreach (var change in changes.Reverse()) Execute(change,"Restore","IsRestored");
            if (!Snapshot().SequenceEqual(initial)) throw new Exception("Gun settings did not restore.");
        }
        finally { context.Unload(); }
    }

    private static void CheckRemoval(Assembly native,Assembly mod)
    {
        var ship=native.GetType("RemovalFixture",true)!.GetMethod("Ship")!.Invoke(null,null)!;
        var select=mod.GetType("FtdMcp.Mod.VesselInspector",true)!.GetMethod("SelectRemovals",BindingFlags.NonPublic|BindingFlags.Static)!;
        var type=mod.GetType("FtdMcp.Core.RemovalSelection",true)!;
        int[] Roots(string json)
        {
            var input=System.Text.Json.JsonSerializer.Deserialize(json,type);
            var steps=(Array)select.Invoke(null,[ship,input])!;
            return steps.Cast<object>().Select(step=>
            {
                object? Get(string name)=>step.GetType().GetProperty(name)!.GetValue(step);
                if (Get("ExpectedBlock") is not string {Length:>0} || Get("Action") as string!="remove")
                    throw new Exception("Unguarded removal.");
                return ((int[])Get("Cell")!)[0];
            }).ToArray();
        }
        if (!Roots("""{"Min":[0,0,0],"Max":[4,0,0],"Block":"Beam"}""").SequenceEqual([3,1]) ||
            !Roots("""{"Cells":[[1,0,0],[2,0,0],[4,0,0],[4,0,0]]}""").SequenceEqual([3,1]))
            throw new Exception("Expected one removal per beam, outside-in.");
        try { Roots("""{"Min":[1,0,0],"Max":[3,0,0],"AllBlocks":true}"""); }
        catch(TargetInvocationException e) when (e.InnerException is ArgumentException a && a.Message.Contains("cuts through")) { return; }
        throw new Exception("Allowed a partial footprint.");
    }

    private static void CheckRoutineBinding(Assembly native,Type editor)
    {
        var fixture=native.GetType("RemovalFixture",true)!;
        var engine=Activator.CreateInstance(editor)!;
        var freeze=editor.GetMethod("FreezeBlock",BindingFlags.NonPublic|BindingFlags.Instance)!;
        var opType=editor.Assembly.GetType("FtdMcp.Core.EditOp",true)!;
        // Remove the routine, reuse its ID for a different type, or replace its ID.
        foreach(uint replacement in new uint[]{0,12,13})
        {
            var ship=fixture.GetMethod("WithRoutines")!.Invoke(null,null)!;
            var op=System.Text.Json.JsonSerializer.Deserialize(
                """{"Action":"configure","Cell":[0,0,0],"Settings":{"manoeuvre":"ship"}}""",opType)!;
            var key="plan/switch";
            var expected=freeze.Invoke(engine,[ship,op]) ?? throw new Exception("Mainframe missing.");
            opType.GetProperty("ExpectedBlock")!.SetValue(op,expected);
            object Run(string method)=>editor.GetMethod(method)!.Invoke(engine,[ship,op,key,0d])!;
            var step=Run("Check");
            string Status(object s)=>(string)s.GetType().GetProperty("Status")!.GetValue(s)!;
            if (Status(step)!="ready" || !(bool)step.GetType().GetProperty("Reversible")!.GetValue(step)!)
                throw new Exception("Expected a reversible routine switch.");
            fixture.GetMethod("ChangeInactive")!.Invoke(null,[ship,replacement]);
            if (Status(Run("Check"))!="invalid" || Status(Run("Submit"))!="invalid")
                throw new Exception("Changed inactive routine was accepted under the original preview.");
        }
    }

    private static void CheckDesignEdits(Assembly native,Assembly mod)
    {
        var fixture=native.GetType("RemovalFixture",true)!;
        var ship=fixture.GetMethod("LiveBridge")!.Invoke(null,null)!;
        var type=mod.GetType("FtdMcp.Mod.VesselInspector",true)!;
        var inspector=Activator.CreateInstance(type)!;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var request=System.Text.Json.JsonSerializer.Deserialize("""{"ShipId":"ship","ConfirmSnapshot":true}""",
            mod.GetType("FtdMcp.Core.Request",true)!);
        type.GetMethod("CaptureDesign",flags)!.Invoke(inspector,[ship,ship,request]);
        var designs=(System.Collections.IEnumerable)type.GetField("designs",flags)!.GetValue(inspector)!;
        var snapshot=designs.Cast<object>().Single();
        var entries=(System.Collections.IDictionary)snapshot.GetType().GetField("Entries")!.GetValue(snapshot)!;
        var block=fixture.GetMethod("At")!.Invoke(null,[ship,1,0])!;
        var saved=entries[block.GetType().GetField("LocalPosition")!.GetValue(block)!]!;
        bool Edited()=>(bool)saved.GetType().GetField("Edited")!.GetValue(saved)!;
        void Remove(string grid)
        {
            var op=System.Text.Json.JsonSerializer.Deserialize($$"""{"Action":"remove","Grid":"{{grid}}","Cell":[1,0,0]}""",
                mod.GetType("FtdMcp.Core.EditOp",true)!);
            type.GetMethod("NoteChange",flags)!.Invoke(inspector,["ship",op]);
        }
        Remove("1");
        if (Edited()) throw new Exception("A child edit marked the hull as edited.");
        Remove("");
        if (!Edited()) throw new Exception("Empty-grid removal was left eligible for restoration.");
    }

    private static void CheckNativeGroups(Assembly native,Type editor)
    {
        var helper=native.GetType("RemovalFixture",true)!;
        var block=native.GetType("Block",true)!;
        var ship=helper.GetMethod("Bridges")!.Invoke(null,null)!;
        object At(int x,int y)=>helper.GetMethod("At")!.Invoke(null,[ship,x,y])!;
        Array Roots(params object[] targets)
        {
            var roots=Array.CreateInstance(block,targets.Length);
            for (int i=0;i<targets.Length;i++) roots.SetValue(targets[i],i);
            return roots;
        }
        var flags=BindingFlags.Static|BindingFlags.NonPublic;
        var exact=editor.GetMethod("ExactEraseArea",flags)!;
        bool CanErase(params object[] targets)=>(bool)exact.Invoke(null,[ship,Roots(targets),null,null])!;
        if (!CanErase(At(0,0),At(1,0)) || CanErase(At(0,0),At(2,0)) || CanErase(At(0,0),At(0,0)))
            throw new Exception("Area erase included an unapproved or repeated root.");
        var connected=editor.GetMethod("CheckRemoval",flags)!;
        connected.Invoke(null,[ship,Roots(At(1,0))]);
        connected.Invoke(null,[ship,Roots(At(1,1))]);
        bool unsafeBridge=false;
        try { connected.Invoke(null,[ship,Roots(At(1,0),At(1,1))]); }
        catch (TargetInvocationException e) when (e.InnerException is ArgumentException a && a.Message.Contains("stay connected"))
        { unsafeBridge=true; }
        if (!unsafeBridge) throw new Exception("Two individually removable bridges must not disconnect the hull together.");

        var item=block.GetField("item")!;
        var other=helper.GetMethod("Ship")!.Invoke(null,null)!;
        var targetItem=item.GetValue(helper.GetMethod("At")!.Invoke(null,[other,1,0]))!;
        var change=editor.GetNestedType("Change",BindingFlags.NonPublic)!;
        var selected=Array.CreateInstance(change,2);
        for (int i=0;i<2;i++)
        {
            var value=Activator.CreateInstance(change)!;
            var b=At(i,0);
            change.GetField("Grid")!.SetValue(value,ship);
            change.GetField("Before")!.SetValue(value,b);
            change.GetField("BeforeItem")!.SetValue(value,item.GetValue(b));
            change.GetField("Item")!.SetValue(value,targetItem);
            change.GetField("Position")!.SetValue(value,block.GetField("LocalPosition")!.GetValue(b));
            selected.SetValue(value,i);
        }
        var refit=editor.GetMethod("ExactRefit",flags)!;
        bool Matches(object grid,object target,params object[] roots)
        {
            var plan=helper.GetMethod("Plan")!.Invoke(null,[grid,Roots(roots),target]);
            return (bool)refit.Invoke(null,[plan,ship,selected])!;
        }
        if (!Matches(ship,targetItem,At(1,0),At(0,0)) || Matches(ship,targetItem,At(0,0),At(2,0)) ||
            Matches(ship,targetItem,At(0,0),At(0,0)) || Matches(other,targetItem,At(0,0),At(1,0)) ||
            Matches(ship,item.GetValue(At(0,0))!,At(0,0),At(1,0)))
            throw new Exception("Refit accepted a different grid, material, duplicate or unapproved root.");
        var fits=editor.GetMethod("FitsPumpLimit",flags)!;
        var component=targetItem.GetType().GetField("ComponentId")!.GetValue(targetItem)!;
        component.GetType().GetField("Guid")!.SetValue(component,FtdMcp.Core.ShipRequirements.Pump);
        if ((bool)fits.Invoke(null,[selected,0,1])! || !(bool)fits.Invoke(null,[selected,0,2])! ||
            (bool)fits.Invoke(null,[selected,1,2])!)
            throw new Exception("Two individually valid replacements exceeded the aggregate pump cap.");
    }

    private static void CheckSpreadGroups(Assembly native,Type editor)
    {
        var helper=native.GetType("RemovalFixture",true)!;
        var block=native.GetType("Block",true)!;
        var connected=editor.GetMethod("CheckRemoval",BindingFlags.Static|BindingFlags.NonPublic)!;
        object Grid(params string[] rows)=>helper.GetMethod("Grid")!.Invoke(null,[rows])!;
        bool Safe(object ship,params (int x,int y)[] cells)
        {
            var roots=Array.CreateInstance(block,cells.Length);
            for (int i=0;i<cells.Length;i++) roots.SetValue(helper.GetMethod("At")!.Invoke(null,[ship,cells[i].x,cells[i].y]),i);
            try { connected.Invoke(null,[ship,roots]); return true; }
            catch (TargetInvocationException e) when (e.InnerException is ArgumentException) { return false; }
        }
        void Expect(bool actual,bool expected,string reason) { if (actual!=expected) throw new Exception(reason); }

        // The ends are further apart than one search can reach.
        var full=new string('#',1500);
        var hull=Grid(full,full,full,full);
        Expect(Safe(hull,(5,1),(1494,2)),true,"Distant removals needed a route to each other.");
        Expect(Safe(hull,Enumerable.Range(0,32).Select(i=>(20+i*45,i%4)).ToArray()),true,"A spread group was refused.");

        // One far target must not hide two blocks that hold the hull together.
        var neck=new string('#',700)+"."+new string('#',799);
        var thin=Grid(full,full,neck,neck);
        Expect(Safe(thin,(700,0),(5,3)) && Safe(thin,(700,1),(1494,3)),true,"A safe side of the neck was refused.");
        Expect(Safe(thin,(5,3),(700,0),(700,1),(1494,3)),false,"A spread group split the hull at its neck.");
        // Separate clusters can cut the hull together: both share the section between them.
        Expect(Safe(Grid("#####","#...#","#####"),(2,0),(2,2)),false,"Two separate cuts opened a ring.");

        // Keep the search bounded for one cluster and for a whole group.
        var side=new string('.',2098);
        var ring=Grid(new string('#',2100),"#"+side+"#",new string('#',2100));
        Expect(Safe(ring,(1000,0)),false,"A single cluster exceeded its search limit.");
        var row=new string('#',6401);
        var gaps=string.Concat(Enumerable.Repeat("#"+new string('.',399),16))+"#";
        var ladder=Grid(row,gaps,row);
        Expect(Safe(ladder,(200,0)) && Safe(ladder,(200,0),(3000,0)),true,"A detour within the limit was refused.");
        Expect(Safe(ladder,Enumerable.Range(0,12).Select(i=>(200+i*400,0)).ToArray()),false,"A group exceeded its search limit.");

        // Compare with a full flood fill on small irregular grids. Refusal is allowed. A split is not.
        var random=new Random(7);
        int accepted=0,split=0;
        for (int trial=0;trial<1500;trial++)
        {
            var rows=Enumerable.Range(0,5).Select(_=>string.Concat(Enumerable.Range(0,9)
                .Select(_=>random.Next(100)<75?'#':'.'))).ToArray();
            var all=(from y in Enumerable.Range(0,5) from x in Enumerable.Range(0,9) where rows[y][x]=='#' select (x,y)).ToHashSet();
            int Parts(HashSet<(int x,int y)> cells)
            {
                var left=cells.ToHashSet();
                int parts=0;
                while (left.Count>0)
                {
                    parts++;
                    var work=new Stack<(int x,int y)>();
                    var start=left.First();
                    left.Remove(start);
                    work.Push(start);
                    while (work.TryPop(out var c))
                        foreach (var n in new[]{(c.x+1,c.y),(c.x-1,c.y),(c.x,c.y+1),(c.x,c.y-1)})
                            if (left.Remove(n)) work.Push(n);
                }
                return parts;
            }
            var targets=all.OrderBy(_=>random.Next()).Take(random.Next(1,7)).ToArray();
            if (Parts(all)!=1 || targets.Length>=all.Count) continue;
            bool whole=Parts(all.Except(targets).ToHashSet())==1;
            if (!whole) split++;
            if (!Safe(Grid(rows),targets)) continue;
            accepted++;
            Expect(whole,true,"Accepted a group that splits "+string.Join("/",rows)+" at "+string.Join(" ",targets));
        }
        if (accepted<50 || split<50) throw new Exception($"Random grids lost coverage: {accepted} accepted, {split} split.");
        Console.WriteLine($"Spread removal groups: {accepted} accepted, none of {split} splitting groups.");
    }

    private static void CheckGroupSettlement(Assembly unity,Assembly native,Type editor)
    {
        var ship=native.GetType("RemovalFixture",true)!.GetMethod("LiveBridge")!.Invoke(null,null)!;
        var instance=Activator.CreateInstance(editor)!;
        var operation=editor.Assembly.GetType("FtdMcp.Core.EditOp",true)!;
        var canBatch=editor.GetMethod("CanBatch",BindingFlags.NonPublic|BindingFlags.Static)!;
        var stepType=editor.Assembly.GetType("FtdMcp.Core.EditStep",true)!;
        bool Eligible(object input,double cost=0,double? available=null) => (bool)canBatch.Invoke(null,[
            System.Text.Json.JsonSerializer.Deserialize(System.Text.Json.JsonSerializer.Serialize(input),operation),
            System.Text.Json.JsonSerializer.Deserialize(System.Text.Json.JsonSerializer.Serialize(
                new { Cost=cost,AvailableMaterials=available }),stepType)])!;
        var root=native.GetType("RemovalFixture")!.GetMethod("At")!.Invoke(null,[ship,0,0])!;
        var item=root.GetType().GetField("item")!.GetValue(root)!;
        var component=item.GetType().GetField("ComponentId")!.GetValue(item)!;
        var guid=component.GetType().GetField("Guid")!.GetValue(component)!.ToString();
        var place=new { Action="place",Block=guid };
        if (!Eligible(place) || Eligible(place,1) || Eligible(place,2,1) || !Eligible(place,2,2) ||
            !Eligible(new { Action="configure",Settings=new { name="Trial" } }) ||
            Eligible(new { Action="configure",Settings=new { name="Trial",shellIndex="1" } }))
            throw new Exception("Wrong native batch eligibility");
        var ops=(Array)System.Text.Json.JsonSerializer.Deserialize(
            """[{"Action":"remove","Cell":[0,0,0],"Key":"a"},{"Action":"remove","Cell":[0,1,0],"Key":"b"}]""",
            operation.MakeArrayType())!;
        var keys=new[]{"trial/a","trial/b"};
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object?[] args=[ship,ops,keys,null,null];
        bool Submit()
        {
            object?[] selection=[ship,ops,keys,null,20d,null];
            var accepted=(bool)editor.GetMethod("TrySubmitGroup",flags)!.Invoke(instance,selection)!;
            args[3]=selection[3];
            return accepted;
        }
        string? Read(object step,string name)=>(string?)step.GetType().GetProperty(name)!.GetValue(step);
        var expected=operation.GetProperty("ExpectedBlock")!;
        expected.SetValue(ops.GetValue(1),"stale");
        if (Submit()) throw new Exception("A stale target must prevent group dispatch.");
        for (int i=0;i<2;i++)
        {
            var op=ops.GetValue(i)!;
            expected.SetValue(op,editor.GetMethod("FreezeBlock",flags)!.Invoke(instance,[ship,op]));
            var check=editor.GetMethod("Check")!.Invoke(instance,[ship,op,keys[i],20d])!;
            if (Read(check,"Status")!="ready") throw new Exception("Group check failed. "+Read(check,"Message"));
        }
        if (!Submit()) throw new Exception("Expected exact-area dispatch.");
        var results=(Array)args[3]!;
        string? group=Read(results.GetValue(0)!,"Group");
        void Expect(object step,string status)
        {
            if (group==null || Read(step,"Group")!=group || Read(step,"Status")!=status)
                throw new Exception("Expected "+status+" for the submitted group. "+Read(step,"Message"));
        }
        void Verify(string status)
        {
            for (int i=0;i<2;i++) Expect(editor.GetMethod("Verify")!.Invoke(instance,[ship,ops.GetValue(i),keys[i]])!,status);
        }
        foreach (var result in results) Expect(result,"pending");
        Verify("pending");
        unity.GetType("UnityEngine.Time")!.GetProperty("frameCount")!.SetValue(null,2);
        Verify("pending");
        var damage=ship.GetType().GetField("Damage")!.GetValue(ship)!;
        damage.GetType().GetField("DoDamageCalcs")!.SetValue(damage,false);
        Verify("verified");
        var undo=editor.GetMethod("TryUndoGroup",flags)!;
        var one=Array.CreateInstance(operation,1);
        one.SetValue(ops.GetValue(0),0);
        if ((bool)undo.Invoke(instance,[ship,one,keys[..1],null,null])! ||
            Read(editor.GetMethod("Undo")!.Invoke(instance,[ship,ops.GetValue(0),keys[0],null])!,"Status")!="skipped")
            throw new Exception("Accepted incomplete group reversal.");
        var brief=editor.Assembly.GetType("FtdMcp.Core.DesignBrief",true)!;
        args[4]=System.Text.Json.JsonSerializer.Deserialize("""{"ClearCells":[[0,1,0]]}""",brief);
        if ((bool)undo.Invoke(instance,args)!) throw new Exception("Restored a block inside a newly reserved passage.");
        args[4]=System.Text.Json.JsonSerializer.Deserialize("""{"LockedDrives":[{"Cell":[0,0,0]}]}""",brief);
        if ((bool)undo.Invoke(instance,args)!) throw new Exception("Reversed through a new drive lock.");
        args[4]=null;
        var neighbor=native.GetType("RemovalFixture")!.GetMethod("At")!.Invoke(null,[ship,1,0])!;
        var color=neighbor.GetType().GetField("color")!;
        color.SetValue(neighbor,3);
        if ((bool)undo.Invoke(instance,args)!) throw new Exception("Reversed across a neighbor change.");
        color.SetValue(neighbor,0);
        if (!(bool)undo.Invoke(instance,args)!) throw new Exception("Safe group reversal failed.");
        foreach (var result in (Array)args[3]!) Expect(result,"pending");
        unity.GetType("UnityEngine.Time")!.GetProperty("frameCount")!.SetValue(null,3);
        Verify("reversed");
        if ((bool)undo.Invoke(instance,args)!) throw new Exception("Reversed the same group twice.");
        editor.GetMethod("Release",flags)!.Invoke(instance,[keys]);
        var released=editor.GetMethod("Verify")!.Invoke(instance,[ship,ops.GetValue(0),keys[0]])!;
        if (Read(released,"Status")!="unknown") throw new Exception("Expired group records retained.");
    }

    // Run the real save path against the fixture's file format in a temporary vehicle folder.
    private static void CheckSave(Assembly native,Assembly mod)
    {
        var dir=Directory.CreateTempSubdirectory("FtdMcpSave").FullName;
        try
        {
            native.GetType("BrilliantSkies.Core.Constants.Get",true)!.GetField("Dir")!.SetValue(null,dir);
            var ship=native.GetType("ForceManager",true)!.GetMethod("NewShip")!.Invoke(null,null)!;
            void Set(string field,object value) => ship.GetType().GetField(field)!.SetValue(ship,value);
            var creator=ship.GetType().GetField("CreatorDetails")!;
            var mine=Activator.CreateInstance(creator.FieldType)!;
            mine.GetType().GetField("IsMine")!.SetValue(mine,true);
            creator.SetValue(ship,mine);
            var changed=ship.GetType().GetProperty("designChanged")!;
            string Name()=>(string)ship.GetType().GetField("blueprintName")!.GetValue(ship)!;
            var type=mod.GetType("FtdMcp.Mod.FleetDirectory",true)!;
            var directory=Activator.CreateInstance(type)!;
            type.GetMethod("IdFor",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(directory,[ship]);
            var fresh=(System.Collections.IDictionary)type.GetField("unsaved",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(directory)!;
            bool Fresh()=>fresh.Contains(ship);
            // A new ship under this name arrives in a later frame, as it does for a multiplayer host.
            // Its network binding then changes once.
            void Spawn(string name,int version,bool fromFile=false,bool arrive=true)
            {
                var design=mod.GetType("FtdMcp.Core.FleetDesign",true)!;
                var shape=Activator.CreateInstance(design)!;
                design.GetProperty("Name")!.SetValue(shape,name);
                var draft=Activator.CreateInstance(mod.GetType("FtdMcp.Core.ShipDraft",true)!,shape,new object(),100)!;
                draft.GetType().GetProperty("FromFile")!.SetValue(draft,fromFile);
                type.GetMethod("Expect",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(directory,[draft]);
                var manager=native.GetType("ForceManager",true)!;
                ship=manager.GetMethod("NewShip")!.Invoke(null,null)!;
                creator.SetValue(ship,mine);
                Set("blueprintName",name); Set("Version",version); Set("TestBlocks",100);
                if (!arrive) return;
                var idFor=type.GetMethod("IdFor",BindingFlags.Instance|BindingFlags.NonPublic)!;
                idFor.Invoke(directory,[ship]);
                manager.GetMethod("Rebind")!.Invoke(null,[ship]);
                idFor.Invoke(directory,[ship]);
            }
            // FtD's own save screen: raise the version of a changed ship, then write the file.
            void SaveInGame(string name)
            {
                ship.GetType().GetMethod("NotifySaved")!.Invoke(ship,[name]);
                File.WriteAllText(At(name),ship.GetType().GetField("Version")!.GetValue(ship)+"|100|True");
                File.SetLastWriteTimeUtc(At(name),DateTime.UtcNow.AddSeconds(2));
            }
            string? error=null;
            bool Save(string? name=null)
            {
                error=null;
                try
                {
                    var reply=type.GetMethod("Save")!.Invoke(directory,[ship,name,null])!;
                    error=(string)reply.GetType().GetProperty("Message")!.GetValue(reply)!;
                    return (bool)reply.GetType().GetProperty("Ok")!.GetValue(reply)!;
                }
                catch (TargetInvocationException e) when (e.InnerException is ArgumentException inner) { error=inner.Message; return false; }
            }
            void Need(bool ok,string what) { if (!ok) throw new Exception(what+" | "+error); }
            string At(string file)=>Path.Combine(dir,file+".blueprint");
            string Read(string file)=>File.ReadAllText(At(file));

            // A saved design in a subfolder is saved over in place, with its version and backup.
            Directory.CreateDirectory(Path.Combine(dir,"Cruisers"));
            string nested=Path.Combine("Cruisers","Vanguard Mk. 1");
            File.WriteAllText(At(nested),"4|90|True");
            Set("blueprintName","Vanguard Mk. 1"); Set("Version",4); Set("TestBlocks",100);
            changed.SetValue(ship,true);
            Need(Save() && Read(nested)=="5|100|True" && File.ReadAllText(At(nested)+"_backup")=="4|90|True" &&
                error!.Contains("version 5") && !File.Exists(At("Vanguard Mk. 1")),"save over current design");
            Need(Save() && Read(nested)=="5|100|True","an unchanged save keeps its version");
            Need(!Directory.EnumerateFiles(dir,"FtdMcp*",SearchOption.AllDirectories).Any(),"staging file left behind");

            // A named save is a separate copy. It never overwrites or renames the ship.
            Need(Save("Vanguard Trial") && Name()=="Vanguard Mk. 1" && File.Exists(At("Vanguard Trial")),"separate copy");
            Need(!Save("Vanguard Trial") && error!.Contains("already exists"),"copy replaced a file");

            // Someone saved a newer revision after this ship was loaded.
            File.WriteAllText(At(nested),"9|500|True");
            Need(!Save() && error!.Contains("newer") && Read(nested)=="9|500|True","replaced a newer design");
            File.WriteAllText(At(nested),"5|100|True");
            File.WriteAllText(At("Vanguard Mk. 1"),"1|7|True");
            Need(!Save() && error!.Contains("Several") && Read("Vanguard Mk. 1")=="1|7|True","ambiguous design");
            File.Delete(At("Vanguard Mk. 1"));

            // A failed native write is reported and does not count as a save.
            var fail=native.GetType("Assets.Scripts.Persistence.Source",true)!.GetField("Fail")!;
            changed.SetValue(ship,true);
            fail.SetValue(null,true);
            bool failed=!Save();
            fail.SetValue(null,false);
            Need(failed && Read(nested)=="5|100|True" && (bool)changed.GetValue(ship)!,"failed write");

            // A new ship never replaces a design that only shares its name. Its first save names it.
            Spawn("Vanguard Mk. 1",12);
            Need(!Save() && error!.Contains("different saved design") && Read(nested)=="5|100|True" && Fresh(),"new ship replaced a design");
            Need(Save("Nightjar") && Name()=="Nightjar" && !Fresh() && Read("Nightjar")=="12|100|True","first save names the ship");
            changed.SetValue(ship,true);
            Need(Save() && Read("Nightjar")=="13|100|True" && File.Exists(At("Nightjar")+"_backup"),"later saves follow the new name");

            // An older copy cannot replace a file created moments ago.
            Set("Version",3); changed.SetValue(ship,true);
            Need(!Save() && error!.Contains("newer") && Read("Nightjar")=="13|100|True","older copy replaced a new file");
            Set("Version",13);
            Set("TestBlocks",30);
            Need(!Save() && error!.Contains("only 30 blocks") && Read("Nightjar")=="13|100|True","fragment replaced a design");
            Set("TestBlocks",31);
            Need(Save() && Read("Nightjar")=="14|31|True","small ship could not be saved");

            // A new ship saved in the game is no longer new, whether or not it had changed.
            foreach (bool edited in new[]{true,false})
            {
                string name=edited?"Petrel":"Gannet";
                Spawn(name,0);
                Need(Fresh(),"late arrival not recognized as new");
                changed.SetValue(ship,edited);
                SaveInGame(name);
                changed.SetValue(ship,true);
                Need(Save() && Read(name)==(edited?"2":"1")+"|100|True" && Name()==name,"save after a save in the game");
            }
            // Another ship's first save under the same name does not make it this ship's design.
            Spawn("Skua",0);
            var twin=ship;
            Spawn("Skua",0);
            Need(Save() && Read("Skua")=="0|100|True","first twin");
            ship=twin;
            Need(!Save() && error!.Contains("different saved design"),"second twin replaced the first");

            // An older design of the same version is still someone else's.
            File.WriteAllText(At("Plover"),"0|222|True");
            File.SetLastWriteTimeUtc(At("Plover"),DateTime.UtcNow.AddMinutes(-1));
            Spawn("Plover",0);
            Need(!Save() && error!.Contains("different saved design") && Read("Plover")=="0|222|True","same version replaced");
            // So is one written while another live ship has the name. It may be that ship's save.
            var forces=native.GetType("ForceManager",true)!;
            var other=Activator.CreateInstance(native.GetType("ObjectId",true)!)!;
            other.GetType().GetField("Id")!.SetValue(other,99);
            forces.GetMethod("Join")!.Invoke(null,[other,mine,"Plover",0]);
            File.SetLastWriteTimeUtc(At("Plover"),DateTime.UtcNow.AddSeconds(2));
            Need(!Save() && Read("Plover")=="0|222|True","copy replaced its live original");

            // Requested ships are noticed without a tool call, and only then can the request expire.
            Spawn("Curlew",0,arrive:false);
            type.GetMethod("Sample")!.Invoke(directory,null);
            Need(Fresh(),"arrival missed between calls");

            // A damaged design blocks a save over it, never a rescue copy.
            File.WriteAllText(At("Echo"),"3|broken");
            Set("blueprintName","Echo"); Set("Version",3); fresh.Clear();
            Need(!Save() && error!.Contains("could not be read") && Read("Echo")=="3|broken","damaged design replaced");
            Need(Save("Echo Rescue") && File.Exists(At("Echo Rescue")),"rescue copy");

            // A saved design brought back into the game continues its own file.
            File.WriteAllText(At("Harrier"),"5|100|True");
            Spawn("Harrier",5,true);
            changed.SetValue(ship,true);
            Need(!Fresh() && Save() && Read("Harrier")=="6|100|True","loaded design");
            Directory.CreateDirectory(Path.Combine(dir,"Old"));
            File.WriteAllText(At(Path.Combine("Old","Fulmar")),"1|100|True");
            Need(!Save("Fulmar") && error!.Contains("already exists"),"copy shares a name in a subfolder");

            var used=(IEnumerable<string>)type.GetMethod("UsedNames")!.Invoke(directory,null)!;
            Need(new[]{"Harrier","Fulmar","Nightjar"}.All(used.Contains),"used names");

            // Build mode first, then the ship FtD finds in view or closest. Never an unlisted ship.
            string? Current(object? building)
            {
                var found=type.GetMethod("InFront",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(directory,[building]);
                return found==null?null:(string)found.GetType().GetProperty("Reason")!.GetValue(found)!;
            }
            var nearest=native.GetType("BrilliantSkies.Ftd.Avatar.ClientInterface",true)!.GetField("Nearest")!;
            Need(Current(ship)=="In build mode" && Current(null)==null,"build mode");
            nearest.SetValue(null,ship);
            Need(Current(null)=="In view or closest, 42 m away","nearest ship");
            nearest.SetValue(null,Activator.CreateInstance(ship.GetType()));
            Need(Current(null)==null,"reported a ship outside the team");
            nearest.SetValue(null,null);
        }
        finally { Directory.Delete(dir,true); }
    }

    private static void CheckFleet(Assembly native,Assembly mod)
    {
        var manager=native.GetType("ForceManager",true)!;
        var ship=manager.GetMethod("NewShip")!.Invoke(null,null)!;
        var type=mod.GetType("FtdMcp.Mod.FleetDirectory",true)!;
        var directory=Activator.CreateInstance(type)!;
        object? Call(string method,object arg) =>
            type.GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(directory,[arg]);
        void Stale(object id)
        {
            try { Call("Resolve",id); }
            catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { return; }
            throw new Exception("Resolved a stale ship ID.");
        }
        var first=Call("IdFor",ship)!;
        if (!ReferenceEquals(Call("Resolve",first),ship) || !Equals(Call("IdFor",ship),first))
            throw new Exception("Failed to reuse an active ship ID.");
        manager.GetMethod("Rebind")!.Invoke(null,[ship]);
        Stale(first);
        var next=Call("IdFor",ship)!;
        if (Equals(first,next)) throw new Exception("Reused ID after force changed.");
        Stale(first);
        type.GetMethod("Reset")!.Invoke(directory,null);
        Stale(next);
    }
}

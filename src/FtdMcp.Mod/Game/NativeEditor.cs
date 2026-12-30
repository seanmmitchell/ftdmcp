using BrilliantSkies.Core;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.DataManagement.CopyPasting;
using BrilliantSkies.DataManagement.Saving;
using BrilliantSkies.FromTheDepths.Game.Battle;
using BrilliantSkies.Ftd.Avatar.Build;
using BrilliantSkies.Ftd.Avatar.Build.UndoRedo;
using BrilliantSkies.Ftd.Constructs.Modules.All.Damage;
using BrilliantSkies.Ftd.Constructs.Modules.All.Decorations;
using BrilliantSkies.Ftd.Planets.Instances;
using BrilliantSkies.Modding.Types;
using BrilliantSkies.Ui.Displayer;
using FtdMcp.Core;
using NetInfrastructure;
using UnityEngine;

namespace FtdMcp.Mod;

// One instance per Designer session. Accessed only on the game's main thread.
internal sealed partial class NativeEditor
{
    // Keep the object identities. An identical replacement at the same cell belongs to someone else.
    private sealed class Change
    {
        public MainConstruct Ship = null!;
        public AllConstruct Grid = null!;
        public Vector3i Position;
        public Vector3i[] Cells = Array.Empty<Vector3i>();
        public string Action = "";
        public ItemDefinition Item = null!;
        public int Rotation;
        public string RotationNote = "";
        public int Color;
        public Block? Before;
        public ItemDefinition? BeforeItem;
        public Quaternion BeforeRotation;
        public string BeforeState = "";
        public Block? After;
        public string AfterState = "";
        public byte[]? AfterData;
        public Block? OriginalAnchor;
        public SubConstruct? Child;
        public Blueprint? Prefab;
        public Change[] Parts = Array.Empty<Change>();
        public string LocalAfter = "";
        public List<Setting> Settings = new();
        public ICommand? Command;
        public int GroupSize;
        public IConnectionData? Owner;
        public EditStep Step = null!;
        public bool Confirmed;
        public bool IncompleteDrive;
        public Dictionary<string,string>? InlineDriveSettings;
        public bool Reversing;
        public int Frame;

        public EditStep Result(string status, string message) => new()
        {
            Key = Step.Key, Group = Step.Group, Status = status, Message = message, Cost = Reversing ? 0 : Step.Cost,
            Cells = Step.Cells, Rotation=Step.Rotation, Revision = Step.Revision, Reversible = Step.Reversible && !Reversing &&
                status is "verified" or "pending"
        };
    }

    private readonly Dictionary<string, Change> records = new(StringComparer.Ordinal);
    public void Reset() => records.Clear();

    internal AllConstruct? ResolveGrid(MainConstruct ship, EditOp op, string key)
    {
        if (op.Grid?.StartsWith("@", StringComparison.Ordinal) == true)
        {
            var index = key.LastIndexOf('/');
            var parent = op.Grid.Substring(1);
            if (index < 0 || parent.Length == 0 || parent.Contains('/') ||
                !records.TryGetValue(key.Substring(0, index + 1) + parent, out var step) ||
                !ReferenceEquals(step.Ship, ship) || step.Reversing || !step.Confirmed ||
                step.Child is not { Destroyed: false } child ||
                !ReferenceEquals(step.Grid.AllBasicsRestricted.GetSubConstructableViaLocalPosition(step.Position), child))
                return null;
            return child;
        }
        try { return VesselInspector.Grid(ship, op.Grid); }
        catch (ArgumentException) { return null; }
    }

    private static EditStep Failure(EditOp op, string status, string message) =>
        new() { Key = op.Key, Status = status, Message = message };

    public EditStep Check(MainConstruct ship, EditOp op, string key,double reserve)
    {
        try { return Prepare(ship, op, key,reserve).Step; }
        catch (Exception ex) { return Failure(op, "invalid", ex.Message); }
    }

    public EditStep Submit(MainConstruct ship, EditOp op, string key,double reserve)
    {
        if (records.ContainsKey(key)) return Failure(op, "unknown", "This step was already submitted. Verify it before retrying.");
        Change change;
        try { change = Prepare(ship, op, key,reserve); }
        catch (Exception ex) { return Failure(op, "invalid", ex.Message); }
        if (change.Step.Status != "ready") return change.Step;
        if (op.ExpectedRevision != null && op.ExpectedRevision != change.Step.Revision)
            return change.Result("skipped", "The target or its attachments changed before dispatch.");

        // Save the token before the first side effect. A thrown callback can still have changed the grid.
        records.Add(key, change);
        change.Frame = Time.frameCount;
        try
        {
            change.Owner = NetSys.System?.MyConnection;
            if (change.Action == "configure")
            {
                int started=0;
                try
                {
                    foreach (var setting in change.Settings) { started++; setting.Apply(); }
                }
                catch
                {
                    for (int i=started-1;i>=0;i--)
                        if (change.Settings[i].Reversible) change.Settings[i].Restore();
                    throw;
                }
            }
            else
            {
                var grid = change.Grid;
                var p = change.Position;
                var rot = Quats.IndexToQuaternion(change.Rotation);
                change.Command = change.Action switch
                {
                    "prefab" => new PrefabCommand(change.Prefab!,grid,p,rot,MirrorSet.none),
                    "place" => new PlaceBlockCommand(grid, p, rot, change.Item, change.Color, MirrorSet.none),
                    "remove" => new RemoveBlockCommand(grid, p, MirrorSet.none),
                    _ => new ReplaceBlockCommand(grid, p, rot, change.Item, change.Color, MirrorSet.none)
                };
                change.Command.Apply();
                if (!ReferenceEquals(ship.undoRedo.Container.GetCurrentCommand(), change.Command))
                    return change.Result("unknown", "FtD did not record the requested command. Inspect the ship before retrying.");
                if (change.InlineDriveSettings!=null && change.Item.ItemType==enumItemType.block)
                    ConfigureInstalledDrive(change,op);
            }

            if (change.Item.ItemType == enumItemType.subconstructable)
                change.Child = change.Grid.AllBasicsRestricted.GetSubConstructableViaLocalPosition(change.Position);
            if (change.Prefab != null)
            {
                change.Step.Reversible = true;
                foreach (var piece in change.Parts) CaptureAfter(piece);
                change.Step.Reversible &= AppliedDeck(change);
            }
            else CaptureAfter(change);
            change.LocalAfter = LocalRevision(change);
            return change.Result("pending", "Submitted to FtD. Waiting for a live grid check.");
        }
        catch (Exception ex) { return change.Result("unknown", "FtD interrupted the edit. Inspect the affected cells. " + ex.Message); }
    }

    private static Block? Current(Change c) => c.Grid.AllBasicsRestricted.GetBlockViaLocalPosition(c.Position);

    private static void CaptureAfter(Change c)
    {
        c.After = Current(c);
        if (c.After == null) return;
        c.AfterState = State(c.After);
        if (!c.Step.Reversible) return;
        try { c.AfterData = RootCopyPaster.Serialize(c.After, SaveCriteria.SavingOfNonDefaultValues); }
        catch (Exception) { c.Step.Reversible = false; }
    }

    private static bool ParametersMatch(Change c) => c.After == null || c.AfterData != null &&
        c.AfterData.SequenceEqual(RootCopyPaster.Serialize(c.After, SaveCriteria.SavingOfNonDefaultValues));

    private static bool SameGrid(Change c, MainConstruct ship) =>
        ReferenceEquals(c.Ship, ship) && !ship.Destroyed && !c.Grid.Destroyed &&
        ReferenceEquals(c.Grid.Main, ship) && ship.GetForce()?.IsInPlay == true &&
        GAME_STATE.HasTeam && ship.Team == GAME_STATE.MyTeam &&
        ReferenceEquals(c.Owner, NetSys.System?.MyConnection);

    private static bool Matches(Change c, Block? block)
    {
        var basics = c.Grid.AllBasicsRestricted;
        return c.Cells.All(p => ReferenceEquals(basics.GetBlockViaLocalPosition(p), block) &&
            basics.GetSubConstructableViaLocalPosition(p) == null);
    }

    private static bool Applied(Change c)
    {
        if (c.Prefab != null) return AppliedDeck(c);
        if (c.Item.ItemType == enumItemType.subconstructable)
        {
            var child = c.Grid.AllBasicsRestricted.GetSubConstructableViaLocalPosition(c.Position);
            return child != null && !child.Destroyed && ReferenceEquals(c.Child,child) &&
                child.Item.ComponentId.Guid == c.Item.ComponentId.Guid &&
                Quats.QuaternionToIndex(child.SpawnedLocalRotation) == c.Rotation &&
                child.ActiveBlock is { IsAlive: true, IsDeleted: false };
        }
        if (c.Action == "remove")
            return c.Before is { IsDeleted: true } && Matches(c, null);
        var block = Current(c);
        if (block == null || !ReferenceEquals(block, c.After) || block.IsDeleted || !block.IsAlive ||
            !Matches(c, block) || block.LocalPosition != c.Position ||
            block.item.ComponentId.Guid != c.Item.ComponentId.Guid || block.color != c.Color ||
            Quats.QuaternionToIndex(block.LocalRotation) != c.Rotation || State(block) != c.AfterState)
            return false;
        return c.Action == "configure"
            ? ReferenceEquals(c.Before, block) && c.Settings.All(s => s.IsApplied())
            : !ReferenceEquals(c.Before, block) && (c.Before == null || c.Before.IsDeleted) &&
                !c.IncompleteDrive && c.Settings.All(s=>s.IsApplied());
    }

    public EditStep Verify(MainConstruct ship, EditOp op, string key)
    {
        if (!records.TryGetValue(key, out var c) || !SameGrid(c, ship))
            return Failure(op, "unknown", "The original ship or edit receipt is unavailable.");
        try
        {
            if (Time.frameCount == c.Frame) return c.Result("pending", "Waiting for the next game frame.");
            // A removal schedules a separate connectivity pass. Do not report a completed reversal
            // while FtD is still deciding whether additional blocks should detach.
            bool removed = c.Prefab != null || (c.Reversing ? c.After != null && c.Action != "configure" :
                c.Action is "remove" or "replace" or "rotate");
            if (removed && (c.Grid.Damage.DoDamageCalcs ||
                c.Grid.Damage is ConstructableDamage { FinishedDisconnections: false }))
                return c.Result("pending", "Waiting for FtD to finish its connectivity checks.");
            if (c.Reversing)
            {
                var restored = Current(c);
                var ok = c.Prefab != null ? c.Parts.All(p => p.After is { IsDeleted: true }) && Matches(c,null) :
                    c.Before == null
                    ? c.After is { IsDeleted: true } && Matches(c, null)
                    : restored != null && !restored.IsDeleted && restored.IsAlive && Matches(c, restored) &&
                      State(restored) == c.BeforeState &&
                      (c.Action != "configure" || ReferenceEquals(restored, c.Before) && c.Settings.All(s => s.IsRestored()));
                if (ok) c.Step.Revision = LocalRevision(c);
                return ok ? c.Result("reversed", "Verified the previous state on the live grid.")
                    : c.Result("partial", "The original state could not be verified. Inspect the affected cells.");
            }
            if (Applied(c))
            {
                c.Confirmed = true;
                c.Step.Revision = LocalRevision(c);
                string name = c.Item.ComponentId.Name;
                string message = c.Action switch
                {
                    "prefab" => $"Verified all {c.Parts.Length} prefab blocks across {c.Cells.Length} cells.",
                    "remove" => $"Removed {name}.",
                    "replace" => $"Replaced {c.BeforeItem!.ComponentId.Name} with {name}.",
                    "rotate" => $"Rotated {name} to orientation {c.Rotation}.",
                    "configure" => $"Verified {c.Settings.Count} setting(s) on {name}.",
                    _ when c.Child != null => $"Created and verified child grid {c.Child.PersistentSubConstructIndex}.",
                    _ => $"Verified {name} on the live grid."
                };
                return c.Result("verified",message + c.RotationNote);
            }
            if (c.Prefab != null)
                return c.Result("partial", $"Verified {c.Parts.Count(Applied)} of {c.Parts.Length} blocks. Check the prefab and native history before retrying.");
            if (c.IncompleteDrive)
                return c.Result("partial",c.RotationNote+" "+DriveEvidence(c,op));
            return c.Result("partial", "The requested block, state or footprint was not confirmed. Inspect before retrying.");
        }
        catch (Exception ex) { return c.Result("unknown", "Live verification failed. " + ex.Message); }
    }

    // The brief may have changed after the original edit. Check the actual inverse
    // on the recorded grid, including newly locked drives and reserved passages.
    private static string? UndoConflict(Change c,DesignBrief? brief)
    {
        if (brief==null) return null;
        var inverse=new EditOp {
            Action=c.Action switch { "place" or "prefab"=>"remove", "remove"=>"place", _=>c.Action },
            Cell=new[]{c.Position.x,c.Position.y,c.Position.z},
            Grid=c.Grid.IsMain?"main":c.Grid.PersistentSubConstructIndex.ToString(),
            Block=c.BeforeItem?.ComponentId.Guid.ToString()
        };
        return Authority.BriefConflict(c.Ship,brief,inverse,c.Step.Cells);
    }

    public EditStep Undo(MainConstruct ship, EditOp op, string key,DesignBrief? brief)
    {
        if (!records.TryGetValue(key, out var c) || !c.Confirmed || c.Reversing || !c.Step.Reversible)
            return Failure(op, "skipped", "No reversible receipt remains for this step.");
        if (c.GroupSize>1)
            return c.Result("skipped", "This native command must be reversed as a complete group.");
        try
        {
            if (!SameGrid(c, ship) || !Applied(c))
                return c.Result("skipped", "The original ship, block identity or state has changed.");
            if (UndoConflict(c,brief) is string conflict) return c.Result("skipped",conflict);
            CheckAuthority(ship, c.Grid, c.Cells);
            if (!InstanceSpecification.i.Header.IsSinglePlayerDesigner && BattleOrchestrator.Active)
                return c.Result("skipped", "FtD disables undo during this battle.");
            if (GuiDisplayBase.GetBaseSingleton()?.IsTypeShowingOrInStack(typeof(MultiDecorationEditor)) == true)
                return c.Result("skipped", "Finish the open decoration edit before undoing.");
            if (LocalRevision(c) != c.LocalAfter || !ParametersMatch(c) || !c.Parts.All(ParametersMatch))
                return c.Result("skipped", "Saved parameters or local attachments have changed since the edit.");
            if (c.Prefab != null) CheckRemoval(c.Grid,c.Parts.Select(p => p.After!).ToArray());
            else if (c.After != null && c.Action != "configure") CheckRemoval(c.Grid, c.After);
            if (c.BeforeItem != null && c.Action != "configure")
            {
                CheckUnlocked(ship,c.BeforeItem);
                if (!BuildChecks.CanIPlaceHere(c.Grid,c.Position,c.BeforeRotation,c.BeforeItem) ||
                    !BuildChecks.CheckWithBlockWhetherItCanBePlaced(c.BeforeItem,c.Grid) ||
                    !BuildChecks.CheckResourceCost(ship.Team,c.Grid.SafeLocalToGlobal(c.Position),c.BeforeItem))
                    return c.Result("skipped", "The original block cannot be restored safely at this location.");
            }
            var module = ship.undoRedo;
            var history = module.Container;
            bool native = c.Command != null && c.Command.Next == null && module.CanUndo() &&
                ReferenceEquals(c.Command.Owner, c.Owner) && ReferenceEquals(history.GetCurrentCommand(), c.Command);
            if (c.Action != "configure" && !native)
            {
                if (c.Action != "place" || c.After == null || !SimpleStructural(c.After) ||
                    history.GetNextCommand() != null || !IsIsolatedAddition(c))
                    return c.Result("skipped", "Later work prevents safe undo. The original edit was left in place.");
            }

            c.Reversing = true;
            c.Frame = Time.frameCount;
            if (c.Action == "configure")
            {
                for (int i=c.Settings.Count-1;i>=0;i--) c.Settings[i].Restore();
            }
            else if (native) module.Undo();
            else new RemoveBlockCommand(c.Grid, c.Position, MirrorSet.none).Apply();
            return c.Result("pending", "Checking the result of the reversal.");
        }
        catch (Exception ex) { return c.Result(c.Reversing ? "unknown" : "skipped", ex.Message); }
    }
}

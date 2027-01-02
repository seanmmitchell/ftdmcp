using System.Globalization;
using System.Text;
using BrilliantSkies.Blocks.Ai.WeaponControl;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.DataManagement.Vars;

namespace FtdMcp.Mod;

internal sealed partial class NativeEditor
{
    // Keep setters typed and bounded. FtD's Var.Us setter handles change notifications and sync.
    private sealed class Setting
    {
        public bool Reversible=true;
        public Action Apply = null!, Restore = null!;
        public Func<bool> IsApplied = null!, IsRestored = null!;
    }

    private static Setting Bind<T>(Var<T> variable, T value)
    {
        if (variable.Locked) throw new ArgumentException("This setting is locked in the current session.");
        T previous = variable.Us;
        return new Setting
        {
            Apply = () => variable.Us = value, Restore = () => variable.Us = previous,
            IsApplied = () => EqualityComparer<T>.Default.Equals(variable.Us, value),
            IsRestored = () => EqualityComparer<T>.Default.Equals(variable.Us, previous)
        };
    }

    private static Setting Number(VarFloatClamp variable, string text) =>
        Number(variable,text,variable.Min,variable.Max);

    private static Setting Number(Var<float> variable, string text, float min, float max)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            float.IsNaN(value) || float.IsInfinity(value) || value < min || value > max)
            throw new ArgumentException($"Use a value between {min} and {max}.");
        return Bind(variable,value);
    }

    private static Setting SetPoint(PIDGP pid, string text, Dictionary<string,string> options)
    {
        var input = pid.Data.InputType.Us;
        if (options.TryGetValue("pidInput",out var name) && !Enum.TryParse(name,true,out input))
            throw new ArgumentException("Choose a valid PID input before specifying a set point.");
        PIDGP.SetPointRange(input,out var min,out var max,out _);
        return Number(pid.Controller.FakeSetPoint,text,min,max);
    }

    private static Setting Integer(Var<int> variable, string text, int min, int max)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ||
            value < min || value > max) throw new ArgumentException($"Use an integer from {min} to {max}.");
        return Bind(variable,value);
    }

    private static Setting Choice<T>(Var<T> variable, string text) where T : struct, Enum
    {
        if (!Enum.TryParse<T>(text,true,out var value) || !Enum.IsDefined(typeof(T), value))
            throw new ArgumentException("Choose " + string.Join(", ", Enum.GetNames(typeof(T))) + ".");
        return Bind(variable,value);
    }

    private static List<Setting> Configure(Block block, Dictionary<string,string>? options) =>
        ConfigureChecked(block,options,false);

    private static List<Setting> ConfigureChecked(Block block, Dictionary<string,string>? options, bool allowMatching)
    {
        if (options == null || options.Count == 0) throw new ArgumentException("Supply at least one setting.");
        var changes = new List<Setting>();
        if (block is AdvCannonFiringPiece gun && (options.ContainsKey("shellModules") || options.ContainsKey("newShellName")))
            return new List<Setting> { DesignShell(gun,options) };
        if (block is AIMainframe ai && ai.Pack == null)
            throw new ArgumentException("Wait for the mainframe to initialise.");
        if (block is AIMainframe aiReady)
            ConfigureAi(aiReady,options,changes);
        ConfigureVehicleSettings(block,options,changes);
        foreach (var pair in options)
        {
            if (block is AIMainframe && AiKeys.Contains(pair.Key)) continue;
            if (VehicleKeys.Contains(pair.Key)) continue;
            if (pair.Key=="ownerCell")
            {
                if (OwnerCell(block)!=pair.Value) throw new ArgumentException("The pad or feeder has changed networks.");
                continue;
            }
            string s = pair.Value ?? throw new ArgumentException("Supply a setting value.");
            changes.Add(pair.Key switch
            {
                "name" when s.Length <= 30 && !s.Any(char.IsControl) && block.item.ExtraSettings.UseCustomName
                    => Bind(block.IdSet.Name, s),
                "weaponSlotMask" when block is ConstructableWeapon w => Integer(w.WeaponData.WeaponSlotMask,s,0,31),
                "requiredAccuracy" when block is ConstructableWeapon w => Number(w.WeaponData.RequiredAccuracy,s),
                "firingDelay" when block is ConstructableWeapon w => Number(w.WeaponData.FiringDelay,s),
                "idleAzimuth" when block is Turret360Precision t => Number(t.TurretData.IdleAzimuth,s),
                "idleElevation" when block is Turret360Precision t => Number(t.TurretData.IdleElevation,s),
                "idleAzimuth" when block is WorldWarCannonBase w => Number(w.SWData.IdleAzimuth,s),
                "idleElevation" when block is WorldWarCannonBase w => Number(w.SWData.IdleElevation,s),
                "rotationSpeedLimit" when block is Turret360Precision t => Number(t.TurretData.RotationSpeedLimitation,s),
                "lockAzimuth" when block is Turret360Precision t => Bind(t.TurretData.LockAzimuth,bool.Parse(s)),
                "lockElevation" when block is Turret360Precision t => Bind(t.TurretData.LockElevation,bool.Parse(s)),
                "pidInput" when block is PIDGP p => Choice(p.Data.InputType,s),
                "pidOutput" when block is PIDGP p => Choice(p.Data.OutputType,s),
                "pidMode" when block is PIDGP p => Choice(p.Controller.Type,s),
                "pidGain" when block is PIDGP p => Number(p.Controller.Pid.kP,s,0,100),
                "pidIntegral" when block is PIDGP p => Number(p.Controller.Pid.kI,s,0,250),
                "pidDerivative" when block is PIDGP p => Number(p.Controller.Pid.kD,s,0,250),
                "pidSetPoint" when block is PIDGP p => SetPoint(p,s,options),
                "pidOverride" when block is PIDGP p => Bind(p.Controller.FakeSetPointInUse,bool.Parse(s)),
                "priority" when block is AiWeaponControlBlock a => Integer(a.Data.Priority,s,-500,500),
                "maximumFireRate" when block is AiWeaponControlBlock a => Number(a.Data.MaximumFireRate,s),
                "missileRecipe" when block is LaunchpadAbstract pad => MissileSetting(pad,s),
                "shellIndex" when block is AdvCannonAmmoIntake feeder => AssignShell(feeder,s),
                _ when block is AdvCannonFiringPiece aps => GunSetting(aps,pair.Key,s),
                _ => throw new ArgumentException($"Setting '{pair.Key}' is unavailable on this block or has an invalid value.")
            });
        }
        if (changes.Count==0 || (!allowMatching && changes.All(c => c.IsApplied()))) throw new ArgumentException("The requested settings already match.");
        return changes;
    }

    // The state string is used only inside the game. Public revisions carry an opaque comparison token.
    private static string State(Block b)
    {
        var state = new StringBuilder();
        void Add(object? value) => state.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('|');
        Add(b.item.ComponentId.Guid);
        Add(b.LocalPosition.x); Add(b.LocalPosition.y); Add(b.LocalPosition.z);
        Add(Quats.QuaternionToIndex(b.LocalRotation));
        Add(b.color); Add(b.IsAlive); Add(b.IsDeleted); Add(b.CurrentHealth);
        Add(b.IdSet?.IgnoreFacesRestriction.Us); Add(b.IdSet?.Name.Us);
        if (b is ConstructableWeapon w && w.WeaponData != null)
        {
            Add(w.WeaponData.WeaponSlotMask.Us); Add(w.WeaponData.RequiredAccuracy.Us); Add(w.WeaponData.FiringDelay.Us);
        }
        if (b is Turret360Precision t && t.TurretData != null)
        {
            Add(t.TurretData.IdleAzimuth.Us); Add(t.TurretData.IdleElevation.Us);
            Add(t.TurretData.LockAzimuth.Us); Add(t.TurretData.LockElevation.Us);
            Add(t.TurretData.RotationSpeedLimitation.Us);
        }
        if (b is WorldWarCannonBase gun && gun.SWData != null)
        {
            Add(gun.SWData.IdleAzimuth.Us); Add(gun.SWData.IdleElevation.Us);
        }
        if (b is PIDGP pid && pid.Data != null)
        {
            Add(pid.Data.InputType.Us); Add(pid.Data.OutputType.Us);
            if (pid.Controller != null)
            {
                Add(pid.Controller.Type.Us); Add(pid.Controller.FakeSetPoint.Us); Add(pid.Controller.FakeSetPointInUse.Us);
                Add(pid.Controller.Pid.kP.Us); Add(pid.Controller.Pid.kI.Us); Add(pid.Controller.Pid.kD.Us);
            }
        }
        if (b is AiWeaponControlBlock a && a.Data != null) { Add(a.Data.Priority.Us); Add(a.Data.MaximumFireRate.Us); }
        if (HasVehicleSettings(b))
            foreach (var field in VehicleSettings(b,null)) { Add(field.Key); Add(field.Value); }
        if (b is AdvCannonFiringPiece or AdvCannonAmmoIntake or AIMainframe or LaunchpadAbstract)
            foreach (var field in CombatSettings(b,null)) { Add(field.Key); Add(field.Value); }
        // An alias can resolve to an inactive routine, or create a package when
        // none matches. Bind that choice even if the active IDs did not change.
        if (b is AIMainframe ai && ai.Pack?.PackagesNotBeingRemoved is { } routines)
            foreach (var routine in routines.OrderBy(r=>r.UniqueId))
            {
                Add(routine.UniqueId); Add(routine.RoutineType); Add(routine.GetType().FullName);
            }
        if (b is LaunchpadAbstract pad) Add(pad.Node?.GoverningBlock?.GetHashCode());
        if (b is AdvCannonAmmoIntake intake) Add(intake.Node?.GoverningBlock?.GetHashCode());
        return state.ToString();
    }

}

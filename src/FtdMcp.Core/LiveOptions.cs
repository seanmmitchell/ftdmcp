using System.Runtime.Serialization.Json;
using System.Runtime.InteropServices;

namespace FtdMcp.Core;

// Each process reads the same optional file once. The simulation reports its effective options.
public sealed class LiveOptions
{
    public const string Version="0.8.0";
    public const string BuildId="0.8.0-rc1";
    public static readonly LiveOptions Current=Load(Path.Combine(Path.GetDirectoryName(Wire.Endpoint)!,"ftdmcp.json"));
    public int FrameBudgetMs { get; set; }=2;
    public int VerificationTimeoutMs { get; set; }=15000;
    public int PreviewIdleMinutes { get; set; }=30;
    public int PageSize { get; set; }=24;
    public int HistoryLimit { get; set; }=96;
    public int MaxGroup { get; set; }=32;
    public int PlanMemoryMiB { get; set; }=96;
    public int ResponseKiB { get; set; }=32;
    public bool AdaptiveBudget { get; set; }=true;
    public bool CompactProgress { get; set; }
    public string? Warning { get; set; }

    public sealed class Input
    {
        public int? FrameBudgetMs, VerificationTimeoutMs, PreviewIdleMinutes, PageSize, HistoryLimit, MaxGroup, PlanMemoryMiB, ResponseKiB;
        public bool? AdaptiveBudget, CompactProgress;
        public Input() { FrameBudgetMs=VerificationTimeoutMs=PreviewIdleMinutes=PageSize=HistoryLimit=MaxGroup=PlanMemoryMiB=ResponseKiB=null; AdaptiveBudget=CompactProgress=null; }
    }
    public static LiveOptions Load(string path)
    {
        if (!File.Exists(path)) return new LiveOptions();
        try
        {
            if (new FileInfo(path).Length>32768) throw new ArgumentException("Settings file exceeds 32 KiB.");
            using var stream=File.OpenRead(path);
            var i=(Input?)new DataContractJsonSerializer(typeof(Input)).ReadObject(stream)
                ?? throw new ArgumentException("Empty settings.");
            int Value(int? value,int fallback,int min,int max,string name)
            {
                if (!value.HasValue) return fallback;
                if (value.Value<min || value.Value>max) throw new ArgumentException($"{name} expects {min}..{max}.");
                return value.Value;
            }
            return new LiveOptions {
                FrameBudgetMs=Value(i.FrameBudgetMs,2,1,12,nameof(FrameBudgetMs)),
                VerificationTimeoutMs=Value(i.VerificationTimeoutMs,15000,1000,60000,nameof(VerificationTimeoutMs)),
                PreviewIdleMinutes=Value(i.PreviewIdleMinutes,30,0,1440,nameof(PreviewIdleMinutes)),
                PageSize=Value(i.PageSize,24,4,96,nameof(PageSize)),
                HistoryLimit=Value(i.HistoryLimit,96,4,1024,nameof(HistoryLimit)),
                MaxGroup=Value(i.MaxGroup,32,1,128,nameof(MaxGroup)),
                PlanMemoryMiB=Value(i.PlanMemoryMiB,96,8,512,nameof(PlanMemoryMiB)),
                ResponseKiB=Value(i.ResponseKiB,32,8,512,nameof(ResponseKiB)),
                AdaptiveBudget=i.AdaptiveBudget??true, CompactProgress=i.CompactProgress??false };
        }
        catch (Exception e) { return new LiveOptions { Warning="Defaults active. "+e.Message }; }
    }
}

// Opt in only when separate native commands can safely share a verification frame.
public interface IIndependentEditPort
{
    bool CanBatch(EditOp op,EditStep check);
}

public interface ILiveGroupPort
{
    bool TrySubmitGroup(string ship,EditOp[] ops,string[] keys,out EditStep[] results,int? maxPumps);
}
public interface IGroupUndoPort
{
    bool TryUndoGroup(string ship,EditOp[] ops,string[] keys,out EditStep[] results);
}
public interface IIdentityPort { string? FreezeBlock(string ship,EditOp op); }
public interface IRecoveryPort { EditStep? Recover(string ship,EditOp op,string key,EditStep previous); }
public interface IHistoryPort { void Release(string[] keys); }

public sealed partial class Request
{
    public int? Part { get; set; }
    public int? Parts { get; set; }
    public string[]? StepKeys { get; set; }
    public string[]? OriginalIds { get; set; }
    public bool PreviewOnly { get; set; }
    public bool TuningOnly { get; set; }
    public long Since { get; set; }
}
public sealed partial class Reply
{
    public LiveOptions? Options { get; set; }
    public int? Capacity { get; set; }
    public string? LimitReason { get; set; }
    public int? GroupSize { get; set; }
    public int? Staged { get; set; }
    public int? Parts { get; set; }
    public long? Cursor { get; set; }
    public RecoveryReport[]? Reports { get; set; }
}
public sealed class RecoveryReport
{
    public long Cursor { get; set; }
    public string OperationId { get; set; }="";
    public string ShipId { get; set; }="";
    public string Step { get; set; }="";
    public string Status { get; set; }="";
    public string Details { get; set; }="";
    public int[]? Cell { get; set; }
    public string? Grid { get; set; }
}

internal static class PlanResources
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length,Load;
        public ulong Total,Available,PageTotal,PageAvailable,VirtualTotal,VirtualAvailable,Extended;
    }
    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    internal static (long bytes,string reason) Measure()
    {
        long bytes=LiveOptions.Current.PlanMemoryMiB*1048576L;
        string reason="PlanMemoryMiB";
        void Bound(long x,string name) { if (x<bytes) { bytes=x;reason=name; } }
        try
        {
            var status=new MemoryStatus { Length=(uint)Marshal.SizeOf<MemoryStatus>() };
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && GlobalMemoryStatusEx(ref status))
                Bound((long)(Math.Min(status.Available,status.PageAvailable)/16),"available memory");
            else Bound(16*1048576,"memory estimate unavailable");
            var root=Path.GetPathRoot(Wire.Endpoint);
            if (!string.IsNullOrEmpty(root)) Bound(new DriveInfo(root).AvailableFreeSpace/32,"free storage");
        }
        catch { Bound(16*1048576,"conservative resource estimate"); }
        return (bytes,reason);
    }
}

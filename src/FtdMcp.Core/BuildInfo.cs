using System.Reflection;
using System.Security.Cryptography;

namespace FtdMcp.Core;

// Measure the loaded modules and resources. A file at the original path may now
// belong to a different release. Never put paths or exception text on the wire.
public sealed class BuildInfo
{
    public string? Fingerprint { get; set; }
    public string? BuildRevision { get; set; }
    public string? CatalogRevision { get; set; }
    public int? PresetCount { get; set; }

    internal BuildInfo Copy() => (BuildInfo)MemberwiseClone();

    internal static string Hash(Stream source)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(source)).Replace("-", "").ToLowerInvariant();
    }

    public static BuildInfo Read(Assembly assembly)
    {
        var info = new BuildInfo { Fingerprint = assembly.ManifestModule.ModuleVersionId.ToString("N") };
        using var source = assembly.GetManifestResourceStream("FtdMcp.build");
        if (source != null) info.BuildRevision = Hash(source);
        try
        {
            (info.PresetCount, info.CatalogRevision) = Catalog.Metadata;
        }
        // Includes missing dependencies during lazy initialization in a stale bundle.
        catch (Exception) { /* Leave the catalog unknown. Discovery and diagnostics must still work. */ }
        return info;
    }
}

public sealed partial class Reply
{
    // Local transport evidence, independent of how much the peer knows about diagnostics.
    [System.Runtime.Serialization.IgnoreDataMember]
    public bool? BridgeReachable { get; set; }
    public BuildInfo? ModInfo { get; set; }
    public bool? DesignerAvailable { get; set; }
}

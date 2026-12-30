using System.Globalization;
using System.Text.RegularExpressions;

namespace FtdMcp.Core;

public static class CombatRules
{
    // Keep the filename a single Windows path segment, including on non-Windows build machines.
    public static string BlueprintName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value!.Length>60 || value!=value.Trim() ||
            !Regex.IsMatch(value,@"^[\p{L}\p{Nd}][\p{L}\p{Nd} _()-]*$") ||
            Regex.IsMatch(value,@"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new ArgumentException("Use a fresh 1–60 character name starting with a letter or digit. Spaces, underscores, parentheses and hyphens are allowed.");
        return value;
    }

    public static (string type,float[] values)[] Recipe(string text,int slots)
    {
        var parts=text.Split(',');
        if (slots<1 || text.Length>4096 || parts.Length!=slots)
            throw new ArgumentException($"Provide exactly {slots} components, tail to nose, within 4096 characters.");
        return parts.Select(part=>
        {
            var match=Regex.Match(part.Trim(),@"^([^()|,]+)(?:\(([^()]+)\))?$");
            if (!match.Success || string.IsNullOrWhiteSpace(match.Groups[1].Value))
                throw new ArgumentException("Use component IDs or names with optional numeric parameters like 8(0.5|1).");
            var values=match.Groups[2].Success ? match.Groups[2].Value.Split('|') : Array.Empty<string>();
            if (values.Length>9) throw new ArgumentException("Too many parameters for a component.");
            return (match.Groups[1].Value.Trim(), values.Select(s=>
            {
                if (!float.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out float x) ||
                    float.IsInfinity(x) || float.IsNaN(x)) throw new ArgumentException("Use finite numeric component parameters.");
                return x;
            }).ToArray());
        }).ToArray();
    }

    // A unit cube swept through a full yaw turn occupies an annulus at its height.
    public static (double inner,double outer) Ring(double x,double z)
    {
        x=Math.Abs(x);
        z=Math.Abs(z);
        double a=Math.Max(0,x-.5), b=Math.Max(0,z-.5);
        return (Math.Sqrt(a*a+b*b),Math.Sqrt((x+.5)*(x+.5)+(z+.5)*(z+.5)));
    }

    public static bool Overlap((double inner,double outer) a,(double inner,double outer) b) =>
        a.inner < b.outer-.001 && b.inner < a.outer-.001;

    public static int CoolersNeeded(int target,int barrels,double seconds,double multiplier,double gain)
    {
        if (target<1 || barrels<1 || seconds<0 || multiplier<=0 || gain<=0)
            throw new ArgumentException("Cannot estimate cooling until the gun network is ready.");
        return checked((int)Math.Ceiling(Math.Max(0,(target*seconds/(60*barrels)-multiplier)/gain)));
    }

    public static int Delta(int previous,int current) => current>=previous ? current-previous : Math.Max(0,current);
}

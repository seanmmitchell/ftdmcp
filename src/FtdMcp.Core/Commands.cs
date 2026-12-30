using System.Text.RegularExpressions;

namespace FtdMcp.Core;

public static class Commands
{
    public static readonly string[] Numbers =
        { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
          "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen" };

    public static Request Parse(string text)
    {
        string command = Regex.Replace(text.Trim().TrimEnd('.', '!').ToLowerInvariant(), @"\s+", " ");
        var action = command switch
        {
            "inspect" or "status" => "inspect",
            "build it" or "apply" or "confirm" => "apply",
            "cancel" or "cancel that" => "cancel",
            "undo" or "undo that" => "undo",
            "approve this ship" => "approve_live",
            "cancel live edit" => "cancel_live",
            "revoke editing" => "revoke_live",
            _ => null
        };
        if (action != null) return new Request { Action = action };
        // This is a marker-relative extension. The native preview and placement click still apply.
        if (command == "make the bow longer")
            return new Request { Action = "preview", Length = 4, Width = 1, Material = "metal" };

        var ship = Regex.Match(command, @"^(?:build|preview|create) (?:a |an )?(?:new )?(sleek|fast|armored|armoured) (corvette|frigate|destroyer|cruiser|battleship)$");
        if (ship.Success)
            return new Request { Action = "ship", DesignId = ship.Groups[1].Value.Replace("armoured", "armored") + "-" + ship.Groups[2].Value };
        var fleet = Regex.Match(command, @"^(?:build|preview) (two|three|four|[234]) (?:new )?(sleek|fast|armored|armoured) (corvette|frigate|destroyer|cruiser|battleship)s$");
        static int Number(string token) => int.TryParse(token, out var n) ? n : Array.IndexOf(Numbers,token);
        if (fleet.Success)
        {
            var id = fleet.Groups[2].Value.Replace("armoured","armored") + "-" + fleet.Groups[3].Value;
            // Let the catalog name each copy. Member numbers are only for targeting a preview.
            return new Request { Action = "fleet", Orders = Enumerable.Range(1,Number(fleet.Groups[1].Value))
                .Select(_ => new ShipOrder { DesignId=id }).ToArray() };
        }
        var member = Regex.Match(command, @"^make ship (one|two|three|four|[1-4]) (longer|shorter|wider|narrower)$");
        if (member.Success) return new Request { Action="adjust", Member=Number(member.Groups[1].Value), Adjustment=member.Groups[2].Value };
        var adjust = Regex.Match(command, @"^make it (longer|shorter|wider|narrower)$");
        if (adjust.Success) return new Request { Action = "adjust", Adjustment = adjust.Groups[1].Value };

        command = Regex.Replace(command, @"\b[a-z]+\b", m =>
        {
            int value = Array.IndexOf(Numbers, m.Value);
            return value < 0 ? m.Value : value.ToString();
        });
        var resize = Regex.Match(command, @"^make it (\d{1,2})(?: ?m| met(?:er|re)s?)?(?: instead)?$");
        if (resize.Success) return new Request { Action = "resize", Length = int.Parse(resize.Groups[1].Value) };
        var match = Regex.Match(command,
            @"^(?:deck|row|preview|extend (?:this |the )?deck) (\d{1,2})(?: ?m| met(?:er|re)s?)?(?: forward)?(?: (?:by |x )?(\d{1,2})(?: wide)?)?(?: (?:in )?(metal|wood|alloy))?$");
        if (!match.Success) throw new ArgumentException("Try 'deck 4 by 3 metal', 'make it two metres', 'build it', 'cancel', 'undo' or 'inspect'.");
        var r = new Request
        {
            Action = "preview", Length = int.Parse(match.Groups[1].Value),
            Width = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 1,
            Material = match.Groups[3].Success ? match.Groups[3].Value : "metal"
        };
        _ = new Deck(r.Length, r.Width, r.Material);
        return r;
    }
}

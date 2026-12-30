#:project ../src/FtdMcp.Core/FtdMcp.Core.csproj
#:property PublishAot=false
// Run from the repository root with .NET 10: dotnet run --file fleet/UpdateGallery.cs
// Only the embedded data in gallery.html changes. No browser or network is required.
using FtdMcp.Core;
using System.Text;
using System.Text.Json;

string path = "fleet/gallery.html";
const string begin = "<script id=\"catalog\" type=\"application/json\">";
var html = File.ReadAllText(path);
int first = html.IndexOf(begin, StringComparison.Ordinal);
int last = html.IndexOf("</script>", first + begin.Length, StringComparison.Ordinal);
if (first < 0 || last < 0) throw new InvalidDataException("Missing gallery data container.");

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var designs = JsonSerializer.Deserialize<FleetDesign[]>(File.ReadAllText("fleet/designs.json"), json)!;
var palette = new Dictionary<Guid,char>
{
    [new("2d519ca8-1f12-4a8e-9340-aa6648b5e799")] = 'G',
    [new("6c0bab88-aa88-4825-9cf5-55df36aa12b8")] = 'R',
    [new("e71e6f97-fbe8-4bf5-9645-d15179ba0c17")] = 'L',
    [new("d5e50322-fbc0-4e09-bfab-050f431146a9")] = 'L',
    [new("19ee2ba3-9443-4a44-97fd-bad9b1443895")] = 'L',
    [new("f5d2db25-114e-473a-8313-96831ccd011e")] = 'L',
    [new("8331c71c-5725-472d-ad2e-65e4110982b7")] = 'P',
    [new("d51549fd-2e38-4271-b85a-afded45400df")] = 'G',
    [Outfit.Hatch] = 'H', [Outfit.Ladder] = 'D',
    [Outfit.Chair] = 'S', [Outfit.Controller] = 'C',
    [Outfit.Generator] = 'E', [Outfit.Cylinder] = 'Y',
    [Outfit.Injector] = 'I', [Outfit.Radiator] = 'T', [Outfit.Fuel] = 'F',
    [Propulsion.Propeller] = 'V', [Propulsion.Rudder] = 'U'
};
foreach (var m in Deck.Materials.Keys)
    for (int length = 1; length <= 4; ++length)
        palette[new Deck(length, 1, m).Blocks().Single().Item] = char.ToUpperInvariant(m[0]);

var plans = new List<string>();
foreach (var d in designs)
{
    var blocks = Outfit.Build(d);
    var occupied = blocks.SelectMany(b => b.Cells()).ToArray();
    int high = occupied.Max(c => c.Y), low = occupied.Min(c => c.Y);
    int firstZ = Math.Min(0, occupied.Min(c => c.Z));
    int endZ = Math.Max(d.Length, occupied.Max(c => c.Z) + 1);
    int span = Math.Max(d.Beam, 2 * occupied.Max(c => Math.Abs(c.X)) + 1);
    int height = high - low + 1;
    // Each section looks forward from the stern. Rows are ordered top to bottom, port to starboard.
    var cells = new string('.', (endZ - firstZ) * height * span).ToCharArray();
    var slopes = new List<int[]>();
    foreach (var b in blocks)
    {
        char code;
        if (Fairing.IsSlope(b.Item))
        {
            code = Fairing.IsMetal(b.Item) ? 'N' : 'B';
            // Store the thick-end anchor and both native axes so the viewer can cut the real wedge.
            var (f, u) = Fairing.Axes(b.Rotation);
            slopes.Add(new[] { b.X, b.Y, b.Z, b.Length, f.X, f.Y, f.Z, u.X, u.Y, u.Z });
        }
        else code = palette[b.Item];
        foreach (var (x, y, z) in b.Cells())
        {
            int offset = ((z - firstZ) * height + high - y) * span + x + span / 2;
            if (cells[offset] != '.') throw new InvalidDataException($"Overlapping blocks in {d.Name}.");
            cells[offset] = code;
        }
    }
    plans.Add(JsonSerializer.Serialize(new
    {
        d.Id, d.Name, d.Class, d.Style, d.Role, d.Notes, d.Length, d.Depth, d.Beam, d.Material,
        d.Mounts, d.Bridge, d.BridgeLength, d.BridgeWidth, d.BridgeHeight,
        high, low, firstZ, endZ, span, count = occupied.Length, blocks = blocks.Count, cells = Encode(cells), slopes
    }, json));
}
var script = "\n[\n" + string.Join(",\n", plans) + "\n]\n";
File.WriteAllText(path, html[..(first + begin.Length)] + script + html[last..], new UTF8Encoding(false));
Console.WriteLine($"Projected {plans.Count} designs from the builder into {path}.");

static string Encode(char[] cells)
{
    // An optional decimal run length followed by a single material code, or '.' for air.
    var result = new StringBuilder();
    for (int i = 0; i < cells.Length; )
    {
        int j = i + 1;
        while (j < cells.Length && cells[j] == cells[i]) ++j;
        if (j - i > 1) result.Append(j - i);
        result.Append(cells[i]);
        i = j;
    }
    return result.ToString();
}

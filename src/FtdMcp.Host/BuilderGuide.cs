using System.ComponentModel;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

public sealed class BuilderGuide
{
    [McpServerResource(UriTemplate = "ftdmcp://guides/ftd-builder", Name = "ftd-builder", MimeType = "text/markdown")]
    [Description("Optional From the Depths design, commissioning and session note guide. Read only when useful.")]
    public static string Read()
    {
        // Only resources/read needs the guide. Tool discovery and calls stand alone.
        using var reader = new StreamReader(typeof(BuilderGuide).Assembly.GetManifestResourceStream("ftd-builder.md")
            ?? throw new InvalidOperationException("Missing embedded builder skill."));
        var skill = reader.ReadToEnd().ReplaceLineEndings("\n").Split("\n---\n", 2);
        if (skill.Length != 2 || !skill[0].StartsWith("---\n", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(skill[1]))
            throw new InvalidDataException("Expected builder skill frontmatter followed by instructions.");
        return skill[1].Trim();
    }
}

using System.ComponentModel;
using ModelContextProtocol.Server;

namespace FtdMcp.Host;

public sealed class BuilderGuide
{
    [McpServerResource(UriTemplate = "ftdmcp://guides/ftd-builder", Name = "ftd-builder", MimeType = "text/markdown")]
    [Description("Optional From the Depths design, editing and session note guide. Read only when useful.")]
    public static string Read()
    {
        // The resource and builder_guide share this text. Other tools never need it.
        using var reader = new StreamReader(typeof(BuilderGuide).Assembly.GetManifestResourceStream("ftd-builder.md")
            ?? throw new InvalidOperationException("Missing embedded builder skill."));
        var skill = reader.ReadToEnd().ReplaceLineEndings("\n").Split("\n---\n", 2);
        if (skill.Length != 2 || !skill[0].StartsWith("---\n", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(skill[1]))
            throw new InvalidDataException("Expected builder skill frontmatter followed by instructions.");
        return skill[1].Trim();
    }
}

public sealed partial class BuilderTools
{
    [McpServerTool(Name = "builder_guide", ReadOnly = true),
     Description("How to build, edit and answer questions about ships with these tools, and how to reply to the player. Read once before answering about or editing a ship. Skip if the ftd-builder skill is already loaded. Works without the game running.")]
    public static string ReadBuilderGuide() => BuilderGuide.Read();
}

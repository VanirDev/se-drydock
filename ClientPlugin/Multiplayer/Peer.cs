using System;
using System.IO;
using VRageMath;

namespace ClientPlugin.Multiplayer;

/// <summary>A player with Drydock in a shared world, this one included.</summary>
public sealed class Peer
{
    // Told apart from each other and from the editor's own colours: yellow is the selection, cyan its symmetric copies,
    // light blue a waiting move, purple subassemblies, red and green what an action would do. The blues are last because
    // they are the closest to one of those
    private static readonly Color[] Colors =
    {
        new Color(255, 122, 69),
        new Color(255, 92, 176),
        new Color(32, 201, 151),
        new Color(178, 122, 82),
        new Color(120, 190, 60),
        new Color(74, 144, 255),
        new Color(140, 150, 255),
    };

    public ulong Id { get; set; }

    public string Name { get; set; }

    /// <summary>Which of the colours is theirs, the same for everyone.</summary>
    public int ColorIndex { get; set; }

    public Color Color => Colors[ColorIndex % Colors.Length];

    /// <summary>What decides how the blocks they build are treated.</summary>
    public BuildState State { get; set; }

    /// <summary>What they show of what they are doing (<see cref="Presence"/>).</summary>
    public PeerActivity Activity { get; } = new PeerActivity();

    /// <summary>The first letters of the first two words of the name, or its first letter.</summary>
    public string Initials
    {
        get
        {
            var words = (Name ?? "").Split(new[] { ' ', '_', '-', '.' }, StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? "?" : words.Length == 1 ? Letter(words[0]) : Letter(words[0]) + Letter(words[1]);
        }
    }

    // Two chars where the first letter takes a surrogate pair
    private static string Letter(string word) => (char.IsHighSurrogate(word[0]) && word.Length > 1 ? word.Substring(0, 2) : word.Substring(0, 1)).ToUpperInvariant();
}

/// <summary>What the host needs to know to treat the blocks someone builds as their own editor would.</summary>
/// <param name="EditorOpen">Their editor is open.</param>
/// <param name="MirrorMode">Their mirror mode is on.</param>
/// <param name="OpenedGrid">The grid of the subassembly they work inside, 0 for none.</param>
/// <param name="Opened">That subassembly's id.</param>
public readonly record struct BuildState(bool EditorOpen, bool MirrorMode, long OpenedGrid, Guid Opened)
{
    public void Write(BinaryWriter writer)
    {
        writer.Write(EditorOpen);
        writer.Write(MirrorMode);
        writer.Write(OpenedGrid);
        writer.WriteId(Opened);
    }

    public static BuildState Read(BinaryReader reader) => new BuildState(reader.ReadBoolean(), reader.ReadBoolean(), reader.ReadInt64(), reader.ReadId());
}

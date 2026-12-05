namespace ClientPlugin.Editor;

/// <summary>Numbers of things in messages.</summary>
public static class Counts
{
    public static string Blocks(int count) => count == 1 ? "1 block" : $"{count:N0} blocks";
}

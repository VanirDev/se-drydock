namespace ClientPlugin.Editor;

/// <summary>Numbers of things in messages.</summary>
public static class Counts
{
    public static string Blocks(int count) => count == 1 ? "1 block" : $"{count:N0} blocks";

    public static string FunctionalBlocks(int count) => count == 1 ? "1 functional block" : $"{count:N0} functional blocks";

    public static string Networks(int count) => count == 1 ? "1 network" : $"{count:N0} networks";

    public static string DisconnectedSections(int count) => count == 1 ? "1 disconnected section" : $"{count:N0} disconnected sections";

    /// <summary>The verb that agrees with a count: <paramref name="singular"/> for 1, <paramref name="plural"/> otherwise.</summary>
    public static string Verb(int count, string singular, string plural) => count == 1 ? singular : plural;
}

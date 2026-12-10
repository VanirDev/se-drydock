using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using ClientPlugin.Settings;
using VRage.Utils;

namespace ClientPlugin.Editor;

/// <summary>A part of a release's notes: a section title, a list item (nested by <see cref="Depth"/>) or a paragraph.</summary>
public sealed class ChangelogBlock
{
    public enum Kind
    {
        Section,
        Item,
        Paragraph,
    }

    public ChangelogBlock(Kind type, string text, int depth = 0)
    {
        Type = type;
        Text = text;
        Depth = depth;
    }

    public Kind Type { get; }

    /// <summary>Markdown inline text (see <see cref="UI.RichText"/>), its lines joined.</summary>
    public string Text { get; private set; }

    public int Depth { get; }

    internal void Continue(string line) => Text += " " + line;
}

/// <summary>One version's entry in the changelog.</summary>
public sealed class Release
{
    public Release(string version, DateTime? date)
    {
        Version = version;
        Date = date;
    }

    public string Version { get; }

    public DateTime? Date { get; }

    public List<ChangelogBlock> Blocks { get; } = new List<ChangelogBlock>();
}

/// <summary>
/// The changelog, read from CHANGELOG.md, which Pulsar brings along with the plugin (the Changelog asset in
/// Drydock.xml), and whether the user has read it. Drydock.cfg keeps the version the editor last opened with and
/// whether the changelog was opened since; a new version makes it unread again, and the version card shows NEW until
/// it is opened.
/// </summary>
/// <remarks>
/// The file follows Keep a Changelog: <c>## [1.1.0] - 2026-12-10</c> starts a release (an Unreleased one is left out),
/// <c>### Added</c> a section, <c>-</c>, <c>*</c> or <c>+</c> a list item (nested when indented by two spaces or more),
/// and other lines a paragraph. Lines indented under an item continue it. Everything before the first release, link
/// reference definitions and HTML comments are left out. Inline formatting is <see cref="UI.RichText"/>'s.
/// </remarks>
public static class Changelog
{
    /// <summary>The asset's name in Drydock.xml.</summary>
    public const string AssetName = "Changelog";

    public const string OnlineUrl = "https://github.com/VanirDev/se-drydock/blob/main/CHANGELOG.md";

    /// <summary>A fresh install shows NEW only while the newest release is this recent.</summary>
    private static readonly TimeSpan RecentForNewUsers = TimeSpan.FromDays(7);

    private static readonly Regex ReleaseHeading = new Regex(@"^##\s+\[?(?<version>[^\]\s]+)\]?(?:\s*[-–—]\s*(?<date>\d{4}-\d{2}-\d{2}))?", RegexOptions.Compiled);
    private static readonly Regex ListItem = new Regex(@"^(?<indent>\s*)[-*+]\s+(?<text>.*)$", RegexOptions.Compiled);
    private static readonly Regex LinkDefinition = new Regex(@"^\s*\[[^\]]+\]:\s*\S+", RegexOptions.Compiled);

    private static IReadOnlyList<Release> releases;

    /// <summary>Where Pulsar put CHANGELOG.md, set before the editor first opens. Null with Pulsar before 2.4.</summary>
    public static string FilePath { get; set; }

    /// <summary>The releases, newest first, read the first time they are asked for. Empty if there is no file.</summary>
    public static IReadOnlyList<Release> Releases => releases ??= Load();

    /// <summary>Major.minor.patch of the plugin's assembly (Version.Build.props, or Plugin.cs when Pulsar compiles it).</summary>
    public static readonly string CurrentVersion = VersionOfAssembly();

    /// <summary>The version card shows NEW.</summary>
    public static bool IsUnread => !Config.Current.ChangelogRead && Releases.Count > 0;

    /// <summary>
    /// Called as the editor opens. A version the editor hasn't opened with before makes the changelog unread, except on
    /// a fresh install (no Drydock.cfg yet), where only a recent release does. A Drydock.cfg from 1.0.0 has no version
    /// in it, which counts as an older version, not a fresh install. The editor saves the settings when it closes.
    /// </summary>
    public static void EditorOpened()
    {
        var config = Config.Current;
        if (config.LastOpenedVersion == CurrentVersion)
            return;

        var freshInstall = ConfigStorage.IsNewDeployment && string.IsNullOrEmpty(config.LastOpenedVersion);
        var newest = Releases.FirstOrDefault(release => release.Date.HasValue)?.Date;
        config.LastOpenedVersion = CurrentVersion;
        config.ChangelogRead = freshInstall && !(DateTime.Now - newest <= RecentForNewUsers);
    }

    public static void MarkRead() => Config.Current.ChangelogRead = true;

    private static IReadOnlyList<Release> Load()
    {
        if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath))
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: no changelog, Pulsar 2.4 or newer brings it with the plugin");
            return Array.Empty<Release>();
        }

        try
        {
            return Parse(File.ReadAllLines(FilePath));
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: could not read the changelog {FilePath}: {e}");
            return Array.Empty<Release>();
        }
    }

    /// <summary>The releases in the lines of a CHANGELOG.md, newest (first in the file) first.</summary>
    public static List<Release> Parse(IEnumerable<string> lines)
    {
        var result = new List<Release>();
        Release release = null;
        ChangelogBlock open = null;
        var inComment = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();

            // HTML comments, also over several lines
            if (inComment || line.TrimStart().StartsWith("<!--", StringComparison.Ordinal))
            {
                inComment = !line.Contains("-->");
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                open = null;
                var heading = ReleaseHeading.Match(line);
                var version = heading.Success ? heading.Groups["version"].Value : line.Substring(3).Trim();
                if (version.Equals("Unreleased", StringComparison.OrdinalIgnoreCase))
                {
                    release = null;
                    continue;
                }

                DateTime? date = DateTime.TryParseExact(heading.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out var parsed) ? parsed : null;
                release = new Release(version, date);
                result.Add(release);
                continue;
            }

            if (release == null || LinkDefinition.IsMatch(line))
                continue;

            if (line.Trim().Length == 0)
            {
                open = null;
                continue;
            }

            if (line.StartsWith("#", StringComparison.Ordinal))
            {
                open = null;
                release.Blocks.Add(new ChangelogBlock(ChangelogBlock.Kind.Section, line.TrimStart('#').Trim()));
                continue;
            }

            var item = ListItem.Match(line);
            if (item.Success)
            {
                var depth = Math.Min(2, item.Groups["indent"].Value.Replace("\t", "    ").Length / 2);
                open = new ChangelogBlock(ChangelogBlock.Kind.Item, item.Groups["text"].Value.Trim(), depth);
                release.Blocks.Add(open);
                continue;
            }

            // A line under an item, or the next line of a paragraph
            if (open != null)
            {
                open.Continue(line.Trim());
                continue;
            }

            open = new ChangelogBlock(ChangelogBlock.Kind.Paragraph, line.Trim());
            release.Blocks.Add(open);
        }

        return result;
    }

    private static string VersionOfAssembly()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        return version == null ? "?" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }
}

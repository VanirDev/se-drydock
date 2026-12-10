using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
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
    public string Text { get; }

    public int Depth { get; }
}

/// <summary>One version's entry in the changelog.</summary>
public sealed class ChangelogRelease
{
    public ChangelogRelease(string version, DateTime? date)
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
/// Drydock.xml), and whether the user has seen it: Drydock.cfg keeps the version whose changelog was opened, and the
/// version card shows NEW while that isn't the running version.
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

    public const string OnlineUrl = Plugin.RepositoryUrl + "/blob/main/CHANGELOG.md";

    /// <summary>How long a release counts as recent: see <see cref="NewestIsRecent"/>.</summary>
    private static readonly TimeSpan Recent = TimeSpan.FromDays(7);

    private static readonly Regex ReleaseHeading = new Regex(@"^##\s+\[?(?<version>[^\]\s]+)\]?(?:\s*[-–—]\s*(?<date>\d{4}-\d{2}-\d{2}))?", RegexOptions.Compiled);
    private static readonly Regex ListItem = new Regex(@"^(?<indent>\s*)[-*+]\s+(?<text>.*)$", RegexOptions.Compiled);
    private static readonly Regex LinkDefinition = new Regex(@"^\s*\[[^\]]+\]:\s*\S+", RegexOptions.Compiled);

    private static IReadOnlyList<ChangelogRelease> releases;

    /// <summary>Where Pulsar put CHANGELOG.md, set before the editor first opens. Null with Pulsar before 2.4.</summary>
    public static string FilePath { get; set; }

    /// <summary>The releases, newest first, read the first time they are asked for. Empty if there is no file.</summary>
    public static IReadOnlyList<ChangelogRelease> Releases => releases ??= Load();

    /// <summary>Major.minor.patch of the plugin's assembly (Version.Build.props, or Plugin.cs when Pulsar compiles it).</summary>
    public static readonly string CurrentVersion = VersionOfAssembly();

    /// <summary>
    /// The version card shows NEW: the changelog of the running version hasn't been seen. A Drydock.cfg from 1.0.0 has
    /// no version in it, so an upgrade from it shows NEW too.
    /// </summary>
    public static bool IsUnread => Releases.Count > 0 && Config.Current.ChangelogSeenVersion != CurrentVersion;

    public static void MarkRead() => Config.Current.ChangelogSeenVersion = CurrentVersion;

    /// <summary>
    /// The newest release came out in the last week: the window tags it NEW, and a fresh install shows NEW on the card.
    /// </summary>
    public static bool NewestIsRecent => Releases.Count > 0 && Releases[0].Date is { } date && DateTime.Now - date <= Recent;

    /// <summary>
    /// On a fresh install (no Drydock.cfg yet), the changelog counts as seen unless its newest release is recent, so a
    /// new user isn't shown old news as NEW. Called as the editor opens; the editor saves the settings when it closes.
    /// </summary>
    public static void HideOldNewsOnFreshInstall()
    {
        if (ConfigStorage.IsNewDeployment && string.IsNullOrEmpty(Config.Current.ChangelogSeenVersion) && !NewestIsRecent)
            MarkRead();
    }

    private static IReadOnlyList<ChangelogRelease> Load()
    {
        if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath))
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: no changelog, Pulsar 2.4 or newer brings it with the plugin");
            return Array.Empty<ChangelogRelease>();
        }

        try
        {
            return Parse(File.ReadAllLines(FilePath));
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: could not read the changelog {FilePath}: {e}");
            return Array.Empty<ChangelogRelease>();
        }
    }

    /// <summary>The releases in the lines of a CHANGELOG.md, newest (first in the file) first.</summary>
    public static List<ChangelogRelease> Parse(IEnumerable<string> lines)
    {
        var result = new List<ChangelogRelease>();
        ChangelogRelease release = null;
        var inComment = false;

        // The item or paragraph being read, which the lines after it may continue
        ChangelogBlock.Kind? openKind = null;
        var openDepth = 0;
        var openText = new StringBuilder();

        void Open(ChangelogBlock.Kind kind, string text, int depth = 0)
        {
            Close();
            openKind = kind;
            openDepth = depth;
            openText.Append(text);
        }

        void Close()
        {
            if (openKind is { } kind)
                release.Blocks.Add(new ChangelogBlock(kind, openText.ToString(), openDepth));
            openKind = null;
            openText.Clear();
        }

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
                Close();
                var heading = ReleaseHeading.Match(line);
                var version = heading.Success ? heading.Groups["version"].Value : line.Substring(3).Trim();
                if (version.Equals("Unreleased", StringComparison.OrdinalIgnoreCase))
                {
                    release = null;
                    continue;
                }

                DateTime? date = DateTime.TryParseExact(heading.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out var parsed) ? parsed : null;
                release = new ChangelogRelease(version, date);
                result.Add(release);
                continue;
            }

            if (release == null || LinkDefinition.IsMatch(line))
                continue;

            if (line.Trim().Length == 0)
            {
                Close();
                continue;
            }

            if (line.StartsWith("#", StringComparison.Ordinal))
            {
                Close();
                release.Blocks.Add(new ChangelogBlock(ChangelogBlock.Kind.Section, line.TrimStart('#').Trim()));
                continue;
            }

            var item = ListItem.Match(line);
            if (item.Success)
            {
                var depth = Math.Min(2, item.Groups["indent"].Value.Replace("\t", "    ").Length / 2);
                Open(ChangelogBlock.Kind.Item, item.Groups["text"].Value.Trim(), depth);
                continue;
            }

            // A line under an item, or the next line of a paragraph
            if (openKind != null)
                openText.Append(' ').Append(line.Trim());
            else
                Open(ChangelogBlock.Kind.Paragraph, line.Trim());
        }

        Close();
        return result;
    }

    private static string VersionOfAssembly()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        return version == null ? "?" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }
}

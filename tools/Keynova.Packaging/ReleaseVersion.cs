using System.Globalization;
using System.Text.RegularExpressions;

namespace Keynova.Packaging;

/// <summary>
/// Picks the version a release run builds, so no release fails because a version was already released.
/// <c>&lt;Version&gt;</c> in Directory.Build.props is the lowest version the next release may have: raise it by hand
/// for a minor or major release. When it is already released (or lower than the latest release), the next patch
/// after the latest release is used instead.
/// </summary>
public static partial class ReleaseVersion
{
    public static string Next(string configured, IEnumerable<string> releasedTags)
    {
        var floor = Parse(configured) ?? throw new ArgumentException($"Version '{configured}' must look like 1.2.3.", nameof(configured));

        Version? latest = null;
        foreach (var tag in releasedTags)
        {
            var released = Parse(tag.Trim().TrimStart('v'));
            if (released is not null && (latest is null || released > latest))
            {
                latest = released;
            }
        }

        var next = latest is null || floor > latest ? floor : new Version(latest.Major, latest.Minor, latest.Build + 1);
        return next.ToString(3);
    }

    private static Version? Parse(string text)
    {
        var match = Plain().Match(text);
        if (!match.Success)
        {
            return null;
        }

        return new Version(
            int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"\A(\d{1,9})\.(\d{1,9})\.(\d{1,9})\z")]
    private static partial Regex Plain();
}

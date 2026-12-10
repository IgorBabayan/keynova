using System.Globalization;
using System.Text;

namespace Keynova.Platform.Linux.Desktop;

/// <summary>The [Desktop Entry] group of a .desktop file (freedesktop Desktop Entry Specification 1.5).</summary>
public sealed class DesktopEntry
{
    private readonly Dictionary<string, string> _values;

    private DesktopEntry(Dictionary<string, string> values) => _values = values;

    public string? Type => Get("Type");

    public string? Exec => Get("Exec");

    public string? TryExec => Get("TryExec");

    public string? WorkingDirectory => Get("Path");

    public string? Icon => Get("Icon");

    public string? StartupWmClass => Get("StartupWMClass");

    public bool Terminal => GetBool("Terminal");

    public bool NoDisplay => GetBool("NoDisplay");

    public bool Hidden => GetBool("Hidden");

    public IReadOnlyList<string> OnlyShowIn => GetList("OnlyShowIn");

    public IReadOnlyList<string> NotShowIn => GetList("NotShowIn");

    public IReadOnlyList<string> Categories => GetList("Categories");

    public string? Get(string key) => _values.GetValueOrDefault(key);

    public bool GetBool(string key) => string.Equals(Get(key)?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The best translation for the user's language: Name[uk_UA], then Name[uk], then Name.</summary>
    public string? GetLocalized(string key, string? locale)
    {
        foreach (var candidate in LocaleCandidates(locale))
        {
            if (_values.TryGetValue($"{key}[{candidate}]", out var value))
            {
                return value;
            }
        }

        return Get(key);
    }

    public IReadOnlyList<string> GetList(string key, string? locale = null) => SplitList(locale is null ? Get(key) : GetLocalized(key, locale));

    /// <summary>Whether the entry is shown in the given desktops (XDG_CURRENT_DESKTOP).</summary>
    public bool IsShownIn(IReadOnlyList<string> desktops)
    {
        if (OnlyShowIn.Count > 0 && !OnlyShowIn.Any(d => desktops.Contains(d, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        return !NotShowIn.Any(d => desktops.Contains(d, StringComparer.OrdinalIgnoreCase));
    }

    public static DesktopEntry? Parse(string content)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var inEntry = false;
        var sawEntry = false;
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r').Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (line[0] == '[')
            {
                // Only the first [Desktop Entry] group matters; actions and other groups are ignored.
                inEntry = line == "[Desktop Entry]" && !sawEntry;
                sawEntry |= inEntry;
                continue;
            }

            var equals = line.IndexOf('=');
            if (!inEntry || equals <= 0)
            {
                continue;
            }

            var key = line[..equals].Trim();
            values.TryAdd(key, Unescape(line[(equals + 1)..].Trim()));
        }

        return sawEntry ? new DesktopEntry(values) : null;
    }

    public static DesktopEntry? Load(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Length > 1024 * 1024 ? null : Parse(File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The general escapes of string values: \s \n \t \r \\.</summary>
    public static string Unescape(string value)
    {
        if (!value.Contains('\\', StringComparison.Ordinal))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                var next = value[++i];
                builder.Append(next switch
                {
                    's' => ' ',
                    'n' => '\n',
                    't' => '\t',
                    'r' => '\r',
                    '\\' => '\\',
                    // Kept for list values ("a\;b") and unknown escapes.
                    _ => "\\" + next,
                });
            }
            else
            {
                builder.Append(value[i]);
            }
        }

        return builder.ToString();
    }

    private static IReadOnlyList<string> SplitList(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        var items = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length && value[i + 1] == ';')
            {
                current.Append(';');
                i++;
            }
            else if (value[i] == ';')
            {
                Add();
            }
            else
            {
                current.Append(value[i]);
            }
        }

        Add();
        return items;

        void Add()
        {
            var item = current.ToString().Trim();
            if (item.Length > 0)
            {
                items.Add(item);
            }

            current.Clear();
        }
    }

    private static IEnumerable<string> LocaleCandidates(string? locale)
    {
        // "uk_UA.UTF-8@euro" → uk_UA@euro, uk_UA, uk@euro, uk
        if (string.IsNullOrEmpty(locale) || locale is "C" or "POSIX")
        {
            yield break;
        }

        var modifier = locale.IndexOf('@') is var at and >= 0 ? locale[at..] : string.Empty;
        var core = locale.Split('@')[0].Split('.')[0];
        var language = core.Split('_')[0];
        if (core.Contains('_'))
        {
            if (modifier.Length > 0)
            {
                yield return core + modifier;
            }

            yield return core;
        }

        if (modifier.Length > 0)
        {
            yield return language + modifier;
        }

        yield return language;
    }

    public static string? UserLocale(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        return new[] { "LC_ALL", "LC_MESSAGES", "LANG" }.Select(environment).FirstOrDefault(v => !string.IsNullOrEmpty(v))
            ?? CultureInfo.CurrentUICulture.Name.Replace('-', '_');
    }
}

/// <summary>Turns an Exec value into a program and separate arguments, as the specification describes. No shell is involved.</summary>
public static class ExecLine
{
    /// <returns>The program and its arguments, or null when the line is malformed.</returns>
    public static IReadOnlyList<string>? Parse(string exec, string? name = null, string? icon = null, string? desktopFile = null)
    {
        var arguments = new List<string>();
        var current = new StringBuilder();
        var hasToken = false;
        var quoted = false;
        for (var i = 0; i < exec.Length; i++)
        {
            var c = exec[i];
            if (quoted)
            {
                if (c == '\\' && i + 1 < exec.Length && exec[i + 1] is '"' or '`' or '$' or '\\')
                {
                    current.Append(exec[++i]);
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    current.Append(c);
                }

                continue;
            }

            if (c == '"')
            {
                quoted = true;
                hasToken = true;
            }
            else if (c is ' ' or '\t')
            {
                Flush();
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }

        if (quoted)
        {
            return null;
        }

        Flush();
        return arguments.Count == 0 ? null : arguments;

        void Flush()
        {
            if (!hasToken)
            {
                return;
            }

            var token = current.ToString();
            current.Clear();
            hasToken = false;
            switch (token)
            {
                // Keynova opens applications without files or URLs, so these expand to nothing.
                case "%f" or "%F" or "%u" or "%U" or "%d" or "%D" or "%n" or "%N" or "%v" or "%m":
                    return;
                case "%i":
                    if (!string.IsNullOrEmpty(icon))
                    {
                        arguments.Add("--icon");
                        arguments.Add(icon);
                    }

                    return;
                default:
                    arguments.Add(ExpandFieldCodes(token, name, desktopFile));
                    return;
            }
        }
    }

    private static string ExpandFieldCodes(string token, string? name, string? desktopFile)
    {
        if (!token.Contains('%', StringComparison.Ordinal))
        {
            return token;
        }

        var builder = new StringBuilder(token.Length);
        for (var i = 0; i < token.Length; i++)
        {
            if (token[i] != '%' || i + 1 >= token.Length)
            {
                builder.Append(token[i]);
                continue;
            }

            var code = token[++i];
            builder.Append(code switch
            {
                '%' => "%",
                'c' => name ?? string.Empty,
                'k' => desktopFile ?? string.Empty,
                _ => string.Empty,
            });
        }

        return builder.ToString();
    }
}

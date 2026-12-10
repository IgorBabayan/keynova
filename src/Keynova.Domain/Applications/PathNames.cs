namespace Keynova.Domain.Applications;

/// <summary>
/// File-name helpers that understand both '\' and '/' separators regardless of the current OS,
/// so Windows paths are handled identically when processed (or tested) elsewhere.
/// </summary>
public static class PathNames
{
    public static string GetFileName(string path)
    {
        var index = path.AsSpan().LastIndexOfAny('\\', '/');
        return index < 0 ? path : path[(index + 1)..];
    }

    public static string GetFileNameWithoutExtension(string path)
    {
        var name = GetFileName(path);
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? name : name[..dot];
    }
}

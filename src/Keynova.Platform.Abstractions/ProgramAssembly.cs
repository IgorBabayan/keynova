using System.Reflection;

namespace Keynova.Platform.Abstractions;

/// <summary>Finds Keynova's own assembly file, needed to start it again when it runs as "dotnet keynova.dll" (development).</summary>
public static class ProgramAssembly
{
    /// <summary>The program's .dll; null in the released app, which is one native program without assemblies.</summary>
    public static string? FilePath => Find(AppContext.BaseDirectory, Assembly.GetEntryAssembly()?.GetName().Name);

    // Not Assembly.Location: it is always empty in a Native AOT program.
    internal static string? Find(string directory, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var path = Path.Combine(directory, name + ".dll");
        return File.Exists(path) ? path : null;
    }
}

using Keynova.Packaging;

// keynova-pack <names|windows|linux|macos> --version 1.2.3 --rid linux-x64 [--publish DIR --out DIR --repo DIR --maintainer "Name <email>"]
// keynova-pack next-version --version 1.2.3 [--released "v1.2.3 v1.2.2 ..."]
return Cli.Run(args, Console.Out, Console.Error);

namespace Keynova.Packaging
{
    public static class Cli
    {
        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            try
            {
                if (args.Length == 0)
                {
                    throw new ArgumentException("Usage: keynova-pack <names|windows|linux|macos> --version X.Y.Z --rid RID [--publish DIR] [--out DIR] [--repo DIR] [--maintainer TEXT]"
                        + " | keynova-pack next-version --version X.Y.Z [--released TAGS]");
                }

                var options = Options(args.Skip(1).ToArray());
                if (args[0] == "next-version")
                {
                    // Released tags separated by whitespace (one per line from the GitHub API); none for the first release.
                    var released = options.TryGetValue("released", out var tags) ? tags.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : [];
                    output.WriteLine($"version={ReleaseVersion.Next(Required(options, "version"), released)}");
                    return 0;
                }

                var release = new Release(Required(options, "version"), Required(options, "rid"));
                switch (args[0])
                {
                    case "names":
                        // KEY=VALUE lines, ready to append to $GITHUB_OUTPUT.
                        output.WriteLine($"tag={release.Tag}");
                        foreach (var (key, name) in release.Artifacts)
                        {
                            output.WriteLine($"{key}={name}");
                        }

                        return 0;
                    case "windows":
                        var windows = WindowsPackaging.Prepare(release, Required(options, "publish"), Required(options, "out"), Required(options, "repo"));
                        output.WriteLine($"zip={windows.Zip}");
                        output.WriteLine($"script={windows.SetupScript}");
                        return 0;
                    case "linux":
                        var linux = LinuxPackaging.Prepare(release, Required(options, "publish"), Required(options, "out"), Required(options, "repo"), Required(options, "maintainer"));
                        output.WriteLine($"appdir={linux.AppDir}");
                        output.WriteLine($"debroot={linux.DebianRoot}");
                        output.WriteLine($"spec={linux.RpmSpec}");
                        return 0;
                    case "macos":
                        var mac = MacPackaging.Prepare(release, Required(options, "publish"), Required(options, "out"), Required(options, "repo"));
                        output.WriteLine($"app={mac.AppBundle}");
                        output.WriteLine($"dmgroot={mac.DiskImageRoot}");
                        output.WriteLine($"entitlements={mac.Entitlements}");
                        return 0;
                    default:
                        throw new ArgumentException($"Unknown command '{args[0]}'.");
                }
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
            {
                error.WriteLine(e.Message);
                return 1;
            }
        }

        internal static Dictionary<string, string> Options(string[] args)
        {
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < args.Length; i += 2)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                {
                    throw new ArgumentException($"Expected '--name value' at '{args[i]}'.");
                }

                options[args[i][2..]] = args[i + 1];
            }

            return options;
        }

        private static string Required(Dictionary<string, string> options, string name) =>
            options.TryGetValue(name, out var value) && value.Length > 0 ? value : throw new ArgumentException($"--{name} is required.");
    }
}

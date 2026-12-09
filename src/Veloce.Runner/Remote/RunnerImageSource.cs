using System.Security.Cryptography;
using System.Text;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Remote;

internal static class RunnerImageSource
{
    public const string ProvidersPrefix = "src/Veloce.Runner/Providers/";

    public static string? ComputeHash(Repository repo)
    {
        var files = new List<string>();
        if (File.Exists(Path.Combine(repo.Root, "global.json")))
            files.Add("global.json");

        foreach (var folder in new[] { "src/Veloce.Runner", "tools/runner" })
        {
            var full = Path.Combine(repo.Root, folder);
            if (!Directory.Exists(full))
                continue;

            foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(repo.Root, file).Replace(Path.DirectorySeparatorChar, '/');
                if (!relative.Split('/').Any(part => part is "bin" or "obj")
                    && !relative.StartsWith(ProvidersPrefix, StringComparison.Ordinal))
                    files.Add(relative);
            }
        }

        if (files.Count == 0)
            return null;

        files.Sort(StringComparer.Ordinal);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] separator = [0];
        foreach (var path in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(path));
            hash.AppendData(separator);
            hash.AppendData(File.ReadAllBytes(Path.Combine(repo.Root, path)));
            hash.AppendData(separator);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

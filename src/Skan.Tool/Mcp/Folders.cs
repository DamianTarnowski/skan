namespace Skan.Tool.Mcp;

/// <summary>The folders a server may read from. A path is judged by where it really leads, after every link on the way has been followed.</summary>
internal sealed class Folders
{
    private const int MostLinks = 40;
    private static readonly StringComparison Comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string[] _real;

    /// <summary>The folders as they were given, in full.</summary>
    public IReadOnlyList<string> Roots { get; }

    /// <exception cref="DirectoryNotFoundException">One of them does not exist.</exception>
    public Folders(IEnumerable<string> roots)
    {
        Roots = [.. roots.Select(Path.GetFullPath).Distinct()];
        foreach (var root in Roots) if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"The folder {root} does not exist.");
        _real = [.. Roots.Select(r => Real(r) ?? throw new DirectoryNotFoundException($"The folder {r} cannot be followed."))];
    }

    /// <summary>
    /// The file a path leads to, which is the one to open; null with a reason when it may not be read. Whether a file outside exists is not told.
    /// </summary>
    public string? Find(string path, out string? problem)
    {
        problem = "The path is not valid.";
        if (path.Length is 0 or > 4096 || path.Contains('\0')) return null;
        if (OperatingSystem.IsWindows() && (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) || path.LastIndexOf(':') > 1)) return null; // devices, other machines, streams of a file
        problem = $"The path is outside of the folders this server may read: {string.Join(", ", Roots)}.";
        var inside = false;
        foreach (var root in Roots)
        {
            string? real;
            try
            {
                // An absolute path stays what it is, whatever the root.
                real = Real(Path.GetFullPath(path, root));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                continue;
            }
            if (real is null || !_real.Any(r => Holds(r, real))) continue;
            inside = true;
            if (!File.Exists(real)) continue;
            problem = null;
            return real;
        }
        if (inside) problem = "There is no such file. A path is relative to the folder of the server, or absolute.";
        return null;
    }

    private static bool Holds(string root, string path)
    {
        if (!path.StartsWith(root, Comparison)) return false;
        return path.Length == root.Length || Path.EndsInDirectorySeparator(root) || path[root.Length] == Path.DirectorySeparatorChar;
    }

    /// <summary>The path with every link on the way replaced by where it leads; null when they go round in circles.</summary>
    private static string? Real(string full)
    {
        var links = 0;
        var top = Path.GetPathRoot(full)!;
        var made = top;
        var left = new Stack<string>(Parts(full, top));
        while (left.TryPop(out var part))
        {
            var next = Path.Combine(made, part);
            // Asked without following, because each step is followed here.
            if (new FileInfo(next).LinkTarget is not { } target) { made = next; continue; }
            if (++links > MostLinks) return null;
            if (OperatingSystem.IsWindows() && target.StartsWith(@"\\?\", StringComparison.Ordinal)) target = target[4..];
            // The target may itself go through links, so it is walked from its start.
            var whole = Path.GetFullPath(target, made);
            foreach (var piece in Parts(whole, Path.GetPathRoot(whole)!)) left.Push(piece);
            made = Path.GetPathRoot(whole)!;
        }
        return made;

        // The last one first, as they go on the stack.
        static IEnumerable<string> Parts(string path, string root) => path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Reverse();
    }
}

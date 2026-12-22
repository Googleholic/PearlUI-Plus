namespace PearUI.Launcher;

/// <summary>
/// Folders whose contents nobody looks for by name: build output, packages, caches, Windows' own. They are not gone through, and what
/// changes in them is not followed. Plain C# so the tests can link it.
/// </summary>
internal static class FileNoise
{
    private static readonly HashSet<string> Always = new(StringComparer.OrdinalIgnoreCase)
    {
        // Windows and installed programs (apps are found by their own names)
        "$RECYCLE.BIN", "$WINDOWS.~BT", "$WinREAgent", "System Volume Information", "Recovery", "Config.Msi", "Windows", "Windows.old", "WindowsApps", "WpSystem", "WUDownloadCache",
        "DeliveryOptimization", "OneDriveTemp", "msdownld.tmp", "Program Files", "Program Files (x86)", "ProgramData", "AppData", "XboxGames", "SteamLibrary", "steamapps",
        // code
        ".git", ".hg", ".svn", "node_modules", "bower_components", "bin", "obj", "__pycache__", "site-packages", "dist-packages", ".venv", "venv", ".tox", ".vs", ".idea",
        ".gradle", ".m2", ".nuget", ".cargo", ".rustup", ".next", ".nuxt", ".svelte-kit", ".turbo", ".parcel-cache", ".dart_tool", ".pnpm-store", ".npm", ".yarn", "go-build", "gopath",
        ".fingerprint", ".terraform",
        // pictures and video
        "CacheClip", "Media Cache Files", "Media Cache", "OptimizedMedia",
        // Google Drive's and other bins
        ".Trash", ".Trashes", ".Spotlight-V100", ".fseventsd", ".tmp.drivedownload", ".tmp.driveupload",
    };

    /// <summary>Common words that only mean build output when the project they belong to is beside them.</summary>
    private static readonly (string Folder, string[] Beside)[] BuildOutput =
    {
        ("target", new[] { "Cargo.toml", "pom.xml", "build.sbt" }),
        ("build", new[] { "build.gradle", "build.gradle.kts", "pubspec.yaml", "package.json", "CMakeLists.txt", "setup.py", "pyproject.toml" }),
        ("dist", new[] { "package.json", "setup.py", "pyproject.toml" }),
        ("out", new[] { "package.json", "build.gradle", "CMakeLists.txt" }),
        ("vendor", new[] { "composer.json", "go.mod", "Gemfile" }),
        ("platforms", new[] { "platform-tools", "build-tools" }), ("sources", new[] { "platform-tools", "build-tools" }), ("ndk", new[] { "platform-tools", "build-tools" }), ("system-images", new[] { "platform-tools", "build-tools" }),
    };

    /// <summary>By its name alone.</summary>
    public static bool Is(ReadOnlySpan<char> folder) =>
        Always.GetAlternateLookup<ReadOnlySpan<char>>().Contains(folder) || folder.EndsWith("cache", StringComparison.OrdinalIgnoreCase) || folder.EndsWith("caches", StringComparison.OrdinalIgnoreCase)
        || folder.EndsWith(".lrdata", StringComparison.OrdinalIgnoreCase);

    /// <param name="parent">The name of the folder it is in.</param>
    /// <param name="beside">Whether something with this name is in the same folder.</param>
    public static bool Is(string folder, string parent, Func<string, bool> beside)
    {
        if (Is(folder)) return true;
        // Whole copies of a project, made for a while by coding tools.
        if (folder.Equals("worktrees", StringComparison.OrdinalIgnoreCase) && parent is ".claude" or ".git") return true;
        foreach (var (name, files) in BuildOutput)
            if (folder.Equals(name, StringComparison.OrdinalIgnoreCase)) return files.Any(beside);
        return false;
    }

    /// <summary>Whether a path below <paramref name="root"/> goes through a folder that is noise by name.</summary>
    public static bool Inside(string root, string path)
    {
        if (path.Length <= root.Length) return false;
        var rest = path.AsSpan(root.Length).TrimStart('\\');
        for (int cut; (cut = rest.IndexOf('\\')) >= 0; rest = rest[(cut + 1)..])
            if (Is(rest[..cut])) return true;
        return false;
    }

    public static bool LeftAlone(string path, IReadOnlyList<string> folders)
    {
        foreach (string f in folders)
            if (path.StartsWith(f, StringComparison.OrdinalIgnoreCase) && (path.Length == f.Length || path[f.Length] == '\\' || f.EndsWith('\\'))) return true;
        return false;
    }
}

using Newtonsoft.Json.Linq;

internal static class PureGreenAuditChecks
{
    internal static readonly (string Name, Action Run)[] Tests =
    [
        ("production source contains zero automation IPC or travel dependencies", NoAutomationReferences),
        ("STrainHelper manifest uses standalone pure-green S-train metadata", ManifestCheck),
    ];

    private static string ResolveRepoRoot()
    {
        if (Directory.Exists("HuntHelper"))
            return Path.GetFullPath(".");
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "HuntHelper.sln")) &&
                Directory.Exists(Path.Combine(dir.FullName, "HuntHelper")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Path.GetFullPath(".");
    }

    private static void NoAutomationReferences()
    {
        var sourceDir = Path.Combine(ResolveRepoRoot(), "HuntHelper");
        if (!Directory.Exists(sourceDir))
            throw new Exception($"HuntHelper source directory not found at {sourceDir}");

        string[] forbiddenTokens =
        [
            "Lifestream",
            "vnavmesh",
            "GetIpcSubscriber",
            "TeleportManager",
            "NavigationManager",
            "HuntAutomationManager",
            "HuntFinderUI",
            "ATrainAutoBroadcaster",
            "HuntCrystalTravel",
        ];

        foreach (var file in Directory.EnumerateFiles(sourceDir, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            if (rel.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;

            var text = File.ReadAllText(file);
            foreach (var token in forbiddenTokens)
            {
                if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"Forbidden automation reference '{token}' found in {rel}");
            }
        }
    }

    private static void ManifestCheck()
    {
        var rootDir = ResolveRepoRoot();
        var csprojPath = Path.Combine(rootDir, "HuntHelper", "HuntHelper.csproj");
        var csprojText = File.ReadAllText(csprojPath);
        if (!csprojText.Contains("Dalamud.NET.Sdk/15.", StringComparison.Ordinal))
            throw new Exception("HuntHelper.csproj must target Dalamud.NET.Sdk 15");
        if (!csprojText.Contains("<AssemblyName>STrainHelper</AssemblyName>", StringComparison.Ordinal))
            throw new Exception("HuntHelper.csproj AssemblyName must be STrainHelper");

        var path = Path.Combine(rootDir, "HuntHelper", "STrainHelper.json");
        var root = JObject.Parse(File.ReadAllText(path));
        if (root.Value<string>("InternalName") != "STrainHelper")
            throw new Exception("STrainHelper.json InternalName mismatch");
        if (root.Value<string>("Name") != "S车助手")
            throw new Exception("STrainHelper.json Name mismatch");
        var repoUrl = root.Value<string>("RepoUrl") ?? string.Empty;
        if (!repoUrl.StartsWith("https://github.com/Laficia/STrainHelper", StringComparison.Ordinal))
            throw new Exception($"Unexpected RepoUrl: {repoUrl}");
    }
}

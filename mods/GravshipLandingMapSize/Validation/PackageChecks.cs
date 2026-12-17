using System.Xml.Linq;

internal static class PackageChecks
{
    internal static void Run(string directory)
    {
        XDocument about = XDocument.Load(Path.Combine(directory, "About", "About.xml"));
        string? pkgId = (string?)about.Root!.Element("packageId");
        Require(pkgId == "whitegiver.odyssey.gravshiplandingmapsize", "Expected packageId whitegiver.odyssey.gravshiplandingmapsize");

        HashSet<string?> deps = about.Root.Element("modDependencies")!.Elements("li")
            .Select(li => (string?)li.Element("packageId"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Require(deps.SetEquals(["brrainz.harmony", "ludeon.rimworld.odyssey"]), "Required dependencies are Harmony + Odyssey only (Map Preview is optional)");

        HashSet<string?> loadAfter = about.Root.Element("loadAfter")!.Elements("li")
            .Select(li => (string?)li.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Require(loadAfter.Contains("m00nl1ght.mappreview"), "loadAfter includes m00nl1ght.mappreview");

        XDocument loadFolders = XDocument.Load(Path.Combine(directory, "LoadFolders.xml"));
        string[] v17 = loadFolders.Root!.Element("v1.7")!.Elements("li").Select(x => x.Value).ToArray();
        Require(v17.SequenceEqual(["/", "1.7"]), "LoadFolders v1.7 includes / and 1.7");

        string[] Keys(string lang) => XDocument.Load(Path.Combine(directory, "Languages", lang, "Keyed", "GravshipLandingMapSize.xml"))
            .Root!.Elements().Select(e => e.Name.LocalName).Order().ToArray();

        string[] zhKeys = Keys("ChineseSimplified");
        string[] enKeys = Keys("English");
        Require(zhKeys.Length >= 15 && zhKeys.SequenceEqual(enKeys), "Simplified Chinese and English keyed XML have identical non-empty key sets");

        Console.WriteLine($"PASS: package metadata & {zhKeys.Length} bilingual keyed strings verified.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

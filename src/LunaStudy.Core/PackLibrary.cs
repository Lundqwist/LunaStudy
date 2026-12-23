namespace LunaStudy.Core;

/// <summary>Research files: the ones shipped with the app and the ones the user has imported.</summary>
public sealed class PackLibrary(string builtInFolder, string importFolder)
{
    public List<Pack> Load()
    {
        var packs = new Dictionary<string, Pack>(StringComparer.OrdinalIgnoreCase);
        // Imported files come last, so a newer version replaces the shipped one with the same title.
        foreach (var folder in new[] { builtInFolder, importFolder })
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.md").Order(StringComparer.OrdinalIgnoreCase))
            {
                var pack = Read(file);
                if (pack.Domains.Count > 0) packs[pack.Title] = pack;
            }
        }
        return [.. packs.Values.OrderBy(p => p.Title, StringComparer.OrdinalIgnoreCase)];
    }

    public Pack Import(string file)
    {
        var pack = Read(file);
        if (!pack.Questions.Any() && !pack.Topics.Any(t => t.Notes.Length > 0))
            throw new InvalidDataException(
                "No research found in the file. It needs \"## Domain\" and \"### Topic\" headings, see docs/FORMAT.md.");
        Directory.CreateDirectory(importFolder);
        var name = string.Concat(pack.Title.Split(Path.GetInvalidFileNameChars())).Trim();
        File.Copy(file, Path.Combine(importFolder, name + ".md"), overwrite: true);
        return pack;
    }

    private static Pack Read(string file) =>
        ResearchParser.Parse(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file));
}

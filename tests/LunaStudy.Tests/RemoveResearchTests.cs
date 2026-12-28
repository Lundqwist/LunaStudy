using System.IO.Compression;
using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

/// <summary>Removing imported research from the library.</summary>
public sealed class RemoveResearchTests : IDisposable
{
    private readonly string sandbox = Directory.CreateTempSubdirectory("lunastudy-remove-").FullName;
    private readonly string shipped;
    private readonly string imports;
    private readonly PackLibrary library;

    public RemoveResearchTests()
    {
        shipped = Path.Combine(sandbox, "shipped");
        imports = Path.Combine(sandbox, "imports");
        Directory.CreateDirectory(shipped);
        library = new PackLibrary(shipped, imports);
    }

    public void Dispose() => Directory.Delete(sandbox, true);

    private static string Research(string title, string note = "A note.") => $"# {title}\n\n## Area\n### Topic\n{note}\n";

    private static byte[] ZipWithImage(string title)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] data)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
            Add("research.md", Encoding.UTF8.GetBytes(Research(title, "A note.\n![A graph](images/graph.png)")));
            Add("images/graph.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);
        }
        return stream.ToArray();
    }

    private IEnumerable<string> Titles => library.Load().Select(p => p.Title);

    [Fact]
    public void Only_the_chosen_research_is_removed()
    {
        library.Import(Research("Biology"), "x");
        library.Import(Research("Biology 2"), "x");

        library.Remove("Biology");

        Assert.Equal(["Biology 2"], Titles);
        Assert.Single(Directory.EnumerateFileSystemEntries(imports));
    }

    [Fact]
    public void A_zip_is_removed_with_its_images()
    {
        library.Import("x.zip", ZipWithImage("Graphs"));
        Assert.Equal(1, Assert.Single(library.Load()).ImageCount);

        library.Remove("Graphs");

        Assert.Empty(library.Load());
        Assert.Empty(Directory.EnumerateFileSystemEntries(imports));
    }

    [Fact]
    public void Letter_case_does_not_matter_as_when_importing()
    {
        library.Import(Research("Biology"), "x");

        Assert.True(library.CanRemove("BIOLOGY"));
        library.Remove("BIOLOGY");

        Assert.Empty(library.Load());
    }

    [Fact]
    public void Research_that_came_with_the_app_cannot_be_removed()
    {
        File.WriteAllText(Path.Combine(shipped, "Exam.md"), Research("Exam"));

        Assert.False(library.CanRemove("Exam"));
        library.Remove("Exam");

        Assert.Equal(["Exam"], Titles);
    }

    [Fact]
    public void Removing_an_own_version_brings_back_the_one_that_came_with_the_app()
    {
        File.WriteAllText(Path.Combine(shipped, "Exam.md"), Research("Exam", "Shipped."));
        library.Import(Research("Exam", "Own."), "x");
        Assert.Contains("Own.", library.Load()[0].Topics.First().Notes.ToString());

        Assert.True(library.CanRemove("Exam"));
        library.Remove("Exam");

        Assert.Contains("Shipped.", Assert.Single(library.Load()).Topics.First().Notes.ToString());
        Assert.False(library.CanRemove("Exam"));
    }

    [Fact]
    public void Nothing_happens_for_an_unknown_title_or_without_a_folder()
    {
        Assert.False(library.CanRemove("Nothing"));
        library.Remove("Nothing");
        library.Import(Research("Biology"), "x");
        library.Remove("Nothing");

        Assert.Equal(["Biology"], Titles);
    }

    [Fact]
    public void Removed_research_can_be_imported_again()
    {
        library.Import(Research("Biology"), "x");
        library.Remove("Biology");
        library.Import(Research("Biology", "New."), "x");

        Assert.Contains("New.", Assert.Single(library.Load()).Topics.First().Notes.ToString());
    }

    [Fact]
    public void Research_that_is_in_use_stays_whole()
    {
        // Only Windows refuses to move a folder with an open file.
        if (!OperatingSystem.IsWindows()) return;
        library.Import("x.zip", ZipWithImage("Graphs"));
        var image = Directory.EnumerateFiles(imports, "*.png", SearchOption.AllDirectories).Single();
        using (new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => library.Remove("Graphs"));

        Assert.Equal(1, Assert.Single(library.Load()).ImageCount);
    }
}

using System.Net;
using System.Text;
using LunaStudy.Core;

namespace LunaStudy.Tests;

public class ResearchDraftTests
{
    /// <summary>Answers instead of the network. A path with "missing" in it is not found.</summary>
    private sealed class Web : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        /// <summary>Addresses that are not found until they are taken out of here.</summary>
        public HashSet<string> Down { get; } = [];
        /// <summary>Asking for this address cancels, and never answers.</summary>
        public (string Address, CancellationTokenSource Source)? Stop { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var address = request.RequestUri!.AbsoluteUri;
            lock (Asked) Asked.Add(address);
            if (Stop is { } stop && stop.Address == address)
            {
                stop.Source.Cancel();
                await Task.Delay(Timeout.Infinite, cancel);
            }
            if (Down.Contains(address) || address.Contains("missing"))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(Text(address)));
            content.Headers.TryAddWithoutValidation("Content-Type", "text/plain; charset=utf-8");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }

    /// <summary>Told at once, unlike <see cref="Progress{T}"/>.</summary>
    private sealed class Told(Action<(int Number, int Count, string Origin)>? then = null)
        : IProgress<(int Number, int Count, string Origin)>
    {
        public List<(int Number, int Count, string Origin)> All { get; } = [];

        public void Report((int Number, int Count, string Origin) value)
        {
            All.Add(value);
            then?.Invoke(value);
        }
    }

    /// <summary>Text that is long enough to be a source, and tells where it came from.</summary>
    private static string Text(string from) =>
        string.Join("\n", Enumerable.Range(1, 20).Select(i => $"Line {i} of {from} is here to be read."));

    private static (string Name, byte[] Data) File(string name, string? text = null) =>
        (name, Encoding.UTF8.GetBytes(text ?? Text(name)));

    private static async Task Read(ResearchDraft draft, Web web, bool failedToo = false, Told? told = null)
    {
        using var pages = new WebPages(web);
        await draft.ReadAsync(pages, failedToo, told);
    }

    private static string[] Origins(ResearchDraft draft) => [.. draft.Sources.Select(s => s.Origin)];

    // Length

    [Theory]
    [InlineData(0, TextLength.Short)]
    [InlineData(19_999, TextLength.Short)]
    [InlineData(20_000, TextLength.Enough)]
    [InlineData(59_999, TextLength.Enough)]
    [InlineData(60_000, TextLength.Long)]
    [InlineData(int.MaxValue, TextLength.Long)]
    public void The_length_is_told_apart_at_the_limits(int characters, TextLength length) =>
        Assert.Equal(length, ResearchDraft.LengthOf(characters));

    // Replaced

    private static readonly Pack[] Packs = [new() { Title = "Other" }, new() { Title = "Network Basics" }];

    [Theory]
    [InlineData("Network Basics")]
    [InlineData("network basics")]
    [InlineData("NETWORK BASICS")]
    [InlineData("  Network    Basics  ")]
    [InlineData("Network\tBasics\r\n")]
    public void A_title_that_differs_in_case_or_spaces_replaces_the_pack(string title) =>
        Assert.Same(Packs[1], ResearchDraft.Replaced(title, Packs));

    [Theory]
    [InlineData("")]
    [InlineData("    ")]
    [InlineData("\t\r\n")]
    [InlineData("Network")]
    [InlineData("NetworkBasics")]
    [InlineData("Network Basics 2")]
    public void An_empty_or_other_title_replaces_nothing(string title) =>
        Assert.Null(ResearchDraft.Replaced(title, Packs));

    [Fact]
    public void An_empty_title_replaces_nothing_even_next_to_a_pack_without_one() =>
        Assert.Null(ResearchDraft.Replaced("  ", [new Pack()]));

    [Fact]
    public void A_very_long_title_is_compared_in_full()
    {
        var title = new string('a', 100_000);
        var pack = new Pack { Title = title };
        Assert.Same(pack, ResearchDraft.Replaced(title.ToUpperInvariant(), [pack]));
        Assert.Null(ResearchDraft.Replaced(title + "a", [pack]));
    }

    // Addresses

    [Fact]
    public void Typed_addresses_are_moved_to_the_sources_once_each_and_in_order()
    {
        var draft = new ResearchDraft { NewAddresses = "example.com/b\r\n\r\n  example.com/a  \nhttps://example.com/b" };
        Assert.Empty(draft.AddAddresses());
        Assert.Equal(["https://example.com/b", "https://example.com/a"], Origins(draft));
        Assert.Equal("", draft.NewAddresses);
        Assert.All(draft.Sources, s => Assert.False(s.IsFile));
    }

    [Fact]
    public void An_address_that_is_already_there_is_reported_and_not_added()
    {
        var draft = new ResearchDraft { NewAddresses = "example.com/a" };
        draft.AddAddresses();
        draft.NewAddresses = "HTTPS://EXAMPLE.COM/a\nexample.com/A\nexample.com/a?page=2";
        Assert.Equal(["HTTPS://EXAMPLE.COM/a"], draft.AddAddresses());
        // The path and the question part can name other pages.
        Assert.Equal(3, draft.Sources.Count);
    }

    [Fact]
    public void Addresses_that_differ_only_after_the_hash_sign_are_one_page()
    {
        var draft = new ResearchDraft { NewAddresses = "example.com/a#one\nexample.com/a#two" };
        Assert.Empty(draft.AddAddresses());
        Assert.Single(draft.Sources);
        draft.NewAddresses = "example.com/a#three";
        Assert.Equal(["https://example.com/a#three"], draft.AddAddresses());
        Assert.Single(draft.Sources);
    }

    [Fact]
    public async Task An_address_that_failed_is_read_again_when_it_is_typed_again()
    {
        var web = new Web { Down = { "https://example.com/a" } };
        var draft = new ResearchDraft { NewAddresses = "example.com/a" };
        draft.AddAddresses();
        await Read(draft, web);
        Assert.Equal(1, draft.Failed);

        draft.NewAddresses = "example.com/a#again";
        Assert.Empty(draft.AddAddresses());
        Assert.Single(draft.Sources);
        Assert.Equal((1, 0), (draft.Unread, draft.Failed));

        web.Down.Clear();
        await Read(draft, web);
        Assert.Equal(2, web.Asked.Count);
        Assert.NotEmpty(Assert.Single(draft.Texts).Text);
    }

    [Theory]
    [InlineData("ftp://example.com/a")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData(@"C:\notes\a.txt")]
    [InlineData("//")]
    [InlineData("two words")]
    public async Task An_invalid_address_is_kept_and_reported_as_a_problem_without_being_fetched(string address)
    {
        var web = new Web();
        var draft = new ResearchDraft { NewAddresses = address };
        draft.AddAddresses();
        await Read(draft, web);
        var source = Assert.Single(draft.Sources);
        Assert.Equal(address, source.Origin);
        Assert.Null(source.Result!.Source);
        Assert.Contains("not a web address", source.Result.Problem);
        Assert.Empty(web.Asked);
        Assert.Equal(1, draft.Failed);
    }

    [Fact]
    public void The_list_of_addresses_gives_each_page_once_with_what_tells_it_apart()
    {
        var found = WebPages.Addresses("example.com/a#x\nexample.com/a#y\nftp://x\nftp://x\n\n");
        Assert.Equal([("https://example.com/a", "https://example.com/a#x"), ("ftp://x", "ftp://x")], found);
    }

    // Files

    [Fact]
    public void The_same_file_twice_is_added_once_and_reported()
    {
        var draft = new ResearchDraft();
        Assert.Equal(["a.txt"], draft.AddFiles([File("a.txt"), File("a.txt")]));
        Assert.Equal(["A.TXT"], draft.AddFiles([("A.TXT", File("a.txt").Data)]));
        var source = Assert.Single(draft.Sources);
        Assert.True(source.IsFile);
        Assert.Equal("a.txt", source.Origin);
    }

    [Fact]
    public async Task A_file_that_has_been_read_is_still_known_when_it_is_added_again()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([File("a.txt")]);
        await Read(draft, new Web());
        Assert.Equal(["a.txt"], draft.AddFiles([File("a.txt")]));
        Assert.Equal(0, draft.Unread);
        Assert.Single(draft.Texts);
    }

    [Fact]
    public async Task Another_file_with_the_same_name_is_a_source_of_its_own()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([File("a.txt", Text("first"))]);
        await Read(draft, new Web());
        Assert.Empty(draft.AddFiles([File("a.txt", Text("second"))]));
        await Read(draft, new Web());
        Assert.Equal([Text("first"), Text("second")], draft.Texts.Select(t => t.Text));
    }

    [Fact]
    public async Task A_file_takes_the_place_of_a_failed_one_with_its_name()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([File("a.txt", "too short"), File("b.txt")]);
        await Read(draft, new Web());
        Assert.Equal(1, draft.Failed);

        Assert.Empty(draft.AddFiles([File("A.txt")]));
        Assert.Equal(["A.txt", "b.txt"], Origins(draft));
        Assert.Equal((1, 0), (draft.Unread, draft.Failed));
        await Read(draft, new Web());
        Assert.Equal(2, draft.Texts.Count);
    }

    [Fact]
    public async Task The_same_failed_file_added_again_is_to_be_read_again()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([File("a.txt", "too short")]);
        await Read(draft, new Web());
        Assert.Empty(draft.AddFiles([File("a.txt", "too short")]));
        Assert.Single(draft.Sources);
        Assert.Equal((1, 0), (draft.Unread, draft.Failed));
    }

    [Fact]
    public async Task A_file_with_no_data_fails_and_the_real_one_replaces_it()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([("a.txt", [])]);
        await Read(draft, new Web());
        var source = Assert.Single(draft.Sources);
        Assert.Equal("The file is empty or could not be read.", source.Result!.Problem);
        Assert.False(draft.Complete);

        draft.AddFiles([File("a.txt")]);
        await Read(draft, new Web());
        Assert.Equal(Text("a.txt"), Assert.Single(draft.Texts).Text);
        Assert.Single(draft.Sources);
    }

    [Fact]
    public async Task A_failed_file_keeps_its_data_and_can_be_tried_again()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([File("a.txt", "too short")]);
        await Read(draft, new Web());
        var first = draft.Sources[0].Result;
        await Read(draft, new Web(), failedToo: true);
        Assert.NotSame(first, draft.Sources[0].Result);
        Assert.Equal(first, draft.Sources[0].Result);
    }

    [Fact]
    public async Task A_file_with_an_address_as_name_does_not_stand_for_the_page()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([File("x.txt")]);
        draft.NewAddresses = "x.txt";
        Assert.Empty(draft.AddAddresses());
        await Read(draft, new Web());
        Assert.Equal(["x.txt", "https://x.txt"], Origins(draft));
    }

    // Reading

    [Fact]
    public async Task Sources_are_read_in_order_with_progress_and_a_bad_one_stops_no_other()
    {
        var web = new Web();
        var told = new Told();
        var draft = new ResearchDraft { NewAddresses = "example.com/a\nexample.com/missing\nftp://x" };
        draft.AddAddresses();
        draft.AddFiles([("empty.txt", []), File("bad.pdf", "not a PDF"), File("x.exe"), File("b.txt")]);
        draft.NewAddresses = "example.com/c";
        draft.AddAddresses();
        await Read(draft, web, told: told);

        Assert.Equal(["https://example.com/a", "https://example.com/missing", "https://example.com/c"], web.Asked);
        Assert.Equal(Origins(draft).Select((o, i) => (i + 1, 8, o)), told.All);
        Assert.Equal(["https://example.com/a", "b.txt", "https://example.com/c"], draft.Texts.Select(t => t.Origin));
        Assert.Equal(5, draft.Failed);
        Assert.Equal(0, draft.Unread);
    }

    [Fact]
    public async Task A_good_source_is_never_read_again_and_a_failed_one_only_when_asked_for()
    {
        var web = new Web { Down = { "https://example.com/b" } };
        var draft = new ResearchDraft { NewAddresses = "example.com/a\nexample.com/b" };
        draft.AddAddresses();
        await Read(draft, web);
        var good = draft.Sources[0].Result;
        web.Asked.Clear();

        var told = new Told();
        await Read(draft, web, told: told);
        Assert.Empty(web.Asked);
        Assert.Empty(told.All);

        web.Down.Clear();
        await Read(draft, web, failedToo: true, told);
        Assert.Equal(["https://example.com/b"], web.Asked);
        Assert.Equal([(1, 1, "https://example.com/b")], told.All);
        Assert.Same(good, draft.Sources[0].Result);
        Assert.Equal(2, draft.Texts.Count);
    }

    [Fact]
    public async Task A_cancel_while_a_page_is_fetched_keeps_what_was_read_and_leaves_the_rest()
    {
        using var cancel = new CancellationTokenSource();
        var web = new Web { Stop = ("https://example.com/b", cancel) };
        var draft = new ResearchDraft { NewAddresses = "example.com/a\nexample.com/b\nexample.com/c" };
        draft.AddAddresses();
        using var pages = new WebPages(web);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => draft.ReadAsync(pages, cancel: cancel.Token));
        Assert.NotNull(draft.Sources[0].Result!.Source);
        Assert.Null(draft.Sources[1].Result);
        Assert.Null(draft.Sources[2].Result);
        Assert.Equal((2, 0), (draft.Unread, draft.Failed));

        web.Stop = null;
        web.Asked.Clear();
        await draft.ReadAsync(pages);
        Assert.Equal(["https://example.com/b", "https://example.com/c"], web.Asked);
        Assert.Equal(3, draft.Texts.Count);
    }

    [Fact]
    public async Task A_cancel_before_a_file_is_read_leaves_it_to_be_read_later()
    {
        using var cancel = new CancellationTokenSource();
        var draft = new ResearchDraft();
        draft.AddFiles([File("a.txt"), File("b.txt"), File("c.txt")]);
        using var pages = new WebPages(new Web());
        var told = new Told(at => { if (at.Number == 2) cancel.Cancel(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => draft.ReadAsync(pages, progress: told, cancel: cancel.Token));
        Assert.Single(draft.Texts);
        Assert.Equal(2, draft.Unread);
        Assert.Equal(2, told.All.Count);

        await draft.ReadAsync(pages);
        Assert.Equal([Text("a.txt"), Text("b.txt"), Text("c.txt")], draft.Texts.Select(t => t.Text));
    }

    [Fact]
    public async Task Reading_that_is_cancelled_from_the_start_reads_nothing()
    {
        var web = new Web();
        var told = new Told();
        var draft = new ResearchDraft { NewAddresses = "example.com/a" };
        draft.AddAddresses();
        using var pages = new WebPages(web);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => draft.ReadAsync(pages, progress: told, cancel: new CancellationToken(true)));
        Assert.Empty(web.Asked);
        Assert.Empty(told.All);
        Assert.Equal(1, draft.Unread);
    }

    [Fact]
    public async Task A_cancelled_second_try_keeps_the_earlier_problem()
    {
        using var cancel = new CancellationTokenSource();
        var web = new Web();
        var draft = new ResearchDraft { NewAddresses = "example.com/missing" };
        draft.AddAddresses();
        using var pages = new WebPages(web);
        await draft.ReadAsync(pages);
        var problem = draft.Sources[0].Result;

        web.Stop = ("https://example.com/missing", cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => draft.ReadAsync(pages, failedToo: true, cancel: cancel.Token));
        Assert.Same(problem, draft.Sources[0].Result);
    }

    // What the screen shows

    [Fact]
    public void A_new_draft_is_empty_and_not_complete()
    {
        var draft = new ResearchDraft();
        Assert.Empty(draft.Sources);
        Assert.Empty(draft.Texts);
        Assert.Equal((0, 0, 0), (draft.Characters, draft.Unread, draft.Failed));
        Assert.False(draft.Complete);
    }

    [Fact]
    public async Task Counts_and_complete_follow_what_is_added_and_read()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([File("a.txt"), ("e.txt", []), File("b.txt")]);
        Assert.Equal((0, 3, 0), (draft.Characters, draft.Unread, draft.Failed));
        Assert.False(draft.Complete);

        await Read(draft, new Web());
        Assert.Equal((Text("a.txt").Length + Text("b.txt").Length, 0, 1), (draft.Characters, draft.Unread, draft.Failed));
        // A failed source is left out, and does not stand in the way.
        Assert.True(draft.Complete);

        draft.NewAddresses = " \r\n\t ";
        Assert.True(draft.Complete);
        draft.NewAddresses = "example.com/a";
        Assert.False(draft.Complete);
        draft.AddAddresses();
        Assert.False(draft.Complete);
        draft.Remove(draft.Sources[^1]);
        Assert.True(draft.Complete);
    }

    [Fact]
    public async Task With_only_failed_sources_it_is_not_complete()
    {
        var draft = new ResearchDraft { NewAddresses = "example.com/missing" };
        draft.AddAddresses();
        await Read(draft, new Web());
        Assert.False(draft.Complete);
        Assert.Equal((0, 0, 1), (draft.Characters, draft.Unread, draft.Failed));
    }

    [Fact]
    public async Task Removing_a_source_takes_its_text_away_and_lets_it_be_added_again()
    {
        var draft = new ResearchDraft();
        draft.AddFiles([File("a.txt"), File("b.txt")]);
        await Read(draft, new Web());
        draft.Remove(draft.Sources[0]);
        Assert.Equal(Text("b.txt").Length, draft.Characters);
        Assert.Empty(draft.AddFiles([File("a.txt")]));
        Assert.Equal(1, draft.Unread);
    }

    [Fact]
    public async Task Clear_empties_everything_and_the_draft_can_be_used_again()
    {
        var draft = new ResearchDraft { Title = "Title", NewAddresses = "example.com/a" };
        draft.AddAddresses();
        draft.AddFiles([File("a.txt")]);
        await Read(draft, new Web());
        draft.NewAddresses = "example.com/b";

        draft.Clear();
        Assert.Empty(draft.Sources);
        Assert.Empty(draft.Texts);
        Assert.Equal(("", ""), (draft.Title, draft.NewAddresses));
        Assert.Equal(0, draft.Characters);
        Assert.False(draft.Complete);
        Assert.Empty(draft.AddFiles([File("a.txt")]));
    }

    // To the pack

    [Fact]
    public async Task Every_line_of_every_source_reaches_the_pack()
    {
        // One long text without headings, one with them, and one that looks like a research file.
        var lines = Enumerable.Range(1, 2500).Select(i => $"Sentence number {i} of the long text is here.").ToArray();
        var headed = "Text before any heading.\n\n# First heading\n\n" + Text("under first") +
            "\n\n## Heading with nothing under it\n\n## Second heading\n\n" + Text("under second") +
            "\n\n# Last heading with nothing under it";
        var tricky = "Line to start with.\n\n#### Q: not a question\n- [x] yes\n- [ ] no\n> quoted\n```\n# in code\n```\n" +
            Text("tricky");
        var draft = new ResearchDraft { NewAddresses = "example.com/page\nexample.com/missing" };
        draft.AddAddresses();
        draft.AddFiles([
            File("long.txt", string.Join('\n', lines)), File("headed.md", headed), File("tricky.md", tricky)]);
        await Read(draft, new Web());

        Assert.Equal(4, draft.Texts.Count);
        Assert.Equal(TextLength.Long, ResearchDraft.LengthOf(draft.Characters));
        var pack = ResearchBuilder.Build("  My \t research ", draft.Texts);

        Assert.Equal("My research", pack.Title);
        Assert.Equal(4, pack.Domains.Count);
        var topics = pack.Domains.SelectMany(d => d.Topics).ToList();
        var kept = topics.SelectMany(t => t.Notes.ToString().ReplaceLineEndings("\n").Split('\n'))
            .CountBy(l => l).ToDictionary();
        var names = string.Join("\n", topics.Select(t => t.Name));
        foreach (var line in draft.Texts.SelectMany(t => t.Text.Split('\n')).Where(l => l.Length > 0))
        {
            // A heading with text under it is the name of its topic, without the marks.
            var there = kept.ContainsKey(line) || line.StartsWith('#') && names.Contains(line.TrimStart('#', ' '));
            Assert.True(there, $"Lost: {line}");
        }
        // Each sentence of the long text once, so nothing is doubled where it was divided.
        Assert.All(lines, l => Assert.Equal(1, kept[l]));
        Assert.Empty(topics.SelectMany(t => t.Questions));
    }

    [Fact]
    public async Task A_title_saved_from_the_draft_is_recognised_the_next_time()
    {
        var draft = new ResearchDraft { Title = "  Öland   and  ÅÄÖ # (50%) " };
        draft.AddFiles([File("a.txt")]);
        await Read(draft, new Web());
        var pack = ResearchBuilder.Build(draft.Title, draft.Texts);
        Assert.Same(pack, ResearchDraft.Replaced(draft.Title.ToLowerInvariant(), [pack]));
    }
}

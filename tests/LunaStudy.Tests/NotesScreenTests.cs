#pragma warning disable BL0006 // The render tree is read to see the page, with no browser and no new library.
using System.Text;
using LunaStudy.Core;
using LunaStudy.UI;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace LunaStudy.Tests;

/// <summary>The page for reading the notes, drawn without a browser.</summary>
public sealed partial class NotesScreenTests
{
    private sealed class Node(string name)
    {
        public string Name { get; } = name;
        public string Text { get; init; } = "";
        public Dictionary<string, object?> Attributes { get; } = [];
        public Dictionary<string, ulong> Events { get; } = [];
        public List<Node> Children { get; } = [];

        public IEnumerable<Node> All => Children.SelectMany(c => c.All.Prepend(c));
        public string Content => Name is "#text" or "#markup" ? Text : string.Concat(Children.Select(c => c.Content));
    }

    private sealed class Page(IServiceProvider services, BackButton back) : Renderer(services, NullLoggerFactory.Instance)
    {
        private int root;
        public BackButton Back { get; } = back;
        public List<(string Id, string How, double At)> Moves { get; } = [];
        public int Left { get; private set; }

        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public static async Task<Page> Show(Pack pack)
        {
            var back = new BackButton();
            var script = new Script();
            var services = new ServiceCollection().AddSingleton<IJSRuntime>(script).AddSingleton(back)
                .AddSingleton<IDevice, Device>();
            var page = new Page(services.BuildServiceProvider(), back);
            script.Moves = page.Moves;
            await page.Dispatcher.InvokeAsync(() =>
            {
                page.root = page.AssignRootComponentId(page.InstantiateComponent(typeof(Notes)));
                return page.RenderRootComponentAsync(page.root, ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    ["Pack"] = pack,
                    ["OnBack"] = EventCallback.Factory.Create(page, () => page.Left++),
                }));
            });
            return page;
        }

        public Node Tree
        {
            get
            {
                var node = new Node("#root");
                Read(root, node);
                return node;
            }
        }

        private void Read(int component, Node into)
        {
            var frames = GetCurrentRenderTreeFrames(component);
            Add(frames.Array, 0, frames.Count, into);
        }

        private void Add(RenderTreeFrame[] frames, int from, int to, Node into)
        {
            for (var i = from; i < to; i++)
            {
                var frame = frames[i];
                switch (frame.FrameType)
                {
                    case RenderTreeFrameType.Text:
                        into.Children.Add(new Node("#text") { Text = frame.TextContent });
                        break;
                    case RenderTreeFrameType.Markup:
                        if (frame.MarkupContent.Trim().Length > 0)
                            into.Children.Add(new Node("#markup") { Text = frame.MarkupContent });
                        break;
                    case RenderTreeFrameType.Element:
                        var element = new Node(frame.ElementName);
                        into.Children.Add(element);
                        Add(frames, i + 1, i + frame.ElementSubtreeLength, element);
                        i += frame.ElementSubtreeLength - 1;
                        break;
                    case RenderTreeFrameType.Attribute:
                        into.Attributes[frame.AttributeName] = frame.AttributeValue;
                        if (frame.AttributeEventHandlerId != 0)
                            into.Events[frame.AttributeName] = frame.AttributeEventHandlerId;
                        break;
                    case RenderTreeFrameType.Component:
                        Read(frame.ComponentId, into);
                        i += frame.ComponentSubtreeLength - 1;
                        break;
                    case RenderTreeFrameType.Region:
                        Add(frames, i + 1, i + frame.RegionSubtreeLength, into);
                        i += frame.RegionSubtreeLength - 1;
                        break;
                }
            }
        }

        public IEnumerable<Node> Elements(string name) => Tree.All.Where(n => n.Name == name);
        public string Content => Tree.Content;
        public string Heading => Elements("h1").Single().Content;
        public List<string> Buttons => Elements("button").Select(b => b.Content.Trim()).ToList();

        public Task Click(Func<Node, bool> wanted) => Dispatcher.InvokeAsync(() =>
        {
            var button = Elements("button").First(wanted);
            Assert.False(button.Attributes.GetValueOrDefault("disabled") is true, "The button is off.");
            return DispatchEventAsync(button.Events["onclick"], null, new MouseEventArgs { Detail = 1 });
        });

        public Task Click(string label) => Click(b => b.Content.Trim() == label);

        /// <summary>Opens a topic from the contents or from what was found.</summary>
        public Task Open(string title) => Click(b => b.Content.Contains(title));

        public Task Search(string words) => Dispatcher.InvokeAsync(() => DispatchEventAsync(
            Elements("input").Single().Events["oninput"], null, new ChangeEventArgs { Value = words }));

        public Task PressBack() => Dispatcher.InvokeAsync(() => { Back.Press(); });

        protected override void HandleException(Exception exception)
        {
            if (!exception.Message.Contains("ElementReference")) throw new InvalidOperationException("Screen", exception);
        }

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;

        private sealed class Script : IJSRuntime
        {
            public List<(string, string, double)> Moves = [];

            public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            {
                if (identifier == "lunaStudy.moveTo") Moves.Add(((string)args![0]!, (string)args[1]!, (double)args[2]!));
                return identifier == "lunaStudy.scrolled" ? new((TValue)(object)123.0) : default;
            }

            public ValueTask<TValue> InvokeAsync<TValue>(
                string identifier, CancellationToken cancellationToken, object?[]? args) =>
                InvokeAsync<TValue>(identifier, args);
        }

        private sealed class Device : IDevice
        {
            public bool MakesQuestions => false;
            public Task<PickedFile?> PickResearchAsync() => Task.FromResult<PickedFile?>(null);
            public Task<IReadOnlyList<PickedFile>> PickSourcesAsync() => Task.FromResult<IReadOnlyList<PickedFile>>([]);
            public Task<string?> SaveFileAsync(string suggestedName, byte[] data) => Task.FromResult<string?>(null);
            public Task OpenLinkAsync(string url) => Task.CompletedTask;
            public void KeepScreenAwake(bool on) { }
            public bool? OllamaInstalled => null;
            public Task<bool> StartOllamaAsync() => Task.FromResult(false);
        }
    }

    private static Pack Parse(string text, Func<string, byte[]?>? images = null) =>
        ResearchParser.Parse(text, images: images ?? (_ => Pictures.Png()));

    private const string Three = """
        # Research
        The introduction.
        ## Area one
        ### First topic
        Apples <img src=x onerror=alert(1)> and [bad](javascript:alert(1)) and [good](https://example.com/g).
        ### Second topic
        Pears grow here.
        ## Area two
        ### Third topic
        Plums.
        """;

    [Fact]
    public async Task The_contents_list_the_introduction_and_the_topics_by_area()
    {
        var page = await Page.Show(Parse(Three));

        Assert.Equal("Research", page.Heading);
        Assert.Equal(["Area one", "Area two"], page.Elements("h2").Select(h => h.Content));
        Assert.Equal(["Back", "Introduction", "First topic", "Second topic", "Third topic"], page.Buttons);
        await page.Click("Back");
        Assert.Equal(1, page.Left);
    }

    [Fact]
    public async Task Text_from_the_notes_is_never_markup()
    {
        var page = await Page.Show(Parse(Three));

        await page.Open("First topic");

        Assert.Empty(page.Elements("img"));
        Assert.Empty(page.Elements("#markup"));
        Assert.Contains("<img src=x onerror=alert(1)>", page.Content);
        Assert.Contains("[bad](javascript:alert(1))", page.Content);
        var link = Assert.Single(page.Elements("a"));
        Assert.Equal("https://example.com/g", link.Attributes["href"]);
        Assert.Equal("good", link.Content);
    }

    [Fact]
    public async Task Previous_and_next_go_through_the_topics_and_stop_at_the_ends()
    {
        var page = await Page.Show(Parse(Three));
        await page.Open("Introduction");
        bool Off(string label) => page.Elements("button").Where(b => b.Content.Trim() == label)
            .All(b => b.Attributes.GetValueOrDefault("disabled") is true);

        Assert.True(Off("Previous"));
        await page.Click("Next");
        Assert.Equal("First topic", page.Heading);
        await page.Click("Next");
        await page.Click("Next");
        Assert.Equal("Third topic", page.Heading);
        Assert.True(Off("Next"));
        await page.Click("Previous");
        Assert.Equal("Second topic", page.Heading);
        Assert.Contains("Pears", page.Content);
        Assert.Contains("Area one", page.Content);
    }

    [Fact]
    public async Task Contents_and_the_back_button_return_to_the_place_in_the_list()
    {
        var page = await Page.Show(Parse(Three));
        await page.Open("Second topic");

        await page.PressBack();

        Assert.Equal("Research", page.Heading);
        Assert.Equal(("note-entry-2", "back", 123.0), page.Moves[^1]);
        // On the contents the back button is left to the app.
        Assert.False(page.Back.Press());
        await page.Open("Third topic");
        await page.Click("Contents");
        Assert.Equal("Research", page.Heading);
    }

    [Fact]
    public async Task Searching_lists_the_topics_and_marks_the_words_in_the_opened_one()
    {
        var page = await Page.Show(Parse(Three));

        await page.Search("PEARS");
        Assert.Contains("Found in 1 part.", page.Content);
        Assert.Equal(["Pears"], page.Elements("mark").Select(m => m.Content));
        await page.Open("Second topic");
        Assert.Equal(("note-block-0", "hit", 0.0), page.Moves[^1]);
        Assert.Equal(["Pears"], page.Elements("mark").Select(m => m.Content));
        Assert.Contains("Search results", page.Buttons);
        await page.Click("Search results");
        Assert.Equal("PEARS", page.Elements("input").Single().Attributes["value"]);
        Assert.Contains("Found in 1 part.", page.Content);

        await page.Search("quince");
        Assert.Contains("Not found in the notes.", page.Content);
        await page.Search("   ");
        Assert.DoesNotContain("Found", page.Content);
        Assert.Contains("Third topic", page.Buttons);
    }

    [Fact]
    public async Task A_long_topic_is_drawn_a_piece_at_a_time_and_a_far_hit_is_reached()
    {
        var notes = string.Join("\n\n", Enumerable.Range(0, 200).Select(i => $"Line{i} " + new string('x', 300)));
        var page = await Page.Show(Parse($"# T\n## A\n### Long\n{notes} NEEDLE"));
        await page.Open("Long");
        Assert.DoesNotContain("NEEDLE", page.Content);

        await page.Click("Show more");
        Assert.Contains("Line0 ", page.Content);
        Assert.Contains("Line20 ", page.Content);
        await page.Click("Contents");
        await page.Search("needle");
        await page.Open("Long");

        Assert.Equal(("note-block-199", "hit", 0.0), page.Moves[^1]);
        Assert.Equal(["NEEDLE"], page.Elements("mark").Select(m => m.Content));
        Assert.DoesNotContain("Line0 ", page.Content);
        for (var i = 0; i < 40 && page.Buttons.Contains("Show earlier"); i++) await page.Click("Show earlier");
        Assert.Contains("Line0 ", page.Content);
        Assert.Contains("Line199 ", page.Content);
    }

    [Fact]
    public async Task An_image_is_shown_and_a_missing_one_says_so()
    {
        var files = new Dictionary<string, byte[]> { ["a.png"] = Pictures.Png(), ["b.png"] = Pictures.Png(mark: "b") };
        var pack = Parse("# T\n## A\n### Pictures\n![A kept graph](a.png)\n![A lost graph](b.png)",
            file => files.GetValueOrDefault(file));
        files.Remove("b.png");
        var page = await Page.Show(pack);

        await page.Open("Pictures");

        var image = Assert.Single(page.Elements("img"));
        Assert.StartsWith("data:image/png;base64,", (string)image.Attributes["src"]!);
        Assert.Contains("The image is missing", page.Content);
        Assert.Contains("A lost graph", page.Content);
        Assert.Contains("Enlarge image: A kept graph", page.Elements("button")
            .Select(b => b.Attributes.GetValueOrDefault("aria-label")));
    }
}

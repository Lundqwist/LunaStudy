using LunaStudy.Core;

namespace LunaStudy.Tests;

public class HtmlTextTests
{
    private static string Read(string body) => HtmlText.Read($"<html><body>{body}</body></html>").Text;

    /// <summary>What the questions would be asked about.</summary>
    private static List<string> Statements(string body) => StatementSplitter.Split([Read(body)])[0];

    private static void Asked(List<string> statements, params string[] expected)
    {
        foreach (var text in expected)
            Assert.True(statements.Any(s => s.Contains(text, StringComparison.Ordinal)),
                $"Not asked about: \"{text}\". Statements:\n{string.Join("\n", statements)}");
    }

    [Theory]
    [InlineData("<head><title>  The   title </title></head><body><h1>Other</h1></body>", "The title")]
    [InlineData("<body><h1>First <em>heading</em></h1><h1>Second</h1></body>", "First heading")]
    [InlineData("<body><p>Nothing to name it</p></body>", "")]
    public void TitleIsTheTitleElementElseTheFirstHeading(string html, string title) =>
        Assert.Equal(title, HtmlText.Read(html).Title);

    [Fact]
    public void HeadingsParagraphsAndLinkTextAreKept() =>
        Assert.Equal("# One\n\n### Three\n\nSee the report here.\n\nLine one\nLine two",
            Read("<h1>One</h1><h3>Three</h3><p>See <a href='https://example.com'>the report</a> here.</p>"
                + "<p>Line one<br>Line two</p>"));

    [Theory]
    [InlineData("<script>var secret = 1;</script>")]
    [InlineData("<style>.secret{}</style>")]
    [InlineData("<noscript>secret</noscript>")]
    [InlineData("<template><p>secret</p></template>")]
    [InlineData("<nav><ul><li>secret</li></ul></nav>")]
    [InlineData("<footer>secret</footer>")]
    [InlineData("<header>secret</header>")]
    [InlineData("<select><option>secret</option></select>")]
    [InlineData("<textarea>secret</textarea>")]
    [InlineData("<button>secret</button>")]
    [InlineData("<div role='navigation'>secret</div>")]
    [InlineData("<div role='banner'>secret</div>")]
    [InlineData("<div role='contentinfo'>secret</div>")]
    [InlineData("<div role='search'>secret</div>")]
    [InlineData("<div hidden>secret</div>")]
    [InlineData("<div aria-hidden='true'>secret</div>")]
    [InlineData("<div class='navbox'>secret</div>")]
    public void WhatIsClearlyNotContentIsLeftOut(string part) =>
        Assert.Equal("kept", Read($"<p>kept</p>{part}"));

    [Theory]
    [InlineData("<aside>wanted</aside>")]
    [InlineData("<details><summary>Question</summary><p>wanted</p></details>")]
    [InlineData("<article><header>wanted</header></article>")]
    [InlineData("<section><header>wanted</header></section>")]
    [InlineData("<blockquote><p>A saying</p><footer>wanted</footer></blockquote>")]
    [InlineData("<footer><ol class='footnotes'><li>wanted</li></ol></footer>")]
    [InlineData("<footer role='doc-endnotes'><p>wanted</p></footer>")]
    [InlineData("<div class='footnotes'><p>wanted</p></div>")]
    [InlineData("<img src='x.png' alt='wanted'>")]
    [InlineData("<form><fieldset><legend>wanted</legend></fieldset></form>")]
    [InlineData("<h2><button>wanted</button></h2>")]
    [InlineData("<button aria-expanded='false'>wanted</button>")]
    [InlineData("<div hidden='until-found'>wanted</div>")]
    [InlineData("<div role='tabpanel' hidden>wanted</div>")]
    [InlineData("<div role='tabpanel' aria-hidden='true'>wanted</div>")]
    [InlineData("<button aria-expanded='false' aria-controls='a'>More</button><div id='a' hidden>wanted</div>")]
    [InlineData("<button role='tab' aria-controls='b c'>Tab</button><div id='c' aria-hidden='true'>wanted</div>")]
    [InlineData("<div class='collapse' style='display:none'>wanted</div>")]
    public void WhatMayBeContentIsKept(string part) => Assert.Contains("wanted", Read($"<p>kept</p>{part}"));

    [Fact]
    public void TheOnlyMainIsReadAlone() =>
        Assert.Equal("Inside", Read("<p>Outside</p><main><p>Inside</p></main>"));

    [Fact]
    public void WithTwoMainsNothingIsLost() =>
        Assert.Equal("Outside\n\nFirst\n\nSecond", Read("<p>Outside</p><main>First</main><main>Second</main>"));

    [Fact]
    public void AHiddenMainDoesNotStandForThePage() =>
        Assert.Equal("The page", Read("<div hidden><main>Old</main></div><p>The page</p>"));

    [Fact]
    public void ABigArticleIsThePage()
    {
        var text = Read($"<p>Short side line</p><article><p>{new string('a', 200)}</p></article>");
        Assert.Equal(new string('a', 200), text);
    }

    [Fact]
    public void ASmallArticleDoesNotHideTheRestOfThePage()
    {
        var text = Read($"<p>{new string('a', 200)}</p><article><p>A teaser box</p></article>");
        Assert.Contains(new string('a', 200), text);
        Assert.Contains("A teaser box", text);
    }

    [Fact]
    public void WithSeveralArticlesAllAreRead() =>
        Assert.Equal("First\n\nBetween\n\nSecond", Read("<article>First</article><p>Between</p><article>Second</article>"));

    [Fact]
    public void NestedAndNumberedListsKeepTheirShape() =>
        Assert.Equal("3. Three\n   - Under three\n4. Four\n9. Nine",
            Read("<ol start='3'><li>Three<ul><li>Under three</li></ul></li><li>Four</li><li value='9'>Nine</li></ol>"));

    [Fact]
    public void AReversedListCountsDown() =>
        Assert.Equal("2. Silver\n1. Gold", Read("<ol reversed><li>Silver</li><li>Gold</li></ol>"));

    [Fact]
    public void AListStraightInsideAListIsUnderTheItemBefore() =>
        Assert.Equal("- Animals\n  - Cat\n  - Dog\n- Plants",
            Read("<ul><li>Animals</li><ul><li>Cat</li><li>Dog</li></ul><li>Plants</li></ul>"));

    [Fact]
    public void ShortListItemsAreAllAskedAbout() =>
        Asked(Statements("<h2>Metals</h2><ul><li>Iron</li><li>Tin</li><ul><li>Zinc</li></ul><li>Gold</li></ul>"),
            "Iron", "Tin", "Zinc", "Gold");

    [Fact]
    public void DefinitionListsKeepTermAndMeaningTogether() =>
        Assert.Equal("- Osmosis: Water through a membrane\n- Cell, Unit:\n  - The smallest living part\n  - A building block",
            Read("<dl><dt>Osmosis</dt><dd>Water through a membrane</dd><div><dt>Cell</dt><dt>Unit:</dt>"
                + "<dd>The smallest living part</dd><dd>A building block</dd></div></dl>"));

    [Fact]
    public void ATermWithoutMeaningAndAMeaningWithoutTermAreAskedAbout() =>
        Asked(Statements("<dl><dd>Said of nothing named</dd><dt>Lonely term</dt></dl>"),
            "Said of nothing named", "Lonely term");

    [Fact]
    public void LooseTextInADefinitionListIsKept()
    {
        var text = Read("<dl><dt>Term</dt><dd>Meaning</dd>Loose words<div>Words in a box</div></dl>");
        Assert.Contains("Loose words", text);
        Assert.Contains("Words in a box", text);
    }

    [Fact]
    public void TablesBecomeRowsWithAHeader() =>
        Assert.Equal("Planets\n\n| Name | Moons |\n| --- | --- |\n| Mars | 2 |",
            Read("<table><caption>Planets</caption><thead><tr><th>Name</th><th>Moons</th></tr></thead>"
                + "<tbody><tr><td>Mars</td><td>2</td></tr></tbody></table>"));

    [Fact]
    public void MergedCellsAreSaidInEveryRowAndColumnTheyCover()
    {
        var text = Read("<table><tr><td rowspan='3'>Europe</td><td colspan='2'>North</td></tr>"
            + "<tr><td>Oslo</td><td>Norway</td></tr><tr><td>Rome</td><td>Italy</td></tr></table>");
        Assert.Equal("| Europe | North |  |\n| Europe | Oslo | Norway |\n| Europe | Rome | Italy |", text);
    }

    [Fact]
    public void ARowspanInTheLastColumnIsSaidOnLaterRows() =>
        Assert.Equal("| a | shared |\n| b | shared |",
            Read("<table><tr><td>a</td><td rowspan='2'>shared</td></tr><tr><td>b</td></tr></table>"));

    [Theory]
    [InlineData("1000000")]
    [InlineData("-5")]
    [InlineData("0")]
    [InlineData("many")]
    public void StrangeSpansNeitherHangNorLoseCells(string span)
    {
        var text = Read($"<table><tr><td rowspan='{span}' colspan='{span}'>one</td><td>two</td></tr>"
            + "<tr><td>three</td><td>four</td></tr></table>");
        foreach (var cell in (string[])["one", "two", "three", "four"]) Assert.Contains(cell, text);
        Assert.InRange(text.Length, 1, 5000);
    }

    [Fact]
    public void AVeryWideRowKeepsItsLastCell()
    {
        var cells = string.Concat(Enumerable.Range(0, 1000).Select(i => $"<td>c{i}</td>"));
        var text = Read($"<table><tr>{cells}<td>lastcell</td></tr></table>");
        Assert.Contains("lastcell", text);
    }

    [Fact]
    public void ANestedTableLosesNoCell()
    {
        var text = Read("<table><tr><td>Outer one</td><td><table><tr><td>Inner a</td><td>Inner b</td></tr></table></td></tr>"
            + "<tr><td>Outer two</td><td>Outer three</td></tr></table>");
        foreach (var cell in (string[])["Outer one", "Inner a", "Inner b", "Outer two", "Outer three"])
            Assert.Contains(cell, text);
        Assert.Contains("| Inner a | Inner b |", text);
    }

    [Fact]
    public void BlocksInACellStayInItsRow() =>
        Assert.Equal("| Fruit | Apple; Pear. Plum |",
            Read("<table><tr><td>Fruit</td><td><ul><li>Apple</li><li>Pear.</li><li>Plum</li></ul></td></tr></table>"));

    [Fact]
    public void EveryTableRowIsAskedAbout() =>
        Asked(Statements("<table><tr><th>Pipe</th><th>Meaning</th></tr><tr><td>a|b</td><td>or</td></tr>"
                + "<tr><td>x</td><td>y</td></tr><tr><td>-</td><td>none</td></tr></table>"),
            "b | or", "x | y", "none");

    [Fact]
    public void APipeInACellIsEscaped() =>
        Assert.Equal(@"| a\|b | c |", Read("<table><tr><td>a|b</td><td>c</td></tr></table>"));

    [Theory]
    [InlineData("10<sup>6</sup>", "10^6")]
    [InlineData("x<sup>2</sup>", "x^2")]
    [InlineData("(a+b)<sup>n</sup>", "(a+b)^n")]
    [InlineData("10<sup>−3</sup>", "10^−3")]
    [InlineData("the 1<sup>st</sup> time", "the 1st time")]
    [InlineData("H<sub>2</sub>O", "H2O")]
    public void RaisedNumbersDoNotRunIntoTheNumberBefore(string html, string text) =>
        Assert.Equal(text, Read($"<p>{html}</p>"));

    [Fact]
    public void FootnoteNumbersAreSetApart() =>
        Assert.Equal("In 1905[12] it happened[3].",
            Read("<p>In 1905<sup><a href='#n12'>12</a></sup> it happened<sup><a href='#n3'>[3]</a></sup>.</p>"));

    [Fact]
    public void CodeKeepsItsLinesAndHashComments()
    {
        var html = "<pre><code># set up\nx = 1\n\n  # indented\ny = 2</code></pre>";
        Assert.Equal("```\n# set up\nx = 1\n\n  # indented\ny = 2\n```", Read(html));
        Asked(Statements(html), "# set up", "x = 1", "# indented", "y = 2");
    }

    [Fact]
    public void CodeLinesMadeOfElementsDoNotRunTogether() =>
        Assert.Equal("```\none\ntwo\nthree\n```", Read("<pre><div>one</div><div>two</div>three</pre>"));

    [Fact]
    public void CodeWithBackticksIsFencedAnotherWay() =>
        Assert.Equal("~~~\n```\n# a comment\n```\n~~~", Read("<pre>```\n# a comment\n```</pre>"));

    [Fact]
    public void HashLinesInCodeWithBackticksAreAskedAbout() =>
        Asked(Statements("<p>Write it like this.</p><pre>```\n# Run the setup script before anything else\n```</pre>"),
            "# Run the setup script before anything else");

    [Theory]
    [InlineData("<p># of planets in the solar system is eight</p>")]
    [InlineData("<ul><li># of planets in the solar system is eight</li></ul>")]
    public void TextThatStartsWithAHashSignIsAskedAbout(string html) =>
        Asked(Statements(html), "of planets in the solar system is eight");

    [Fact]
    public void AQuoteIsMarked() =>
        Assert.Equal("> First\n\n> Second", Read("<blockquote><p>First</p><p>Second</p></blockquote>"));

    [Theory]
    [InlineData("<p>Open <b>bold <i>both</b> italic</i><ul><li>item", "Open", "both", "italic", "item")]
    [InlineData("</div></p><table><td>cell<p>after", "cell", "after")]
    [InlineData("<div><a href='x'>unclosed<div>next</div></span></section>tail", "unclosed", "next", "tail")]
    public void BrokenHtmlKeepsItsText(string html, params string[] words)
    {
        var text = HtmlText.Read(html).Text;
        foreach (var word in words) Assert.Contains(word, text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<script>document.write('x')</script>")]
    [InlineData("<html><head><script>a()</script></head><body><noscript>Turn it on</noscript></body></html>")]
    [InlineData("<frameset><frame src='a.html'></frameset>")]
    public void APageWithNothingToReadGivesEmptyText(string html) => Assert.Equal("", HtmlText.Read(html).Text);

    [Fact]
    public void SwedishLettersAndNonBreakingSpacesBecomePlainText() =>
        Assert.Equal("Räksmörgås på ön: 5 000 kr Å Ä Ö",
            Read("<p>R&auml;ksm&ouml;rg\u00e5s p\u00e5&nbsp;&nbsp;ön: 5&#160;000&nbsp;kr Å Ä\u00ad Ö</p>"));

    [Theory]
    [InlineData("div", 20_000)]
    [InlineData("span", 20_000)]
    [InlineData("blockquote", 5_000)]
    public void VeryDeepNestingKeepsTheText(string element, int depth)
    {
        var html = string.Concat(Enumerable.Repeat($"<{element}>", depth)) + "deep down"
            + string.Concat(Enumerable.Repeat($"</{element}>", depth));
        Assert.Contains("deep down", Read(html));
    }

    [Fact]
    public void ListsStraightInsideListsKeepTheirTextHoweverDeep()
    {
        const int depth = 100_000;
        var text = Read(string.Concat(Enumerable.Repeat("<ul>", depth)) + "<li>deep down</li>");
        Assert.Contains("deep down", text);
        Assert.InRange(text.Length, 1, 5000);
    }

    [Theory]
    [InlineData("<div class='navbar'><ul><li class='nv-view'><a href='x'>secret</a></li></ul></div>")]
    [InlineData("<div class='plainlinks navbar mini'><span class='nv-talk'>secret</span></div>")]
    [InlineData("<div class='navbar'><abbr class='nv-edit'>secret</abbr></div>")]
    [InlineData("<div popover id='share-tooltip'>secret</div>")]
    [InlineData("<div popover='auto' id='btn_Share_label'>secret</div>")]
    [InlineData("<div class='loading'>Loading...</div>")]
    [InlineData("<div class='page-Loading-box'> Laddar … </div>")]
    [InlineData("<span class='spinner'>Läser in</span>")]
    [InlineData("<a href='#top'>Back to top</a>")]
    [InlineData("<a href='#'>↑ Back to the top ↑</a>")]
    [InlineData("<a href='#content'>Return to top</a>")]
    [InlineData("<a href='#a'>To the top</a>")]
    [InlineData("<a href='#a'>Till toppen</a>")]
    [InlineData("<a href='#a'>Tillbaka till toppen</a>")]
    [InlineData("<a href='#a'>Tillbaka upp</a>")]
    public void WhatTheMarkupMarksAsClutterIsLeftOut(string part) =>
        Assert.Equal("kept", Read($"<p>kept</p>{part}"));

    [Theory]
    [InlineData("<div class='navbar'><a href='x'>wanted</a></div>")]
    [InlineData("<div class='navbar-text'><span class='nv-view'>wanted</span></div>")]
    [InlineData("<div popover id='term-help'>wanted</div>")]
    [InlineData("<div popover id='shareholder-help'>wanted</div>")]
    [InlineData("<div popover>wanted</div>")]
    [InlineData("<div id='share-tooltip'>wanted</div>")]
    [InlineData("<article class='loading-docks'><p>wanted: loading docks take lorries.</p></article>")]
    [InlineData("<div class='loading'>Loading wanted cargo takes an hour.</div>")]
    [InlineData("<div class='spinner'>wanted</div>")]
    [InlineData("<div class='step'>Loading wanted</div>")]
    [InlineData("<a href='#top'>wanted</a>")]
    [InlineData("<a href='#top'>Back to top management, wanted</a>")]
    [InlineData("<a href='https://example.com/page#top'>Back to top (wanted)</a>")]
    [InlineData("<p>Climb back to the top of the wanted hill.</p>")]
    public void WhatOnlyLooksLikeClutterStays(string part) => Assert.Contains("wanted", Read(part));

    [Fact]
    public void APopoverThatExplainsTheWordShareStays() =>
        Assert.Contains("A share is a part of a company.",
            Read("<p>Buy a <button popovertarget='share-definition'>share</button>.</p>"
                + "<div popover id='share-definition'>A share is a part of a company.</div>"));

    [Theory]
    [InlineData("<span>T<br>o<br>t<br>a<br>l</span>", "Total")]
    [InlineData("<span>\n  Å<br/>\n  r<br/>\n  e<br/>\n  t<br/>\n</span>", "Året")]
    [InlineData("<table><tr><th><span>S<br>u<br>m</span></th><th>Kind</th></tr><tr><td>1</td><td>2</td></tr></table>", "| Sum | Kind |")]
    public void AWordWrittenDownwardsIsJoined(string html, string word) => Assert.Contains(word, Read(html));

    [Theory]
    [InlineData("<span>A<br>B<br>C</span>", "A\nB\nC")]
    [InlineData("<span>a<br>b<br>c</span>", "a\nb\nc")]
    [InlineData("<span>O<br>n</span>", "O\nn")]
    [InlineData("<span>One<br>two<br>three</span>", "One\ntwo\nthree")]
    [InlineData("<span>X<br>y<br>2</span>", "X\ny\n2")]
    [InlineData("<span><b>T</b><br>o<br>p</span>", "T\no\np")]
    [InlineData("<p>A<br>b<br>c</p>", "A\nb\nc")]
    public void WhatIsNotAWordWrittenDownwardsStaysAsItIs(string html, string text) => Assert.Equal(text, Read(html));
}

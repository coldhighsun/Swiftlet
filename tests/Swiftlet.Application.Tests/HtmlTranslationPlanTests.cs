using AwesomeAssertions;
using Swiftlet.Application.Ai;

namespace Swiftlet.Application.Tests;

/// <summary>
/// Tests splitting an HTML mail into pieces of text and putting translations back.
/// </summary>
public sealed class HtmlTranslationPlanTests
{
    /// <summary>
    /// Every block is a piece, inline elements become markers and attributes never reach the pieces.
    /// </summary>
    [Fact]
    public void Create_Blocks_BecomePiecesWithMarkers()
    {
        var plan = HtmlTranslationPlan.Create(
            "<h1>Title</h1><p>Hello <a href=\"https://x.example/secret\">link</a><br>next</p><ul><li>One</li><li>Two</li></ul>");

        plan.Texts.Should().Equal("Title", "Hello <x1>link</x1><x2/>next", "One", "Two");
    }

    /// <summary>
    /// Scripts, styles, empty cells and text without letters are left alone.
    /// </summary>
    [Fact]
    public void Create_ScriptStyleAndNumbers_AreNotPieces()
    {
        var plan = HtmlTranslationPlan.Create(
            "<style>p{color:red}</style><script>var a = 'text';</script><table><tr><td> </td><td>123</td><td>Name</td></tr></table>");

        plan.Texts.Should().Equal("Name");
    }

    /// <summary>
    /// Special characters are escaped so that they cannot be mistaken for markers, and come back as they were.
    /// </summary>
    [Fact]
    public void Apply_EscapedCharacters_RoundTrip()
    {
        var plan = HtmlTranslationPlan.Create("<p>a &lt;x1&gt; &amp; b</p>");
        plan.Texts.Should().Equal("a &lt;x1&gt; &amp; b");

        var result = plan.Apply(["c &lt;x1&gt; &amp; d"]);

        result.Html.Should().Contain("<p>c &lt;x1&gt; &amp; d</p>");
        result.Applied.Should().Be(1);
    }

    /// <summary>
    /// A translation may move a marker; the element comes back with its attributes and its translated content.
    /// </summary>
    [Fact]
    public void Apply_MovedMarkers_KeepAttributes()
    {
        var plan = HtmlTranslationPlan.Create("<p>Click <a href=\"https://x.example/a\" style=\"color:red\">here</a> now</p>");

        var result = plan.Apply(["现在<x1>点击这里</x1>"]);

        result.Html.Should().Contain("<p>现在<a href=\"https://x.example/a\" style=\"color:red\">点击这里</a></p>");
    }

    /// <summary>
    /// A translation with a missing, extra, unknown or unpaired marker is not used.
    /// </summary>
    /// <param name="translation">The faulty translation.</param>
    [Theory]
    [InlineData("点击这里")]
    [InlineData("<x1>点击</x1><x1>这里</x1>")]
    [InlineData("<x1>点击</x1><x2>这里</x2>")]
    [InlineData("<x1>点击这里")]
    [InlineData("</x1>点击<x1>")]
    [InlineData("<x1/>点击")]
    public void Apply_FaultyMarkers_KeepTheOriginal(string translation)
    {
        var plan = HtmlTranslationPlan.Create("<p><a href=\"https://x.example\">Click here</a></p>");

        var result = plan.Apply([translation]);

        result.Html.Should().Contain("<a href=\"https://x.example\">Click here</a>");
        result.Should().Match<HtmlTranslationResult>(r => r.Applied == 0 && r.Skipped == 1);
    }

    /// <summary>
    /// A missing translation leaves the piece, and the rest is still translated.
    /// </summary>
    [Fact]
    public void Apply_NullTranslation_SkipsOnlyThatPiece()
    {
        var plan = HtmlTranslationPlan.Create("<p>One</p><p>Two</p>");

        var result = plan.Apply([null, "二"]);

        result.Html.Should().Contain("<p>One</p>").And.Contain("<p>二</p>");
        result.Should().Match<HtmlTranslationResult>(r => r.Applied == 1 && r.Skipped == 1);
    }

    /// <summary>
    /// The plain text of a translation has neither markers nor escapes.
    /// </summary>
    [Fact]
    public void PlainText_Markers_AreRemoved()
    {
        HtmlTranslationPlan.PlainText("a <x1>b</x1><x2/> &amp; c").Should().Be("a b & c");
    }

    /// <summary>
    /// The plan can be applied only once, because it changes the parsed message.
    /// </summary>
    [Fact]
    public void Apply_Twice_Throws()
    {
        var plan = HtmlTranslationPlan.Create("<p>One</p>");
        plan.Apply(["一"]);

        var act = () => plan.Apply(["二"]);

        act.Should().Throw<InvalidOperationException>();
    }

    /// <summary>
    /// An empty element may be written collapsed by the model, but one with content may not.
    /// </summary>
    [Fact]
    public void Apply_CollapsedEmptyElement_IsAcceptedOnlyWithoutContent()
    {
        var plan = HtmlTranslationPlan.Create("<p>Go <a name=\"top\"></a>now</p><p>See <b>this</b></p>");
        plan.Texts.Should().Equal("Go <x1></x1>now", "See <x1>this</x1>");

        var result = plan.Apply(["去 <x1/>现在", "看 <x1/>"]);

        result.Html.Should().Contain("<p>去 <a name=\"top\"></a>现在</p>").And.Contain("<p>See <b>this</b></p>");
        result.Should().Match<HtmlTranslationResult>(r => r.Applied == 1 && r.Skipped == 1);
    }

    /// <summary>
    /// A void element written as an empty pair is accepted.
    /// </summary>
    [Fact]
    public void Apply_VoidElementAsEmptyPair_IsAccepted()
    {
        var plan = HtmlTranslationPlan.Create("<p>One<br>two</p>");
        plan.Texts.Should().Equal("One<x1/>two");

        var result = plan.Apply(["一<x1></x1>二"]);

        result.Html.Should().Contain("<p>一<br>二</p>");
        result.Applied.Should().Be(1);
    }

    /// <summary>
    /// A void element written as a pair with something inside, or repeated, is still rejected.
    /// </summary>
    /// <param name="translation">The faulty translation.</param>
    [Theory]
    [InlineData("一<x1>二</x1>")]
    [InlineData("一<x1> </x1>二")]
    [InlineData("一<x1></x1><x1/>二")]
    [InlineData("一<x1></x2>二")]
    public void Apply_VoidElementWithContent_KeepsTheOriginal(string translation)
    {
        var plan = HtmlTranslationPlan.Create("<p>One<br>two</p>");

        var result = plan.Apply([translation]);

        result.Html.Should().Contain("<p>One<br>two</p>");
        result.Applied.Should().Be(0);
    }

    /// <summary>
    /// A translation can be checked without changing the message.
    /// </summary>
    /// <param name="translation">The translation.</param>
    /// <param name="expected">What is wrong with it.</param>
    [Theory]
    [InlineData(null, HtmlTranslationProblem.Missing)]
    [InlineData("  ", HtmlTranslationProblem.Empty)]
    [InlineData("这里", HtmlTranslationProblem.MarkerMismatch)]
    [InlineData("<x1>这里</x1>", HtmlTranslationProblem.None)]
    public void Check_Translation_NamesTheProblem(string? translation, HtmlTranslationProblem expected)
    {
        var plan = HtmlTranslationPlan.Create("<p><b>here</b></p>");

        var problem = plan.Check(0, translation);

        problem.Should().Be(expected);
        plan.Apply([null]).Html.Should().Contain("<p><b>here</b></p>");
    }

    /// <summary>
    /// The words between the markers are translated alone and put back around the untouched markers.
    /// </summary>
    [Fact]
    public void Compose_Segments_KeepsMarkersAndSpaces()
    {
        var plan = HtmlTranslationPlan.Create("<p>Read <a href=\"https://x.example\">the &amp; terms</a> <b>2</b>.<br>Thanks</p>");

        plan.Segments(0).Should().Equal("Read", "the &amp; terms", "Thanks");
        var composed = plan.Compose(0, ["阅读", " 条款 ", "谢谢"]);

        composed.Should().Be("阅读 <x1>条款</x1> <x2>2</x2>.<x3/>谢谢");
        plan.Check(0, composed).Should().Be(HtmlTranslationProblem.None);
    }

    /// <summary>
    /// A missing or blank segment, or a different number of them, gives no translation.
    /// </summary>
    [Fact]
    public void Compose_IncompleteSegments_GivesNothing()
    {
        var plan = HtmlTranslationPlan.Create("<p>One <b>two</b></p>");

        plan.Compose(0, ["一"]).Should().BeNull();
        plan.Compose(0, ["一", " "]).Should().BeNull();
        plan.Compose(0, ["一", null]).Should().BeNull();
    }

    /// <summary>
    /// The whitespace at the start of preformatted text survives a translation.
    /// </summary>
    [Fact]
    public void Apply_PreformattedText_KeepsLeadingWhitespace()
    {
        var plan = HtmlTranslationPlan.Create("<pre>    indented comment\nsecond line</pre>");

        var result = plan.Apply(["    缩进的注释\n第二行"]);

        result.Html.Should().Contain("<pre>    缩进的注释\n第二行</pre>");
    }

    /// <summary>
    /// A message nested deeper than the limit is not walked, so a hostile message cannot overflow the stack.
    /// </summary>
    [Fact]
    public void Create_VeryDeepNesting_HasNoPieces()
    {
        var html = string.Concat(Enumerable.Repeat("<div>", 5000)) + "Hello" + string.Concat(Enumerable.Repeat("</div>", 5000));

        HtmlTranslationPlan.Create(html).Texts.Should().BeEmpty();
    }

    /// <summary>
    /// Common entities a model writes on its own are turned into characters.
    /// </summary>
    [Fact]
    public void PlainText_CommonEntities_AreResolved()
    {
        HtmlTranslationPlan.PlainText("&quot;a&quot; &#39;b&#39; c&nbsp;d").Should().Be("\"a\" 'b' c\u00A0d");
    }

    /// <summary>
    /// A block too long for one piece is cut at its line breaks, which stay in the message.
    /// </summary>
    [Fact]
    public void Create_LongBlockWithLineBreaks_CutsAtThem()
    {
        var plan = HtmlTranslationPlan.Create("<div>first line<br>second line<br>third line</div>", 15);

        plan.Texts.Should().Equal("first line", "second line", "third line");
        var html = plan.Apply(["一", "二", "三"]).Html;
        html.Should().Contain("<div>一<br>二<br>三</div>");
    }

    /// <summary>
    /// A long inline element wrapping the whole mail stays, and what is inside it is cut.
    /// </summary>
    [Fact]
    public void Create_LongInlineElement_CutsInsideAndKeepsIt()
    {
        var plan = HtmlTranslationPlan.Create(
            "<div><span style=\"color:red\">first line<br><b>second line</b><br>third line</span></div>", 22);

        plan.Texts.Should().Equal("first line", "<x1>second line</x1>", "third line");
        var result = plan.Apply(["一", "<x1>二</x1>", "三"]);
        result.Html.Should().Contain("<span style=\"color:red\">一<br><b>二</b><br>三</span>");
        result.Skipped.Should().Be(0);
    }

    /// <summary>
    /// One long text is cut into several pieces and the spaces between them stay.
    /// </summary>
    [Fact]
    public void Create_LongText_CutsAtSentences()
    {
        var plan = HtmlTranslationPlan.Create("<p>One sentence here. Another one\nfollows it.</p>", 25);

        plan.Texts.Should().Equal("One sentence here.", "Another one follows it.");
        plan.Apply(["甲。", "乙。"]).Html.Should().Contain("<p>甲。 乙。</p>");
    }

    /// <summary>
    /// A long preformatted text is cut at its lines, and the line breaks between the pieces stay.
    /// </summary>
    [Fact]
    public void Create_LongPreformattedText_KeepsLineBreaks()
    {
        var plan = HtmlTranslationPlan.Create("<pre>first line\nsecond line</pre>", 15);

        plan.Texts.Should().Equal("first line", "second line");
        plan.Apply(["一", "二"]).Html.Should().Contain("<pre>一\n二</pre>");
    }

    /// <summary>
    /// Cutting alone does not change the message.
    /// </summary>
    [Fact]
    public void Apply_NothingTranslated_LeavesACutMessageAsItWas()
    {
        const string Body = "<div><font>first line<br>second line. And more words here</font></div>";
        var plan = HtmlTranslationPlan.Create(Body, 15);

        var result = plan.Apply([.. new string?[plan.Texts.Count]]);

        plan.Texts.Count.Should().BeGreaterThan(2);
        result.Html.Should().Contain(Body);
    }

    /// <summary>
    /// A long Chinese paragraph cut between sentences gets a space there in English, and none otherwise.
    /// </summary>
    /// <param name="space">Whether the translation separates sentences with a space.</param>
    /// <param name="expected">The paragraph expected.</param>
    [Theory]
    [InlineData(true, "<p>It rained. It stopped. </p>")]
    [InlineData(false, "<p>It rained.It stopped.</p>")]
    public void Apply_CutBetweenChineseSentences_AddsASpaceWhenAsked(bool space, string expected)
    {
        var plan = HtmlTranslationPlan.Create("<p>今天下雨了很久。后来停了一会儿。</p>", 10);

        var result = plan.Apply(["It rained.", "It stopped."], space);

        result.Html.Should().Contain(expected);
    }

    /// <summary>
    /// No piece is longer than the limit, however long the numbers of its markers or its escapes are.
    /// </summary>
    /// <param name="unit">What the long block repeats.</param>
    [Theory]
    [InlineData("a<br>")]
    [InlineData("<img>b")]
    [InlineData("x & y < z ")]
    [InlineData("&&&&&&&&a")]
    public void Create_ManyMarkersOrEscapes_NoPieceExceedsTheLimit(string unit)
    {
        var plan = HtmlTranslationPlan.Create($"<div>{string.Concat(Enumerable.Repeat(unit, 600))}</div>", 1000);

        plan.Texts.Should().NotBeEmpty().And.OnlyContain(t => t.Length <= 1000);
    }

    /// <summary>
    /// Line breaks followed by source line breaks stay outside the pieces at a cut.
    /// </summary>
    [Fact]
    public void Create_BreaksWithSourceNewlinesAtACut_StayOutsideThePieces()
    {
        var plan = HtmlTranslationPlan.Create("<div>first line<br>\n<br>\nsecond line</div>", 20);

        plan.Texts.Should().Equal("first line", "second line");
    }
}

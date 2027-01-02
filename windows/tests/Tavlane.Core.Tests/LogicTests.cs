using Tavlane.Core;
using Xunit;

namespace Tavlane.Core.Tests;

public class MarkdownTests
{
    private static string Shown(string text, MdResult result)
    {
        var hidden = new bool[text.Length];
        foreach (var span in result.Spans.Where(span => span.Style.HasFlag(MdStyle.Hidden)))
        {
            for (var i = span.Start; i < span.Start + span.Length; i++) hidden[i] = true;
        }
        return new string(text.Where((_, index) => !hidden[index]).ToArray());
    }

    [Theory]
    [InlineData(@"D:\code\field-notes", "Field notes")]
    [InlineData("//wsl$/Ubuntu/home/me/My_App/", "My App")]
    [InlineData(@"C:\", "C:")]
    public void ANewProjectTakesItsNameFromTheFolder(string folder, string name) => Assert.Equal(name, ProjectStart.NameOf(folder));

    [Fact]
    public void ReadmeGivesItsFirstParagraph()
    {
        const string readme = "# Field notes\r\n\r\n[![CI](x.svg)](x)\r\n<p align=\"center\">\r\n\r\nNotes from the garden,\r\nkept in one place.\r\n\r\n## Install\r\n";
        Assert.Equal("Notes from the garden,\nkept in one place.", ProjectStart.FirstLines(readme));
        Assert.Equal("", ProjectStart.FirstLines("# Only a title\n"));
        var cut = ProjectStart.FirstLines(string.Join(' ', Enumerable.Repeat("word", 400)));
        Assert.True(cut.Length <= 601 && cut.EndsWith("word…"));
    }

    [Fact]
    public void AFolderAwayFromThisPcIsPointedOut()
    {
        Assert.Contains("WSL", ProjectStart.Note(@"\\wsl.localhost\Ubuntu\home\me\app"));
        Assert.Contains("network drive", ProjectStart.Note(@"\\server\share\app"));
        Assert.Equal("", ProjectStart.Note(Path.GetTempPath()));
    }

    [Fact]
    public void HidesMarkersAwayFromTheCaret()
    {
        const string text = "# Title\n**bold** and _it_ and `code` and [link](https://example.com)";
        var unfocused = MarkdownStyler.Style(text, null);
        Assert.Equal("Title\nbold and it and code and link", Shown(text, unfocused));
        Assert.Equal(1, unfocused.Lines[0].HeadingLevel);
        Assert.Contains(unfocused.Spans, span => span.Link == "https://example.com");
        Assert.Contains(unfocused.Spans, span => span.Style.HasFlag(MdStyle.Bold) && text.Substring(span.Start, span.Length) == "bold");

        var editingFirstLine = MarkdownStyler.Style(text, 2);
        Assert.StartsWith("# Title\n", Shown(text, editingFirstLine));
    }

    [Fact]
    public void ListsBecomeSymbols()
    {
        const string text = "- [x] Done\n- [ ] Open\n- Item\n1. One\n> Quote\n---";
        var result = MarkdownStyler.Style(text, null);
        Assert.Equal(MdSymbol.Checked, result.Lines[0].Symbol);
        Assert.Equal(MdSymbol.Unchecked, result.Lines[1].Symbol);
        Assert.Equal(MdSymbol.Bullet, result.Lines[2].Symbol);
        Assert.Equal(MdSymbol.None, result.Lines[3].Symbol);
        Assert.True(result.Lines[3].IsNumbered);
        Assert.True(result.Lines[4].IsQuote);
        Assert.True(result.Lines[5].IsRule);
        Assert.Equal(6, result.Lines[0].HangLength);
        Assert.Equal(6, result.Lines[1].HangLength);
        Assert.Equal(2, result.Lines[2].HangLength);
        Assert.Equal(3, result.Lines[3].HangLength);
        Assert.Equal(2, result.Lines[4].HangLength);
        Assert.Equal(0, result.Lines[5].HangLength);
        Assert.Contains(result.Spans, span => span.Style.HasFlag(MdStyle.Strike) && text.Substring(span.Start, span.Length) == "Done");
        var toggled = MarkdownStyler.ToggleCheck(text, result.Lines[1].Start, result.Lines[1].CheckIndex);
        Assert.StartsWith("- [x] Done\n- [x] Open", toggled);
    }

    [Fact]
    public void FencedCodeIsOneBlockWithColors()
    {
        var result = MarkdownStyler.Style(SeedData.AboutNotes, null);
        var block = result.Lines.Where(line => line.CodeBlock == 1).ToList();
        Assert.Equal(6, block.Count);
        Assert.Equal("yaml", block[0].Language);
        Assert.StartsWith("name: Release", result.CodeBlocks[1]);
        var keyLine = block[1];
        Assert.Contains(result.Spans, span => span.Color == MdColor.Teal && span.Start == keyLine.Start);
        Assert.Contains(result.Spans, span => span.Color == MdColor.Secondary && SeedData.AboutNotes.Substring(span.Start, span.Length) == "# every version tag");
    }

    [Fact]
    public void HighlighterKnowsKeywordsStringsAndComments()
    {
        var colors = SyntaxHighlighter.Colors("let x = \"a // b\" // note", "rust");
        Assert.Contains(colors, run => run.Offset == 0 && run.Color == MdColor.Pink);
        Assert.Contains(colors, run => run.Color == MdColor.Red && run.Length == 8);
        Assert.Contains(colors, run => run.Color == MdColor.Secondary && run.Offset == 17);
        Assert.Contains(SyntaxHighlighter.Colors("SELECT * from t", "sql"), run => run.Offset == 0 && run.Color == MdColor.Pink);
        Assert.Contains(SyntaxHighlighter.Colors("<div class=\"a\">", "html"), run => run.Color == MdColor.Orange);
    }

    /// WCAG's contrast ratio of two opaque colors.
    private static double Contrast(string first, string second)
    {
        static double Luminance(string hex)
        {
            static double Linear(int channel)
            {
                var value = channel / 255.0;
                return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }
            var rgb = Convert.ToInt32(hex.TrimStart('#'), 16);
            return 0.2126 * Linear(rgb >> 16) + 0.7152 * Linear((rgb >> 8) & 0xFF) + 0.0722 * Linear(rgb & 0xFF);
        }
        var (lighter, darker) = (Math.Max(Luminance(first), Luminance(second)), Math.Min(Luminance(first), Luminance(second)));
        return (lighter + 0.05) / (darker + 0.05);
    }

    [Fact]
    public void ContrastIsTheWcagRatio()
    {
        Assert.Equal(21, Contrast("#000000", "#FFFFFF"), 3);
        Assert.Equal(1, Contrast("#464646", "#464646"), 3);
        // The pink the app drew inline code in, on the dark shading: what OB-26 measured on screen.
        Assert.Equal(2.09, Contrast("#E3008C", "#464646"), 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryCodeColorReadsOnItsBackground(bool dark)
    {
        // The shading under code, and the plainest field inline code is on in the formatted view.
        string[] backgrounds = [CodeColors.Shade(dark), dark ? "#202020" : "#FFFFFF"];
        MdColor[] textColors = [MdColor.Secondary, MdColor.Tertiary, MdColor.Accent, MdColor.Link];
        // Every other color is a code color: a new one without a pair of its own throws here.
        foreach (var color in Enum.GetValues<MdColor>().Except(textColors))
        {
            foreach (var background in backgrounds)
            {
                var contrast = Contrast(CodeColors.Hex(color, dark), background);
                Assert.True(contrast >= 4.5, $"{color} {CodeColors.Hex(color, dark)} on {background} is {contrast:0.00} to 1");
            }
        }
    }

    [Fact]
    public void WrapsTheSelection()
    {
        var (text, start, length) = MarkdownStyler.Wrap("make bold", 5, 4, "**");
        Assert.Equal("make **bold**", text);
        Assert.Equal((7, 4), (start, length));
    }
}

public class BasicsTests
{
    [Fact]
    public void DayLabels()
    {
        try
        {
            Day.Now = () => new DateTime(2026, 6, 15, 10, 0, 0);
            Assert.Equal("Today", Day.Label("2026-06-15"));
            Assert.Equal("Tomorrow", Day.Label("2026-06-16"));
            Assert.Equal("Yesterday", Day.Label("2026-06-14"));
            Assert.True(Day.IsOverdue("2026-06-01"));
            Assert.DoesNotContain("2026", Day.Label("2026-06-01"));
            Assert.Contains("2025", Day.Label("2025-06-15"));
            Day.Now = () => new DateTime(2026, 12, 24, 10, 0, 0);
            Assert.DoesNotContain("2027", Day.Label("2027-01-03"));
            Assert.Equal("2 work items", Day.Counted(2, "work item"));
            // The date list: a day that has two names is there once, under the first.
            Assert.Equal(["Today 2026-12-24", "Tomorrow 2026-12-25", "Sunday 2026-12-27", "Next week 2026-12-28"], Day.Soon().Select(day => $"{day.Name} {day.Date}"));
            Day.Now = () => new DateTime(2026, 12, 27, 10, 0, 0);
            Assert.Equal(["Today 2026-12-27", "Tomorrow 2026-12-28"], Day.Soon().Select(day => $"{day.Name} {day.Date}"));
            Day.Now = () => new DateTime(2026, 12, 28, 10, 0, 0);
            Assert.Equal("2027-01-04", Day.Soon()[^1].Date);
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public void SettingsKeepMacRawValues()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tavlane-settings-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "settings.json");
        try
        {
            var settings = AppSettings.Load(path);
            Assert.Equal(WorkLayout.Kanban, settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
            settings.Set(SettingKey.LaunchPage, LaunchPage.LastProject);
            settings.Set(SettingKey.SidebarWidth, 280.0);
            Assert.Contains("\"lastProject\"", File.ReadAllText(path));
            var again = AppSettings.Load(path);
            Assert.Equal(280, again.Double(SettingKey.SidebarWidth));
            var test = AppSettings.ForTest(path, "workLayout=list,confirmDeletes=false,sidebarWidth=300");
            Assert.Equal(WorkLayout.List, test.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
            Assert.False(test.Bool(SettingKey.ConfirmDeletes));
            Assert.Equal(300, test.Double(SettingKey.SidebarWidth));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void BoardPrefsStayIndependentPerProject()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tavlane-board-prefs-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "settings.json");
        try
        {
            var settings = AppSettings.Load(path);
            settings.Set(SettingKey.Appearance, AppAppearance.Dark);
            settings.UseBoardProject("school");
            settings.Set(SettingKey.WorkLayout, WorkLayout.List);
            settings.Set(SettingKey.ShowBacklogColumn, false);
            settings.Set(SettingKey.Density, CardDensity.Compact);
            settings.UseBoardProject("main");
            Assert.Equal(WorkLayout.Kanban, settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
            Assert.True(settings.Bool(SettingKey.ShowBacklogColumn));
            Assert.Equal(CardDensity.Comfortable, settings.Choice(SettingKey.Density, CardDensity.Compact));
            settings.Set(SettingKey.WorkLayout, WorkLayout.Kanban);
            settings.Set(SettingKey.ShowBacklogColumn, true);

            var again = AppSettings.Load(path);
            Assert.Equal(AppAppearance.Dark, again.Choice(SettingKey.Appearance, AppAppearance.System));
            again.UseBoardProject("school");
            Assert.Equal(WorkLayout.List, again.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
            Assert.False(again.Bool(SettingKey.ShowBacklogColumn));
            Assert.Equal(CardDensity.Compact, again.Choice(SettingKey.Density, CardDensity.Comfortable));
            again.UseBoardProject("main");
            Assert.Equal(WorkLayout.Kanban, again.Choice(SettingKey.WorkLayout, WorkLayout.List));
            Assert.True(again.Bool(SettingKey.ShowBacklogColumn));
            Assert.Contains("\"boardPrefs\"", File.ReadAllText(path));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void NewProjectsInheritPreviousGlobalBoardPrefs()
    {
        var settings = AppSettings.InMemory();
        settings.Set(SettingKey.WorkLayout, WorkLayout.List);
        settings.Set(SettingKey.ShowBacklogColumn, false);
        settings.UseBoardProject("school");
        Assert.Equal(WorkLayout.List, settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
        Assert.False(settings.Bool(SettingKey.ShowBacklogColumn));
        settings.Set(SettingKey.WorkLayout, WorkLayout.Kanban);
        settings.UseBoardProject("main");
        Assert.Equal(WorkLayout.List, settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
        Assert.False(settings.Bool(SettingKey.ShowBacklogColumn));
        settings.UseBoardProject("school");
        Assert.Equal(WorkLayout.Kanban, settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
    }

    [Fact]
    public void DoneDisplayDefaultsToCollapsedAndStaysPerProject()
    {
        var settings = AppSettings.InMemory();
        Assert.Equal(DoneDisplay.Collapsed, settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Hidden));
        Assert.True(BoardSettings.IsKey(SettingKey.DoneDisplay));

        settings.UseBoardProject("obd");
        settings.Set(SettingKey.DoneDisplay, DoneDisplay.Expanded);
        Assert.Equal(DoneDisplay.Expanded, settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed));

        settings.UseBoardProject("other");
        Assert.Equal(DoneDisplay.Collapsed, settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Expanded));
        settings.Set(SettingKey.DoneDisplay, DoneDisplay.Hidden);
        Assert.Equal(DoneDisplay.Hidden, settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Expanded));

        settings.UseBoardProject("obd");
        Assert.Equal(DoneDisplay.Expanded, settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed));

        Assert.Contains(SettingEntry.Matching("collapse"), entry => entry.Id == SettingKey.DoneDisplay);
        Assert.Contains(SettingEntry.Matching("settled"), entry => entry.Id == SettingKey.DoneDisplay);
        // The six switches of the cards are one row now, found by each of their names.
        Assert.All(new[] { "priority", "labels", "due date", "agents" }, word => Assert.Contains(SettingEntry.Matching(word), entry => entry.Id == SettingEntry.CardsShow.Id));
    }

    [Fact]
    public void IconsMapToFluentGlyphs()
    {
        Assert.Equal(ProjectIcons.Glyph("globe"), ProjectIcons.Glyph("globe.fill"));
        Assert.Equal(ProjectIcons.FolderGlyph, ProjectIcons.Glyph("no.such.symbol"));
        Assert.All(ProjectIcons.All, icon => Assert.NotEqual("", ProjectIcons.Glyph(icon)));
        Assert.True(ProjectIcons.IsEmoji("🚀"));
        Assert.False(ProjectIcons.IsEmoji("star.fill"));
        Assert.Contains("🚀", EmojiCatalog.Search("rocket"));
        Assert.Equal(8, EmojiCatalog.Categories.Count);
    }

    [Fact]
    public void ThemesBlend()
    {
        var project = new Project { Color = "blue", ThemeColors = new() { "#6E5BF0", "#C45BD8" }, ThemeIntensity = 50 };
        var theme = SpaceTheme.Of(project);
        Assert.True(theme.Stops.Length >= 2);
        Assert.Equal("#000000", Hsb.Mix("#000000", "#FFFFFF", 0).ToUpperInvariant());
    }
}

public class ChipFitTests
{
    [Fact]
    public void ANarrowRowKeepsTheOverdueDateAndTheAgentAndDropsTheStatusFirst()
    {
        // As drawn: two empty chips, then status, priority, an overdue date, the agent marks.
        var chips = new (double Width, int Keep)[]
        {
            (70, ChipFit.Empty), (60, ChipFit.Empty), (80, ChipFit.GroupedStatus), (90, ChipFit.Priority), (120, ChipFit.Overdue), (40, ChipFit.AgentMarks),
        };
        Assert.Equal(new[] { true, true, true, true, true, true }, ChipFit.Shown(chips, 490, 6));
        // A pixel short: the last of the two empty chips goes.
        Assert.Equal(new[] { true, false, true, true, true, true }, ChipFit.Shown(chips, 489, 6));
        // No room for the status: the date, the marks, and the priority stay; the empty ones don't take its place.
        Assert.Equal(new[] { false, false, false, true, true, true }, ChipFit.Shown(chips, 300, 6));
        Assert.Equal(new[] { false, false, false, false, true, true }, ChipFit.Shown(chips, 166, 6));
        Assert.Equal(new[] { false, false, false, false, true, false }, ChipFit.Shown(chips, 165, 6));
        Assert.Equal(new[] { false, false, false, false, false, false }, ChipFit.Shown(chips, 119, 6));
        Assert.Empty(ChipFit.Shown(Array.Empty<(double, int)>(), 100, 6));
    }

    [Fact]
    public void WhereTheListIsNotGroupedByStatusTheStatusOutlastsTheOtherProperties()
    {
        var order = new[] { ChipFit.Empty, ChipFit.GroupedStatus, ChipFit.Labels, ChipFit.Module, ChipFit.Dates, ChipFit.Priority, ChipFit.Status, ChipFit.AgentMarks, ChipFit.AgentClaim, ChipFit.Overdue };
        Assert.Equal(order.OrderBy(keep => keep), order);
        Assert.Equal(order.Length, order.Distinct().Count());
        // Status, labels: room for one. Grouped, the labels stay; not grouped, the status does.
        Assert.Equal(new[] { false, true }, ChipFit.Shown(new[] { (80.0, ChipFit.GroupedStatus), (80.0, ChipFit.Labels) }, 100, 6));
        Assert.Equal(new[] { true, false }, ChipFit.Shown(new[] { (80.0, ChipFit.Status), (80.0, ChipFit.Labels) }, 100, 6));
    }
}

public class SidebarInkTests
{
    // The sidebar's secondary ink: black at 0x9E on a light sidebar, white at 0xC5 on a dark one.
    private const double Light = 0x9E / 255.0, Dark = 0xC5 / 255.0, Card = 0x1C / 255.0;

    [Fact]
    public void ContrastIsTheWcagRatio()
    {
        Assert.Equal(21, Hsb.Contrast("#000000", "#FFFFFF"), 6);
        Assert.Equal(21, Hsb.Contrast("#FFFFFF", "#000000"), 6);
        Assert.Equal(1, Hsb.Contrast("#5856D6", "#5856D6"), 6);
        // #767676 on white is the well-known gray at the 4.5 line.
        Assert.Equal(4.54, Hsb.Contrast("#767676", "#FFFFFF"), 2);
    }

    [Fact]
    public void TheSmallTitlesReadAtFourAndAHalfToOneOnEveryTint()
    {
        foreach (var token in Palette.Tokens)
        {
            foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark, ThemeMode.Auto })
            {
                foreach (var isDark in mode == ThemeMode.Auto ? new[] { false, true } : new[] { mode == ThemeMode.Dark })
                {
                    foreach (var intensity in new[] { 0, 0.25, 0.5, 0.75, 1 })
                    {
                        var theme = SpaceTheme.Make(new[] { Palette.Hex(token) }, mode, intensity, 0);
                        var (least, under, ink) = isDark ? (Dark, "#202020", "#FFFFFF") : (Light, "#F3F3F3", "#000000");
                        var opacity = theme.InkOpacity(isDark, least, under, isDark ? Card : 0);
                        Assert.InRange(opacity, least, 1);
                        // Yellow at full strength on a dark sidebar is too light for white at any opacity: the
                        // gradient is drawn weaker there (`Fit`), so the ink reads on it like on the others.
                        foreach (var ground in theme.SidebarGrounds(isDark, under, isDark ? Card : 0))
                            Assert.True(Hsb.Contrast(Hsb.Mix(ground, ink, opacity), ground) >= 4.5, $"{token} {mode} {(isDark ? "dark" : "light")} at {intensity}");
                        Assert.InRange(theme.Fit(isDark, under, isDark ? Card : 0), 0, 1);
                        // Up to the tint a new project starts with, the secondary ink is enough on the sidebar as it is.
                        if (intensity <= 0.5) Assert.Equal(least, theme.InkOpacity(isDark, least, under));
                    }
                }
            }
        }
    }

    [Fact]
    public void EveryLineOfTheSidebarReadsOnTheBrightColoursAtFullStrength()
    {
        foreach (var color in new[] { "#E5484D", "#F76B15", "#FFC53D", "#46A758", "#12A594", "#0090FF", "#3E63DD", "#8E4EC6", "#D6409F" })
        foreach (var isDark in new[] { false, true })
        foreach (var mode in new[] { ThemeMode.Auto, isDark ? ThemeMode.Dark : ThemeMode.Light })
        {
            var theme = SpaceTheme.Make(new[] { color }, mode, 1, 0);
            var (under, ink, late, card) = isDark ? ("#111110", "#FFFFFF", "#FF8A80", Card) : ("#F5F5F3", "#000000", "#C2362F", 0);
            var opacity = theme.InkOpacity(isDark, 0.56, under, card);
            var red = theme.Reading(late, isDark, under, card);
            foreach (var ground in theme.SidebarGrounds(isDark, under, card))
            {
                Assert.True(Hsb.Contrast(Hsb.Mix(ground, ink, opacity), ground) >= 4.5, $"{color} {mode} dark {isDark}");
                Assert.True(Hsb.Contrast(red, ground) >= 4.5, $"late on {color} {mode} dark {isDark}");
            }
        }
        // Where the red reads as it is, it stays that red.
        Assert.Equal("#C2362F", SpaceTheme.None.Reading("#C2362F", false, "#F5F5F3"));
    }

    [Fact]
    public void AStrengthOfZeroDrawsNoGradientAndTenOrMoreIsUnchanged()
    {
        SpaceTheme At(double intensity) => SpaceTheme.Make(new[] { Palette.Hex("blue") }, ThemeMode.Light, intensity, 0);
        Assert.Equal(0, At(0).Strength(isWash: false, isDark: false));
        Assert.Equal(0, At(0).Strength(isWash: false, isDark: true));
        // Halfway to 10 it is half of what 5 used to draw.
        Assert.Equal((0.25 + 0.55 * 0.05) * 0.5, At(0.05).Strength(isWash: false, isDark: false), 6);
        foreach (var intensity in new[] { 0.1, 0.45, 1 })
        {
            Assert.Equal(0.25 + 0.55 * intensity, At(intensity).Strength(isWash: false, isDark: false), 6);
            Assert.Equal((0.25 + 0.55 * intensity) * 0.8, At(intensity).Strength(isWash: false, isDark: true), 6);
        }
        // A color no ink reads on is drawn weaker; one that reads is drawn whole.
        var yellow = SpaceTheme.Make(new[] { "#FFFF00" }, ThemeMode.Dark, 1, 0);
        Assert.True(yellow.Fit(true, "#202020") < 1);
        Assert.Equal(1, At(0.45).Fit(false, "#F3F3F3"));
    }

    [Fact]
    public void AStrongTintTakesMoreInkAndTheCardOnADarkSidebarMoreStill()
    {
        var pink = SpaceTheme.Make(new[] { Palette.Hex("pink") }, ThemeMode.Light, 1, 0);
        Assert.True(pink.InkOpacity(false, Light, "#F3F3F3") > Light);
        var yellow = SpaceTheme.Make(new[] { Palette.Hex("yellow") }, ThemeMode.Dark, 1, 0);
        var bare = yellow.InkOpacity(true, Dark, "#202020");
        Assert.True(bare > Dark);
        // Under the card the ground is lighter still, so the gradient is drawn no stronger there.
        Assert.True(yellow.Fit(true, "#202020", Card) <= yellow.Fit(true, "#202020"));
        // Three colors: the worst of them decides.
        var mixed = SpaceTheme.Make(new[] { Palette.Hex("yellow"), Palette.Hex("teal"), Palette.Hex("pink") }, ThemeMode.Light, 1, 0);
        Assert.Equal(pink.InkOpacity(false, Light, "#F3F3F3"), mixed.InkOpacity(false, Light, "#F3F3F3"));
    }
}

public class AppIconTests
{
    private static string Repository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "windows", "src"))) folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException("repository root");
    }

    private static Dictionary<int, byte[]> Images(byte[] ico)
    {
        var images = new Dictionary<int, byte[]>();
        int count = BitConverter.ToUInt16(ico, 4);
        for (var index = 0; index < count; index++)
        {
            var entry = 6 + 16 * index;
            var length = BitConverter.ToInt32(ico, entry + 8);
            var offset = BitConverter.ToInt32(ico, entry + 12);
            var png = ico.AsSpan(offset, length).ToArray();
            var size = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            using var data = new MemoryStream();
            for (var at = 8; at < png.Length;)
            {
                var chunk = (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
                if (System.Text.Encoding.ASCII.GetString(png, at + 4, 4) == "IDAT") data.Write(png, at + 8, chunk);
                at += 12 + chunk;
            }
            data.Position = 0;
            using var inflated = new MemoryStream();
            using (var zlib = new System.IO.Compression.ZLibStream(data, System.IO.Compression.CompressionMode.Decompress)) zlib.CopyTo(inflated);
            var raw = inflated.ToArray();
            var pixels = new byte[size * size * 4];
            for (var row = 0; row < size; row++)
            {
                Assert.Equal(0, raw[row * (size * 4 + 1)]);
                Array.Copy(raw, row * (size * 4 + 1) + 1, pixels, row * size * 4, size * 4);
            }
            images[size] = pixels;
        }
        return images;
    }

    [Fact]
    public void TheExecutableIconIsTheDefaultDrawnIcon()
    {
        var file = Path.Combine(Repository(), "windows", "src", "Tavlane.App", "Assets", "Tavlane.ico");
        // After the drawing changed: run this test once with WRITE_ICON=1 to make the file again.
        if (Environment.GetEnvironmentVariable("WRITE_ICON") == "1") File.WriteAllBytes(file, AppIconArt.Ico());
        var committed = Images(File.ReadAllBytes(file));
        var drawn = Images(AppIconArt.Ico());
        Assert.Equal(drawn.Keys.Order(), committed.Keys.Order());
        foreach (var (size, pixels) in drawn)
        {
            var differences = pixels.Zip(committed[size]).Count(pair => Math.Abs(pair.First - pair.Second) > 2);
            Assert.True(differences == 0, $"{differences} channel values differ at {size} px");
        }
    }

    [Fact]
    public void TheMarkIsTwoTilesInItsOwnColours()
    {
        // 64 px: bone (#ECE8E1) tiles on an ink (#07090E) ground, which shows between them in the middle.
        var icon = AppIconArt.Render(64, 0);
        int Red(int x, int y) => icon[(y * 64 + x) * 4 + 2];
        Assert.Equal(0xEC, Red(27, 23));
        Assert.Equal(0xEC, Red(36, 40));
        Assert.Equal(0x07, Red(32, 32));
        Assert.Equal(0x07, Red(32, 4));
        Assert.Equal(0, icon[3]);
    }

    [Fact]
    public void SettingsCatalogMatchesTitlesSectionsAndKeywords()
    {
        Assert.Empty(SettingEntry.Matching("   "));
        var backups = SettingEntry.Matching("backup");
        Assert.Contains(backups, entry => entry.Id == SettingKey.AutomaticBackups && entry.Pane == SettingsTab.Data);
        Assert.Contains(backups, entry => entry.Id == SettingKey.LastBackupAt);

        var titleFirst = SettingEntry.Matching("accent");
        Assert.Equal(SettingKey.Accent, titleFirst[0].Id);

        var byKeyword = SettingEntry.Matching("sqlite");
        Assert.Contains(byKeyword, entry => entry.Id == SettingEntry.DataFile.Id);

        var multiWord = SettingEntry.Matching("page corner");
        Assert.Single(multiWord);
        Assert.Equal(SettingKey.PageCornerRadius, multiWord[0].Id);
        Assert.Equal("Appearance › Page frame", multiWord[0].Location);

        var mcp = SettingEntry.Matching("wsl");
        Assert.Contains(mcp, entry => entry.Id == SettingEntry.CopyMcpCommand.Id);

        Assert.Equal(SettingEntry.All.Count, SettingEntry.All.Select(entry => entry.Id).Distinct().Count());
    }

    [Fact]
    public void TheTextSizeGoesStepByStepAndStopsAtBothEnds()
    {
        var settings = AppSettings.InMemory();
        Assert.Equal(1, TextSize.Of(settings));
        Assert.Equal(1.1, TextSize.Next(1, 1));
        Assert.Equal(0.9, TextSize.Next(1, -1));
        Assert.Equal(1.5, TextSize.Next(1.5, 1));
        Assert.Equal(0.8, TextSize.Next(0.8, -1));
        Assert.Equal("125%", TextSize.Title(1.25));
        // What a file edited by hand says is brought to a step.
        foreach (var (stored, size) in new[] { (1.3, 1.25), (9, 1.5), (0.1, 0.8), (0, 1), (-2, 1) })
        {
            settings.Set(SettingKey.TextSize, stored);
            Assert.Equal(size, TextSize.Of(settings));
        }
        Assert.Contains(SettingEntry.Matching("font"), entry => entry.Id == SettingKey.TextSize);
    }

    [Fact]
    public void EverySettingEntryIsListedInAGroup()
    {
        // Each entry the class declares is in the list the page is made from, and each group has some.
        var declared = typeof(SettingEntry).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.FieldType == typeof(SettingEntry)).Select(field => ((SettingEntry)field.GetValue(null)!).Id).ToList();
        Assert.NotEmpty(declared);
        Assert.Empty(declared.Except(SettingEntry.All.Select(entry => entry.Id)));
        foreach (var tab in Enum.GetValues<SettingsTab>()) Assert.Contains(SettingEntry.All, entry => entry.Pane == tab && !entry.IsPane);
        // A group saved before OB-67 opens the one its settings went to.
        Assert.Equal(SettingsTab.Tasks, SettingEntry.SavedPane("board"));
        Assert.Equal(SettingsTab.Appearance, SettingEntry.SavedPane("icon"));
        Assert.Equal(SettingsTab.General, SettingEntry.SavedPane("sidebar"));
        Assert.Equal(SettingsTab.Data, SettingEntry.SavedPane("data"));
    }

    [Fact]
    public void SettingsLieOverThePageAndCloseWhenAPlaceIsChosen()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        model.OpenSettings();
        Assert.True(model.ShowsSettings);
        Assert.False(model.ShowsInspector);
        // The place is the one already open: Settings close all the same.
        model.Destination = Destination.Home;
        Assert.False(model.ShowsSettings);
    }

    [Fact]
    public void LabelsOpenInTheProjectsSettingsAndADeletedOneComesBack()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var project = model.Projects[0];
        model.Destination = Destination.Project(project.Id);
        model.ProjectTab = ProjectTab.WorkItems;
        model.ProjectTab = ProjectTab.Labels;
        Assert.Equal((project.Id, ProjectSection.Labels), (model.ProjectInSettings?.Id, model.ProjectSection));
        Assert.Equal(ProjectTab.WorkItems, model.ProjectTab);
        // Asking for a tab closes them, also the one that is open under them.
        model.ProjectTab = ProjectTab.WorkItems;
        Assert.False(model.ShowsProjectSettings);

        var label = model.LabelsFor(project.Id).First(item => model.TasksFor(project.Id).Any(task => task.LabelIds.Contains(item.Id)));
        var count = model.TasksFor(project.Id).Count(task => task.LabelIds.Contains(label.Id));
        Assert.NotNull(model.Refusal(() => model.Store.CreateLabel(project.Id, label.Name.ToUpperInvariant(), "blue")));
        model.DeleteLabel(label);
        Assert.DoesNotContain(model.LabelsFor(project.Id), item => item.Id == label.Id);
        model.Toasts.Current!.Buttons[0].Run();
        Assert.Contains(model.LabelsFor(project.Id), item => item.Id == label.Id);
        Assert.Equal(count, model.TasksFor(project.Id).Count(task => task.LabelIds.Contains(label.Id)));
    }

    [Fact]
    public void TheFirstParagraphIsEditedApartFromTheBrief()
    {
        const string notes = "A quick site.\n\n# How\n\nStatic pages.";
        Assert.Equal("A quick site.", ProjectOverview.Lead(notes));
        Assert.Equal("A slow site.\nTwo lines.\n\n# How\n\nStatic pages.", ProjectOverview.WithLead(notes, " A slow site.\r\r\rTwo lines.\r"));
        Assert.Equal("# How\n\nStatic pages.", ProjectOverview.WithLead(notes, ""));
        Assert.Equal("New.\n\n- one\n- two", ProjectOverview.WithLead("- one\n- two", "New."));
        Assert.Null(ProjectOverview.WithLead(notes, "# A heading"));
        Assert.Null(ProjectOverview.WithLead(notes, "Words\n- and a list"));
        // A link stays as it was written.
        Assert.Equal("See [the site](https://a.b).", ProjectOverview.Lead("See [the site](https://a.b).\n\nMore"));
    }

    [Fact]
    public void ALinkedFolderSaysItsBranch()
    {
        using var temp = new TempStore();
        var folder = Path.Combine(temp.Folder, "repo");
        Assert.Contains("not there", ProjectOverview.RepositorySays(folder));
        Directory.CreateDirectory(folder);
        Assert.Contains("Not a git", ProjectOverview.RepositorySays(folder));
        Directory.CreateDirectory(Path.Combine(folder, ".git", "worktrees", "b"));
        File.WriteAllText(Path.Combine(folder, ".git", "HEAD"), "ref: refs/heads/feature/one\n");
        Assert.Equal("A git repository, on branch feature/one.", ProjectOverview.RepositorySays(folder));
        var tree = Path.Combine(temp.Folder, "tree");
        Directory.CreateDirectory(tree);
        File.WriteAllText(Path.Combine(folder, ".git", "worktrees", "b", "HEAD"), "0123456789abcdef\n");
        File.WriteAllText(Path.Combine(tree, ".git"), "gitdir: ../repo/.git/worktrees/b\n");
        Assert.Equal("A git repository.", ProjectOverview.RepositorySays(tree));
    }

    [Fact]
    public void AnAgentsWorkIsSaidInWords()
    {
        Assert.Equal("6 tasks finished, 1 in progress", new ProjectAgent { Tasks = 9, Finished = 6, Working = 1 }.Worked);
        Assert.Equal("1 task waits for you", new ProjectAgent { Tasks = 1, Waiting = 1 }.Worked);
        Assert.Equal("3 tasks changed", new ProjectAgent { Tasks = 3 }.Worked);
    }

    [Fact]
    public void EveryStoredLabelColorHasOneOfTheEight()
    {
        Assert.All(Palette.Tokens, token => Assert.Contains(Palette.NearestLabelToken(token), Palette.LabelTokens));
        Assert.Equal("Amber", Palette.LabelTitle("yellow"));
    }

    [Fact]
    public void FindsTheToolsThatKnowTheServer()
    {
        using var temp = new TempStore();
        var home = temp.Folder;
        void Write(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(home, file))!);
            File.WriteAllText(Path.Combine(home, file), text);
        }
        Assert.All(new[] { "claude", "codex", "gemini", "cursor" }, tool => Assert.False(AgentSetUp.IsSetUp(tool, home)));
        // The name elsewhere in the file is not a server.
        Write(".claude.json", @"{""projects"":{""E:/tavlane"":{""mcpServers"":{""github"":{}}}}}");
        Assert.False(AgentSetUp.IsSetUp("claude", home));
        Write(".claude.json", @"{""projects"":{""E:/site"":{""mcpServers"":{""tavlane"":{""command"":""x""}}}}}");
        Assert.True(AgentSetUp.IsSetUp("claude", home));
        Write(".codex/config.toml", "model = \"tavlane\"\n");
        Assert.False(AgentSetUp.IsSetUp("codex", home));
        Write(".codex/config.toml", "[mcp_servers.tavlane]\ncommand = 'x'\n");
        Assert.True(AgentSetUp.IsSetUp("codex", home));
        // What Copy set-up gives for Cursor is what is looked for, under any name.
        Write(".cursor/mcp.json", McpCommand.Json(@"C:\apps\tavlane.exe").Replace("\"tavlane\"", "\"tasks\""));
        Assert.True(AgentSetUp.IsSetUp("cursor", home));
        Write(".gemini/settings.json", "{ not json");
        Assert.False(AgentSetUp.IsSetUp("gemini", home));
        Write(".qwen/settings.json", McpCommand.Json(@"C:\apps\tavlane.exe"));
        Write(".copilot/mcp-config.json", McpCommand.Json(@"C:\apps\tavlane.exe"));
        Write(".codeium/windsurf/mcp_config.json", McpCommand.Json(@"C:\apps\tavlane.exe"));
        Write(".config/opencode/opencode.json", McpCommand.OpenCode(@"C:\apps\tavlane.exe"));
        Write("AppData/Roaming/Code/User/mcp.json", McpCommand.VsCode(@"C:\apps\tavlane.exe"));
        Write("AppData/Roaming/Claude/claude_desktop_config.json", McpCommand.Json(@"C:\apps\tavlane.exe"));
        Assert.All(new[] { "qwen", "copilot", "windsurf", "opencode", "vscode", "claude-desktop" }, tool => Assert.True(AgentSetUp.IsSetUp(tool, home)));
        // Antigravity and Kiro: missing, empty, another server only, then what Copy set-up gives.
        foreach (var (tool, file) in new[] { ("antigravity", ".gemini/config/mcp_config.json"), ("kiro", ".kiro/settings/mcp.json") })
        {
            Assert.False(AgentSetUp.IsSetUp(tool, home));
            foreach (var other in new[] { "", @"{""mcpServers"":{""github"":{}}}" }) { Write(file, other); Assert.False(AgentSetUp.IsSetUp(tool, home)); }
            Write(file, McpCommand.Json(@"C:\my apps\tavlane.exe"));
            Assert.True(AgentSetUp.IsSetUp(tool, home));
        }
        // OpenCode reads opencode.jsonc too, comments and all.
        Write(".config/opencode/opencode.jsonc", "{ // mine\n \"mcp\": { \"other\": {} } }");
        Assert.False(AgentSetUp.IsSetUp("opencode", home));
        Write(".config/opencode/opencode.jsonc", "{ // mine\n \"mcp\": { \"servers\": { \"tavlane\": {} } }, }");
        Assert.True(AgentSetUp.IsSetUp("opencode", home));
        Assert.False(AgentSetUp.IsSetUp("claude", home, name => name == "CLAUDE_CONFIG_DIR" ? Path.Combine(home, "other") : null));
    }

    [Fact]
    public void AStoreWithoutAgentsAnswersWithNothing()
    {
        using var temp = new TempStore();
        Assert.Null(temp.Store.LastAgent());
        Assert.Null(temp.Store.Task("gone"));
    }

    [Fact]
    public void BuildsWindowsAndWslMcpCommands()
    {
        var guide = McpCommand.Guide("Add it with `claude mcp add tavlane -- tavlane mcp`.", @"D:\Tavlane\bin\tavlane.exe");
        Assert.Contains("claude mcp add tavlane -- \"D:\\Tavlane\\bin\\tavlane.exe\" mcp", guide);
        Assert.Equal("/mnt/c/Users/Omar/Tavlane/bin/tavlane.exe",
            McpCommand.WslPath(@"C:\Users\Omar\Tavlane\bin\tavlane.exe"));
        Assert.Equal("/mnt/d/tools/tavlane.exe",
            McpCommand.WslPath(@"D:\tools\tavlane.exe"));
        Assert.Equal("claude mcp add tavlane -- \"C:\\Users\\Omar\\Tavlane\\bin\\tavlane.exe\" mcp",
            McpCommand.Windows(@"C:\Users\Omar\Tavlane\bin\tavlane.exe"));
        Assert.Equal("claude mcp add tavlane -- /mnt/c/Users/Omar/Tavlane/bin/tavlane.exe mcp",
            McpCommand.Wsl(@"C:\Users\Omar\Tavlane\bin\tavlane.exe"));
        Assert.Equal("claude mcp add tavlane -- \"/mnt/c/Program Files/Tavlane/bin/tavlane.exe\" mcp",
            McpCommand.Wsl(@"C:\Program Files\Tavlane\bin\tavlane.exe"));
    }
}

public class ModuleProgressTests
{
    private static Lane Lane(string id, TaskStatus status, long order) => new() { Id = id, Name = id, Status = status, SortOrder = order };
    private static TaskItem Task(string lane, TaskStatus status) => new() { LaneId = lane, Status = status };

    [Fact]
    public void RingPartsRunFromDoneBackToTheFirstInProgressLane()
    {
        var lanes = new[]
        {
            Lane("Backlog", TaskStatus.Backlog, 0), Lane("To Do", TaskStatus.Todo, 1), Lane("In Progress", TaskStatus.Doing, 2),
            Lane("Testing", TaskStatus.Doing, 3), Lane("Done", TaskStatus.Done, 4), Lane("Shipped", TaskStatus.Done, 5),
        };
        var tasks = new[]
        {
            Task("Backlog", TaskStatus.Backlog), Task("To Do", TaskStatus.Todo), Task("To Do", TaskStatus.Todo),
            Task("In Progress", TaskStatus.Doing), Task("In Progress", TaskStatus.Doing), Task("Testing", TaskStatus.Doing),
            Task("Done", TaskStatus.Done), Task("Shipped", TaskStatus.Done), Task("Done", TaskStatus.Done), Task("Done", TaskStatus.Done),
        };
        var (parts, total) = ModuleProgress.Of(tasks, lanes);
        Assert.Equal(10, total);
        Assert.Equal(new[] { ("Done", 4, 0), ("Testing", 1, 1), ("In Progress", 2, 0) }, parts.Select(part => (part.Name, part.Count, part.Step)));
        Assert.Equal("4 Done · 1 Testing · 2 In Progress · 3 not started", ModuleProgress.Summary(parts, total));
    }

    [Fact]
    public void APlanListsOpenWorkLateFirstThenInProgressThenBoardOrder()
    {
        var lanes = new[] { Lane("Backlog", TaskStatus.Backlog, 0), Lane("To Do", TaskStatus.Todo, 1), Lane("In Progress", TaskStatus.Doing, 2), Lane("Review", TaskStatus.Doing, 3), Lane("Done", TaskStatus.Done, 4) };
        TaskItem Item(string id, string lane, TaskStatus status, string? module, string? due = null) => Task(lane, status) with { Id = id, ModuleId = module, DueDate = due };
        string In(int days) => Day.String(Day.Now().Date.AddDays(days));
        var tasks = new[]
        {
            Item("idea", "Backlog", TaskStatus.Backlog, "m"), Item("next", "To Do", TaskStatus.Todo, "m", In(3)), Item("review", "Review", TaskStatus.Doing, "m"),
            Item("doing", "In Progress", TaskStatus.Doing, "m"), Item("late", "To Do", TaskStatus.Todo, "m", In(-1)), Item("later", "Backlog", TaskStatus.Backlog, "m", In(-5)),
            Item("done", "Done", TaskStatus.Done, "m", In(-9)), Item("over", "Done", TaskStatus.Done, "f"), Item("loose", "To Do", TaskStatus.Todo, null),
        };
        var modules = new[] { new Module { Id = "m", Name = "Launch" }, new Module { Id = "f", Name = "Blog" }, new Module { Id = "e", Name = "Empty" } };
        var plans = ModulePlan.Of(modules, tasks, lanes);
        Assert.Equal(new[] { "Launch", "Blog", "Empty", "No module" }, plans.Select(plan => plan.Name));
        Assert.Equal(new[] { "later", "late", "doing", "review", "next", "idea" }, plans[0].Open.Select(task => task.Id));
        Assert.Equal(("1 of 7", In(-5), false), (plans[0].Says, plans[0].NextDue, plans[0].IsFinished));
        Assert.Equal((true, 1.0, null), (plans[1].IsFinished, plans[1].Fraction, plans[1].NextDue));
        // A module without tasks is not a finished one, and the last group is there only while it has open work.
        Assert.False(plans[2].IsFinished);
        Assert.DoesNotContain(ModulePlan.Of(modules, tasks.Where(task => task.Id != "loose").ToList(), lanes), plan => plan.Module is null);
    }

    [Fact]
    public void RingIsEmptyWithoutStartedWorkAndCountsItemsOfUnknownLanes()
    {
        var none = ModuleProgress.Of(Array.Empty<TaskItem>(), Array.Empty<Lane>());
        Assert.Empty(none.Parts);
        Assert.Equal("No tasks", ModuleProgress.Summary(none.Parts, none.Total));

        var waiting = ModuleProgress.Of(new[] { Task("To Do", TaskStatus.Todo) }, Array.Empty<Lane>());
        Assert.Empty(waiting.Parts);
        Assert.Equal("1 not started", ModuleProgress.Summary(waiting.Parts, waiting.Total));

        var (parts, total) = ModuleProgress.Of(new[] { Task("gone", TaskStatus.Doing), Task("x", TaskStatus.Done) }, Array.Empty<Lane>());
        Assert.Equal("1 Done · 1 In Progress", ModuleProgress.Summary(parts, total));
    }
}

public class DateRangeTests
{
    [Theory]
    [InlineData("2026-12-20", "2026-12-26", "Dec 20 - 26, 2026")]
    [InlineData("2026-11-28", "2026-12-02", "Nov 28 - Dec 2, 2026")]
    [InlineData("2026-12-28", "2027-01-02", "Dec 28, 2026 - Jan 2, 2027")]
    [InlineData("2026-12-20", "2026-12-20", "Dec 20, 2026")]
    [InlineData(null, "2026-12-26", "Dec 26, 2026")]
    [InlineData("2026-12-20", null, "From Dec 20, 2026")]
    [InlineData(null, null, "")]
    public void StartAndDueReadAsOneRange(string? start, string? due, string expected)
    {
        Assert.Equal(expected, Day.Range(start, due, System.Globalization.CultureInfo.InvariantCulture));
    }
}

public class GanttTests
{
    [Theory]
    [InlineData("2026-12-28", 2026, 53)]
    [InlineData("2027-01-03", 2026, 53)]
    [InlineData("2027-01-04", 2027, 1)]
    [InlineData("2024-12-30", 2025, 1)]
    [InlineData("2021-01-03", 2020, 53)]
    [InlineData("2026-12-21", 2026, 52)]
    public void WeekNumbersAreIsoWeeks(string day, int year, int week)
    {
        Assert.Equal((year, week), Gantt.Week(Day.Date(day)!.Value));
    }

    [Fact]
    public void DurationCountsBothEnds()
    {
        Assert.Equal("1 day", Gantt.Duration(new TaskItem { StartDate = "2026-12-10", DueDate = "2026-12-10" }));
        Assert.Equal("7 days", Gantt.Duration(new TaskItem { StartDate = "2026-12-10", DueDate = "2026-12-16" }));
        Assert.Equal("368 days", Gantt.Duration(new TaskItem { StartDate = "2026-12-30", DueDate = "2028-01-01" }));
        Assert.Equal("", Gantt.Duration(new TaskItem { DueDate = "2026-12-16" }));
        Assert.Equal("", Gantt.Duration(new TaskItem { StartDate = "2026-12-16" }));
        Assert.Equal("", Gantt.Duration(new TaskItem()));
    }

    [Theory]
    [InlineData(1100)]
    [InlineData(1650)]
    [InlineData(2300)]
    public void TheLeftEdgeCanStayOnItsDayAtAnyWidth(double page)
    {
        // OB-22: 40 days at 44 px, scrolled to day 20. However wide the page, the timeline is long
        // enough to scroll there, so widening the window and narrowing it again shows the same dates.
        const double dayWidth = 44, left = 20 * dayWidth;
        var room = page - 32 - 340;
        var days = Gantt.DaysToDraw(40, left, room, dayWidth);
        Assert.True(days >= 40);
        Assert.True(days * dayWidth - room >= left);
    }

    [Fact]
    public void TheScaleIsKeptPerProject()
    {
        Assert.True(BoardSettings.IsKey(SettingKey.GanttScale));
        Assert.Equal(GanttScale.Month, AppSettings.InMemory().Choice(SettingKey.GanttScale, GanttScale.Month));
    }

    [Fact]
    public void ABarGetsRedderAsItsDueDateComesNearer()
    {
        var today = new DateTime(2026, 12, 23);
        double Red(string? due, TaskStatus status = TaskStatus.Todo) => Gantt.Urgency(new TaskItem { DueDate = due, Status = status }, today);
        Assert.Equal(0, Red("2027-01-10"));
        Assert.Equal(0, Red("2026-12-31"));
        Assert.Equal(0, Red("2026-12-30"));
        Assert.Equal(0.125, Red("2026-12-29"));
        Assert.Equal(0.5, Red("2026-12-26"));
        Assert.Equal(0.875, Red("2026-12-23"));
        Assert.Equal(1, Red("2026-12-22"));
        Assert.Equal(1, Red("2025-01-01", TaskStatus.Doing));
        Assert.Equal(0, Red("2026-12-22", TaskStatus.Done));
        Assert.Equal(0, Red(null));
        Assert.Equal(0, Gantt.Urgency(new TaskItem { StartDate = "2026-12-01" }, today));
        // Each day nearer is redder.
        var week = Enumerable.Range(0, 9).Select(days => Red(Day.String(today.AddDays(8 - days)))).ToList();
        Assert.Equal(week.OrderBy(value => value), week);

        // The color: the status color far from the due date, red once overdue, between the two in between.
        var gray = Palette.Hex("gray");
        Assert.Equal(Hsb.Mix(gray, gray, 0), Gantt.BarColor(new TaskItem { DueDate = "2027-02-01" }, today));
        Assert.Equal(Hsb.Mix(Palette.Hex("red"), gray, 0), Gantt.BarColor(new TaskItem { DueDate = "2026-12-01" }, today));
        Assert.Equal(Hsb.Mix(Palette.Hex("green"), gray, 0), Gantt.BarColor(new TaskItem { DueDate = "2026-12-01", Status = TaskStatus.Done }, today));
        Assert.Equal(Hsb.Mix(Palette.Hex("orange"), Palette.Hex("red"), 0.5), Gantt.BarColor(new TaskItem { DueDate = "2026-12-26", Status = TaskStatus.Doing }, today));
    }

    [Fact]
    public void ABarOutOfViewSaysWhichWay()
    {
        Assert.Equal(-1, Gantt.OutOfView(left: 10, width: 40, offset: 50, viewport: 300));
        Assert.Equal(0, Gantt.OutOfView(left: 10, width: 41, offset: 50, viewport: 300));
        Assert.Equal(0, Gantt.OutOfView(left: 349, width: 40, offset: 50, viewport: 300));
        Assert.Equal(1, Gantt.OutOfView(left: 350, width: 40, offset: 50, viewport: 300));
    }

    private static TaskItem Task(string id, string? start, string? due, string? module = null) =>
        new() { Id = id, StartDate = start, DueDate = due, ModuleId = module };

    [Fact]
    public void BarsRunFromStartToDueByModuleAndUndatedItemsStayOut()
    {
        var modules = new[] { new Module { Id = "launch", Name = "Launch" }, new Module { Id = "blog", Name = "Blog" } };
        var chart = Gantt.Plan(new[]
        {
            Task("bar", "2026-12-07", "2026-12-11", "launch"), Task("due only", null, "2026-12-15", "launch"),
            Task("start only", "2026-12-09", null), Task("none", null, null, "blog"), Task("backwards", "2026-12-20", "2026-12-18", "gone"),
            Task("earlier", "2026-12-05", "2026-12-08", "launch"), Task("finished", null, null, "launch") with { Status = TaskStatus.Done },
        }, modules, new DateTime(2026, 12, 10, 15, 0, 0));

        Assert.Equal(new[] { "none" }, chart.Unscheduled.Select(task => task.Id));
        // Blog has no dated item, so no group; an unknown module's item goes with those without one.
        Assert.Equal(new[] { "Launch", null }, chart.Groups.Select(group => group.Module?.Name));
        // The first to start on top, and the module's own count, with its tasks that have no date.
        Assert.Equal(new[] { "earlier", "bar", "due only" }, chart.Groups[0].Bars.Select(bar => bar.Task.Id));
        Assert.Equal((1, 4), (chart.Groups[0].Done, chart.Groups[0].Total));
        string Span(string id)
        {
            var bar = chart.Groups.SelectMany(group => group.Bars).Single(bar => bar.Task.Id == id);
            return $"{Day.String(bar.Start)}..{Day.String(bar.End)}";
        }
        Assert.Equal("2026-12-07..2026-12-11", Span("bar"));
        Assert.Equal("2026-12-15..2026-12-15", Span("due only"));
        Assert.Equal("2026-12-09..2026-12-09", Span("start only"));
        Assert.Equal("2026-12-18..2026-12-18", Span("backwards"));

        // Four weeks before today or more, on a Monday. Three weeks after the last bar.
        Assert.Equal(new DateTime(2026, 11, 9), chart.From);
        Assert.Equal(DayOfWeek.Monday, chart.From.DayOfWeek);
        Assert.Equal(new DateTime(2027, 1, 8), chart.To);
        Assert.Equal(28, chart.Offset(new DateTime(2026, 12, 7)));
        Assert.Equal(61, chart.Days);
    }

    [Fact]
    public void AnEmptyTimelineStillHoldsToday()
    {
        var chart = Gantt.Plan(Array.Empty<TaskItem>(), Array.Empty<Module>(), new DateTime(2026, 12, 10));
        Assert.Empty(chart.Groups);
        Assert.InRange(chart.Offset(new DateTime(2026, 12, 10)), 28, 34);
    }

    [Fact]
    public void ATitleInsideABarShowsWholeOrNotAtAll()
    {
        // A three-day bar at the Week scale is 128 px; with 14 px of padding a title of 113 px fits, with a pixel to spare.
        Assert.Equal(0, Gantt.TitleRoom(113, 128));
        Assert.Equal(0, Gantt.TitleRoom(112.4, 128));
        Assert.True(Gantt.TitleRoom(113.2, 128) < 0);
        Assert.Equal(53, Gantt.TitleRoom(60, 128));
        // The bar starts at 100. Not scrolled into, the title sits at the bar's start.
        Assert.Equal(0, Gantt.TitleShift(100, 53, 0));
        Assert.Equal(0, Gantt.TitleShift(100, 53, 100));
        // Scrolled through the left edge, the title follows the edge while the rest of the bar has room for it.
        Assert.Equal(30, Gantt.TitleShift(100, 53, 130));
        Assert.Equal(53, Gantt.TitleShift(100, 53, 153));
        // Then it goes: no "3 da..." at the edge.
        Assert.Null(Gantt.TitleShift(100, 53, 153.5));
        Assert.Null(Gantt.TitleShift(100, 53, 400));
        // A title that just fits has nowhere to go: any cut of its bar hides it.
        Assert.Equal(0, Gantt.TitleShift(100, 0, 100));
        Assert.Null(Gantt.TitleShift(100, 0, 101));
    }

    [Fact]
    public void AHeaderCellsTextShowsWholeOrNotAtAll()
    {
        // A week of the Month scale is 56 px, 48 inside: "W27" (20 px) and the day (7 px) fit with their gap.
        Assert.True(Gantt.CellTextFits(20, 7, 48));
        Assert.True(Gantt.CellTextFits(20, 7, 31));
        // The last week, four days wide (32 px, 24 inside): the day alone, no "W...".
        Assert.False(Gantt.CellTextFits(20, 7, 24));
        Assert.False(Gantt.CellTextFits(20.2, 7, 31));
        // A month of the Quarter scale has no note, so no gap is kept for one.
        Assert.True(Gantt.CellTextFits(20, 0, 20));
        Assert.False(Gantt.CellTextFits(20, 0, 19));
    }

    [Fact]
    public void EveryLineIconIsAnOutlineOnItsGrid()
    {
        var icons = Enum.GetValues<LineIcon>();
        Assert.True(icons.Length >= 19);
        foreach (var icon in icons)
        {
            var steps = icon.Steps();
            Assert.True(steps.Count > 1, $"{icon} draws nothing");
            Assert.Equal('M', steps[0].Kind);
            Assert.NotEqual('M', steps[^1].Kind);
            // Half the stroke stays inside the 16 px box, so no icon is cut at its edge.
            foreach (var step in steps.Where(step => step.Kind != 'Z'))
            {
                Assert.InRange(step.X, LineIcons.Stroke / 2, LineIcons.Grid - LineIcons.Stroke / 2);
                Assert.InRange(step.Y, LineIcons.Stroke / 2, LineIcons.Grid - LineIcons.Stroke / 2);
                if (step.Kind == 'A') Assert.True(step.Radius > 0, $"{icon} has an arc without a radius");
            }
            // As shapes to fill it stays in the box too, and every arc reaches from its start to its end.
            var from = default(IconStep);
            foreach (var step in LineIcons.Filled(steps).Where(step => step.Kind != 'Z'))
            {
                Assert.InRange(step.X, -0.01, LineIcons.Grid + 0.01);
                Assert.InRange(step.Y, -0.01, LineIcons.Grid + 0.01);
                if (step.Kind == 'A') Assert.True(Math.Sqrt(Math.Pow(step.X - from.X, 2) + Math.Pow(step.Y - from.Y, 2)) <= 2 * step.Radius + 0.01, $"{icon} has an arc too small for its ends");
                from = step;
            }
        }
        // No two icons are one drawing, and each page and each view has its own.
        Assert.Equal(icons.Length, icons.Select(icon => icon.Outline()).Distinct().Count());
        Assert.Equal(ProjectTabs.All.Length, ProjectTabs.All.Select(tab => tab.Icon()).Distinct().Count());
        Assert.Equal(WorkLayouts.All.Length, WorkLayouts.All.Select(layout => layout.Icon()).Distinct().Count());

        // H and V are lines from where the stroke is; a mistake in an outline says so.
        Assert.Equal(new[] { new IconStep('M', 1, 2), new IconStep('L', 5, 2), new IconStep('L', 5, 7), new IconStep('A', 8, 7, 1.5, false, true), new IconStep('Z') },
            LineIcons.Parse("M1,2 H5 V7 A1.5,1.5 0 0 1 8,7 Z"));
        Assert.Throws<FormatException>(() => LineIcons.Parse("M1,2 C3,4 5,6 7,8"));
        Assert.Throws<FormatException>(() => LineIcons.Parse("M1,2 A1,2 0 0 1 8,7"));
        Assert.Throws<FormatException>(() => LineIcons.Parse("M1"));
    }
}

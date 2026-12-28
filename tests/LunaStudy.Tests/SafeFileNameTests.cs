using LunaStudy.Core;

namespace LunaStudy.Tests;

public class SafeFileNameTests
{
    [Theory]
    [InlineData("AZ-900.md", "AZ-900.md")]
    [InlineData("AZ-900/AZ-104.md", "AZ-900AZ-104.md")]
    [InlineData("TCP/IP.zip", "TCPIP.zip")]
    [InlineData(@"..\..\evil.md", "evil.md")]
    [InlineData("../../evil.md", "evil.md")]
    [InlineData("a<b>c:d\"e|f?g*h.md", "abcdefgh.md")]
    [InlineData("a\tb\r\nc\0d.md", "abcd.md")]
    [InlineData("Prov i \u00E5r.md", "Prov i \u00E5r.md")]
    [InlineData("  spaced . .md", "spaced.md")]
    public void Removes_what_a_file_name_cannot_hold(string suggested, string safe) =>
        Assert.Equal(safe, PackFile.SafeFileName(suggested));

    [Theory]
    [InlineData("CON.md", "_CON.md")]
    [InlineData("con.zip", "_con.zip")]
    [InlineData("Nul.md", "_Nul.md")]
    [InlineData("COM1.md", "_COM1.md")]
    [InlineData("LPT9.zip", "_LPT9.zip")]
    [InlineData("AUX .md", "_AUX.md")]
    [InlineData("PRN.backup.md", "_PRN.backup.md")]
    [InlineData("C:ON.md", "_CON.md")]
    [InlineData("CON", "_CON")]
    [InlineData("CONSOLE.md", "CONSOLE.md")]
    public void Reserved_names_are_not_suggested(string suggested, string safe) =>
        Assert.Equal(safe, PackFile.SafeFileName(suggested));

    [Theory]
    [InlineData("", "pack")]
    [InlineData("   ", "pack")]
    [InlineData(".", "pack")]
    [InlineData("..", "pack")]
    [InlineData("///", "pack")]
    [InlineData("???.md", "pack.md")]
    [InlineData(".md", "pack.md")]
    [InlineData(".zip", "pack.zip")]
    public void A_name_is_never_empty(string suggested, string safe) =>
        Assert.Equal(safe, PackFile.SafeFileName(suggested));

    [Theory]
    [InlineData("My exam", "My exam")]
    [InlineData("My exam.", "My exam")]
    [InlineData("Version 2. Final", "Version 2. Final")]
    [InlineData("a.b.c.md", "a.b.c.md")]
    [InlineData("Node.js basics.zip", "Node.js basics.zip")]
    [InlineData("exam..md", "exam.md")]
    public void Keeps_the_ending_and_the_dots_inside(string suggested, string safe) =>
        Assert.Equal(safe, PackFile.SafeFileName(suggested));

    [Theory]
    [InlineData(".md")]
    [InlineData(".zip")]
    public void A_very_long_name_is_cut_and_keeps_its_ending(string ending)
    {
        var name = PackFile.SafeFileName(new string('a', 1000) + ending);

        Assert.Equal(new string('a', 80) + ending, name);
    }

    [Fact]
    public void A_long_name_is_not_cut_inside_a_character_or_left_with_a_space()
    {
        var emoji = PackFile.SafeFileName(new string('a', 79) + "\U0001F600tail.md");
        var space = PackFile.SafeFileName(new string('a', 79) + " tail.md");

        Assert.Equal(new string('a', 79) + ".md", emoji);
        Assert.Equal(new string('a', 79) + ".md", space);
    }
}

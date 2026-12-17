using System.Globalization;
using AgentTeam.Cli.Console;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>
/// 006 T007 (research R8, FR-018, SC-006): every string from the server, logs or permission files is made safe before
/// a console view shows it. Characters are built from code points here so the source holds no raw control text.
/// </summary>
public class ConsoleTextTests
{
    private static string C(int codePoint) => char.ConvertFromUtf32(codePoint);

    /// <summary>The visible escape the console shows for <paramref name="code"/> (backslash, u, four hex digits).</summary>
    private static string Esc(int code) => "\\" + "u" + code.ToString("x4", CultureInfo.InvariantCulture);

    private const int EscKey = 0x1b;

    [Fact]
    public void Terminal_escape_sequences_become_visible_text()
    {
        var title = C(EscKey) + "]0;pwned" + C(0x07);
        var red = C(EscKey) + "[31mred";

        Assert.Equal(Esc(EscKey) + "]0;pwned" + Esc(0x07), ConsoleText.Safe(title));
        Assert.Equal(Esc(EscKey) + "[31mred", ConsoleText.Safe(red));
    }

    [Theory]
    [InlineData(0x202e)] // right-to-left override
    [InlineData(0x200b)] // zero-width space
    [InlineData(0x0000)] // NUL
    [InlineData(0x007f)] // DEL
    [InlineData(0x009b)] // C1 CSI
    [InlineData(0x2028)] // line separator
    public void Control_bidi_and_invisible_characters_are_escaped(int code)
    {
        Assert.Equal("a" + Esc(code) + "b", ConsoleText.Safe("a" + C(code) + "b"));
        Assert.Equal("a" + Esc(code) + "b", ConsoleText.SafeOneLine("a" + C(code) + "b"));
    }

    [Fact]
    public void Plain_text_and_other_scripts_are_unchanged()
    {
        const string text = "Login form — done ✓ 日本語 Ελληνικά עברית 😀";

        Assert.Equal(text, ConsoleText.Safe(text));
        Assert.Equal(text, ConsoleText.SafeOneLine(text));
    }

    [Fact]
    public void Multi_line_text_keeps_its_lines_one_line_text_shows_them_as_a_mark()
    {
        Assert.Equal("one\ntwo\nthree", ConsoleText.Safe("one\r\ntwo\nthree"));
        Assert.Equal("one ⏎ two ⏎ three", ConsoleText.SafeOneLine("one\r\ntwo\nthree"));
        Assert.Equal("a b", ConsoleText.SafeOneLine("a\tb"));
    }

    [Fact]
    public void A_lone_carriage_return_is_escaped()
    {
        // It would move the cursor back over what is already shown.
        Assert.Equal("a" + Esc(0x0d) + "b", ConsoleText.SafeOneLine("a\rb"));
    }

    [Fact]
    public void Every_character_the_runner_log_flattens_is_escaped_here_too()
    {
        // Same character classes as AdapterText.OneLine (research R8): controls and Unicode format characters.
        for (var code = 0; code <= 0xffff; code++)
        {
            var c = (char)code;
            if (char.IsSurrogate(c) || (!char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format))
            {
                continue;
            }
            Assert.DoesNotContain(c, ConsoleText.SafeOneLine("x" + c + "y"));
        }
    }

    [Fact]
    public void Null_is_empty()
    {
        Assert.Equal("", ConsoleText.Safe(null));
        Assert.Equal("", ConsoleText.SafeOneLine(null));
    }
}

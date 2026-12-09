using System.Drawing;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace enviro.Static;

internal static partial class ReleaseNotesFormatter
{
    private const string NoNotes = "No release notes were provided.";

    private const int MaxBodyLength = 32 * 1024;

    public static string ToRtf(string? markdown, string fontName, float sizePoints, Color ink, Color link)
    {
        var body = new StringBuilder();

        var text = string.IsNullOrWhiteSpace(markdown) ? NoNotes : Sanitise(markdown);
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');

        // A comment spans lines, so it goes before the body is split into them.
        text = HtmlComment().Replace(text, string.Empty);

        // Starts at 1 so the first blank line cannot open the box with a gap.
        var blanks = 1;
        foreach (var paragraph in text.Split('\n'))
        {
            var line = MarkdownQuote().Replace(paragraph, string.Empty);

            if (string.IsNullOrWhiteSpace(line))
            {
                // One blank line between blocks, never more.
                if (++blanks > 1)
                    continue;

                body.Append("\\pard\\par ");
                continue;
            }

            if (MarkdownRule().IsMatch(line))
                continue;

            blanks = 0;

            var heading = MarkdownHeading().Match(line);
            if (heading.Success)
            {
                // The top two levels read as titles, the rest as bold lead-ins.
                var level = heading.Groups["hashes"].Value.Length;
                var size = HalfPoints(sizePoints * (level <= 2 ? 1.4f : 1.15f));
                body.Append("\\pard\\sb120\\sa60\\b\\fs").Append(size).Append(' ')
                    .Append(Inline(heading.Groups["text"].Value, link))
                    .Append("\\b0\\fs").Append(HalfPoints(sizePoints)).Append("\\par ");
                continue;
            }

            var bullet = MarkdownBullet().Match(line);
            if (bullet.Success)
            {
                body.Append("\\pard\\li360\\fi-360\\bullet\\tab ")
                    .Append(Inline(line[bullet.Length..], link))
                    .Append("\\par ");
                continue;
            }

            body.Append("\\pard ").Append(Inline(line, link)).Append("\\par ");
        }

        return $@"{{\rtf1\ansi\ansicpg1252\deff0{{\fonttbl{{\f0\fnil\fcharset0 {Escape(fontName)};}}}}"
            + $@"{{\colortbl ;{Colour(ink)};{Colour(link)};}}"
            + $@"\f0\fs{HalfPoints(sizePoints)}\cf1{body}}}";
    }

    private static string Sanitise(string markdown)
    {
        var text = markdown.Length > MaxBodyLength ? markdown[..MaxBodyLength] : markdown;

        var clean = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\n' or '\r' or '\t' || c >= ' ')
                clean.Append(c);
        }

        return clean.ToString();
    }

    private static string Inline(string text, Color link)
    {
        var rtf = new StringBuilder(text.Length);
        var index = 0;

        foreach (Match match in InlineToken().Matches(text))
        {
            rtf.Append(Escape(WebUtility.HtmlDecode(text[index..match.Index])));
            index = match.Index + match.Length;

            if (match.Groups["alt"].Success)
            {
                // An image is a picture this dialog cannot show, so only its description survives.
                rtf.Append(Escape(match.Groups["alt"].Value));
            }
            else if (match.Groups["label"].Success)
            {
                rtf.Append(Link(match.Groups["label"].Value, match.Groups["url"].Value));
            }
            else if (match.Groups["auto"].Success)
            {
                rtf.Append(Link(match.Groups["auto"].Value, match.Groups["auto"].Value));
            }
            else if (match.Groups["br"].Success)
            {
                rtf.Append("\\line ");
            }
            else if (match.Groups["code"].Success)
            {
                rtf.Append(Escape(WebUtility.HtmlDecode(match.Groups["code"].Value)));
            }
            else if (match.Groups["bold"].Success)
            {
                rtf.Append("\\b ").Append(Escape(WebUtility.HtmlDecode(match.Groups["bold"].Value))).Append("\\b0 ");
            }

            // Anything else is an HTML tag: markup only, so it is dropped.
        }

        rtf.Append(Escape(WebUtility.HtmlDecode(text[index..])));
        return rtf.ToString();
    }

    private static string Link(string label, string url)
    {
        var target = Escape(url.Replace("\"", string.Empty));
        return $@"{{\field{{\*\fldinst HYPERLINK ""{target}""}}{{\fldrslt{{\ul\cf2 {Escape(WebUtility.HtmlDecode(label))}}}}}}}";
    }

    private static string Escape(string text)
    {
        var rtf = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\' or '{' or '}':
                    rtf.Append('\\').Append(c);
                    break;
                case '\t':
                    rtf.Append("\\tab ");
                    break;
                case > (char)127:
                    rtf.Append("\\u").Append((short)c).Append('?');
                    break;
                default:
                    rtf.Append(c);
                    break;
            }
        }

        return rtf.ToString();
    }

    private static string Colour(Color colour) => $@"\red{colour.R}\green{colour.G}\blue{colour.B}";

    private static int HalfPoints(float sizePoints) => (int)MathF.Round(sizePoints * 2);

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex HtmlComment();

    [GeneratedRegex(
        @"!\[(?<alt>[^\]]*)\]\([^)]*\)"
        + @"|\[(?<label>[^\]]+)\]\((?<url>[^)\s]+)(?:\s+""[^""]*"")?\)"
        + @"|<(?<auto>(?:https?|mailto):[^>\s]+)>"
        + @"|(?<br><br\s*/?>)"
        + @"|(?<tag></?[a-zA-Z][^>\n]*>)"
        + @"|`(?<code>[^`\n]+)`"
        + @"|\*\*(?<bold>.+?)\*\*",
        RegexOptions.IgnoreCase)]
    private static partial Regex InlineToken();

    [GeneratedRegex(@"^[ \t]{0,3}(?:(?:-[ \t]*){3,}|(?:\*[ \t]*){3,}|(?:_[ \t]*){3,})$")]
    private static partial Regex MarkdownRule();

    [GeneratedRegex(@"^[ \t]{0,3}(?<hashes>#{1,6})[ \t]+(?<text>.+?)(?:[ \t]+#+)?[ \t]*$")]
    private static partial Regex MarkdownHeading();

    [GeneratedRegex(@"^[ \t]{0,3}>[ \t]?")]
    private static partial Regex MarkdownQuote();

    [GeneratedRegex(@"^[ \t]*[-*+][ \t]+")]
    private static partial Regex MarkdownBullet();
}

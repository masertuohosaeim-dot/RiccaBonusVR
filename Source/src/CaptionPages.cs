using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CosplayVR;

internal static class CaptionPages
{
    private static readonly Regex Break = new(@"<br\s*/?>", RegexOptions.IgnoreCase);
    private static readonly Regex Tags = new(@"</?(?:[a-zA-Z][a-zA-Z0-9-]*|#[a-fA-F0-9]+)(?:[= ][^<>]*)?>");

    internal static string Plain(string value) => Tags.Replace(Break.Replace(value ?? "", "\n"), "")
        .Replace("\r\n","\n").Replace('\r','\n').Trim();

    // One full-width glyph takes roughly twice the space of a Latin character.
    internal static string[] Split(string value, int columns = 34)
    {
        var lines = new List<string>();
        foreach (var paragraph in Plain(value).Split('\n'))
        {
            int used = 0;
            var line = new StringBuilder();
            var elements = StringInfo.GetTextElementEnumerator(paragraph);
            while (elements.MoveNext())
            {
                var glyph = elements.GetTextElement();
                int width = glyph[0] < 256 ? 1 : 2;
                if (used + width > columns)
                {
                    int space = line.ToString().LastIndexOf(' ');
                    if (width == 1 && space > line.Length / 2)
                    {
                        lines.Add(line.ToString(0,space).TrimEnd());
                        line.Remove(0,space+1);
                        used = 0;
                        foreach (var c in line.ToString()) used += c < 256 ? 1 : 2;
                    }
                    else { lines.Add(line.ToString().TrimEnd()); line.Clear(); used = 0; }
                }
                if (line.Length == 0 && glyph == " ") continue;
                line.Append(glyph);
                used += width;
            }
            lines.Add(line.ToString().TrimEnd());
        }
        var pages = new List<string>();
        for (int i = 0; i < lines.Count; i += 2)
            pages.Add(i + 1 < lines.Count ? lines[i] + "\n" + lines[i+1] : lines[i]);
        return pages.ToArray();
    }
}

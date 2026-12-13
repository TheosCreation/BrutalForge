using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;

namespace ScriptReference;

// Splits README.md into User Manual pages: every "## " heading becomes a page, and every "# "
// heading after the title starts a new group (its own intro text becomes a page too). Links to
// headings on other pages are rewritten to point at the page that now holds the heading.
internal sealed class Manual
{
    internal sealed record Heading(int Level, string Text, string Slug);

    internal sealed class Page
    {
        public required string Group { get; init; }
        public required string Title { get; init; }
        public required string Slug { get; init; }
        public string File => Slug + ".html";
        public StringBuilder Markdown { get; } = new();
        public List<Heading> Headings { get; } = [];
        public string Summary { get; set; } = "";
    }

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .UseAdvancedExtensions()
        .Build();

    public List<Page> Pages { get; } = [];
    private readonly Dictionary<string, Page> pageForAnchor = new(StringComparer.Ordinal);

    public static Manual Read(string path)
    {
        var manual = new Manual();
        var lines = File.ReadAllLines(path);
        var start = Array.FindIndex(lines, line => line.StartsWith("## ", StringComparison.Ordinal));
        if (start < 0) return manual;
        var group = "Introduction";
        Page? page = null;
        var fenced = false;
        var used = new HashSet<string>(StringComparer.Ordinal);

        for (var index = start; index < lines.Length; index++) {
            var line = lines[index];
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)) fenced = !fenced;
            if (!fenced && (line.StartsWith("# ", StringComparison.Ordinal) || line.StartsWith("## ", StringComparison.Ordinal))) {
                var title = line.TrimStart('#').Trim();
                if (line.StartsWith("# ", StringComparison.Ordinal)) group = title;
                var slug = Slug(title);
                var file = slug;
                for (var suffix = 2; !used.Add(file); suffix++) file = slug + "-" + suffix;
                page = new Page { Group = group, Title = title, Slug = file };
                manual.Pages.Add(page);
                manual.pageForAnchor.TryAdd(slug, page);
                continue;
            }
            if (page == null) continue;
            var heading = fenced ? null : Regex.Match(line, @"^(#{3,6})\s+(.+?)\s*#*$");
            if (heading is { Success: true }) {
                var level = heading.Groups[1].Length - 1;
                var text = heading.Groups[2].Value;
                var slug = Slug(text);
                page.Headings.Add(new Heading(level, PlainHeading(text), slug));
                manual.pageForAnchor.TryAdd(slug, page);
                page.Markdown.AppendLine(new string('#', level) + " " + text);
                continue;
            }
            page.Markdown.AppendLine(line);
        }

        manual.Pages.RemoveAll(item => item.Markdown.ToString().Trim().Length == 0 && item.Headings.Count == 0);
        foreach (var item in manual.Pages) item.Summary = FirstSentence(item.Markdown.ToString());
        return manual;
    }

    public string Render(Page page, Func<string, bool, string> resolve)
    {
        var html = Markdown.ToHtml(page.Markdown.ToString(), Pipeline);
        return Regex.Replace(html, "(href|src)=\"([^\"]*)\"", match => {
            var attribute = match.Groups[1].Value;
            var url = System.Net.WebUtility.HtmlDecode(match.Groups[2].Value);
            if (url.StartsWith('#')) {
                var anchor = url[1..];
                if (pageForAnchor.TryGetValue(anchor, out var target) && target != page)
                    url = target.Slug == anchor ? target.File : target.File + "#" + anchor;
            } else url = resolve(url, attribute == "src");
            return $"{attribute}=\"{System.Net.WebUtility.HtmlEncode(url)}\"";
        });
    }

    // GitHub heading anchors: lower case, punctuation removed, spaces become hyphens.
    public static string Slug(string text)
    {
        var plain = PlainHeading(text).ToLowerInvariant();
        plain = Regex.Replace(plain, @"[^\p{L}\p{Nd}\s_-]", "");
        return Regex.Replace(plain.Trim(), @"\s", "-");
    }

    private static string PlainHeading(string text)
    {
        text = Regex.Replace(text, @"\[([^\]]*)\]\([^)]*\)", "$1");
        return text.Replace("`", "").Replace("**", "").Trim();
    }

    private static string FirstSentence(string markdown)
    {
        foreach (var block in markdown.Split(["\r\n\r\n", "\n\n"], StringSplitOptions.RemoveEmptyEntries)) {
            var text = block.Trim();
            if (text.Length == 0 || text[0] is '#' or '|' or '`' or '<' or '-' or '*' or '>' || char.IsDigit(text[0])) continue;
            text = Regex.Replace(text, @"\[([^\]]*)\]\([^)]*\)", "$1");
            text = Regex.Replace(text.Replace("`", "").Replace("**", ""), @"\s+", " ");
            var end = text.IndexOf(". ", StringComparison.Ordinal);
            text = end > 0 ? text[..(end + 1)] : text;
            return text.Length > 160 ? text[..157].TrimEnd() + "…" : text;
        }
        return "";
    }
}

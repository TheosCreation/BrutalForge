using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScriptReference;

// Page output: the documentation home, the Script Reference (api/) and the User Manual (manual/).
// Every page shares one shell; navigation trees, search and the version switcher are rendered by
// assets/docs.js from assets/docs-data.js so pages stay small.
internal static partial class Program
{
    private const string LearnCSharpUrl = "https://learn.microsoft.com/dotnet/csharp/";
    private const string LearnOpenGlUrl = "https://learnopengl.com/";
    private const string GlslReferenceUrl = "https://registry.khronos.org/OpenGL-Refpages/gl4/";
    private const string ModdingUrl = "https://deviousdevs.co.nz/brutalforge/modding/";
    private const string BrutalUrl = "https://github.com/ahwootech/BRUTAL";
    private const string DiscordUrl = "https://discord.gg/RXtXguPNsE";

    private static readonly List<object[]> SearchMembers = [];
    private static readonly Regex Keywords = new(
        @"\b(public|protected|private|internal|static|abstract|sealed|virtual|override|readonly|const|class|struct|interface|enum|event|void|ref|out|in|params|new|where|get|set|init|bool|int|uint|long|ulong|short|ushort|byte|sbyte|float|double|decimal|string|char|object|null|true|false|default|record|unmanaged|notnull)\b",
        RegexOptions.Compiled);

    private static bool IsRelease => Regex.IsMatch(Version, @"^v\d+\.\d+\.\d+");
    private static string SourceRef => IsRelease ? Version : "master";
    private static string ReleaseUrl => IsRelease ? $"{SourceUrl}/releases/tag/{Version}" : $"{SourceUrl}/releases";

    // ----- shell -----

    private sealed record TocItem(string Id, string Text, int Level);

    // Script Reference pages are many and thin, so they are kept out of search results; every
    // other page names its copy at the docs root (the latest release) as canonical, so the copies
    // kept for older releases in docs/<version>/ do not compete with it.
    private static string SearchHead(string area, string page) =>
        area == "api" ? "<meta name=\"robots\" content=\"noindex, follow\">" : $"<link rel=\"canonical\" href=\"{Attr(CanonicalUrl(page))}\">";

    private static string CanonicalUrl(string page) =>
        DocsUrl + (page == "index.html" ? "" : page.EndsWith("/index.html", StringComparison.Ordinal) ? page[..^"index.html".Length] : page);

    // sitemap.xml lists the pages search engines should index: the documentation home and the User Manual.
    private static void WriteSitemap(Manual manual)
    {
        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");
        var pages = new List<string> { "index.html", "manual/index.html" };
        pages.AddRange(manual.Pages.Select(page => "manual/" + page.File));
        foreach (var page in pages) xml.Append($"  <url><loc>{Esc(CanonicalUrl(page))}</loc></url>\n");
        xml.Append("</urlset>\n");
        Write("sitemap.xml", xml.ToString());
    }

    private static string Shell(string title, string description, string depth, string area, string page,
        string crumbs, string content, IReadOnlyList<TocItem> toc)
    {
        var tocHtml = new StringBuilder();
        if (toc.Count > 0) {
            tocHtml.Append("<div class=\"toc-title\">On this page</div><ul>");
            foreach (var item in toc)
                tocHtml.Append($"<li class=\"l{item.Level}\"><a href=\"#{Attr(item.Id)}\">{Esc(item.Text)}</a></li>");
            tocHtml.Append("</ul>");
        }
        string Current(string name) => area == name ? " aria-current=\"page\"" : "";
        return $"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>{Esc(title)} | BrutalForge {Esc(Version)}</title>
              <meta name="description" content="{Attr(description)}">
              <meta name="bf-root" content="{depth}">
              <meta name="bf-version" content="{Attr(Version)}">
              <meta name="bf-area" content="{area}">
              <meta name="bf-page" content="{Attr(page)}">
              {SearchHead(area, page)}
              <link rel="icon" type="image/png" href="{depth}assets/brutalforge-icon.png">
              <link rel="preconnect" href="https://fonts.googleapis.com">
              <link rel="preconnect" href="https://fonts.gstatic.com" crossorigin>
              <link rel="stylesheet" href="https://fonts.googleapis.com/css2?family=IBM+Plex+Mono:wght@400;600&family=IBM+Plex+Sans:wght@400;600;700&display=swap">
              <link rel="stylesheet" href="{depth}assets/docs.css">
            </head>
            <body id="top">
              <a class="skip" href="#main">Skip to content</a>
              <header class="top">
                <div class="bar1">
                  <a class="brand" href="{depth}index.html"><img src="{depth}assets/brutalforge-icon.png" alt="" width="30" height="30"><span class="brand-name">BrutalForge</span><span class="brand-sub">Documentation</span></a>
                  <button class="search-btn" type="button" data-search aria-label="Search the documentation"><svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="10.5" cy="10.5" r="6.5"/><path d="m15.5 15.5 5 5"/></svg><span>Search</span><kbd>Ctrl K</kbd></button>
                  <a class="icon-link" href="{SourceUrl}" title="BrutalForge on GitHub" rel="noopener"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 .5a11.5 11.5 0 0 0-3.64 22.41c.58.1.79-.25.79-.56v-2c-3.2.7-3.88-1.37-3.88-1.37-.52-1.33-1.28-1.69-1.28-1.69-1.05-.71.08-.7.08-.7 1.16.08 1.77 1.19 1.77 1.19 1.03 1.77 2.7 1.26 3.36.96.1-.75.4-1.26.73-1.55-2.55-.29-5.24-1.28-5.24-5.69 0-1.26.45-2.28 1.19-3.09-.12-.29-.52-1.46.11-3.05 0 0 .97-.31 3.17 1.18a11 11 0 0 1 5.77 0c2.2-1.49 3.17-1.18 3.17-1.18.63 1.59.23 2.76.11 3.05.74.81 1.19 1.83 1.19 3.09 0 4.42-2.7 5.39-5.26 5.68.41.36.78 1.06.78 2.14v3.17c0 .31.21.67.8.56A11.5 11.5 0 0 0 12 .5Z"/></svg><span class="sr">GitHub</span></a>
                </div>
                <div class="bar2">
                  <button class="side-toggle" type="button" aria-controls="bf-side" aria-expanded="false">Contents</button>
                  <label class="version"><span>Version:</span> <select id="bf-version" aria-label="Documentation version"><option value="{Attr(Version)}">{Esc(Version)}</option></select></label>
                  <nav class="areas" aria-label="Documentation">
                    <a href="{depth}manual/index.html"{Current("manual")}>User Manual</a>
                    <a href="{depth}api/index.html"{Current("api")}>Script Reference</a>
                    <a class="ext" href="{LearnCSharpUrl}" rel="noopener">Learn C#</a>
                    <a class="ext" href="{LearnOpenGlUrl}" rel="noopener">Shaders (GLSL)</a>
                  </nav>
                </div>
              </header>
              <div id="bf-old" class="old-banner" hidden></div>
              <div class="layout">
                <aside class="side" id="bf-side">
                  <input id="bf-filter" type="search" placeholder="Filter by title" aria-label="Filter the navigation">
                  <nav id="bf-tree" aria-label="Pages"><a href="{depth}manual/index.html">User Manual</a><br><a href="{depth}api/index.html">Script Reference</a></nav>
                </aside>
                <main id="main" class="content">
                  {crumbs}
                  {content}
                  <footer class="foot">
                    <p>BrutalForge {Esc(Version)} &middot; Built on <a href="{BrutalUrl}" rel="noopener">BRUTAL</a> &middot; &copy; 2026 <a href="https://deviousdevs.co.nz/" rel="noopener">Devious Devs</a></p>
                    <p><a href="{SourceUrl}" rel="noopener">Source</a> &middot; <a href="{ReleaseUrl}" rel="noopener">Release notes</a> &middot; <a href="{SourceUrl}/issues/new" rel="noopener">Report a problem with the docs</a> &middot; <a href="{DiscordUrl}" rel="noopener">Discord</a></p>
                  </footer>
                </main>
                <aside class="toc" aria-label="On this page">{tocHtml}<a class="totop" href="#top">&uarr; Back to top</a></aside>
              </div>
              <dialog id="bf-search" aria-label="Search">
                <form method="dialog" class="search-form">
                  <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="10.5" cy="10.5" r="6.5"/><path d="m15.5 15.5 5 5"/></svg>
                  <input id="bf-query" type="search" autocomplete="off" spellcheck="false" placeholder="Search types, members and manual pages" aria-label="Search">
                  <button type="submit" class="search-close" aria-label="Close search">Esc</button>
                </form>
                <ul id="bf-results" role="listbox"></ul>
                <p class="search-hint"><kbd>&uarr;</kbd><kbd>&darr;</kbd> to move, <kbd>Enter</kbd> to open</p>
              </dialog>
              <script src="{depth}assets/docs-data.js"></script>
              <script src="{depth}assets/docs.js"></script>
            </body>
            </html>
            """;
    }

    private static string Crumbs(string depth, params (string Text, string? Href)[] items)
    {
        var html = new StringBuilder("<nav class=\"crumbs\" aria-label=\"Breadcrumb\"><a href=\"").Append(depth).Append("index.html\">Documentation</a>");
        foreach (var (text, href) in items) {
            html.Append("<span aria-hidden=\"true\">&rsaquo;</span>");
            html.Append(href == null ? $"<span>{Esc(text)}</span>" : $"<a href=\"{href}\">{Esc(text)}</a>");
        }
        return html.Append("</nav>").ToString();
    }

    private static string Attr(string? text) => Esc(text).Replace("\"", "&quot;");

    private static string Highlight(string code) =>
        Keywords.Replace(Esc(code), match => $"<span class=\"kw\">{match.Value}</span>");

    private static string PlainText(string html)
    {
        var text = Regex.Replace(html, "<[^>]+>", "");
        text = text.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&amp;", "&");
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    private static string Shorten(string text, int length)
    {
        if (text.Length <= length) return text;
        var cut = text.LastIndexOf(' ', length - 1);
        return text[..(cut > 40 ? cut : length)] + "…";
    }

    // ----- home -----

    private static string HomePage(Manual manual)
    {
        var start = manual.Pages.FirstOrDefault(page => page.Slug == "getting-started") ?? manual.Pages.FirstOrDefault();
        var startHref = start == null ? "manual/index.html" : "manual/" + start.File;
        var html = new StringBuilder();
        html.Append($"""
            <div class="hero">
              <div class="hero-icons"><img src="assets/brutalforge-icon.png" alt="BrutalForge logo" width="88" height="88">{CSharpIcon(56)}</div>
              <div>
                <h1>BrutalForge documentation</h1>
                <p class="lead">Learn how to make games with the BrutalForge engine and editor, and look up the C# APIs you use to control them.</p>
                <p class="meta">Version {Esc(Version)} &middot; C# on .NET 10 &middot; Built on <a href="{BrutalUrl}" rel="noopener">BRUTAL</a></p>
              </div>
            </div>
            <p class="intro">The documentation has two parts. Use the <a href="manual/index.html">User Manual</a> to learn the concepts, workflows and editor features you need to build a game. Use the <a href="api/index.html">Script Reference</a> to look up the classes, methods and other APIs you call from C# code.</p>
            <div class="cards">
              <a class="card" href="manual/index.html"><h2>User Manual</h2><p>Concepts, workflows and features of the BrutalForge engine and editor.</p></a>
              <a class="card" href="api/index.html"><h2>Script Reference</h2><p>Every public engine type and member, generated from the engine's documentation comments.</p></a>
              <a class="card" href="{startHref}"><h2>Get started</h2><p>Install the editor, create a project and run your first scene.</p></a>
              <a class="card" href="{ReleaseUrl}" rel="noopener"><h2>Download BrutalForge</h2><p>The Windows installer, portable editor ZIP and source ZIP for {Esc(Version)}.</p></a>
              <a class="card" href="{ReleaseUrl}" rel="noopener"><h2>What's new</h2><p>Release notes for {Esc(Version)}.</p></a>
              <a class="card" href="{ModdingUrl}" rel="noopener"><h2>Modding guide</h2><p>Write C# code mods and asset mods for BrutalForge games.</p></a>
            </div>
            <h2 id="learn">Learn C# and shaders</h2>
            <p>BrutalForge games are written in C#, and materials use shaders written in GLSL. New to either? Start here.</p>
            <div class="cards">
              <a class="card learn" href="{LearnCSharpUrl}" rel="noopener">{CSharpIcon(40)}<div><h3>Learn C#</h3><p>Microsoft's free C# tutorials, from your first program to the full language.</p></div></a>
              <a class="card learn" href="{LearnOpenGlUrl}" rel="noopener">{GlslIcon(40)}<div><h3>LearnOpenGL</h3><p>The best free guide to GLSL shaders, lighting and the graphics pipeline.</p></div></a>
              <a class="card learn" href="{GlslReferenceUrl}" rel="noopener">{GlslIcon(40)}<div><h3>GLSL reference</h3><p>Khronos reference pages for every GLSL built-in function.</p></div></a>
            </div>
            <h2 id="resources">Additional resources</h2>
            <ul>
              <li><a href="{SourceUrl}" rel="noopener">BrutalForge source on GitHub</a></li>
              <li><a href="{SourceUrl}/releases" rel="noopener">All releases and release notes</a></li>
              <li><a href="https://github.com/TheosCreation/BrutalForgePlugins" rel="noopener">BrutalForge plugins</a></li>
              <li><a href="{BrutalUrl}" rel="noopener">BRUTAL, the C# game framework under BrutalForge</a></li>
              <li><a href="{DiscordUrl}" rel="noopener">Discord: help, feedback and showcases</a></li>
            </ul>
            """);
        return Shell("Documentation", "BrutalForge documentation: User Manual and C# Script Reference.", "", "home", "index.html",
            "", html.ToString(), [new("learn", "Learn C# and shaders", 2), new("resources", "Additional resources", 2)]);
    }

    private static string CSharpIcon(int size) => $"""<svg class="lang-icon" width="{size}" height="{size}" viewBox="0 0 64 64" role="img" aria-label="C#"><path fill="#68217a" d="M32 2 58 17v30L32 62 6 47V17Z"/><path fill="#9b4f96" d="M32 2 58 17 32 32 6 17Z" opacity=".55"/><text x="31" y="41" text-anchor="middle" font-family="IBM Plex Sans, Segoe UI, sans-serif" font-weight="700" font-size="22" fill="#fff">C#</text></svg>""";

    private static string GlslIcon(int size) => $"""<svg class="lang-icon" width="{size}" height="{size}" viewBox="0 0 64 64" role="img" aria-label="GLSL"><rect x="2" y="2" width="60" height="60" rx="10" fill="#1d3b5c"/><path d="M14 46 32 14l18 32Z" fill="none" stroke="#7fb6e6" stroke-width="3"/><text x="32" y="58" text-anchor="middle" font-family="IBM Plex Mono, Consolas, monospace" font-weight="600" font-size="11" fill="#fff">GLSL</text></svg>""";

    // ----- Script Reference -----

    private static string ApiIndex(List<Type> types)
    {
        var html = new StringBuilder();
        html.Append("<h1>Script Reference</h1>");
        html.Append("<p class=\"lead\">Every public type and member in the BrutalForge runtime, generated from the engine's C# documentation comments. Rider and Visual Studio show the same text when you hover a symbol.</p>");
        html.Append($"<p class=\"meta\">Version {Esc(Version)} &middot; {types.Count} types</p>");
        var toc = new List<TocItem>();
        foreach (var group in types.GroupBy(type => type.Namespace ?? "Global").OrderBy(group => group.Key, StringComparer.Ordinal)) {
            var id = Id(group.Key);
            toc.Add(new(id, group.Key, 2));
            html.Append($"<h2 id=\"{id}\" class=\"ns\">{Esc(group.Key)}</h2><ul class=\"types\">");
            foreach (var type in group.OrderBy(type => type.Name, StringComparer.Ordinal))
                html.Append($"<li><a href=\"{PageForType["T:" + type.FullName]}\"><span class=\"badge {Kind(type)}\">{Kind(type)[0]}</span>{Esc(TypeName(type))}</a></li>");
            html.Append("</ul>");
        }
        return Shell("Script Reference", "BrutalForge Script Reference: every public engine type and member.", "../", "api", "api/index.html",
            Crumbs("../", ("Script Reference", null)), html.ToString(), toc);
    }

    private static string TypePage(Type type)
    {
        var name = TypeName(type);
        var ns = type.Namespace ?? "Global";
        var html = new StringBuilder();
        var toc = new List<TocItem> { new("definition", "Definition", 2) };
        Docs.TryGetValue(TypeKey(type), out var member);
        var summary = MemberHtml(member?.Element("summary"));
        var remarks = member?.Element("remarks");

        html.Append($"<h1>{Esc(name)}</h1>");
        html.Append(summary.Length > 0 ? $"<p class=\"lead\">{summary}</p>" : "<p class=\"lead nodoc\">Not yet documented.</p>");
        html.Append($"<p class=\"meta\">{KindLabel(type)} in <a href=\"index.html#{Id(ns)}\">{Esc(ns)}</a> &middot; {Esc(type.Assembly.GetName().Name)}</p>");

        html.Append("<h2 id=\"definition\">Definition</h2><ul class=\"definition\">");
        html.Append($"<li><b>Type:</b> {KindLabel(type)}</li>");
        html.Append($"<li><b>Namespace:</b> <a href=\"index.html#{Id(ns)}\">{Esc(ns)}</a></li>");
        html.Append($"<li><b>Assembly:</b> {Esc(type.Assembly.GetName().Name)}</li>");
        if (type.IsNested && type.DeclaringType != null) html.Append($"<li><b>Declared in:</b> {Link(type.DeclaringType)}</li>");
        if (!type.IsInterface && !type.IsEnum && type.BaseType is { } baseType && baseType != typeof(object) && baseType != typeof(ValueType))
            html.Append($"<li><b>Inherits from:</b> {Link(baseType)}</li>");
        var interfaces = DirectInterface(type).ToList();
        if (interfaces.Count > 0) html.Append($"<li><b>{(type.IsInterface ? "Extends" : "Implements")}:</b> {string.Join(", ", interfaces.Select(Link))}</li>");
        var derived = AllTypes.Where(other => other.BaseType == type || (type.IsInterface && DirectInterface(other).Contains(type))).ToList();
        if (derived.Count > 0) html.Append($"<li><b>Derived types:</b> {string.Join(", ", derived.Take(24).Select(Link))}{(derived.Count > 24 ? $" and {derived.Count - 24} more" : "")}</li>");
        html.Append("</ul>");
        html.Append($"<pre class=\"sig\"><code>{Highlight(Signature(type))}</code></pre>");

        var remarksHtml = remarks == null ? "" : WithoutSelfLink(MemberHtml(remarks));
        if (remarksHtml.Length > 0) {
            toc.Add(new("remarks", "Remarks", 2));
            html.Append($"<h2 id=\"remarks\">Remarks</h2><div class=\"remarks\"><p>{remarksHtml}</p></div>");
        }

        var typeIndex = AllTypes.IndexOf(type);
        foreach (var (title, entries) in Members(type)) {
            if (entries.Count == 0) continue;
            var id = SafeId(title).ToLowerInvariant();
            toc.Add(new(id, title, 2));
            html.Append($"<h2 id=\"{id}\">{Esc(title)}</h2><table class=\"members\"><thead><tr><th>{Esc(SingularHeading(title))}</th><th>Description</th></tr></thead><tbody>");
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries) {
                var anchor = entry.Anchor;
                var idAttribute = used.Add(anchor) ? $" id=\"{anchor}\"" : "";
                if (idAttribute.Length > 0) SearchMembers.Add([entry.Name, title[0..1].ToLowerInvariant(), typeIndex, anchor]);
                var text = entry.Text.Length == 0 ? "<p class=\"nodoc\">Not yet documented.</p>" : entry.Text;
                html.Append($"<tr{idAttribute}><td class=\"name\"><a href=\"#{anchor}\">{Esc(entry.Name)}</a></td><td><pre class=\"sig small\"><code>{Highlight(entry.Signature)}</code></pre>{text}</td></tr>");
            }
            html.Append("</tbody></table>");
        }

        return Shell(name, PlainText(summary).Length > 0 ? Shorten(PlainText(summary), 155) : $"{name} in the BrutalForge Script Reference.",
            "../", "api", "api/" + PageForType["T:" + type.FullName],
            Crumbs("../", ("Script Reference", "index.html"), (ns, $"index.html#{Id(ns)}")), html.ToString(), toc);
    }

    private static string SingularHeading(string title) => title switch {
        "Properties" => "Property",
        "Enum Values" => "Value",
        _ => title.TrimEnd('s'),
    };

    private static string KindLabel(Type type)
    {
        if (type.IsInterface) return "Interface";
        if (type.IsEnum) return "Enum";
        if (type.IsValueType) return "Struct";
        if (typeof(Delegate).IsAssignableFrom(type)) return "Delegate";
        if (type.IsAbstract && type.IsSealed) return "Static class";
        if (type.IsAbstract) return "Abstract class";
        if (type.IsSealed) return "Sealed class";
        return "Class";
    }

    private static string Kind(Type type) => type.IsInterface ? "interface"
        : type.IsEnum ? "enum" : type.IsValueType ? "struct" : "class";

    private static string Signature(Type type)
    {
        var text = "public ";
        if (type.IsInterface) text += "interface ";
        else if (type.IsEnum) text += "enum ";
        else if (type.IsValueType) text += (type.IsByRefLike ? "ref " : "") + "struct ";
        else {
            if (type.IsAbstract && type.IsSealed) text += "static ";
            else {
                if (type.IsAbstract) text += "abstract ";
                if (type.IsSealed) text += "sealed ";
            }
            text += "class ";
        }
        text += TypeName(type);
        if (type.IsEnum) {
            var underlying = Enum.GetUnderlyingType(type);
            return underlying == typeof(int) ? text : text + " : " + TypeName(underlying);
        }
        var bases = new List<string>();
        if (!type.IsInterface && type.BaseType is { } baseType
            && baseType != typeof(object) && baseType != typeof(ValueType)) bases.Add(TypeName(baseType));
        bases.AddRange(DirectInterface(type).Select(TypeName));
        if (bases.Count > 0) text += " : " + string.Join(", ", bases);
        return text;
    }

    private static IEnumerable<Type> DirectInterface(Type type)
    {
        var all = type.GetInterfaces();
        var inherited = type.BaseType?.GetInterfaces() ?? [];
        return all
            .Where(candidate => !inherited.Contains(candidate))
            .Where(candidate => !all.Any(other => other != candidate && candidate.IsAssignableFrom(other)))
            .Distinct();
    }

    private static string Link(Type type)
    {
        var lookup = type.IsGenericType && !type.IsGenericTypeDefinition ? type.GetGenericTypeDefinition() : type;
        return PageForType.TryGetValue("T:" + lookup.FullName, out var page)
            ? $"<a href=\"{page}\">{Esc(TypeName(type))}</a>"
            : $"<code>{Esc(TypeName(type))}</code>";
    }

    private sealed record Entry(string Name, string Anchor, string Signature, string Text);

    private static List<(string Title, List<Entry> Entries)> Members(Type type)
    {
        if (type.IsEnum) return [("Enum Values", EnumMembers(type))];
        var members = type.GetMembers(All).Where(member => !CompilerGenerated(member)).ToList();

        var fields = new List<Entry>();
        foreach (var field in members.OfType<FieldInfo>().Where(VisibleField).OrderBy(field => field.Name, StringComparer.Ordinal)) {
            try {
                var key = "F:" + (field.DeclaringType!.FullName ?? field.DeclaringType.Name) + "." + field.Name;
                var constant = field.IsLiteral ? " = " + Constant(field.GetRawConstantValue()) : "";
                fields.Add(new Entry(field.Name, SafeId(field.Name), $"{Modifiers(field)}{TypeName(field.FieldType)} {field.Name}{constant};", DocHtml(key)));
            } catch { }
        }

        var properties = new List<Entry>();
        foreach (var property in members.OfType<PropertyInfo>().Where(VisibleProperty).OrderBy(property => property.Name, StringComparer.Ordinal)) {
            try {
                var key = "P:" + (property.DeclaringType!.FullName ?? property.DeclaringType.Name) + "." + property.Name;
                var setter = property.SetMethod;
                var access = setter == null ? " { get; }"
                    : setter.ReturnParameter.GetRequiredCustomModifiers().Any(modifier => modifier.Name is "IsExternalInit" or "IsInitOnly")
                        ? " { get; init; }" : " { get; set; }";
                var indexer = property.GetIndexParameters();
                var shown = indexer.Length > 0 ? $"this[{string.Join(", ", indexer.Select(ParamText))}]" : property.Name;
                properties.Add(new Entry(indexer.Length > 0 ? "this[]" : property.Name, SafeId(property.Name),
                    $"{Modifiers(property.GetMethod ?? setter)}{TypeName(property.PropertyType)} {shown}{access}", DocHtml(key)));
            } catch { }
        }

        var constructors = new List<Entry>();
        foreach (var constructor in type.GetConstructors(All)
            .Where(constructor => !CompilerGenerated(constructor)
                && (constructor.IsPublic || constructor.IsFamily || constructor.IsFamilyOrAssembly))
            .OrderBy(constructor => constructor.GetParameters().Length)) {
            try {
                var owner = constructor.DeclaringType!;
                var parameterCount = constructor.GetParameters().Length;
                var key = FindMethodKey(owner, "#ctor", parameterCount);
                var prefix = constructor.IsFamily || constructor.IsFamilyOrAssembly ? "protected " : "public ";
                constructors.Add(new Entry(Strip(owner.Name), SafeId("#ctor"),
                    $"{prefix}{Strip(owner.Name)}({string.Join(", ", constructor.GetParameters().Select(ParamText))});",
                    DocHtml(key)));
            } catch { }
        }

        var methods = new List<Entry>();
        var operators = new List<Entry>();
        foreach (var method in members.OfType<MethodInfo>()
            .Where(method => VisibleMethod(method) || (method.IsSpecialName && method.IsPublic && method.Name.StartsWith("op_", StringComparison.Ordinal)))
            .OrderBy(method => method.Name, StringComparer.Ordinal)) {
            try {
                var parameterArray = method.GetParameters();
                var parameters = string.Join(", ", parameterArray.Select(ParamText));
                var generic = method.IsGenericMethodDefinition
                    ? "<" + string.Join(", ", method.GetGenericArguments().Select(argument => argument.Name)) + ">" : "";
                var constraints = WhereConstraints(method);
                var returnType = method.ReturnType == typeof(void) ? "void " : TypeName(method.ReturnType) + " ";
                var doc = DocHtml(FindMethodKey(method.DeclaringType!, method.Name, parameterArray.Length));
                if (method.IsSpecialName) {
                    var symbol = OperatorSymbol(method.Name);
                    operators.Add(new Entry(symbol, SafeId(method.Name), $"public static {returnType}operator {symbol}({parameters});", doc));
                    continue;
                }
                methods.Add(new Entry(method.Name + generic, SafeId(method.Name),
                    $"{Modifiers(method)}{returnType}{method.Name}{generic}({parameters}){(constraints.Length > 0 ? " " + constraints : "")};", doc));
            } catch { }
        }

        var events = new List<Entry>();
        foreach (var @event in members.OfType<EventInfo>()
            .Where(@event => !CompilerGenerated(@event)
                && (@event.AddMethod != null && VisibleMethod(@event.AddMethod)
                    || @event.RemoveMethod != null && VisibleMethod(@event.RemoveMethod)))
            .OrderBy(@event => @event.Name, StringComparer.Ordinal)) {
            try {
                var owner = @event.DeclaringType!;
                var key = "E:" + (owner.FullName ?? owner.Name) + "." + @event.Name;
                events.Add(new Entry(@event.Name, SafeId(@event.Name), $"{Modifiers(@event)}event {TypeName(@event.EventHandlerType)} {@event.Name};", DocHtml(key)));
            } catch { }
        }

        return [("Fields", fields), ("Constructors", constructors), ("Properties", properties),
            ("Methods", methods), ("Operators", operators), ("Events", events)];
    }

    private static string OperatorSymbol(string name) => name switch {
        "op_Addition" => "+", "op_Subtraction" => "-", "op_Multiply" => "*", "op_Division" => "/",
        "op_Modulus" => "%", "op_UnaryNegation" => "-", "op_UnaryPlus" => "+", "op_Equality" => "==",
        "op_Inequality" => "!=", "op_LessThan" => "<", "op_GreaterThan" => ">", "op_LessThanOrEqual" => "<=",
        "op_GreaterThanOrEqual" => ">=", "op_Implicit" => "implicit", "op_Explicit" => "explicit",
        "op_LogicalNot" => "!", "op_BitwiseAnd" => "&", "op_BitwiseOr" => "|", "op_ExclusiveOr" => "^",
        "op_OnesComplement" => "~", "op_Increment" => "++", "op_Decrement" => "--",
        "op_LeftShift" => "<<", "op_RightShift" => ">>", "op_True" => "true", "op_False" => "false",
        _ => name.Replace("op_", ""),
    };

    private static List<Entry> EnumMembers(Type type)
    {
        var underlying = Enum.GetUnderlyingType(type);
        return Enum.GetNames(type).Select(name => {
            var field = type.GetField(name)!;
            var key = "F:" + type.FullName + "." + name;
            return new Entry(name, SafeId(name), $"{name} = {Convert.ChangeType(field.GetRawConstantValue(), underlying)}", DocHtml(key));
        }).ToList();
    }

    private static string Id(string value) => "ns-" + Regex.Replace(value, "[^a-zA-Z0-9]", "-");

    // ----- User Manual -----

    private static void WriteManual(Manual manual)
    {
        var html = new StringBuilder("<h1>User Manual</h1>");
        html.Append("<p class=\"lead\">Concepts, workflows and features of the BrutalForge engine and editor.</p>");
        html.Append($"<p class=\"meta\">Version {Esc(Version)}</p>");
        var toc = new List<TocItem>();
        foreach (var group in manual.Pages.GroupBy(page => page.Group)) {
            var id = SafeId(group.Key).ToLowerInvariant();
            toc.Add(new(id, group.Key, 2));
            html.Append($"<h2 id=\"{id}\">{Esc(group.Key)}</h2><div class=\"cards compact\">");
            foreach (var page in group)
                html.Append($"<a class=\"card\" href=\"{page.File}\"><h3>{Esc(page.Title)}</h3>{(page.Summary.Length > 0 ? $"<p>{Esc(page.Summary)}</p>" : "")}</a>");
            html.Append("</div>");
        }
        if (manual.Pages.Count == 0) html.Append("<p>This version has no manual pages yet. See the <a href=\"" + SourceUrl + "\">README on GitHub</a>.</p>");
        Write("manual/index.html", Shell("User Manual", "BrutalForge User Manual.", "../", "manual", "manual/index.html",
            Crumbs("../", ("User Manual", null)), html.ToString(), toc));

        for (var index = 0; index < manual.Pages.Count; index++) {
            var page = manual.Pages[index];
            var body = manual.Render(page, ResolveManualLink);
            var content = new StringBuilder($"<h1 id=\"{page.Slug}\">{Esc(page.Title)}</h1>");
            content.Append(body);
            content.Append("<nav class=\"pager\">");
            if (index > 0) content.Append($"<a class=\"prev\" href=\"{manual.Pages[index - 1].File}\"><span>Previous</span>{Esc(manual.Pages[index - 1].Title)}</a>");
            if (index + 1 < manual.Pages.Count) content.Append($"<a class=\"next\" href=\"{manual.Pages[index + 1].File}\"><span>Next</span>{Esc(manual.Pages[index + 1].Title)}</a>");
            content.Append("</nav>");
            var toc2 = page.Headings.Select(heading => new TocItem(heading.Slug, heading.Text, heading.Level)).ToList();
            Write("manual/" + page.File, Shell(page.Title, page.Summary.Length > 0 ? page.Summary : page.Title + " in the BrutalForge User Manual.",
                "../", "manual", "manual/" + page.File,
                Crumbs("../", ("User Manual", "index.html"), (page.Group, $"index.html#{SafeId(page.Group).ToLowerInvariant()}")), content.ToString(), toc2));
        }

        string ResolveManualLink(string url, bool image)
        {
            foreach (var prefix in new[] { DocsUrl, "https://deviousdevs.co.nz/brutalforge/reference/", "https://theoscreation.github.io/BrutalForge/" }) {
                if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var rest = url[prefix.Length..];
                if (prefix != DocsUrl) rest = "api/" + rest;
                return "../" + (rest.Length == 0 ? "index.html" : rest.EndsWith('/') ? rest + "index.html" : rest);
            }
            if (url.Contains("://") || url.StartsWith("mailto:", StringComparison.Ordinal) || url.StartsWith('#')) return url;
            var path = url.TrimStart('.', '/');
            return image
                ? SourceUrl.Replace("https://github.com/", "https://raw.githubusercontent.com/") + "/" + SourceRef + "/" + path
                : SourceUrl + "/blob/" + SourceRef + "/" + path;
        }
    }

    // ----- shared assets -----

    private static void WriteAssets(Manual manual)
    {
        var site = Path.Combine(AppContext.BaseDirectory, "Site");
        foreach (var file in Directory.GetFiles(site))
            File.Copy(file, Path.Combine(OutDirectory, "assets", Path.GetFileName(file)), true);
        if (IconPath.Length > 0 && File.Exists(IconPath))
            File.Copy(IconPath, Path.Combine(OutDirectory, "assets", "brutalforge-icon.png"), true);
        else Console.Error.WriteLine("No --icon given; the documentation pages will show a missing logo.");

        var types = AllTypes.Select(type => (object[])[
            TypeName(type), type.Namespace ?? "Global", Kind(type), PageForType["T:" + type.FullName],
            Docs.TryGetValue(TypeKey(type), out var member) ? Shorten(PlainText(MemberHtml(member.Element("summary"))), 120) : "",
        ]).ToList();
        var pages = manual.Pages.Select(page => (object[])[
            page.Group, page.Title, page.File, page.Headings.Where(heading => heading.Level == 2).Select(heading => new[] { heading.Text, heading.Slug }).ToArray(),
        ]).ToList();
        var data = new Dictionary<string, object> {
            ["version"] = Version,
            ["manual"] = pages,
            ["types"] = types,
            ["members"] = SearchMembers,
        };
        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        File.WriteAllText(Path.Combine(OutDirectory, "assets", "docs-data.js"),
            "// Generated by tools/ScriptReference: navigation and search data for this documentation version.\nwindow.BF_DOCS = " + json + ";\n",
            new UTF8Encoding(false));
    }
}

// Generates the static BrutalForge Documentation website (home, User Manual from README.md and
// the Script Reference from built assemblies plus their compiler XML doc files).
// tools/Build-ScriptReference.ps1 builds the runtime with GenerateDocumentationFile, then invokes this tool.
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ScriptReference;

internal sealed class ReferenceLoader : IDisposable
{
    private readonly List<string> directories;
    private readonly AssemblyLoadContext context;

    public ReferenceLoader(List<string> directories)
    {
        this.directories = directories;
        context = new AssemblyLoadContext("ScriptReferenceRefs", true);
        context.Resolving += Resolve;
    }

    public Assembly Load(string path) => context.LoadFromAssemblyPath(Path.GetFullPath(path));

    private Assembly? Resolve(AssemblyLoadContext _, AssemblyName name)
    {
        if (name.Name == null) return null;
        foreach (var directory in directories) {
            var candidate = Path.GetFullPath(Path.Combine(directory, name.Name + ".dll"));
            if (File.Exists(candidate)) return context.LoadFromAssemblyPath(candidate);
        }
        return null;
    }

    public void Dispose()
    {
        context.Resolving -= Resolve;
        context.Unload();
    }
}

internal static partial class Program
{
    private static readonly Regex Arity = new(@"``?\d+", RegexOptions.Compiled);
    private static string OutDirectory = ".build/ScriptReference";
    private static string Title = "BrutalForge Documentation";
    private static string Version = "dev";
    private static string IconPath = "";
    private static string ManualPath = "";
    private static string SourceUrl = "https://github.com/TheosCreation/BrutalForge";
    private static string DocsUrl = "https://deviousdevs.co.nz/brutalforge/docs/";
    private static readonly List<Type> AllTypes = [];
    private static readonly Dictionary<string, XElement> Docs = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> PageForType = new(StringComparer.Ordinal);
    private static readonly List<string> Unresolved = [];

    private static int Main(string[] args)
    {
        List<string> assemblies = [];
        for (var i = 0; i < args.Length; i++) {
            var value = args[i];
            if (value is "--out" or "-o") OutDirectory = args[++i];
            else if (value is "--title" or "-t") Title = args[++i];
            else if (value == "--version") Version = args[++i];
            else if (value == "--icon") IconPath = args[++i];
            else if (value == "--manual") ManualPath = args[++i];
            else if (value == "--source-url") SourceUrl = args[++i].TrimEnd('/');
            else if (value == "--docs-url") DocsUrl = args[++i].TrimEnd('/') + "/";
            else if (value is "--help" or "-h") { Usage(); return 0; }
            else if (value.StartsWith('-')) { Console.Error.WriteLine($"Unknown option '{value}'."); Usage(); return 1; }
            else assemblies.Add(value);
        }
        if (assemblies.Count == 0) { Usage(); return 1; }

        var directories = assemblies
            .Select(Path.GetDirectoryName)
            .Where(directory => !string.IsNullOrEmpty(directory))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(directory => directory!)
            .ToList();
        using var loader = new ReferenceLoader(directories);
        var types = new List<Type>();
        foreach (var path in assemblies) {
            var assembly = loader.Load(path);
            var docPath = Path.ChangeExtension(path, ".xml");
            if (File.Exists(docPath)) ReadDocs(docPath);
            else Console.Error.WriteLine($"No XML doc file next to {path}; summaries will be missing.");
            foreach (var type in SafeTypes(assembly))
                // Compiler-generated types (C# extension blocks emit "<G>$..." names) are not
                // user-facing and their names are not valid file names.
                if (type.IsVisible && type.FullName != null && !type.FullName.Contains('<')) types.Add(type);
        }
        types.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));

        foreach (var type in types) PageForType["T:" + type.FullName] = PageFile(type);
        AllTypes.Clear();
        AllTypes.AddRange(types);

        if (Directory.Exists(OutDirectory)) Directory.Delete(OutDirectory, true);
        Directory.CreateDirectory(Path.Combine(OutDirectory, "api"));
        Directory.CreateDirectory(Path.Combine(OutDirectory, "manual"));
        Directory.CreateDirectory(Path.Combine(OutDirectory, "assets"));

        var manual = ManualPath.Length > 0 && File.Exists(ManualPath) ? Manual.Read(ManualPath) : new Manual();
        if (ManualPath.Length > 0 && manual.Pages.Count == 0) Console.Error.WriteLine($"No manual sections found in {ManualPath}.");

        foreach (var type in types) Write("api/" + PageForType["T:" + type.FullName], TypePage(type));
        Write("api/index.html", ApiIndex(types));
        WriteManual(manual);
        Write("index.html", HomePage(manual));
        WriteSitemap(manual);
        WriteAssets(manual);

        Console.WriteLine($"{Title} {Version} -> {Path.GetFullPath(OutDirectory)} ({types.Count} type pages, {manual.Pages.Count} manual pages).");
        if (Unresolved.Count > 0) Console.Error.WriteLine($"{Unresolved.Count} cref links were not resolved, for example {Unresolved[0]}.");
        return 0;
    }

    private static void Write(string name, string html) =>
        File.WriteAllText(Path.Combine(OutDirectory, name), html, new UTF8Encoding(false));

    private static void Usage()
    {
        Console.WriteLine("Generates the static BrutalForge Documentation website (home, User Manual, Script Reference).");
        Console.WriteLine("Usage: ScriptReference [--out dir] [--title text] [--version v1.2.3] [--icon logo.png]");
        Console.WriteLine("                       [--manual README.md] [--source-url url] [--docs-url url] <assembly.dll> [...]");
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException error) { return error.Types.OfType<Type>().Where(type => type != null); }
    }

    private static void ReadDocs(string path)
    {
        try {
            var document = XDocument.Load(path);
            foreach (var member in document.Descendants("member")) {
                var key = member.Attribute("name")?.Value;
                if (!string.IsNullOrEmpty(key)) Docs[key!] = member;
            }
        } catch (Exception error) { Console.Error.WriteLine($"Could not parse {path}: {error.Message}"); }
    }

    private static string PageFile(Type type) => Strip(type.FullName!).Replace('+', '.') + ".html";

    private static string Strip(string name) => Arity.Replace(name, "");

    // ----- documentation lookup -----

    private static string TypeKey(Type type) => "T:" + type.FullName;

    private static string DocKeyMember(Type owner, string name) =>
        "M:" + Strip(owner.FullName ?? owner.Name) + "." + name;

    private static string FindMethodKey(Type owner, string name, int parameterCount)
    {
        var prefix = DocKeyMember(owner, name);
        foreach (var pair in Docs) {
            var key = pair.Key;
            if (key[0] != 'M' || !key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var cut = key.IndexOf('(');
            if (count(key, cut) == parameterCount) return key;
        }
        return "";
        static int count(string key, int cut)
        {
            if (cut < 0) return 0;
            var tail = key.Substring(cut + 1, key.Length - cut - 2);
            if (tail.Trim().Length == 0) return 0;
            var depth = 0;
            var value = 1;
            foreach (var character in tail) {
                if (character is '(' or '[' or '{' or '<') depth++;
                else if (character is ')' or ']' or '}' or '>') depth--;
                else if (character == ',' && depth == 0) value++;
            }
            return value;
        }
    }

    private static string DocHtml(string? key)
    {
        if (string.IsNullOrEmpty(key) || !Docs.TryGetValue(key, out var member)) return "";
        var html = new StringBuilder();
        var summary = MemberHtml(member.Element("summary"));
        if (summary.Length == 0) summary = "<span class=\"nodoc\">Not yet documented.</span>";
        html.Append($"<p class=\"docsummary\">{summary}</p>");
        foreach (var parameter in member.Elements("param")) {
            var name = parameter.Attribute("name")?.Value ?? "";
            html.Append($"<p class=\"docparam\"><code>@{Esc(name)}</code> {MemberHtml(parameter)}</p>");
        }
        var returns = member.Element("returns");
        if (returns != null) html.Append($"<p class=\"docreturns\"><b>Returns:</b> {MemberHtml(returns)}</p>");
        var remarks = member.Element("remarks");
        var remarksHtml = remarks == null ? "" : WithoutSelfLink(MemberHtml(remarks));
        if (remarksHtml.Length > 0) html.Append($"<p class=\"docremarks\">{remarksHtml}</p>");
        return html.ToString();
    }

    private static string MemberHtml(XElement? element)
    {
        if (element == null) return "";
        var html = new StringBuilder();
        foreach (var node in element.Nodes()) html.Append(NodeHtml(node));
        return html.ToString();
    }

    private static string NodeHtml(XNode node)
    {
        if (node is XText text) return Esc(text.Value);
        if (node is not XElement element) return "";
        switch (element.Name.LocalName) {
            case "see": return SeeHtml(element);
            case "c": return $"<code>{Esc(element.Value)}</code>";
            case "code": return $"<pre class=\"codeBlock\">{Esc(element.Value)}</pre>";
            case "paramref" or "typeparamref":
                return $"<code>{Esc(element.Attribute("name")?.Value ?? "")}</code>";
            case "para": return $"<p class=\"para\">{MemberHtml(element)}</p>";
            default: return MemberHtml(element);
        }
    }

    private static string SeeHtml(XElement see)
    {
        var langword = see.Attribute("langword")?.Value;
        if (langword != null) return $"<code>{Esc(langword)}</code>";
        var cref = see.Attribute("cref")?.Value;
        if (cref == null) return MemberHtml(see);
        var inline = "";

        foreach (var node in see.Nodes())
            if (node is XText words && words.Value.Trim().Length > 0) inline += words.Value;
        var href = CrefTarget(cref, out var label);
        if (href == null) {
            Unresolved.Add(cref);
            return inline.Length > 0 ? inline : $"<code>{Esc(label)}</code>";
        }
        var shown = inline.Length > 0 ? inline : Esc(label);
        return $"<a class=\"docLink\" href=\"{href}\">{shown}</a>";
    }

    private static string? CrefTarget(string cref, out string label)
    {
        label = "";
        if (cref.StartsWith("T:")) {
            var name = cref[2..];
            if (PageForType.TryGetValue(cref, out var page)) {
                label = DisplayName(name);
                return page;
            }
            label = DisplayName(name);
            return null;
        }
        var body = cref.Length > 2 && cref[0] is 'M' or 'F' or 'P' or 'E' ? cref[2..] : cref;
        var cut = body.IndexOfAny(['(', '<']);
        if (cut >= 0) body = body[..cut];
        var search = body;
        while (search.Length > 0) {
            if (PageForType.TryGetValue("T:" + search, out var page)) {
                var suffix = body.Length > search.Length ? body[(search.Length + 1)..] : "";
                suffix = suffix.IndexOf('(') is { } index and > 0 ? suffix[..index] : suffix;
                label = Strip(suffix.Length > 0 ? suffix : DisplayName(search));
                if (suffix.Length > 0) return page + "#" + SafeId(Strip(suffix));
                return page;
            }
            var dot = search.LastIndexOf('.');
            if (dot < 0) break;
            search = search[..dot];
        }
        var slash = body.LastIndexOfAny(['.', '+']);
        label = Strip(slash < 0 ? body : body[(slash + 1)..]);
        return null;
    }

    private static string DisplayName(string name)
    {
        var cut = name.LastIndexOfAny(['+', '.']);
        var tail = cut < 0 ? name : name[(cut + 1)..];
        return Strip(tail);
    }

    private static string Esc(string? text) => text == null
        ? ""
        : text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string SafeId(string value) => Regex.Replace(value, "[^a-zA-Z0-9]", "-");

    private static string MemberName(string key)
    {
        var body = key;
        var colon = body.IndexOf(':');
        if (colon >= 0) body = body[(colon + 1)..];
        var dot = body.LastIndexOf('.');
        if (dot >= 0) body = body[(dot + 1)..];
        var paren = body.IndexOf('(');
        if (paren >= 0) body = body[..paren];
        return Strip(body);
    }

    // ----- reflection helpers -----

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static bool VisibleMethod(MethodInfo method) => !method.IsSpecialName
        && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly);

    private static bool VisibleField(FieldInfo field) =>
        field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly;

    private static bool VisibleProperty(PropertyInfo property) =>
        (property.GetMethod != null && VisibleMethod(property.GetMethod))
        || (property.SetMethod != null && !property.SetMethod.IsSpecialName && VisibleMethod(property.SetMethod));

    private static bool CompilerGenerated(MemberInfo member) =>
        member.GetCustomAttributesData().Any(data => data.AttributeType.Name == "CompilerGeneratedAttribute");

    private static string Modifiers(MethodInfo? method)
    {
        if (method == null) return "";
        var text = new StringBuilder();
        if (method.IsPublic) text.Append("public ");
        else if (method.IsFamilyAndAssembly) text.Append("private protected ");
        else if (method.IsFamily || method.IsFamilyOrAssembly) text.Append("protected ");
        else return "";
        if (method.IsStatic) text.Append("static ");
        else if (method.IsAbstract) text.Append("abstract ");
        else if (method.IsVirtual && !method.IsFinal) text.Append("virtual ");
        return text.ToString();
    }

    private static string Modifiers(FieldInfo field)
    {
        var text = new StringBuilder();
        if (field.IsPublic) text.Append("public ");
        else if (field.IsFamilyAndAssembly) text.Append("private protected ");
        else if (field.IsFamily || field.IsFamilyOrAssembly) text.Append("protected ");
        else return "";
        if (field.IsLiteral) text.Append("const ");
        else if (field.IsStatic) text.Append("static ");
        if (field.IsInitOnly && !field.IsLiteral) text.Append("readonly ");
        return text.ToString();
    }

    private static string Modifiers(EventInfo @event) => Modifiers(@event.AddMethod ?? @event.RemoveMethod);

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal) {
        ["System.Boolean"] = "bool", ["System.Byte"] = "byte", ["System.SByte"] = "sbyte", ["System.Char"] = "char",
        ["System.Int16"] = "short", ["System.UInt16"] = "ushort", ["System.Int32"] = "int", ["System.UInt32"] = "uint",
        ["System.Int64"] = "long", ["System.UInt64"] = "ulong", ["System.Single"] = "float", ["System.Double"] = "double",
        ["System.Decimal"] = "decimal", ["System.String"] = "string", ["System.Object"] = "object", ["System.Void"] = "void",
        ["System.IntPtr"] = "nint", ["System.UIntPtr"] = "nuint",
    };

    // Engine sources end type remarks with a link back to this site; inside the site it is noise.
    private static string WithoutSelfLink(string html) =>
        Regex.Replace(html, @"Full reference:\s*(<a[^>]*>)?\s*Open in Script Reference\s*(</a>)?\s*\.?", "").Trim();

    private static string TypeName(Type? type)
    {
        if (type == null) return "";
        if (type.IsGenericParameter) return type.Name;
        if (Aliases.TryGetValue(type.FullName ?? "", out var alias)) return alias;
        if (type.IsByRef || type.IsPointer)
            return TypeName(type.GetElementType()) + (type.IsPointer ? "*" : "");
        if (type.IsArray) return TypeName(type.GetElementType()) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>))
            return TypeName(type.GetGenericArguments()[0]) + "?";
        var text = new StringBuilder();
        Append(type, text);
        return text.ToString();

        static void Append(Type item, StringBuilder text)
        {
            if (item.IsNested && item.DeclaringType != null) Append(item.DeclaringType, text);
            text.Append(Strip(item.Name));
            if (!(item.IsGenericType && item.ContainsGenericParameters)) {
                if (item.IsNested && item.DeclaringType == null && item.Name.Length == 0) return;
            } else {
                text.Append('<');
                var arguments = item.GetGenericArguments();
                for (var index = 0; index < arguments.Length; index++) {
                    if (index > 0) text.Append(", ");
                    text.Append(TypeName(arguments[index]));
                }
                text.Append('>');
            }
        }
    }

    private static string WhereConstraints(MethodInfo method)
    {
        if (!method.IsGenericMethodDefinition) return "";
        var clauses = new List<string>();
        foreach (var parameter in method.GetGenericArguments()) {
            var attributes = parameter.GenericParameterAttributes;
            var list = new List<string>();
            if (attributes.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint)) list.Add("class");
            if (attributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint)) list.Add("struct");
            if (attributes.HasFlag(GenericParameterAttributes.DefaultConstructorConstraint)) list.Add("new()");
            if (list.Count > 0) clauses.Add($"where {parameter.Name} : " + string.Join(", ", list));
        }
        return string.Join(" ", clauses);
    }

    private static string ParamText(ParameterInfo parameter)
    {
        var type = parameter.ParameterType;
        var prefix = "";
        if (type.IsByRef) prefix = parameter.IsOut ? "out " : "ref ";
        else if (parameter.IsIn) prefix = "in ";
        if (parameter.GetCustomAttributesData().Any(data => data.AttributeType.Name == "ParamArrayAttribute")) prefix = "params ";
        if (type.IsByRef) type = type.GetElementType()!;
        var value = "";
        if (parameter.HasDefaultValue) {
            try {
                value = parameter.DefaultValue switch {
                    null => " = null",
                    string literal => $" = \"{literal}\"",
                    char character => $" = '{character}'",
                    bool boolean => $" = {(boolean ? "true" : "false")}",
                    IFormattable number => $" = {number.ToString(null, System.Globalization.CultureInfo.InvariantCulture)}",
                    _ => " = default",
                };
                if (parameter.DefaultValue == null && parameter.ParameterType.IsValueType
                    && Nullable.GetUnderlyingType(parameter.ParameterType) == null) value = "";
            } catch { value = ""; }
        }
        return prefix + TypeName(type) + " " + (parameter.Name ?? "") + value;
    }

    private static string Constant(object? value) => value switch {
        null => "null",
        string text => $"\"{text}\"",
        char character => $"'{character}'",
        bool boolean => boolean ? "true" : "false",
        IFormattable number => number.ToString(null, System.Globalization.CultureInfo.InvariantCulture) ?? "null",
        _ => value.ToString() ?? "null",
    };
}

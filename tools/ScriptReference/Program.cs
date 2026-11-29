// Generates a static Unity-style Script Reference website from built assemblies and their
// compiler XML doc files. tools/Build-ScriptReference.ps1 builds the runtime assemblies with
// GenerateDocumentationFile, then invokes this tool.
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

internal static class Program
{
    private static readonly Regex Arity = new(@"``?\d+", RegexOptions.Compiled);
    private static string OutDirectory = ".build/ScriptReference";
    private static string Title = "BrutalForge Script Reference";
    private static string CurrentPage = "";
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

        foreach (var type in types) PageForType["T:" + type.FullName] = PageFile(type);
        AllTypes.Clear();
        AllTypes.AddRange(types);
        Directory.CreateDirectory(OutDirectory);
        foreach (var type in types) {
            CurrentPage = PageForType["T:" + type.FullName];
            Write(CurrentPage, TypePage(type));
        }
        CurrentPage = "index.html";
        Write(CurrentPage, Index(types));
        Console.WriteLine($"{Title} -> {Path.GetFullPath(OutDirectory)} ({types.Count} type pages).");
        if (Unresolved.Count > 0) Console.Error.WriteLine($"{Unresolved.Count} cref links were not resolved, for example {Unresolved[0]}.");
        return 0;
    }

    private static void Write(string name, string html) =>
        File.WriteAllText(Path.Combine(OutDirectory, name), html, new UTF8Encoding(false));

    private static void Usage()
    {
        Console.WriteLine("Generates a static Script Reference website from built assemblies plus their XML doc files.");
        Console.WriteLine("Usage: ScriptReference [--out .build/ScriptReference] [--title \"Script Reference\"] <assembly.dll> [...]");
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
        if (remarks != null) html.Append($"<p class=\"docremarks\">{MemberHtml(remarks)}</p>");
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

    private static string TypeName(Type? type)
    {
        if (type == null) return "";
        if (type.IsGenericParameter) return type.Name;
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

    // ----- pages -----

    private static string TypePage(Type type)
    {
        var html = new StringBuilder();
        html.Append($"<p class=\"crumb\"><a href=\"index.html\">{Esc(Title)}</a>");
        html.Append($" → <a href=\"index.html#{Id(type.Namespace ?? "Global")}\">{Esc(type.Namespace ?? "Global")}</a>");
        html.Append($" → {Esc(Strip(type.Name))}</p>");
        html.Append($"<h1>{Esc(Strip(type.Name))} <span class=\"kind kind-{Kind(type)}\">{Kind(type)}</span></h1>");
        html.Append($"<pre class=\"signature\">{Esc(Signature(type))}</pre>");
        if (Docs.TryGetValue(TypeKey(type), out var member)) {
            var summary = member.Element("summary");
            if (summary != null) html.Append($"<div class=\"documentation\"><p>{MemberHtml(summary)}</p>");
            var remarks = member.Element("remarks");
            if (remarks != null) html.Append($"<p class=\"remarks\">{MemberHtml(remarks)}</p>");
            if (summary != null) html.Append("</div>");
        } else html.Append("<div class=\"documentation\"><span class=\"nodoc\">No type documentation yet.</span></div>");
        html.Append(Members(type));
        html.Append("<p class=\"backLink\"><a href=\"index.html\">← Back to index</a></p>");
        return Shell(Strip(type.Name), html.ToString());
    }

    private static string Kind(Type type) => type.IsInterface ? "interface"
        : type.IsEnum ? "enum" : type.IsValueType ? "struct" : "class";

    private static string Signature(Type type)
    {
        var text = "public ";
        if (type.IsInterface) text += "interface ";
        else if (type.IsEnum) text += "enum ";
        else if (type.IsValueType) text += "struct ";
        else {
            if (type.IsAbstract && type.IsSealed) text += "static ";
            else {
                if (type.IsAbstract) text += "abstract ";
                if (type.IsSealed) text += "sealed ";
            }
            text += "class ";
        }
        text += DisplayName(type.FullName!);
        if (type.IsEnum) return text;
        var bases = new List<string>();
        if (!type.IsInterface && type.BaseType is { } baseType
            && baseType != typeof(object) && baseType != typeof(ValueType)) bases.Add(Link(baseType));
        if (type.IsInterface)
            bases.AddRange(DirectInterface(type).Select(Link));
        else
            bases.AddRange(DirectInterface(type).Select(Link));
        if (bases.Count > 0) text += " : " + string.Join(", ", bases);
        return text;
    }

    private static IEnumerable<Type> DirectInterface(Type type)
    {
        return type.GetInterfaces()
            .Where(candidate => !type.GetInterfaces().Any(other => other != candidate && other.IsAssignableFrom(candidate)))
            .Distinct();
    }

    private static string Link(Type type) => PageForType.TryGetValue("T:" + type.FullName, out var page)
        ? $"<a class=\"docLink\" href=\"{page}\">{Esc(TypeName(type))}</a>"
        : Esc(TypeName(type));

    private static string Members(Type type)
    {
        if (type.IsEnum) return EnumMembers(type);
        const BindingFlags flags = All;
        var members = type.GetMembers(flags).Where(member => !CompilerGenerated(member)).ToList();

        var fields = new List<Entry>();
        foreach (var field in members.OfType<FieldInfo>().Where(VisibleField).OrderBy(field => field.Name, StringComparer.Ordinal)) {
            try {
                var key = "F:" + (field.DeclaringType!.FullName ?? field.DeclaringType.Name) + "." + field.Name;
                var constant = field.IsLiteral ? " = " + Constant(field.GetRawConstantValue()) : "";
                fields.Add(new Entry($"{Modifiers(field)}{TypeName(field.FieldType)} {field.Name};{constant}", DocHtml(key)));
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
                properties.Add(new Entry(
                    $"{Modifiers(property.GetMethod ?? setter)}{TypeName(property.PropertyType)} {property.Name}{access};",
                    DocHtml(key)));
            } catch { }
        }

        var constructors = new List<Entry>();
        foreach (var constructor in type.GetConstructors(flags)
            .Where(constructor => !CompilerGenerated(constructor)
                && (constructor.IsPublic || constructor.IsFamily || constructor.IsFamilyOrAssembly))
            .OrderBy(constructor => constructor.GetParameters().Length)) {
            try {
                var owner = constructor.DeclaringType!;
                var parameterCount = constructor.GetParameters().Length;
                var key = FindMethodKey(owner, "#ctor", parameterCount);
                var prefix = constructor.IsFamily || constructor.IsFamilyOrAssembly ? "protected " : "";
                constructors.Add(new Entry(
                    $"{prefix}{Strip(owner.Name)}({string.Join(", ", constructor.GetParameters().Select(ParamText))});",
                    DocHtml(key)));
            } catch { }
        }

        var methods = new List<Entry>();
        foreach (var method in members.OfType<MethodInfo>().Where(VisibleMethod).OrderBy(method => method.Name, StringComparer.Ordinal)) {
            try {
                var parameterArray = method.GetParameters();
                var parameters = string.Join(", ", parameterArray.Select(ParamText));
                var generic = method.IsGenericMethodDefinition
                    ? "<" + string.Join(", ", method.GetGenericArguments().Select(argument => argument.Name)) + ">" : "";
                var constraints = WhereConstraints(method);
                var returnType = method.ReturnType == typeof(void) ? "void " : TypeName(method.ReturnType) + " ";
                methods.Add(new Entry(
                    $"{Modifiers(method)}{returnType}{method.Name}{generic}({parameters}){(constraints.Length > 0 ? " " + constraints : "")};",
                    DocHtml(FindMethodKey(method.DeclaringType!, method.Name, parameterArray.Length))));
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
                events.Add(new Entry(
                    $"{Modifiers(@event)}event {TypeName(@event.EventHandlerType)} {@event.Name};",
                    DocHtml(key)));
            } catch { }
        }

        var html = new StringBuilder();
        html.Append(Section("Fields", fields));
        html.Append(Section("Constructors", constructors));
        html.Append(Section("Properties", properties));
        html.Append(Section("Methods", methods));
        html.Append(Section("Events", events));
        return html.ToString();
    }

    private static string EnumMembers(Type type)
    {
        var underlying = Enum.GetUnderlyingType(type);
        var entries = Enum.GetNames(type).Select(name => {
            var field = type.GetField(name)!;
            return new Entry($"{name} = {Convert.ChangeType(field.GetRawConstantValue(), underlying)}", "");
        }).ToList();
        return Section("Enum Values", entries);
    }

    private static string Section(string title, List<Entry> entries)
    {
        entries.RemoveAll(entry => entry.Signature.Length == 0 && entry.Text.Length == 0);
        if (entries.Count == 0) return "";
        var html = new StringBuilder($"<h2>{Esc(title)}</h2><table class=\"membership\"><thead>");
        html.Append("<tr><th class=\"member\">Signature</th><th>Description</th></tr></thead><tbody>");
        foreach (var entry in entries) {
            var description = entry.Text.Length == 0 ? "<span class=\"nodoc\">Not yet documented.</span>" : entry.Text;
            var anchorMatch = Regex.Match(entry.Signature, @"([A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^>]*>)?\s*[\({;]");
            var anchor = anchorMatch.Success ? anchorMatch.Groups[1].Value : entry.Signature;
            html.Append($"<tr id=\"{SafeId(anchor)}\"><td class=\"cell signature\"><code>{Esc(entry.Signature)}</code></td><td class=\"cell\">{description}</td></tr>");
        }
        html.Append("</tbody></table>");
        return html.ToString();
    }

    private sealed record Entry(string Signature, string Text);

    private static string Index(List<Type> types)
    {
        var html = new StringBuilder("<h1>Script Reference</h1>");
        html.Append("<p>Reference generated from C# documentation comments across the engine and game runtime.");
        html.Append(" Hover the same symbols in code for the same information.</p>");
        foreach (var group in types.GroupBy(type => type.Namespace).OrderBy(group => group.Key, StringComparer.Ordinal)) {
            html.Append($"<h2 id=\"{Id(group.Key ?? "Global")}\" class=\"namespace\">{Esc(group.Key ?? "Global")}</h2><ul class=\"types\">");
            foreach (var type in group.OrderBy(type => type.Name, StringComparer.Ordinal))
                html.Append($"<li><a href=\"{PageForType["T:" + type.FullName]}\">{Esc(Strip(type.Name))}</a></li>");
            html.Append("</ul>");
        }
        return Shell(Title, html.ToString());
    }

    private static string Id(string value) => "ns-" + Regex.Replace(value, "[^a-zA-Z0-9]", "-");

    private static string Shell(string title, string content) => $"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <title>{Esc(Title)} — {Esc(title)}</title>
          <style>{Css}</style>
        </head>
        <body>
          <aside class="sidebar">{Sidebar()}</aside>
          <div class="main">
            <header class="topBar">
              <a class="home" href="index.html">{Esc(Title)}</a>
            </header>
            <main class="content">{content}</main>
            <footer>Generated from C# documentation comments; rebuild with <code>tools/Build-ScriptReference.ps1</code>.</footer>
          </div>
        </body>
        </html>
        """;

    private static string Sidebar()
    {
        var currentNamespace = CurrentNamespace();
        var html = new StringBuilder();
        html.Append("<div class=\"sideTitle\"><a href=\"index.html\">Script Reference</a></div>");
        foreach (var group in AllTypes.GroupBy(type => type.Namespace ?? "Global")
            .OrderBy(group => group.Key, StringComparer.Ordinal)) {
            var open = string.Equals(group.Key, currentNamespace, StringComparison.Ordinal) ? " open" : "";
            html.Append($"<details class=\"nsGroup\"{open}><summary>{Esc(group.Key)}</summary><ul>");
            foreach (var type in group.OrderBy(type => type.Name, StringComparer.Ordinal)) {
                var page = PageForType["T:" + type.FullName];
                var active = page == CurrentPage ? " class=\"active\"" : "";
                html.Append($"<li><a{active} href=\"{page}\">{Esc(Strip(type.Name))}</a></li>");
            }
            html.Append("</ul></details>");
        }
        return html.ToString();
    }

    private static string CurrentNamespace()
    {
        var type = AllTypes.FirstOrDefault(candidate => PageForType.TryGetValue("T:" + candidate.FullName, out var page) && page == CurrentPage);
        return type?.Namespace ?? "";
    }

    private const string Css = """
        :root { --line:#e2e2e2; --soft:#fafafa; --accent:#286090; --text:#1b1b1b; --mute:#8a8a8a; --side:#f4f5f7; }
        html { background:#fff; color:var(--text); font:15px/1.55 "Segoe UI", system-ui, sans-serif; }
        code, pre { font:13px/1.5 "Cascadia Code", Consolas, monospace; }
        .sidebar { position:fixed; top:0; left:0; bottom:0; width:290px; background:var(--side);
                   border-right:1px solid var(--line); overflow-y:auto; padding:14px 10px 40px; z-index:2; }
        .sideTitle { font-weight:700; font-size:15px; margin:2px 6px 12px; }
        .sideTitle a { color:var(--accent); text-decoration:none; }
        details.nsGroup { margin:2px 0; }
        details.nsGroup > summary { cursor:pointer; font-weight:600; font-size:13px; color:#3a3a3a;
                                    padding:4px 6px; border-radius:4px; user-select:none; }
        details.nsGroup > summary:hover { background:#e8eaee; }
        details.nsGroup[open] > summary { color:var(--accent); }
        details.nsGroup ul { list-style:none; margin:2px 0 8px; padding:0 0 0 14px; }
        details.nsGroup li { margin:1px 0; }
        details.nsGroup a { display:block; padding:2px 6px; border-radius:4px; font-size:12.5px;
                            color:#2b2b2b; text-decoration:none; }
        details.nsGroup a:hover { background:#e8eaee; color:var(--accent); }
        details.nsGroup a.active { background:var(--accent); color:#fff; font-weight:600; }
        .main { margin-left:290px; min-height:100vh; }
        .topBar { background:#23272e; padding:12px 22px; }
        .topBar .home { color:#fff; font-weight:600; text-decoration:none; }
        footer { color:var(--mute); padding:28px 22px; border-top:1px solid var(--line); margin-top:40px; font-size:13px; }
        .content { max-width:1100px; margin:0 auto; padding:24px 22px 60px; }
        .crumb { color:var(--mute); font-size:13px; margin:0 0 12px; }
        .crumb a { color:var(--accent); text-decoration:none; }
        h1 { font-size:26px; margin:6px 0 10px; }
        h2 { font-size:17px; text-transform:uppercase; letter-spacing:.06em; color:#4a4a4a;
             border-bottom:2px solid var(--line); padding-bottom:6px; margin:34px 0 0; }
        .kind { font-size:11px; font-weight:600; padding:3px 8px; border-radius:9px;
                background:#eef2f7; color:#45566b; vertical-align:middle; text-transform:uppercase; }
        .kind-struct { background:#eaf5ea; color:#2f6b32; }
        .kind-interface { background:#fdf3e4; color:#8a5b1d; }
        .kind-enum { background:#f5e9f7; color:#6b3a7d; }
        .signature { background:var(--soft); border:1px solid var(--line); border-radius:6px;
                     padding:10px 14px; overflow-x:auto; }
        .documentation p { margin:10px 0 6px; }
        .documentation { margin:12px 0 0; }
        table.membership { width:100%; border-collapse:collapse; margin:12px 0 26px; table-layout:fixed; }
        th { text-align:left; border-bottom:1px solid var(--line); padding:8px 10px; color:#545454; font-weight:600; }
        td.cell { vertical-align:top; padding:10px; border-bottom:1px solid #f0f0f0; }
        td.signature { width:38%; }
        code { background:#f6f6f6; padding:1px 4px; border-radius:3px; }
        td.signature code { background:transparent; padding:0; word-break:break-all; }
        .docsummary code, .docparam code, .docLink { font-size:13px; }
        .docparam { color:#444; font-size:13px; }
        .docreturns, .docremarks { color:#444; font-size:13px; }
        .docsummary { font-size:14px; }
        a.docLink { color:var(--accent); text-decoration:none; }
        a.docLink:hover { text-decoration:underline; }
        .nodoc { color:var(--mute); font-style:italic; font-size:13px; }
        ul.types { list-style:none; margin:6px 0 26px; padding:0;
                   display:grid; grid-template-columns:repeat(auto-fill,minmax(230px,1fr)); gap:2px 18px; }
        ul.types a { color:var(--accent); text-decoration:none; font-size:14px; }
        ul.types a:hover { text-decoration:underline; }
        .backLink { margin-top:34px; }
        .backLink a { color:var(--accent); text-decoration:none; }
        pre.codeBlock { background:var(--soft); border:1px solid var(--line); padding:8px 10px; overflow-x:auto; }
        @media (max-width: 900px) {
          .sidebar { position:static; width:auto; height:auto; border-right:none; border-bottom:1px solid var(--line); }
          .main { margin-left:0; }
          table.membership { display:block; overflow-x:auto; }
          td.signature { width:auto; }
        }
        .crumb { color:var(--mute); font-size:13px; margin:0 0 12px; }
        .crumb a { color:var(--accent); text-decoration:none; }
        h1 { font-size:26px; margin:6px 0 10px; }
        h2 { font-size:17px; text-transform:uppercase; letter-spacing:.06em; color:#4a4a4a;
             border-bottom:2px solid var(--line); padding-bottom:6px; margin:34px 0 0; }
        .kind { font-size:11px; font-weight:600; padding:3px 8px; border-radius:9px;
                background:#eef2f7; color:#45566b; vertical-align:middle; text-transform:uppercase; }
        .kind-struct { background:#eaf5ea; color:#2f6b32; }
        .kind-interface { background:#fdf3e4; color:#8a5b1d; }
        .kind-enum { background:#f5e9f7; color:#6b3a7d; }
        .signature { background:var(--soft); border:1px solid var(--line); border-radius:6px;
                     padding:10px 14px; overflow-x:auto; }
        .documentation p { margin:10px 0 6px; }
        .documentation { margin:12px 0 0; }
        table.membership { width:100%; border-collapse:collapse; margin:12px 0 26px; table-layout:fixed; }
        th { text-align:left; border-bottom:1px solid var(--line); padding:8px 10px; color:#545454; font-weight:600; }
        td.cell { vertical-align:top; padding:10px; border-bottom:1px solid #f0f0f0; }
        td.signature { width:38%; }
        code { background:#f6f6f6; padding:1px 4px; border-radius:3px; }
        td.signature code { background:transparent; padding:0; word-break:break-all; }
        .docsummary code, .docparam code, .docLink { font-size:13px; }
        .docparam { color:#444; font-size:13px; }
        .docreturns, .docremarks { color:#444; font-size:13px; }
        .docsummary { font-size:14px; }
        a.docLink { color:var(--accent); text-decoration:none; }
        a.docLink:hover { text-decoration:underline; }
        .nodoc { color:var(--mute); font-style:italic; font-size:13px; }
        ul.types { list-style:none; margin:6px 0 26px; padding:0;
                   display:grid; grid-template-columns:repeat(auto-fill,minmax(230px,1fr)); gap:2px 18px; }
        ul.types a { color:var(--accent); text-decoration:none; font-size:14px; }
        ul.types a:hover { text-decoration:underline; }
        .backLink { margin-top:34px; }
        .backLink a { color:var(--accent); text-decoration:none; }
        pre.codeBlock { background:var(--soft); border:1px solid var(--line); padding:8px 10px; overflow-x:auto; }
        @media (max-width: 720px) {
          table.membership { display:block; overflow-x:auto; }
          td.signature { width:auto; }
        }
        """;
}

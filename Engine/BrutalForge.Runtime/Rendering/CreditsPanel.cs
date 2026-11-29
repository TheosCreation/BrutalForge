using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Library Credit.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.LibraryCredit.html">Open in Script Reference</seealso>.</remarks>
public sealed record LibraryCredit(string Name, string Role, string Url, string Scope, string Text);
/// <summary>Library Credits.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.LibraryCredits.html">Open in Script Reference</seealso>.</remarks>
public static class LibraryCredits
{
    public const string BrutalCopyright = "BRUTAL game development framework is Copyright (c) 2024 Ahwoo Limited.";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static LibraryCredit[]? loaded;
    public static IReadOnlyList<LibraryCredit> All => loaded ??= JsonSerializer.Deserialize<CreditFile[]>(RuntimeContent.Text("ThirdParty/Credits.json"), JsonOptions)!.Select(e => new LibraryCredit(e.Name, e.Role, e.Url, e.Scope, string.Join("\n\n", e.Files.Select(RuntimeContent.Text))))
        .Concat(EditorLibraries()).ToArray();
    private static IEnumerable<LibraryCredit> EditorLibraries()
    {
        return [new("ImGuizmo", "Scene and Workshop transform handles", "https://github.com/CedricGuillemet/ImGuizmo", "runtime", RuntimeContent.Text("ThirdParty/Editor/ImGuizmo.txt"))];
    }
    private sealed record CreditFile(string Name, string Role, string Url, string Scope, string[] Files);
}

/// <summary>Credits Panel.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.CreditsPanel.html">Open in Script Reference</seealso>.</remarks>
public sealed class CreditsPanel
{
    private int selected;
    private static bool PlayerUses(string name)
    {
        var assembly = name switch
        {
            "Jolt Physics" => "Brutal.Jolt",
            "meshoptimizer" => "Brutal.MeshOptimizer",
            _ => ""
        };
        return assembly.Length > 0 && (File.Exists(Path.Combine(AppContext.BaseDirectory, assembly + ".dll")) || AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == assembly));
    }
    public void Draw(bool editor)
    {
        ImGui.TextWrapped(U8.Get(LibraryCredits.BrutalCopyright));
        ImGui.Separator();
        var libraries = LibraryCredits.All.Where(c => editor || c.Scope == "runtime" || c.Scope == "game" && PlayerUses(c.Name)).ToArray();
        selected = Math.Clamp(selected, 0, libraries.Length - 1);
        if (ImGui.BeginChild("Libraries"u8, new float2(205, 0)))
        for (var i = 0; i < libraries.Length; i++)
        if (ImGui.Selectable(U8.Get(libraries[i].Name), selected == i))
            selected = i;
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("License"u8, new float2(0, 0)))
        {
            var library = libraries[selected];
            ImGui.Text(U8.Get(library.Name));
            ImGui.TextWrapped(U8.Get(library.Role));
            ImGui.TextWrapped(U8.Get(library.Url));
            if (ImGui.Button("Copy license and notices"u8))
                ImGui.SetClipboardText(U8.Get(library.Text));
            ImGui.Separator();
            ImGui.TextWrapped(U8.Get(library.Text));
        }
        ImGui.EndChild();
    }
}

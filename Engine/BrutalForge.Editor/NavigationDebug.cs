using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Navigation;
using BrutalForge.Runtime.Text;
using BrutalForge.Editor.Contracts;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Editor;

internal static class NavigationDebug
{
    internal readonly record struct Line(float3 From, float3 To, ImColor8 Color);
    internal static bool IsVolume(AssetNode component) => (string?)component.Property("type") is "OctNav.OctVolume" or "Engine.NavigationVolume";
    internal static readonly HashSet<string> Fields = new(StringComparer.Ordinal) {
        "showBounds","showOctreeGizmos","showEmptyLeavesGizmos","showHitGizmos","drawGraph","drawGizmosOnlyWhenSelected",
        "debugDepth","debugCellLimit","fadeEndDistance","enableDistanceFade","fadeStartDistance","showSurfaceObjectGizmos","drawGroundedGraph","selectionMode","currentNodeIndex","boundHandles","navigationCellSize",
        "bakeAir","bakeGround","agentRadius","agentHeight","maxSlope","stepHeight","groundCellSize","showNavMesh","showNavLinks"
    };
    internal readonly record struct Fill(float3 A, float3 B, float3 C, ImColor8 Color);
    internal static NavMeshBuildSettings GroundSettings(GameComponentData data)
    {
        static float Positive(float value, float fallback) => float.IsFinite(value) && value > 0 ? value : fallback;
        var cell = Positive(data.Number("groundCellSize", .3f), .3f);
        return new()
        {
            AgentRadius = Math.Max(0, data.Number("agentRadius", .5f)),
            AgentHeight = Positive(data.Number("agentHeight", 2), 2),
            MaxSlope = Math.Clamp(data.Number("maxSlope", 45), 0, 90),
            StepHeight = Math.Max(0, data.Number("stepHeight", .4f)),
            CellSize = cell,
            CellHeight = Math.Max(.05f, cell * .5f)
        };
    }
    internal static void Set(AssetNode component, string name, string kind, object value)
    {
        var field = component.Children().FirstOrDefault(node => (string?)node.Property("name") == name);
        if (field == null)
        {
            field = new("field", new AssetProperty("name", name), new AssetProperty("kind", kind));
            component.Add(field);
        }
        field.Value = value is IFormattable number ? number.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : value.ToString()!.ToLowerInvariant();
    }
    internal static bool Enabled(GameComponentData data) => data.Boolean("showBounds") || data.Boolean("showOctreeGizmos")
        || data.Boolean("showEmptyLeavesGizmos") || data.Boolean("showHitGizmos") || data.Boolean("drawGraph")
        || data.Boolean("showNavMesh") || data.Boolean("showNavLinks");
    internal static SpatialBounds? AuthoredBounds(AssetNode component)
    {
        try
        {
            var text = new GameComponentData(component).Text("bounds");
            if (text.Length == 0)
                return null;
            var values = GameAssetCatalog.Numbers(text, 6);
            if (values[3] < 0 || values[4] < 0 || values[5] < 0)
                return null;
            float3 center = new float3(values[0], values[1], values[2]);
            if ((bool?)component.Parent?.Child("transform")?.Property("native") != true)
                center.Z = -center.Z;
            return new(center, new(values[3], values[4], values[5]));
        }
        catch (Exception error) when (error is FormatException or InvalidDataException or OverflowException) { return null; }
    }
    internal static List<Line> Geometry(SpatialOctree? volume, AssetNode component, float3 eye) => Geometry(volume, null, null, component, eye, null);
    internal static List<Line> Geometry(SpatialOctree? volume, NavMeshNavigation? ground, IReadOnlyList<NavLink>? links, AssetNode component, float3 eye, List<Fill>? fills)
    {
        var lines = new List<Line>();
        var data = new GameComponentData(component);
        var groundRange = data.Number("fadeEndDistance", 200);
        if (!float.IsFinite(groundRange) || groundRange <= 0)
            groundRange = 200;
        if (ground != null && data.Boolean("showNavMesh"))
        {
            // Ground navmesh: translucent blue fill with a lighter outline, lifted off the surface.
            var budget = Math.Clamp(data.Integer("debugCellLimit", 1500), 1, 10000) * 4;
            float3 lift = new(0, .05f, 0);
            foreach (var polygon in ground.Polygons)
            {
                if (float3.DistanceSquared(float3.Clamp(eye, polygon.Min, polygon.Max), eye) > groundRange * groundRange)
                    continue;
                if (budget-- <= 0)
                    break;
                var v = polygon.Vertices;
                for (var i = 1; i + 1 < v.Length; i++)
                    fills?.Add(new(v[0] + lift, v[i] + lift, v[i + 1] + lift, new(40, 150, 255, 70)));
                for (int i = 0, j = v.Length - 1; i < v.Length; j = i++)
                    lines.Add(new(v[j] + lift, v[i] + lift, new(120, 200, 255, 150)));
            }
        }
        if (links != null && data.Boolean("showNavLinks"))
            foreach (var link in links)
                if (float3.DistanceSquared(link.Ground, eye) <= groundRange * groundRange)
                {
                    lines.Add(new(link.Ground, link.Air, new(255, 170, 40, 220)));
                    lines.Add(new(link.Air - new float3(.3f, 0, 0), link.Air + new float3(.3f, 0, 0), new(255, 170, 40, 220)));
                    lines.Add(new(link.Air - new float3(0, 0, .3f), link.Air + new float3(0, 0, .3f), new(255, 170, 40, 220)));
                }
        if (data.Boolean("showBounds") && (AuthoredBounds(component) ?? volume?.Bounds) is { } bounds)
            Box(bounds, new(255, 210, 60, 230));
        if (volume == null)
            return lines;
        var depth = Math.Clamp(data.Integer("debugDepth", 32), 0, 32);
        var limit = Math.Clamp(data.Integer("debugCellLimit", 1500), 1, 10000);
        var range = data.Number("fadeEndDistance", 200);
        if (!float.IsFinite(range) || range <= 0)
            range = 200;
        var octree = data.Boolean("showOctreeGizmos");
        var walkable = data.Boolean("showEmptyLeavesGizmos");
        var blocked = data.Boolean("showHitGizmos");
        var graph = data.Boolean("drawGraph");
        var count = 0;
        foreach (var node in volume.Nodes.Values)
        {
            if (node.Depth > depth || float3.DistanceSquared(node.Bounds.Closest(eye), eye) > range * range)
                continue;
            var show = octree && (node.Depth == depth || node.Leaf) || walkable && node.Walkable || blocked && node.Leaf && (node.Collision || node.Outside);
            if (show)
                Box(node.Bounds, node.Walkable ? new(70, 220, 130, 135) : node.Leaf ? new(255, 90, 80, 150) : new(90, 160, 255, 130));
            if (graph && node.Walkable)
            foreach (var face in node.Faces)
                if (node.Id < face && volume.Nodes.TryGetValue(face, out var other) && other.Walkable)
                    lines.Add(new(node.Bounds.Center, other.Bounds.Center, new(190, 130, 255, 180)));
            if ((show || graph && node.Walkable) && ++count >= limit)
                break;
        }
        return lines;
        void Box(SpatialBounds box, ImColor8 color)
        {
            float3 min = box.Min;
            float3 max = box.Max;
            float3 Corner(int bits) => new((bits & 1) == 0 ? min.X : max.X, (bits & 2) == 0 ? min.Y : max.Y, (bits & 4) == 0 ? min.Z : max.Z);
            for (var corner = 0; corner < 8; corner++)
            for (var axis = 0; axis < 3; axis++)
            if ((corner & (1 << axis)) == 0)
                lines.Add(new(Corner(corner), Corner(corner | (1 << axis)), color));
        }
    }
}

public sealed partial class EditorApp
{
    private Task? navigationBuild;
    private EditorDocument? navigationBuildDocument;
    private string navigationBuildRelative = "", navigationBuildMessage = "";

    private void BeginNavigationBuild(AssetNode component)
    {
        if (navigationBuild != null)
            return;
        if (viewport is not INavigationBakeSource source)
            throw new InvalidOperationException("This project's scene preview does not support navigation baking.");
        var bounds = NavigationDebug.AuthoredBounds(component) ?? throw new InvalidOperationException("Enter valid volume bounds before building navigation.");
        if (bounds.Size.X <= 0 || bounds.Size.Y <= 0 || bounds.Size.Z <= 0)
            throw new InvalidOperationException("Volume bounds must have a positive size.");
        var volumeData = new GameComponentData(component);
        var cell = volumeData.Number("navigationCellSize", 4);
        var bakeAir = volumeData.Boolean("bakeAir", true);
        var groundSettings = volumeData.Boolean("bakeGround", true) ? NavigationDebug.GroundSettings(volumeData) : null;
        if (!bakeAir && groundSettings == null)
            throw new InvalidOperationException("Enable Bake Air or Bake Ground before building navigation.");
        if (!float.IsFinite(cell) || cell <= 0)
            throw new InvalidOperationException("Minimum Cell Size must be positive.");
        var overlay = NavigationOverlayFor(component);
        var relative = (string?)document.Scene.Root.Property("navigation");
        if (string.IsNullOrWhiteSpace(relative))
            relative = overlay.Path.Length > 0 ? Path.GetRelativePath(project.AssetRoot, overlay.Path) : "Navigation/" + Path.GetFileNameWithoutExtension(document.Path) + "_editor.ocv";
        var path = Path.GetFullPath(Path.Combine(project.AssetRoot, relative));
        if (!path.StartsWith(Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetExtension(path), ".ocv", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Baked Data must be an .ocv file inside the project's asset folder.");
        var snapshot = document.Scene.Clone();
        navigationBuildDocument = document;
        navigationBuildRelative = Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/');
        navigationBuildMessage = bakeAir && groundSettings != null ? "Building navigation (octree and navmesh)..." : "Building navigation...";
        status = navigationBuildMessage;
        navigationBuild = Task.Run(() =>
        {
            var triangles = source.NavigationCollision(project, snapshot);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Air and ground bake at the same time from the same collision snapshot.
            NativeNavigationBaker.Bake(bounds.Min, bounds.Max, triangles, path, cell, ground: groundSettings, air: bakeAir);
        });
    }
    private void CompleteNavigationBuild()
    {
        if (navigationBuild?.IsCompleted != true)
            return;
        var task = navigationBuild;
        navigationBuild = null;
        try
        {
            task.GetAwaiter().GetResult();
            if (ReferenceEquals(document, navigationBuildDocument))
            {
                document.Change(() => document.Scene.Root.SetProperty("navigation", navigationBuildRelative));
                navigationOverlays.Clear();
            }
            status = navigationBuildMessage = "Built navigation: " + navigationBuildRelative + ". Save the scene to keep its assignment.";
        }
        catch (Exception error) { status = navigationBuildMessage = "Navigation build failed: " + error.Message; }
        navigationBuildDocument = null;
    }
    private sealed class NavigationOverlay
    {
        public AssetNode Component = null!;
        public SpatialOctree? Volume;
        public NavMeshNavigation? Ground;
        public NavigationWorld? World;
        public long GroundStamp = -1;
        public string GroundError = "";
        public List<NavigationDebug.Fill> Fills = [];
        public string Path = "", Error = "";
        public string Source = "";
        public SpatialBounds? Authored;
        public long Stamp, Length;
        public int MaxDepth, Walkable, Blocked;
        public float3 Eye = new(float.MaxValue);
        public int Revision = -1;
        public List<NavigationDebug.Line> Lines = [];
    }
    private readonly Dictionary<AssetNode, NavigationOverlay> navigationOverlays = [];
    private AssetNode? navigationDataRoot;
    private AssetNode? navigationOverlayRoot;
    private int navigationOverlayRevision = -1;
    private AssetNode[] navigationVolumes = [];
    private GameComponentData[] navigationVolumeData = [];
    private NavigationOverlay NavigationOverlayFor(AssetNode component)
    {
        if (navigationDataRoot != document.Scene.Root)
        {
            navigationOverlays.Clear();
            navigationDataRoot = document.Scene.Root;
        }
        if (!navigationOverlays.TryGetValue(component, out var overlay))
            navigationOverlays.Add(component, overlay = new()
            {
                Component = component
            });
        try
        {
            var relative = (string?)document.Scene.Root.Property("navigation");
            var source = string.IsNullOrWhiteSpace(relative) ? document.Scene.Name : "explicit/" + relative;
            string? path;
            SpatialOctree? loaded = null;
            var authored = NavigationDebug.AuthoredBounds(component);
            if (!string.IsNullOrWhiteSpace(relative))
            {
                path = Path.GetFullPath(Path.Combine(project.AssetRoot, relative));
                if (!path.StartsWith(Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Navigation data must stay inside the project's asset folder.");
            }
            else
            {
                var folder = Path.Combine(project.AssetRoot, "Navigation");
                path = null;
                if (overlay.Source == source && overlay.Authored == authored && overlay.Path.Length > 0)
                    path = overlay.Path;
                else if (Directory.Exists(folder))
                {
                    var files = Directory.EnumerateFiles(folder, document.Scene.Name + "_*.ocv").Order(StringComparer.Ordinal).ToArray();
                    if (files.Length == 1 || authored == null)
                        path = files.FirstOrDefault();
                    else
                    {
                        var closest = float.PositiveInfinity;
                        foreach (var candidate in files)
                        {
                            var volume = SpatialOctree.Load(candidate, true);
                            var difference = float3.DistanceSquared(volume.Bounds.Center, authored.Value.Center) + float3.DistanceSquared(volume.Bounds.Size, authored.Value.Size);
                            if (difference < closest)
                            {
                                closest = difference;
                                path = candidate;
                                loaded = volume;
                            }
                        }
                    }
                }
            }
            if (path == null && !string.IsNullOrWhiteSpace(relative))
                path = Path.GetFullPath(Path.Combine(project.AssetRoot, relative));
            if (path != null && !File.Exists(path))
            {
                overlay.Volume = null;
                overlay.Path = path;
                overlay.Error = "No baked octree; ground navmesh only.";
                LoadNavigationGround(overlay, path);
                return overlay;
            }
            if (path == null)
            {
                overlay.Volume = null;
                overlay.Ground = null;
                overlay.World = null;
                overlay.Path = "";
                overlay.Error = "No baked .ocv data found for this scene.";
                return overlay;
            }
            var file = new FileInfo(path);
            if (overlay.Path != path || overlay.Stamp != file.LastWriteTimeUtc.Ticks || overlay.Length != file.Length)
            {
                var volume = loaded ?? SpatialOctree.Load(path, reverseZCoordinates: true);
                overlay.Volume = volume;
                overlay.Path = path;
                overlay.Stamp = file.LastWriteTimeUtc.Ticks;
                overlay.Length = file.Length;
                overlay.MaxDepth = volume.Nodes.Values.Max(node => node.Depth);
                overlay.Walkable = volume.EmptyLeaves.Length;
                overlay.Blocked = volume.Nodes.Values.Count(node => node.Leaf && (node.Collision || node.Outside));
                overlay.Revision = -1;
                overlay.World = null;
            }
            overlay.Source = source;
            overlay.Authored = authored;
            overlay.Error = "";
            LoadNavigationGround(overlay, path);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { overlay.Volume = null; overlay.Source = ""; overlay.Error = error.Message; }
        return overlay;
    }
    private static void LoadNavigationGround(NavigationOverlay overlay, string airPath)
    {
        var mesh = NavigationWorld.GroundPathFor(airPath);
        try
        {
            var file = new FileInfo(mesh);
            if (!file.Exists)
            {
                if (overlay.Ground != null)
                    overlay.Revision = -1;
                overlay.Ground = null;
                overlay.World = null;
                overlay.GroundStamp = -1;
                overlay.GroundError = "No baked navmesh.";
                return;
            }
            var stamp = file.LastWriteTimeUtc.Ticks ^ file.Length;
            if (stamp != overlay.GroundStamp)
            {
                overlay.Ground = NavMeshNavigation.Load(mesh);
                overlay.GroundStamp = stamp;
                overlay.World = null;
                overlay.Revision = -1;
            }
            overlay.GroundError = "";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            overlay.Ground = null;
            overlay.World = null;
            overlay.GroundStamp = -1;
            overlay.GroundError = error.Message;
        }
    }
    private static IReadOnlyList<NavLink>? NavigationLinks(NavigationOverlay overlay, GameComponentData data)
    {
        if (!data.Boolean("showNavLinks") || overlay.Ground == null || overlay.Volume == null)
            return null;
        if (overlay.World == null)
        {
            overlay.World = new NavigationWorld();
            overlay.World.Set(new AiOctreeNavigation([overlay.Volume]), [overlay.Volume], overlay.Ground);
        }
        return overlay.World.Links;
    }
    private void NavigationVolumeInspector(AssetNode component)
    {
        var overlay = NavigationOverlayFor(component);
        var relative = overlay.Path.Length > 0 ? Path.GetRelativePath(project.AssetRoot, overlay.Path).Replace('\\', '/') : "";
        Input("navigation-file", "Baked Data", (string?)document.Scene.Root.Property("navigation") ?? relative,
            value => document.Scene.Root.SetProperty("navigation", string.IsNullOrWhiteSpace(value) ? null : value));
        var cellSize = new GameComponentData(component).Number("navigationCellSize", 4);
        FieldLabel("Minimum Cell Size");
        if (ImGui.DragFloat("##nav-cell-size"u8, ref cellSize, .25f, .25f, 128, flags: ImGuiSliderFlags.AlwaysClamp))
            document.Change(() => NavigationDebug.Set(component, "navigationCellSize", "Float", cellSize));
        // Rect tool (T) on the volume's object resizes these bounds in the Scene view.
        ImGui.BeginDisabled(play != null || navigationBuild != null);
        var editing = NavigationBoundsTarget(component.Parent) == component && transformTool == 1024;
        if (ImGui.Button(editing ? "Done Editing Bounds"u8 : "Edit Bounds (T)"u8))
        {
            if (editing) { navigationGizmoOwnerId = null; transformTool = 7; }
            else ActivateNavigationGizmo(component);
        }
        ImGui.SameLine();
        if (ImGui.Button("Auto Size"u8)) Try(() => AutoSizeNavigationBounds(component));
        ImGui.EndDisabled();
        ImGui.SeparatorText("Bake"u8);
        NavigationToggle(component, "bakeAir", "Bake Air (Octree)", true);
        NavigationToggle(component, "bakeGround", "Bake Ground (NavMesh)", true);
        if (new GameComponentData(component).Boolean("bakeGround", true))
        {
            var ground = NavigationDebug.GroundSettings(new GameComponentData(component));
            GroundFloat("agentRadius", "Agent Radius", ground.AgentRadius, .05f, 0, 50);
            GroundFloat("agentHeight", "Agent Height", ground.AgentHeight, .05f, .1f, 100);
            GroundFloat("maxSlope", "Max Slope", ground.MaxSlope, .5f, 0, 90);
            GroundFloat("stepHeight", "Step Height", ground.StepHeight, .02f, 0, 20);
            GroundFloat("groundCellSize", "Ground Cell Size", ground.CellSize, .01f, .05f, 8);
        }
        NavigationBuildButton(component);
        if (navigationBuildMessage.Length > 0)
            ImGui.TextWrapped(U8.Get(navigationBuildMessage));
        if (overlay.Volume is { } volume)
        {
            ImGui.TextWrapped(U8.Get($"{volume.Nodes.Count:N0} nodes | {overlay.Walkable:N0} walkable | {overlay.Blocked:N0} blocked | depth {overlay.MaxDepth}"));
            ImGui.TextWrapped(U8.Get($"Baked center: {volume.Bounds.Center}  Size: {volume.Bounds.Size}"));
        }
        else
            ImGui.TextWrapped(U8.Get(overlay.Error));
        if (overlay.Ground is { } groundMesh)
            ImGui.TextWrapped(U8.Get($"NavMesh: {groundMesh.Polygons.Length:N0} polygons | agent radius {groundMesh.Settings.AgentRadius:0.##} height {groundMesh.Settings.AgentHeight:0.##}"));
        else if (overlay.GroundError.Length > 0)
            ImGui.TextWrapped(U8.Get(overlay.GroundError));
        ImGui.SeparatorText("Navigation Debug"u8);
        Toggle("showBounds", "Show Bounds");
        Toggle("showOctreeGizmos", "Show Octree");
        Toggle("showEmptyLeavesGizmos", "Walkable Cells");
        Toggle("showHitGizmos", "Blocked Cells");
        Toggle("drawGraph", "Connections");
        Toggle("showNavMesh", "NavMesh");
        Toggle("showNavLinks", "Ground/Air Links");
        Toggle("drawGizmosOnlyWhenSelected", "Only When Selected");
        var data = new GameComponentData(component);
        var depth = Math.Clamp(data.Integer("debugDepth", overlay.Volume == null ? 14 : overlay.MaxDepth), 0, overlay.Volume == null ? 14 : overlay.MaxDepth);
        FieldLabel("Octree Depth");
        if (ImGui.SliderInt("##nav-depth"u8, ref depth, 0, overlay.Volume == null ? 14 : overlay.MaxDepth))
            Write("debugDepth", "Integer", depth);
        var limit = data.Integer("debugCellLimit", 1500);
        FieldLabel("Cell Limit");
        if (ImGui.DragInt("##nav-limit"u8, ref limit, 50, 1, 10000, flags: ImGuiSliderFlags.AlwaysClamp))
            Write("debugCellLimit", "Integer", limit);
        var range = data.Number("fadeEndDistance", 200);
        FieldLabel("Draw Distance");
        if (ImGui.DragFloat("##nav-distance"u8, ref range, 5, 1, 10000, flags: ImGuiSliderFlags.AlwaysClamp))
            Write("fadeEndDistance", "Float", range);
        ImGui.TextDisabled("Bounds: yellow | Walkable: green | Blocked: red | NavMesh: blue | Links: orange"u8);
        ImGui.TextDisabled("Increase depth to inspect smaller cells."u8);
        void Toggle(string name, string label) => NavigationDebugToggle(component, name, label);
        void Write(string name, string kind, object value) => document.Change(() => NavigationDebug.Set(component, name, kind, value));
        void GroundFloat(string name, string label, float value, float speed, float min, float max)
        {
            FieldLabel(label);
            if (ImGui.DragFloat(U8.Get("##nav-" + name), ref value, speed, min, max, flags: ImGuiSliderFlags.AlwaysClamp))
                document.Change(() => NavigationDebug.Set(component, name, "Float", value));
        }
    }
    private void NavigationDebugToggle(AssetNode component, string name, string label) => NavigationToggle(component, name, label, false);
    private void NavigationToggle(AssetNode component, string name, string label, bool fallback)
    {
        var value = new GameComponentData(component).Boolean(name, fallback);
        if (ImGui.Checkbox(U8.Get(label), ref value))
            document.Change(() => NavigationDebug.Set(component, name, "Boolean", value));
    }
    private void NavigationBuildButton(AssetNode component)
    {
        ImGui.BeginDisabled(navigationBuild != null || play != null || prefabMode);
        if (ImGui.Button("Build Navigation"u8))
            Try(() => BeginNavigationBuild(component));
        ImGui.EndDisabled();
    }
    private void DrawNavigationDebug(float2 origin, float2 size)
    {
        if (navigationDataRoot != document.Scene.Root)
        {
            navigationOverlays.Clear();
            navigationDataRoot = document.Scene.Root;
        }
        if (navigationOverlayRoot != document.Scene.Root || navigationOverlayRevision != document.Revision)
        {
            navigationOverlayRoot = document.Scene.Root;
            navigationOverlayRevision = document.Revision;
            navigationVolumes = document.Scene.Root.Descendants("component").Where(NavigationDebug.IsVolume).ToArray();
            navigationVolumeData = navigationVolumes.Select(component => new GameComponentData(component)).ToArray();
            foreach (var stale in navigationOverlays.Keys.Where(component => !navigationVolumes.Contains(component)).ToArray())
                navigationOverlays.Remove(stale);
        }
        if (navigationVolumes.Length == 0)
            return;
        var viewProjection = float4x4.CreateLookAt(camera.Eye, camera.Eye + camera.Forward, camera.Up)
            * camera.Projection(size.X / Math.Max(1,size.Y));
        var draw = ImGui.GetWindowDrawList();
        for (var index = 0; index < navigationVolumes.Length; index++)
        {
            var component = navigationVolumes[index];
            var data = navigationVolumeData[index];
            if (!NavigationDebug.Enabled(data) || data.Boolean("drawGizmosOnlyWhenSelected") && (string?)component.Parent?.Property("id") != (play == null ? selected : runtimeSelected))
                continue;
            var overlay = NavigationOverlayFor(component);
            if (overlay.Revision != document.Revision || float3.DistanceSquared(overlay.Eye, camera.Eye) > 1)
            {
                overlay.Fills.Clear();
                overlay.Lines = NavigationDebug.Geometry(overlay.Volume, overlay.Ground, NavigationLinks(overlay, data), component, camera.Eye, overlay.Fills);
                overlay.Eye = camera.Eye;
                overlay.Revision = document.Revision;
            }
            foreach (var fill in overlay.Fills)
            {
                float4 a = float4.Transform(new float4(fill.A, 1), viewProjection);
                float4 b = float4.Transform(new float4(fill.B, 1), viewProjection);
                float4 c = float4.Transform(new float4(fill.C, 1), viewProjection);
                if (a.W <= .001f || b.W <= .001f || c.W <= .001f)
                    continue;
                float2 Screen(float4 p) => origin + new float2((p.X / p.W + 1) * size.X * .5f, (1 - p.Y / p.W) * size.Y * .5f);
                draw.AddTriangleFilled(Screen(a), Screen(b), Screen(c), fill.Color);
            }
            foreach (var line in overlay.Lines)
            {
                float4 a = float4.Transform(new float4(line.From, 1), viewProjection);
                float4 b = float4.Transform(new float4(line.To, 1), viewProjection);
                const float near = .001f;
                if (a.W <= near && b.W <= near)
                    continue;
                if (a.W <= near)
                    a = float4.Lerp(a, b, (near - a.W) / (b.W - a.W));
                if (b.W <= near)
                    b = float4.Lerp(b, a, (near - b.W) / (a.W - b.W));
                draw.AddLine(origin + new float2((a.X / a.W + 1) * size.X * .5f, (1 - a.Y / a.W) * size.Y * .5f),
                    origin + new float2((b.X / b.W + 1) * size.X * .5f, (1 - b.Y / b.W) * size.Y * .5f), line.Color, 1);
            }
        }
    }
}

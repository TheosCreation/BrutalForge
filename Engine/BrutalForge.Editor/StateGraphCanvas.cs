using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

internal sealed record StateGraphNode(string Id, string Title, string Subtitle, float2 Position, bool Entry = false, bool Active = false);
internal sealed record StateGraphEdge(string Id, string Source, string Destination, string Label, bool Active = false, bool Alternate = false);

internal sealed class StateGraphCanvas
{
    private string? draggingNode;
    internal float2 Pan = new(40, 40);
    internal string? SelectedNode, SelectedEdge, LinkSource;

    internal void Draw(float2 available, StateGraphNode[] nodes, StateGraphEdge[] edges, float2 nodeSize, string footer,
        Action<string, float2>? moveNode = null, Action<string, string>? connect = null)
    {
        var origin = ImGui.GetCursorScreenPos();
        var io = ImGui.GetIO();
        var draw = ImGui.GetWindowDrawList();
        available = float2.Max(available, new float2(1));
        if (ImGui.IsWindowHovered() && ImGui.IsMouseDragging(ImGuiMouseButton.Middle))
            Pan += io.MouseDelta;
        var positions = nodes.ToDictionary(node => node.Id, node => origin + Pan + node.Position, StringComparer.Ordinal);
        float2 Output(string id) => positions[id] + new float2(nodeSize.X, nodeSize.Y * .5f);
        float2 Input(string id) => positions[id] + new float2(0, nodeSize.Y * .5f);
        var edgeLines = new List<(StateGraphEdge Edge, float2 Start, float2 End)>();

        draw.AddRectFilled(origin, origin + available, new ImColor8(24, 27, 33));
        for (var x = Pan.X % 32; x < available.X; x += 32)
            draw.AddLine(origin + new float2(x, 0), origin + new float2(x, available.Y), new ImColor8(37, 41, 48));
        for (var y = Pan.Y % 32; y < available.Y; y += 32)
            draw.AddLine(origin + new float2(0, y), origin + new float2(available.X, y), new ImColor8(37, 41, 48));
        foreach (var edge in edges)
        {
            if (!positions.ContainsKey(edge.Source) || !positions.ContainsKey(edge.Destination))
                continue;
            var start = Output(edge.Source);
            var end = Input(edge.Destination);
            var color = edge.Alternate ? new ImColor8(190, 135, 215) : edge.Active ? new ImColor8(80, 230, 140) : new ImColor8(135, 150, 175);
            var thickness = edge.Id == SelectedEdge ? 3f : 2f;
            edgeLines.Add((edge, start, end));
            draw.AddLine(start, end, color, thickness);
            var direction = end - start;
            var length = direction.Length();
            if (length > 1)
            {
                direction /= length;
                var normal = new float2(-direction.Y, direction.X);
                draw.AddTriangleFilled(end, end - direction * 12 + normal * 5, end - direction * 12 - normal * 5, color);
            }
            if (edge.Label.Length > 0)
                draw.AddText((start + end) * .5f + new float2(4, -16), color, U8.Get(edge.Label));
        }

        if (LinkSource is { } source && positions.ContainsKey(source))
            draw.AddLine(Output(source), io.MousePos, new ImColor8(255, 205, 95), 2);

        foreach (var node in nodes)
        {
            var position = positions[node.Id];
            var bounds = position + nodeSize;
            var fill = node.Active ? new ImColor8(39, 87, 62) : node.Id == SelectedNode ? new ImColor8(53, 75, 109)
                : node.Entry ? new ImColor8(135, 94, 30) : new ImColor8(45, 49, 60);
            draw.AddRectFilled(position, bounds, fill, 5);
            draw.AddRect(position, bounds, node.Id == SelectedNode ? new ImColor8(255, 205, 95) : new ImColor8(100, 110, 130), 5);
            draw.PushClipRect(position, bounds, true);
            draw.AddText(position + new float2(12, 10), new ImColor8(245, 245, 250), U8.Get(node.Title));
            draw.AddText(position + new float2(12, Math.Max(34, nodeSize.Y * .55f)), new ImColor8(170, 185, 205), U8.Get(node.Subtitle));
            draw.PopClipRect();
            draw.AddCircleFilled(Output(node.Id), 6, new ImColor8(255, 205, 95));
            draw.AddCircleFilled(Input(node.Id), 6, new ImColor8(115, 190, 255));
        }

        if (ImGui.IsWindowHovered())
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                var mouse = io.MousePos;
                var outputNode = nodes.FirstOrDefault(node => float2.DistanceSquared(mouse, Output(node.Id)) <= 15 * 15);
                if (outputNode != null)
                {
                    LinkSource = outputNode.Id;
                    SelectedNode = outputNode.Id;
                    SelectedEdge = null;
                    draggingNode = null;
                }
                else
                {
                    var node = nodes.LastOrDefault(candidate => Contains(positions[candidate.Id], nodeSize, mouse));
                    if (node != null)
                    {
                        SelectedNode = node.Id;
                        SelectedEdge = null;
                        draggingNode = node.Id;
                    }
                    else
                    {
                        var edge = edgeLines.LastOrDefault(line => DistanceToSegment(mouse, line.Start, line.End) <= 9);
                        if (edge.Edge != null)
                        {
                            SelectedEdge = edge.Edge.Id;
                            SelectedNode = edge.Edge.Source;
                        }
                        else
                        {
                            SelectedEdge = null;
                            SelectedNode = null;
                            draggingNode = null;
                        }
                    }
                }
            }
            if (draggingNode is { } dragged && io.MouseDown[0] && ImGui.IsMouseDragging(ImGuiMouseButton.Left) && moveNode != null)
                moveNode(dragged, NodePosition(nodes, dragged) + io.MouseDelta);
            if (LinkSource is { } link && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                var target = nodes.LastOrDefault(node => float2.DistanceSquared(io.MousePos, Input(node.Id)) <= 15 * 15);
                if (target != null)
                    connect?.Invoke(link, target.Id);
                LinkSource = null;
            }
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
                draggingNode = null;
            if (ImGui.IsKeyPressed(ImGuiKey.Escape))
            {
                LinkSource = null;
                draggingNode = null;
            }
        }

        if (footer.Length > 0)
            draw.AddText(origin + new float2(8, Math.Max(0, available.Y - 20)), new ImColor8(145, 155, 170), U8.Get(footer));
        ImGui.SetCursorScreenPos(origin + available);
        ImGui.Dummy(new float2(1));
    }

    private static float2 NodePosition(StateGraphNode[] nodes, string id) => nodes.First(node => node.Id == id).Position;
    private static bool Contains(float2 origin, float2 size, float2 point)
        => point.X >= origin.X && point.Y >= origin.Y && point.X <= origin.X + size.X && point.Y <= origin.Y + size.Y;
    private static float DistanceToSegment(float2 point, float2 start, float2 end)
    {
        var delta = end - start;
        var length = delta.LengthSquared();
        var t = length <= 1e-6f ? 0 : Math.Clamp(float2.Dot(point - start, delta) / length, 0, 1);
        return float2.Distance(point, start + delta * t);
    }
}

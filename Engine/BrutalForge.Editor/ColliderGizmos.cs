using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

public readonly record struct ColliderGizmoValues(float3 Center, float3 Size, float Radius, float Height, int Axis);

public static class ColliderGizmos
{
    // Packed ImGui IM_COL32 layout: low byte R, then G, then B (alpha 0; the gizmo adds its own anchor alpha).
    public static uint Rgb(byte r, byte g, byte b) => (uint)((b << 16) | (g << 8) | r);
    public static readonly uint ColliderGreen = Rgb(0x2E, 0xCC, 0x40);
    public static readonly uint ProbeVolumeWhite = Rgb(0xFF, 0xFF, 0xFF);

    public static bool Supported(AssetNode collider) => (string?)collider.Property("type") is "BoxCollider" or "SphereCollider" or "CapsuleCollider";

    public static ColliderGizmoValues Read(AssetNode collider)
    {
        var type = (string?)collider.Property("type");
        var radius = Math.Max(.0005f, (float?)collider.Property("radius") ?? .5f);
        var height = Math.Max(radius * 2, (float?)collider.Property("height") ?? 2);
        return new(SceneDocument.Vector((string?)collider.Property("center"), float3.Zero),
            type == "BoxCollider" ? float3.Max(SceneDocument.Vector((string?)collider.Property("size"), float3.One), new(.001f)) : float3.Zero,
            radius, height, Math.Clamp((int?)collider.Property("axis") ?? 1, 0, 2));
    }

    public static (float3 Min, float3 Max) Bounds(string type, ColliderGizmoValues values)
    {
        float3 half = type == "BoxCollider" ? values.Size * .5f : new(values.Radius);
        if (type == "CapsuleCollider")
            half[values.Axis] = values.Height * .5f;
        return (values.Center - half, values.Center + half);
    }

    public static float4x4 World(AssetNode owner, AssetNode collider, float4x4 reflection)
    {
        var world = (bool?)owner.Child("transform")?.Property("native") != true ? (string?)collider.Property("world") : null;
        // Collider centers/vertices remain in the imported local basis. Reflect the resulting world position once.
        return world == null ? (bool?)owner.Child("transform")?.Property("native") == true
            ? SceneDocument.World(owner) : SceneDocument.World(owner) * reflection
            : GameAssetCatalog.Matrix(world) * reflection;
    }

    public static (float2 A, float2 B)[] Outline(AssetNode owner, AssetNode collider, float4x4 reflect,
        float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        if ((string?)collider.Property("type") != "BoxCollider") return [];
        var bounds = Bounds("BoxCollider", Read(collider));
        var matrix = World(owner,collider,reflect) * view * projection;
        var corners = new float4[8];
        for(var i=0;i<8;i++) corners[i]=float4.Transform(new float4(new float3(
            (i&1)==0?bounds.Min.X:bounds.Max.X,(i&2)==0?bounds.Min.Y:bounds.Max.Y,(i&4)==0?bounds.Min.Z:bounds.Max.Z),1),matrix);
        var lines = new List<(float2,float2)>();
        for(var i=0;i<8;i++) for(var axis=0;axis<3;axis++)
        {
            if((i&(1<<axis))!=0)continue;
            var a=corners[i];var b=corners[i|(1<<axis)];
            if(!Clip(ref a,ref b,a.W-.001f,b.W-.001f) || !Clip(ref a,ref b,a.Z+a.W,b.Z+b.W)
                || !Clip(ref a,ref b,a.W-a.Z,b.W-b.Z))continue;
            lines.Add((Screen(a),Screen(b)));
        }
        return lines.ToArray();
        float2 Screen(float4 p) => origin+new float2((p.X/p.W+1)*size.X*.5f,(1-p.Y/p.W)*size.Y*.5f);
        static bool Clip(ref float4 a,ref float4 b,float da,float db)
        {
            if(da<0 && db<0)return false;
            if(da<0)a=a+(b-a)*(da/(da-db));
            else if(db<0)b=a+(b-a)*(da/(da-db));
            return true;
        }
    }

    public static ColliderGizmoValues Resize(string type, ColliderGizmoValues values, float4x4 delta)
    {
        float3 scale = new(
            float3.TransformNormal(float3.UnitX, delta).Length(),
            float3.TransformNormal(float3.UnitY, delta).Length(),
            float3.TransformNormal(float3.UnitZ, delta).Length());
        scale = float3.Max(scale, new(.0001f));
        var center = float3.Transform(values.Center, delta);
        if (type == "BoxCollider")
            return values with
            {
                Center = center,
                Size = float3.Max(values.Size * scale, new(.001f))
            };
        if (type == "SphereCollider")
        {
            var uniform = DominantScale(scale);
            return values with
            {
                Center = center,
                Radius = Math.Max(.0005f, values.Radius * uniform)
            };
        }
        var radialA = (values.Axis + 1) % 3;
        var radialB = (values.Axis + 2) % 3;
        var radial = Math.Abs(scale[radialA] - 1) >= Math.Abs(scale[radialB] - 1) ? scale[radialA] : scale[radialB];
        var radius = Math.Max(.0005f, values.Radius * radial);
        var height = Math.Max(radius * 2, values.Height * scale[values.Axis]);
        return values with
        {
            Center = center,
            Radius = radius,
            Height = height
        };
    }

    public static void Write(AssetNode collider, string type, ColliderGizmoValues values)
    {
        collider.SetProperty("center", SceneDocument.Text(values.Center));
        if (type == "BoxCollider")
            collider.SetProperty("size", SceneDocument.Text(values.Size));
        else
            collider.SetProperty("radius", FormattableString.Invariant($"{values.Radius:R}"));
        if (type == "CapsuleCollider")
            collider.SetProperty("height", FormattableString.Invariant($"{values.Height:R}"));
    }

    private static float DominantScale(float3 scale)
    {
        var axis = 0;
        if (Math.Abs(scale.Y - 1) > Math.Abs(scale.X - 1))
            axis = 1;
        if (Math.Abs(scale.Z - 1) > Math.Abs(scale[axis] - 1))
            axis = 2;
        return scale[axis];
    }
}

public sealed partial class EditorApp
{
    private string? colliderGizmoOwnerId;
    private int colliderGizmoIndex = -1;
    private bool colliderGizmoDragging;
    private ColliderGizmoValues? colliderGizmoStart;

    private void ActivateColliderGizmo(AssetNode collider)
    {
        var owner = collider.AncestorsAndSelf("entity").FirstOrDefault();
        if (owner?.Property("id") is not { } id)
            return;
        colliderGizmoOwnerId = id.Value;
        colliderGizmoIndex = owner.Children("collider").TakeWhile(candidate => !ReferenceEquals(candidate, collider)).Count();
        colliderGizmoStart = null;
        transformTool = 1024;
    }

    private AssetNode? ActiveColliderGizmo(AssetNode? owner)
    {
        if (owner == null || colliderGizmoOwnerId != (string?)owner.Property("id") || colliderGizmoIndex < 0)
            return null;
        return owner.Children("collider").ElementAtOrDefault(colliderGizmoIndex) is { } collider && ColliderGizmos.Supported(collider) ? collider : null;
    }

    private void ChangeCollider(AssetNode collider, Action edit, bool? gestureOverride = null)
    {
        var owner = collider.AncestorsAndSelf("entity").FirstOrDefault();
        Change(edit, gestureOverride);
        if (owner != null && !uiMode && viewport?.PreviewAuthoredColliders(owner) == true)
            viewportDirty = viewportDirtyBeforeChange;
    }

    private void DrawColliderOutlines(AssetNode selected, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        var draw=ImGui.GetWindowDrawList();
        draw.PushClipRect(origin,origin+size,true);
        foreach(var owner in selected.DescendantsAndSelf("entity").Where(e=>e.AncestorsAndSelf("entity").All(a=>(bool?)a.Property("active")!=false)))
        foreach(var collider in owner.Children("collider").Where(c=>(bool?)c.Property("enabled")!=false))
        foreach(var line in ColliderGizmos.Outline(owner,collider,
            (bool?)owner.Child("transform")?.Property("native") == true ? float4x4.Identity
                : document.Scene.Root.Name is "level" or "prefab" ? float4x4.CreateScale(1, 1, -1) : reflect,
            view,projection,origin,size))
            draw.AddLine(line.A,line.B,new ImColor8(46,204,64),1f);
        draw.PopClipRect();
    }

    private bool DrawColliderGizmo(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        var collider = ActiveColliderGizmo(owner);
        if (collider == null || play != null || transformTool != 1024)
            return false;
        var type = (string)collider.Property("type")!;
        if (!colliderGizmoDragging && !SceneGizmo.bf_gizmo_using())
            colliderGizmoStart = ColliderGizmos.Read(collider);
        var values = colliderGizmoStart ?? ColliderGizmos.Read(collider);
        var bounds = ColliderGizmos.Bounds(type, values);
        var original = ColliderGizmos.World(owner, collider, reflect);
        var model = original;
        var localScale = new float3(
            new float3(original.M11, original.M12, original.M13).Length(),
            new float3(original.M21, original.M22, original.M23).Length(),
            new float3(original.M31, original.M32, original.M33).Length());
        var snap = new float3(moveSnapStep / Math.Max(.0001f, localScale.X), moveSnapStep / Math.Max(.0001f, localScale.Y), moveSnapStep / Math.Max(.0001f, localScale.Z));
        var changed = SceneGizmo.DrawBounds(origin, size, view, projection, ref model, bounds.Min, bounds.Max, SceneTransformTools.SnapEnabled(moveSnap, ImGui.GetIO().KeyShift), snap, type == "BoxCollider" ? ColliderGizmos.ColliderGreen : 0x00AAAAAAu);
        if (SceneGizmo.bf_gizmo_using())
            colliderGizmoDragging = true;
        if (changed && float4x4.Invert(original, out var inverse))
        {
            var resized = ColliderGizmos.Resize(type, values, model * inverse);
            ChangeCollider(collider, () => ColliderGizmos.Write(collider, type, resized), true);
        }
        if (colliderGizmoDragging && !SceneGizmo.bf_gizmo_using())
        {
            colliderGizmoDragging = false;
            colliderGizmoStart = null;
            document.EndGesture();
        }
        return true;
    }
}

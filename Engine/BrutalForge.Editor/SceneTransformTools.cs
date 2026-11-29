using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

public static class SceneTransformTools
{
    public static AssetNode[] Roots(IEnumerable<AssetNode> selection)
    {
        var nodes=selection.Where(n=>n.Name=="entity" && n.Child("transform")!=null).ToHashSet();
        return nodes.Where(n=>!n.Ancestors("entity").Any(nodes.Contains)).ToArray();
    }
    public static float3 Pivot(IEnumerable<AssetNode> nodes)
    {
        var positions=nodes.Select(n=>SceneDocument.World(n).Translation).ToArray();
        return positions.Length==0?float3.Zero:positions.Aggregate(float3.Zero,(a,b)=>a+b)/positions.Length;
    }
    public static (AssetNode Node,float3 Position,floatQuat Rotation,float3 Scale)[] Transform(AssetNode[] nodes,float4x4 delta)
    {
        var result=new List<(AssetNode,float3,floatQuat,float3)>();
        foreach(var node in nodes)
        {
            var parent=node.Parent?.Name=="entity"?SceneDocument.World(node.Parent):float4x4.Identity;
            if(!float4x4.Invert(parent,out var inverse) || !float4x4.Decompose(SceneDocument.World(node)*delta*inverse,out var scale,out var rotation,out var position))
                throw new InvalidOperationException("Cannot transform selection with a singular parent transform.");
            result.Add((node,position,rotation,scale));
        }
        return result.ToArray();
    }
    public static bool SnapEnabled(bool snap,bool shift)=>snap&&!shift;
}

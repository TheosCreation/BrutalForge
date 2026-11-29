using System.Globalization;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Assets;

public enum VertexOcclusionStyle { Blocky, Smooth, Off }

/// <summary>Shared material controls for geometry-based vertex occlusion.</summary>
public sealed record VertexOcclusionSettings
{
    public VertexOcclusionStyle Style { get; init; } = VertexOcclusionStyle.Blocky;
    public float Strength { get; init; } = .65f;
    public float Radius { get; init; } = .12f;
    public float CellSize { get; init; } = .2f;
    public float Contrast { get; init; } = 1.25f;
    public int Levels { get; init; } = 4;
    public float3 Tint { get; init; } = new(.25f);

    public static VertexOcclusionSettings Read(AssetNode material)
    {
        string? Text(string name)=>material.Children("property").FirstOrDefault(p=>(string?)p.Property("name")==name)?.Value;
        float Number(string name,float fallback)=>float.TryParse(Text(name),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)&&float.IsFinite(value)?value:fallback;
        var tint=GameAssetCatalog.Numbers(Text("_AOTint")??".25 .25 .25 1",4);
        return new()
        {
            Style=Enum.TryParse<VertexOcclusionStyle>(Text("_AOStyle"),true,out var style)?style:VertexOcclusionStyle.Blocky,
            Strength=Math.Clamp(Number("_AOStrength",.65f),0,1),Radius=Math.Clamp(Number("_AORadius",.12f),.02f,3),
            CellSize=Math.Clamp(Number("_AOCellSize",.2f),.05f,2),Contrast=Math.Clamp(Number("_AOContrast",1.25f),.1f,4),
            Levels=Math.Clamp((int)Number("_AOLevels",4),2,16),Tint=float3.Min(float3.One,float3.Max(float3.Zero,new(tint[0],tint[1],tint[2])))
        };
    }
    public static AssetNode CreateMaterial()
    {
        var material=new AssetNode("material",new AssetProperty("shader","Native/Retro"));
        Add("_Color","Color","1 1 1 1");Add("_EmissionColor","Color","0 0 0 1");
        Add("_PrimitiveSurface","string","Plain","Plain|Carpet|Wallpaper|Ceiling|Wood");
        Add("_AOStyle","string","Blocky","Blocky|Smooth|Off");
        Add("_AOStrength","float","0.65");Add("_AORadius","float","0.12");Add("_AOCellSize","float","0.2");
        Add("_AOContrast","float","1.25");Add("_AOLevels","int","4");Add("_AOTint","Color",".25 .25 .25 1");
        return material;
        void Add(string name,string type,string value,string? options=null)
        {
            var property=new AssetNode("property",new AssetProperty("name",name),new AssetProperty("type",type),value);
            if(options!=null) property.SetProperty("options",options);
            material.Add(property);
        }
    }
}

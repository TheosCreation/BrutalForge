using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Depth-tested world-space numeric text, rendered as an emissive segment display.</summary>
public sealed class SevenSegmentDisplay : ComponentDocument
{
    [JsonSerialization] public string Text = "0";
    [JsonSerialization] public float Height = .2f;
    [JsonSerialization] public Color Color = new(1, .25f, .05f);
    [JsonSerialization] public float Brightness = 1;
    public static GameMesh CreateMesh(string text, float height)
    {
        var vertices = new List<SceneVertex>(); var indices = new List<uint>();
        text = (text ?? "").ToUpperInvariant();
        if (text.Length > 8) text = text[..8];
        height = Math.Clamp(float.IsFinite(height) ? height : .2f, .01f, 10);
        for (var digit = 0; digit < text.Length; digit++)
        {
            var bits = text[digit] switch { '0'=>63,'1'=>6,'2'=>91,'3'=>79,'4'=>102,'5'=>109,'6'=>125,'7'=>7,'8'=>127,'9'=>111,'-'=>64,'G'=>61,'B'=>124,'L'=>56,'P'=>115,_=>0 };
            (float X,float Y,float W,float H)[] bars = [(0,.45f,.42f,.09f),(.25f,.225f,.09f,.36f),(.25f,-.225f,.09f,.36f),(0,-.45f,.42f,.09f),(-.25f,-.225f,.09f,.36f),(-.25f,.225f,.09f,.36f),(0,0,.42f,.09f)];
            for (var segment = 0; segment < bars.Length; segment++)
            {
                if ((bits & (1 << segment)) == 0) continue;
                var bar = bars[segment]; var x = (digit - (text.Length - 1) * .5f) * .75f + bar.X;
                var start = (uint)vertices.Count;
                foreach (var corner in new[] { new float2(-1,-1),new float2(1,-1),new float2(1,1),new float2(-1,1) })
                    vertices.Add(new(new((x + corner.X * bar.W * .5f)*height,(bar.Y + corner.Y * bar.H * .5f)*height,0),float3.UnitZ,default,float3.One));
                foreach (var index in new uint[] {0,1,2,0,2,3,2,1,0,3,2,0}) indices.Add(start + index);
            }
        }
        return new(vertices.ToArray(), [indices.ToArray()]);
    }
}

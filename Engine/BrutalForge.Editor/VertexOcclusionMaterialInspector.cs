using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private void VertexOcclusionMaterialInspector(AssetNode material)
    {
        var settings=VertexOcclusionSettings.Read(material);
        ImGui.SeparatorText("Vertex Ambient Occlusion"u8);
        FieldLabel("Style");
        if(ImGui.BeginCombo("##ao-style"u8,U8.Get(settings.Style==VertexOcclusionStyle.Blocky?"Blocky (Minecraft)":settings.Style.ToString())))
        {
            foreach(var style in Enum.GetValues<VertexOcclusionStyle>())
                if(ImGui.Selectable(U8.Get(style==VertexOcclusionStyle.Blocky?"Blocky (Minecraft)":style.ToString()),style==settings.Style)) Set("_AOStyle","string",style.ToString());
            ImGui.EndCombo();
        }
        ImGui.BeginDisabled(materialBatch is { } batch ? batch.Documents.All(d=>VertexOcclusionSettings.Read(d.Root).Style==VertexOcclusionStyle.Off) : settings.Style==VertexOcclusionStyle.Off);
        Slider("_AOStrength","Strength",settings.Strength,0,1);
        Slider("_AORadius","Reach",settings.Radius,.02f,3);
        Slider("_AOCellSize","Cell Size",settings.CellSize,.05f,2);
        Slider("_AOContrast","Contrast",settings.Contrast,.1f,4);
        ImGui.BeginDisabled(materialBatch is { } group ? group.Documents.All(d=>VertexOcclusionSettings.Read(d.Root).Style!=VertexOcclusionStyle.Blocky) : settings.Style!=VertexOcclusionStyle.Blocky);
        FieldLabel("Brightness Steps");var levels=settings.Levels;
        if(ImGui.SliderInt("##ao-levels"u8,ref levels,2,16)) Set("_AOLevels","int",levels.ToString(CultureInfo.InvariantCulture));
        ImGui.EndDisabled();
        FieldLabel("Shadow Tint");var tint=settings.Tint;
        if(ImGui.ColorEdit3("##ao-tint"u8,ref tint)) Set("_AOTint","Color",FormattableString.Invariant($"{tint.X:R} {tint.Y:R} {tint.Z:R} 1"));
        ImGui.EndDisabled();
        ImGui.TextDisabled(materialBatch!=null?"Changes apply to all selected materials."u8:"Shared by every mesh using this material."u8);
        ImGui.Separator();
        void Slider(string name,string label,float value,float min,float max)
        {
            FieldLabel(label);
            if(ImGui.SliderFloat(U8.Get("##"+name),ref value,min,max,"%.2f"u8)) Set(name,"float",value.ToString("R",CultureInfo.InvariantCulture));
        }
        void Set(string name,string type,string value)=>Change(()=>
        {
            var property=material.Children("property").FirstOrDefault(p=>(string?)p.Property("name")==name);
            if(property==null) {property=new("property",new AssetProperty("name",name),new AssetProperty("type",type));material.Add(property);}
            property.Value=value;
        });
    }
}

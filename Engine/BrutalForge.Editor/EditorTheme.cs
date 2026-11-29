using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace BrutalForge.Editor;

internal static class EditorTheme
{
    internal static readonly ImColor8 BrandGold = new(246, 198, 58);
    internal static readonly float4 PrimaryAction = new(.72f, .53f, .18f, 1);
    internal static readonly float4 PrimaryActionHovered = new(.83f, .63f, .24f, 1);
    internal static readonly float4 PrimaryActionActive = new(.61f, .43f, .13f, 1);

    internal static void Apply(bool light)
    {
        var style = ImGui.GetStyle();
        if (light)
        {
            ImGui.StyleColorsLight();
        }
        else
        {
            ImGui.StyleColorsDark();
            var colors = style.Colors;
            colors[(int)ImGuiCol.Text] = new(.88f, .89f, .92f, 1);
            colors[(int)ImGuiCol.TextDisabled] = new(.49f, .52f, .57f, 1);
            colors[(int)ImGuiCol.WindowBg] = new(.105f, .113f, .132f, 1);
            colors[(int)ImGuiCol.ChildBg] = new(.12f, .128f, .148f, 1);
            colors[(int)ImGuiCol.PopupBg] = new(.145f, .153f, .175f, .98f);
            colors[(int)ImGuiCol.Border] = new(.25f, .265f, .30f, .72f);
            colors[(int)ImGuiCol.BorderShadow] = new(0, 0, 0, .22f);
            colors[(int)ImGuiCol.FrameBg] = new(.16f, .17f, .19f, 1);
            colors[(int)ImGuiCol.FrameBgHovered] = new(.22f, .23f, .27f, 1);
            colors[(int)ImGuiCol.FrameBgActive] = new(.27f, .28f, .33f, 1);
            colors[(int)ImGuiCol.TitleBg] = new(.095f, .102f, .12f, 1);
            colors[(int)ImGuiCol.TitleBgActive] = new(.145f, .153f, .18f, 1);
            colors[(int)ImGuiCol.TitleBgCollapsed] = new(.095f, .102f, .12f, .78f);
            colors[(int)ImGuiCol.MenuBarBg] = new(.13f, .14f, .16f, 1);
            colors[(int)ImGuiCol.ScrollbarBg] = new(.09f, .095f, .11f, .55f);
            colors[(int)ImGuiCol.ScrollbarGrab] = new(.31f, .33f, .37f, 1);
            colors[(int)ImGuiCol.ScrollbarGrabHovered] = new(.42f, .44f, .50f, 1);
            colors[(int)ImGuiCol.ScrollbarGrabActive] = new(.51f, .53f, .60f, 1);
            colors[(int)ImGuiCol.CheckMark] = new(.94f, .72f, .29f, 1);
            colors[(int)ImGuiCol.SliderGrab] = new(.78f, .60f, .25f, 1);
            colors[(int)ImGuiCol.SliderGrabActive] = new(.94f, .73f, .32f, 1);
            colors[(int)ImGuiCol.Button] = new(.20f, .21f, .24f, 1);
            colors[(int)ImGuiCol.ButtonHovered] = new(.29f, .30f, .36f, 1);
            colors[(int)ImGuiCol.ButtonActive] = new(.35f, .35f, .44f, 1);
            colors[(int)ImGuiCol.Header] = new(.23f, .24f, .30f, .82f);
            colors[(int)ImGuiCol.HeaderHovered] = new(.34f, .34f, .46f, .92f);
            colors[(int)ImGuiCol.HeaderActive] = new(.39f, .38f, .53f, 1);
            colors[(int)ImGuiCol.Separator] = new(.27f, .285f, .32f, 1);
            colors[(int)ImGuiCol.SeparatorHovered] = new(.48f, .47f, .64f, 1);
            colors[(int)ImGuiCol.SeparatorActive] = new(.57f, .53f, .78f, 1);
            colors[(int)ImGuiCol.ResizeGrip] = new(.40f, .40f, .53f, .28f);
            colors[(int)ImGuiCol.ResizeGripHovered] = new(.51f, .49f, .73f, .72f);
            colors[(int)ImGuiCol.ResizeGripActive] = new(.62f, .58f, .87f, .95f);
            colors[(int)ImGuiCol.InputTextCursor] = new(.96f, .77f, .36f, 1);
            colors[(int)ImGuiCol.Tab] = new(.14f, .15f, .18f, 1);
            colors[(int)ImGuiCol.TabHovered] = new(.35f, .34f, .49f, 1);
            colors[(int)ImGuiCol.TabSelected] = new(.23f, .23f, .31f, 1);
            colors[(int)ImGuiCol.TabSelectedOverline] = new(.69f, .61f, .94f, 1);
            colors[(int)ImGuiCol.TabDimmed] = new(.12f, .13f, .15f, 1);
            colors[(int)ImGuiCol.TabDimmedSelected] = new(.19f, .20f, .25f, 1);
            colors[(int)ImGuiCol.TabDimmedSelectedOverline] = new(.48f, .45f, .65f, 1);
            colors[(int)ImGuiCol.DockingPreview] = new(.52f, .48f, .78f, .58f);
            colors[(int)ImGuiCol.DockingEmptyBg] = new(.09f, .095f, .11f, 1);
            colors[(int)ImGuiCol.TableHeaderBg] = new(.18f, .19f, .22f, 1);
            colors[(int)ImGuiCol.TableBorderStrong] = new(.30f, .31f, .35f, 1);
            colors[(int)ImGuiCol.TableBorderLight] = new(.23f, .24f, .27f, 1);
            colors[(int)ImGuiCol.TableRowBg] = new(0, 0, 0, 0);
            colors[(int)ImGuiCol.TableRowBgAlt] = new(1, 1, 1, .025f);
            colors[(int)ImGuiCol.TextLink] = new(.68f, .66f, .96f, 1);
            colors[(int)ImGuiCol.TextSelectedBg] = new(.40f, .36f, .66f, .48f);
            colors[(int)ImGuiCol.TreeLines] = new(.34f, .35f, .40f, .55f);
            colors[(int)ImGuiCol.DragDropTarget] = new(.96f, .76f, .31f, .95f);
            colors[(int)ImGuiCol.NavCursor] = new(.69f, .64f, .96f, 1);
            colors[(int)ImGuiCol.NavWindowingHighlight] = new(.69f, .64f, .96f, .72f);
            colors[(int)ImGuiCol.NavWindowingDimBg] = new(.04f, .045f, .06f, .68f);
            colors[(int)ImGuiCol.ModalWindowDimBg] = new(.035f, .04f, .05f, .72f);
        }
        style.WindowRounding = 4;
        style.ChildRounding = 3;
        style.FrameRounding = 3;
        style.PopupRounding = 4;
        style.ScrollbarRounding = 5;
        style.GrabRounding = 3;
        style.TabRounding = 3;
        style.WindowBorderSize = 1;
        style.FrameBorderSize = 0;
        style.PopupBorderSize = 1;
        style.FramePadding = new float2(6, 4);
        style.ItemSpacing = new float2(8, 6);
        style.ItemInnerSpacing = new float2(6, 4);
    }

    internal static void PushPrimaryAction()
    {
        ImGui.PushStyleColor(ImGuiCol.Button, PrimaryAction);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, PrimaryActionHovered);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, PrimaryActionActive);
        ImGui.PushStyleColor(ImGuiCol.Text, new float4(.10f, .085f, .055f, 1));
    }
}

using Brutal.Numerics;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;

namespace BrutalForge.Runtime;

public static unsafe class TransformGizmo
{
    private const string Library = "BrutalForge.ImGuizmo";
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)][return: MarshalAs(UnmanagedType.I1)] private static extern bool bf_gizmo_initialize(nint context);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bf_gizmo_begin();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void bf_gizmo_rect(nint draw, float x, float y, float width, float height);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)][return: MarshalAs(UnmanagedType.I1)] private static extern bool bf_gizmo_manipulate(float* view, float* projection, int operation, int mode, float* model, float* snap);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)][return: MarshalAs(UnmanagedType.I1)] private static extern bool bf_gizmo_bounds(float* view, float* projection, float* model, float* bounds, float* snap);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)][return: MarshalAs(UnmanagedType.I1)] public static extern bool bf_gizmo_using();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)][return: MarshalAs(UnmanagedType.I1)] public static extern bool bf_gizmo_over();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void bf_gizmo_bounds_color(uint color);
    public static void Initialize()
    {
        if (!bf_gizmo_initialize((nint)ImGui.PInvoke.GetCurrentContext()))
            throw new InvalidOperationException("The ImGuizmo bridge must match BRUTAL's ImGui version.");
    }
    public static void Begin() => bf_gizmo_begin();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void bf_gizmo_view(float* view, float* projection, float distance, float x, float y, float size);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)][return: MarshalAs(UnmanagedType.I1)] public static extern bool bf_gizmo_view_using();
    public static void DrawView(ref float4x4 view, float4x4 projection, float distance, float2 origin, float size)
    {
        Span<float> viewValues = stackalloc float[16], projectionValues = stackalloc float[16];
        NumericsInterop.WriteRowMajor(view, viewValues);
        NumericsInterop.WriteRowMajor(projection, projectionValues);
        fixed (float* matrix = viewValues, projectionMatrix = projectionValues)
            bf_gizmo_view(matrix, projectionMatrix, distance, origin.X, origin.Y, size);
        view = NumericsInterop.ReadRowMajor(viewValues);
    }
    public static bool Draw(float2 origin, float2 size, float4x4 view, float4x4 projection, ref float4x4 model, int operation, bool local, bool snap, float snapStep)
    {
        bf_gizmo_rect((nint)ImGui.PInvoke.GetWindowDrawList(), origin.X, origin.Y, size.X, size.Y);
        if (operation == 0)
            return false;
        var step = operation == 120 ? 15f : operation == 896 ? .1f : snapStep;
        var snapping = stackalloc float[3] { step, step, step };
        Span<float> viewValues = stackalloc float[16], projectionValues = stackalloc float[16], modelValues = stackalloc float[16];
        NumericsInterop.WriteRowMajor(view, viewValues);
        NumericsInterop.WriteRowMajor(projection, projectionValues);
        NumericsInterop.WriteRowMajor(model, modelValues);
        bool changed;
        fixed (float* viewMatrix = viewValues, projectionMatrix = projectionValues, matrix = modelValues)
            changed = bf_gizmo_manipulate(viewMatrix, projectionMatrix, operation, local ? 0 : 1, matrix, snap ? snapping : null);
        if (changed)
            model = NumericsInterop.ReadRowMajor(modelValues);
        return changed;
    }
    public static bool DrawBounds(float2 origin, float2 size, float4x4 view, float4x4 projection, ref float4x4 model, float3 min, float3 max, bool snap, float3 snapStep, uint color = 0x00AAAAAA)
    {
        bf_gizmo_bounds_color(color);
        bf_gizmo_rect((nint)ImGui.PInvoke.GetWindowDrawList(), origin.X, origin.Y, size.X, size.Y);
        float3 center = (min + max) * .5f;
        min -= center;
        max -= center;
        float4x4 boundsModel = float4x4.CreateTranslation(center) * model;
        var bounds = stackalloc float[6] { min.X, min.Y, min.Z, max.X, max.Y, max.Z };
        var steps = stackalloc float[3] { snapStep.X, snapStep.Y, snapStep.Z };
        Span<float> viewValues = stackalloc float[16], projectionValues = stackalloc float[16], modelValues = stackalloc float[16];
        NumericsInterop.WriteRowMajor(view, viewValues);
        NumericsInterop.WriteRowMajor(projection, projectionValues);
        NumericsInterop.WriteRowMajor(boundsModel, modelValues);
        bool changed;
        fixed (float* viewMatrix = viewValues, projectionMatrix = projectionValues, matrix = modelValues)
            changed = bf_gizmo_bounds(viewMatrix, projectionMatrix, matrix, bounds, snap ? steps : null);
        if (changed)
            boundsModel = NumericsInterop.ReadRowMajor(modelValues);
        if (changed)
            model = float4x4.CreateTranslation(-center) * boundsModel;
        return changed;
    }
}


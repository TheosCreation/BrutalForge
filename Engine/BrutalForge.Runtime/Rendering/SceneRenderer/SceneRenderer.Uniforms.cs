using BrutalForge.Runtime.Text;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.OpenGlApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using static Brutal.OpenGlApi.OpenGl;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal bool ReuseWorldUniforms { get; set; } = true;
    internal int UniformUploads
    {
        get; set;
    }
    internal readonly Dictionary<int, int> uniformInts = [];
    internal readonly Dictionary<int, float> uniformFloats = [];
    internal readonly Dictionary<int, float2> uniformFloat2 = [];
    internal readonly Dictionary<int, float3> uniformFloat3 = [];
    internal readonly Dictionary<int, float4> uniformFloat4 = [];
    internal readonly Dictionary<int, float4x4> uniformMatrices = [];
    internal void ClearWorldUniforms()
    {
        uniformInts.Clear();
        uniformFloats.Clear();
        uniformFloat2.Clear();
        uniformFloat3.Clear();
        uniformFloat4.Clear();
        uniformMatrices.Clear();
    }
    internal bool UploadUniform<T>(Dictionary<int, T> cache, int location, T value) where T : struct, IEquatable<T>
    {
        if (ReuseWorldUniforms && cache.TryGetValue(location, out var previous) && previous.Equals(value))
            return false;
        cache[location] = value;
        UniformUploads++;
        return true;
    }
    internal void WorldUniform(int location, int value)
    {
        if (UploadUniform(uniformInts, location, value))
            worldProgram.Uniform(location, value);
    }
    internal void WorldUniform(int location, float value)
    {
        if (UploadUniform(uniformFloats, location, value))
            worldProgram.Uniform(location, value);
    }
    internal void WorldUniform(int location, float2 value)
    {
        if (UploadUniform(uniformFloat2, location, value))
            worldProgram.Uniform(location, value);
    }
    internal void WorldUniform(int location, float3 value)
    {
        if (UploadUniform(uniformFloat3, location, value))
            worldProgram.Uniform(location, value);
    }
    internal void WorldUniform(int location, float4 value)
    {
        if (UploadUniform(uniformFloat4, location, value))
            worldProgram.Uniform(location, value);
    }
    internal void WorldUniform(int location, float4x4 value)
    {
        if (UploadUniform(uniformMatrices, location, value))
            worldProgram.Uniform(location, value);
    }
}

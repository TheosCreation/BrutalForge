using System.Runtime.InteropServices;
using System.Text;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using N = Brutal.OpenGlApi.OpenGl.Native;

namespace BrutalForge.Graphics.OpenGl;

// Driver-state diagnostics for GPUs that draw wrongly without reporting an error (see the renderer's GPU diagnostics).
public sealed unsafe partial class OpenGlApi
{
    private static int Get(uint name)
    {
        var value = 0;
        N.glGetIntegerv(new GlEnum(name), &value);
        return value;
    }

    public override string DescribeDraw(GpuProgram worldProgram, int firstIndexBytes, int indexCount, int baseVertex)
    {
        var text = new StringBuilder();
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        int Attribute(uint index, uint name)
        {
            var value = 0;
            N.glGetVertexAttribiv(index, new GlEnum(name), &value);
            return value;
        }
        var program = Get(0x8B8D); // GL_CURRENT_PROGRAM
        var elements = Get(0x8895); // GL_ELEMENT_ARRAY_BUFFER_BINDING
        text.Append(culture, $"program {program} (world {worldProgram.Id}), vertex array {Get(0x85B5)}, element buffer {elements}, first index byte {firstIndexBytes}, indices {indexCount}, base vertex {baseVertex}; attributes");
        int positionBuffer = 0, positionStride = 0;
        nint positionOffset = 0;
        for (var index = 0u; index < 14; index++)
        {
            if (Attribute(index, 0x8622) == 0) // GL_VERTEX_ATTRIB_ARRAY_ENABLED
                continue;
            void* pointer = null;
            N.glGetVertexAttribPointerv(index, new GlEnum(0x8645), &pointer);
            int buffer = Attribute(index, 0x889F), size = Attribute(index, 0x8623), type = Attribute(index, 0x8625), stride = Attribute(index, 0x8624);
            text.Append(culture, $" {index}: buffer {buffer} size {size} type 0x{type:X} stride {stride} offset {(nint)pointer} normalized {Attribute(index, 0x886A)} integer {Attribute(index, 0x88FD)} divisor {Attribute(index, 0x88FE)};");
            if (index == 0)
            {
                positionBuffer = buffer;
                positionStride = stride != 0 ? stride : 12;
                positionOffset = (nint)pointer;
            }
        }
        if (positionBuffer == 0 || elements == 0)
            return text.Append(" no position or element buffer").ToString();
        Span<uint> triangle = stackalloc uint[3];
        if (!ReadBufferRange((uint)elements, firstIndexBytes, MemoryMarshal.AsBytes(triangle)))
            return text.Append(" index read failed").ToString();
        var matrix = stackalloc float[16];
        float4x4 Read(string name)
        {
            var location = GetUniformLocation(worldProgram, name);
            if (location < 0)
                return float4x4.Identity;
            N.glGetUniformfv(new GlProgram(worldProgram.Id), location, matrix);
            return MemoryMarshal.Read<float4x4>(new ReadOnlySpan<byte>(matrix, 64));
        }
        var model = Read("uModel");
        var viewProjection = Read("uViewProjection");
        text.Append(" first triangle");
        Span<float3> position = stackalloc float3[1];
        foreach (var vertexIndex in triangle)
        {
            var vertex = (long)vertexIndex + baseVertex;
            var read = ReadBufferRange((uint)positionBuffer, (nint)(positionOffset + vertex * positionStride), MemoryMarshal.AsBytes(position));
            var clip = float4.Transform(float4.Transform(new float4(position[0], 1), model), viewProjection);
            if (read)
                text.Append(culture, $" [{vertexIndex}: ({position[0].X:0.###}, {position[0].Y:0.###}, {position[0].Z:0.###}) clip ({clip.X:0.###}, {clip.Y:0.###}, {clip.Z:0.###}, {clip.W:0.###})]");
            else
                text.Append(culture, $" [{vertexIndex}: read failed]");
        }
        text.Append(culture, $"; {SamplerUnits((uint)program)}; error {GetError()}");
        return text.ToString();
    }

    /// <summary>
    /// The program's active samplers with their texture units, units shared by samplers of different types (which makes a
    /// draw invalid; some drivers skip it without an error) and glValidateProgram's verdict.
    /// </summary>
    private static string SamplerUnits(uint program)
    {
        var id = new GlProgram(program);
        int count = 0, maxLength = 0;
        N.glGetProgramiv(id, new GlEnum(0x8B86), &count); // GL_ACTIVE_UNIFORMS
        N.glGetProgramiv(id, new GlEnum(0x8B87), &maxLength); // GL_ACTIVE_UNIFORM_MAX_LENGTH
        var name = stackalloc byte[Math.Max(maxLength, 1)];
        var units = new Dictionary<int, List<(string Name, uint Type)>>();
        var samplers = new List<string>();
        for (var i = 0u; i < (uint)count; i++)
        {
            int length = 0, size = 0;
            uint type = 0;
            N.glGetActiveUniform(id, i, maxLength, &length, &size, (GlEnum*)&type, name);
            if (!IsSampler(type))
                continue;
            var text = Encoding.UTF8.GetString(name, length);
            var location = N.glGetUniformLocation(id, name);
            for (var element = 0; element < size; element++)
            {
                var unit = 0;
                if (location >= 0)
                    N.glGetUniformiv(id, location + element, &unit);
                var label = size > 1 ? $"{text.Replace("[0]", "")}[{element}]" : text;
                samplers.Add($"{label} 0x{type:X} unit {unit} texture {BoundTexture(unit, type)}");
                if (!units.TryGetValue(unit, out var list))
                    units.Add(unit, list = []);
                list.Add((label, type));
            }
        }
        var conflicts = units.Where(pair => pair.Value.Select(sampler => sampler.Type).Distinct().Count() > 1)
            .Select(pair => $"unit {pair.Key}: {string.Join(" / ", pair.Value.Select(sampler => $"{sampler.Name} 0x{sampler.Type:X}"))}").ToList();
        N.glValidateProgram(id);
        int valid = 0;
        N.glGetProgramiv(id, new GlEnum(0x8B83), &valid); // GL_VALIDATE_STATUS
        var log = ProgramLog(new GpuProgram(program));
        return $"validate {valid} '{log}'; sampler unit conflicts [{string.Join("; ", conflicts)}]; samplers [{string.Join(", ", samplers)}]";

        // The texture bound on a unit for the sampler type's target.
        static int BoundTexture(int unit, uint type)
        {
            var binding = type switch
            {
                0x8B60 or 0x8DC5 or 0x8DCC or 0x8DD4 => 0x8514u, // cube: GL_TEXTURE_BINDING_CUBE_MAP
                0x8DC1 or 0x8DC4 or 0x8DCF or 0x8DD7 => 0x8C1Du, // 2D array: GL_TEXTURE_BINDING_2D_ARRAY
                0x8DC2 or 0x8DD0 or 0x8DD8 => 0x8C2Cu, // buffer: GL_TEXTURE_BINDING_BUFFER
                0x8B5F or 0x8DCB or 0x8DD3 => 0x806Au, // 3D: GL_TEXTURE_BINDING_3D
                _ => 0x8069u, // GL_TEXTURE_BINDING_2D
            };
            var active = Get(0x84E0); // GL_ACTIVE_TEXTURE
            N.glActiveTexture(new GlEnum(0x84C0 + (uint)unit));
            var texture = Get(binding);
            N.glActiveTexture(new GlEnum((uint)active));
            return texture;
        }

        // GLSL sampler types: 0x8B5D-0x8B64, 0x8DC0-0x8DD8, 0x9108-0x910D (multisample), 0x900C-0x900F (cube arrays).
        static bool IsSampler(uint type) => type is >= 0x8B5D and <= 0x8B64 or >= 0x8DC0 and <= 0x8DD8 or >= 0x9108 and <= 0x910D or >= 0x900C and <= 0x900F;
    }

    /// <summary>Copies bytes from a GPU buffer (glMapBufferRange on the copy-read binding, which no vertex array uses).</summary>
    private static bool ReadBufferRange(uint buffer, nint offset, Span<byte> destination)
    {
        const uint CopyReadBuffer = 0x8F36, MapRead = 0x0001;
        var previous = Get(0x8F36);
        N.glBindBuffer(new GlEnum(CopyReadBuffer), new GlBuffer(buffer));
        var data = N.glMapBufferRange(new GlEnum(CopyReadBuffer), offset, destination.Length, MapRead);
        if (data != null)
        {
            new ReadOnlySpan<byte>(data, destination.Length).CopyTo(destination);
            N.glUnmapBuffer(new GlEnum(CopyReadBuffer));
        }
        N.glBindBuffer(new GlEnum(CopyReadBuffer), new GlBuffer((uint)previous));
        return data != null;
    }

    public override string DescribeDepthState()
    {
        int Attachment(uint parameter)
        {
            var value = 0;
            N.glGetFramebufferAttachmentParameteriv(new GlEnum(0x8D40), new GlEnum(0x8D00), new GlEnum(parameter), &value);
            return value;
        }
        var type = Attachment(0x8CD0);
        var depthBits = Attachment(0x8216); // GL_FRAMEBUFFER_ATTACHMENT_DEPTH_SIZE
        var componentType = Attachment(0x8211); // GL_FRAMEBUFFER_ATTACHMENT_COMPONENT_TYPE
        float* range = stackalloc float[2];
        N.glGetFloatv(new GlEnum(0x0B70), range);
        return $"depth attachment type 0x{type:X} ({depthBits} bits, component 0x{componentType:X}), test {IsEnabled(Capability.DepthTest)}, func 0x{Get(0x0B74):X}, write {Get(0x0B72)}, range {range[0]}..{range[1]}, cull {IsEnabled(Capability.CullFace)}";
    }
}

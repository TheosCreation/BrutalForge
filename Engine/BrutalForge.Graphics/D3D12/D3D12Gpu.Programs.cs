using System.Runtime.Versioning;
using System.Text;
using BrutalForge.Graphics.Vulkan;
using Vortice.Direct3D12;

namespace BrutalForge.Graphics.D3D12;

/// <summary>
/// A linked program on Direct3D 12: the stages' DXIL and the root signature its resources are bound through. Constant
/// buffers (each stage's loose uniforms, uniform blocks) are root descriptors; textures, storage buffers and images are one
/// descriptor table, samplers another.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class D3D12Program : ProgramObject
{
    public byte[][] Bytecode = [];
    public ID3D12RootSignature? RootSignature;
    /// <summary>Per binding: its root parameter (constant buffers), else -1.</summary>
    public int[] RootIndex = [];
    /// <summary>Per binding: its first descriptor in the view table or the sampler table, else -1.</summary>
    public int[] TableOffset = [], SamplerOffset = [];
    public int ViewTableIndex = -1, ViewTableSize, SamplerTableIndex = -1, SamplerTableSize;
    /// <summary>Root constants for gl_BaseVertex/gl_BaseInstance and gl_NumWorkGroups, or -1.</summary>
    public int VertexInfoIndex = -1, WorkgroupsIndex = -1;
    /// <summary>Cached descriptor tables by the resources they hold: (view table, sampler table) ring positions.</summary>
    public Dictionary<ulong[], long>? ViewTables, SamplerTables;
    /// <summary>The tables the program's last draw used and their keys: consecutive draws often bind the same resources.</summary>
    public ulong[] LastViewKey = [], LastSamplerKey = [];
    public long LastViews = -1, LastSamplers = -1;

    public void Destroy(D3D12Gpu gpu)
    {
        Bytecode = [];
        RootSignature = null;
        ViewTables?.Clear();
        SamplerTables?.Clear();
        LastViews = LastSamplers = -1;
        gpu.ForgetPipelines(this);
    }
}

[SupportedOSPlatform("windows")]
internal sealed unsafe partial class D3D12Gpu
{
    public override GpuShader CreateShader(ShaderType type) => new(Shaders.Add(new ShaderObject { Type = type }));
    public override void ShaderSource(GpuShader shader, string source)
    {
        if (Shaders[shader.Id] is { } item)
            item.Source = source;
    }
    // Stages compile together when their program links (stage interfaces are matched by name then).
    public override void CompileShader(GpuShader shader) { }
    public override ShaderType GetShaderType(GpuShader shader) => Shaders[shader.Id]?.Type ?? ShaderType.Vertex;
    public override void DeleteShader(GpuShader shader) => Shaders.Remove(shader.Id);

    public override GpuProgram CreateProgram() => new(Programs.Add(new D3D12Program()));
    public override void AttachShader(GpuProgram program, GpuShader shader) => Programs[program.Id]?.Attached.Add(shader.Id);

    public override void DeleteProgram(GpuProgram program)
    {
        if (Programs[program.Id] is { } item)
            item.Destroy(this);
        Programs.Remove(program.Id);
        if (CurrentProgramId == program.Id)
            CurrentProgramId = 0;
    }

    public override void UseProgram(GpuProgram program) => CurrentProgramId = program.Id;
    public override GpuProgram CurrentProgram => new(CurrentProgramId);

    public override int GetProgram(GpuProgram program, ProgramParameter parameter)
    {
        var item = Programs[program.Id];
        return parameter switch
        {
            ProgramParameter.LinkStatus or ProgramParameter.ValidateStatus => item?.Linked == true ? 1 : 0,
            ProgramParameter.InfoLogLength => (item?.Log.Length ?? 0) + 1,
            ProgramParameter.ActiveUniforms => item?.LocationsByName.Count ?? 0,
            ProgramParameter.ActiveUniformMaxLength => (item?.LocationsByName.Keys.DefaultIfEmpty("").Max(name => name.Length) ?? 0) + 1,
            ProgramParameter.ActiveAttributes => item?.Inputs.Length ?? 0,
            _ => 0
        };
    }

    public override void LinkProgram(GpuProgram program)
    {
        if (Programs[program.Id] is not { } item)
            return;
        var stages = item.Attached.Select(id => Shaders[id]).Where(shader => shader != null).Select(shader => (shader!.Type, shader.Source))
            .OrderBy(stage => stage.Type == ShaderType.Vertex ? 0 : stage.Type == ShaderType.Fragment ? 2 : 1).ToArray();
        var compiled = new HlslCompiler.Stage[stages.Length];
        try
        {
            var spirv = SpirvCompiler.Compile(stages).Select(words => (uint[])words.Clone()).ToArray();
            if (item.Linked)
                item.Destroy(this);
            item.Linked = false;
            var reflections = item.Reflect(stages, spirv);
            for (var s = 0; s < stages.Length; s++)
                compiled[s] = HlslCompiler.Compile(stages[s].Type, reflections[s].Words);
        }
        catch (GpuShaderException error)
        {
            item.Linked = false;
            item.Log = error.Message;
            throw;
        }
        item.Bytecode = compiled.Select(stage => stage.Bytecode).ToArray();
        BuildRootSignature(item, compiled.Any(stage => stage.VertexInfo), compiled.Any(stage => stage.Workgroups));
        item.Linked = true;
        item.Log = "";
        item.Version++;
    }

    private readonly Dictionary<string, ID3D12RootSignature> rootSignatures = new(StringComparer.Ordinal);

    /// <summary>Lays out the program's bindings as root parameters and tables, sharing root signatures between programs
    /// with the same layout.</summary>
    private void BuildRootSignature(D3D12Program program, bool vertexInfo, bool workgroups)
    {
        var bindings = program.Bindings;
        program.RootIndex = new int[bindings.Length];
        program.TableOffset = new int[bindings.Length];
        program.SamplerOffset = new int[bindings.Length];
        var parameters = new List<RootParameter1>();
        var views = new List<DescriptorRange1>();
        var samplers = new List<DescriptorRange1>();
        var key = new StringBuilder();
        const DescriptorRangeFlags volatileViews = DescriptorRangeFlags.DescriptorsVolatile | DescriptorRangeFlags.DataVolatile;
        for (var i = 0; i < bindings.Length; i++)
        {
            var binding = bindings[i];
            program.RootIndex[i] = program.TableOffset[i] = program.SamplerOffset[i] = -1;
            var register = (uint)binding.Index;
            switch (binding.Kind)
            {
                case SpirvResourceKind.DefaultUniforms or SpirvResourceKind.UniformBuffer when binding.Count == 1:
                    program.RootIndex[i] = parameters.Count;
                    parameters.Add(new RootParameter1(RootParameterType.ConstantBufferView,
                        new RootDescriptor1(register, 0, RootDescriptorFlags.DataVolatile), ShaderVisibility.All));
                    key.Append($"b{register};");
                    break;
                case SpirvResourceKind.UniformBuffer:
                    program.TableOffset[i] = Range(views, DescriptorRangeType.ConstantBufferView, binding.Count, register, volatileViews);
                    key.Append($"tb{register}x{binding.Count};");
                    break;
                case SpirvResourceKind.Sampler:
                    program.TableOffset[i] = Range(views, DescriptorRangeType.ShaderResourceView, binding.Count, register, volatileViews);
                    program.SamplerOffset[i] = Range(samplers, DescriptorRangeType.Sampler, binding.Count, register, DescriptorRangeFlags.DescriptorsVolatile);
                    key.Append($"ts{register}x{binding.Count};");
                    break;
                case SpirvResourceKind.TexelBuffer:
                    program.TableOffset[i] = Range(views, DescriptorRangeType.ShaderResourceView, binding.Count, register, volatileViews);
                    key.Append($"t{register}x{binding.Count};");
                    break;
                default:
                    // Storage buffers (always UAVs, see HlslCompiler), storage images and image buffers.
                    program.TableOffset[i] = Range(views, DescriptorRangeType.UnorderedAccessView, binding.Count, register, volatileViews);
                    key.Append($"u{register}x{binding.Count};");
                    break;
            }
        }
        program.ViewTableSize = views.Sum(range => (int)range.NumDescriptors);
        program.SamplerTableSize = samplers.Sum(range => (int)range.NumDescriptors);
        program.ViewTableIndex = views.Count > 0 ? parameters.Count : -1;
        if (views.Count > 0)
            parameters.Add(new RootParameter1(new RootDescriptorTable1(views.ToArray()), ShaderVisibility.All));
        program.SamplerTableIndex = samplers.Count > 0 ? parameters.Count : -1;
        if (samplers.Count > 0)
            parameters.Add(new RootParameter1(new RootDescriptorTable1(samplers.ToArray()), ShaderVisibility.All));
        program.VertexInfoIndex = vertexInfo ? parameters.Count : -1;
        if (vertexInfo)
            parameters.Add(new RootParameter1(new RootConstants(HlslCompiler.VertexInfoRegister, 1, 2), ShaderVisibility.All));
        program.WorkgroupsIndex = workgroups ? parameters.Count : -1;
        if (workgroups)
            parameters.Add(new RootParameter1(new RootConstants(HlslCompiler.WorkgroupsRegister, 1, 3), ShaderVisibility.All));
        key.Append(vertexInfo ? "vi;" : "").Append(workgroups ? "wg;" : "").Append(program.IsCompute ? "cs" : "gfx");
        var name = key.ToString();
        if (!rootSignatures.TryGetValue(name, out var signature))
        {
            var description = new RootSignatureDescription1(program.IsCompute ? RootSignatureFlags.None : RootSignatureFlags.AllowInputAssemblerInputLayout,
                parameters.ToArray(), []);
            rootSignatures[name] = signature = Device.CreateRootSignature(in description);
        }
        program.RootSignature = signature;
    }

    private static int Range(List<DescriptorRange1> ranges, DescriptorRangeType type, int count, uint register, DescriptorRangeFlags flags)
    {
        var offset = ranges.Sum(range => (int)range.NumDescriptors);
        ranges.Add(new DescriptorRange1(type, (uint)count, register, 0, (uint)offset, flags));
        return offset;
    }

    public override int GetUniformLocation(GpuProgram program, string name)
        => Programs[program.Id] is { } item && item.LocationsByName.TryGetValue(name, out var location) ? location : -1;

    public override void SetUniform(uint program, int location, UniformType type, int count, void* data, bool transpose = false)
        => Programs[program == 0 ? CurrentProgramId : program]?.SetUniform(location, type, count, data, transpose);

    public override void GetUniform(uint program, int location, UniformType type, void* data)
        => Programs[program == 0 ? CurrentProgramId : program]?.GetUniform(location, type, data);
}

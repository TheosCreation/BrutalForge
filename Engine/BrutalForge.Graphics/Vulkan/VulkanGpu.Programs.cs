using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

internal sealed class ShaderObject
{
    public ShaderType Type;
    public string Source = "";
}

/// <summary>
/// A linked program: SPIR-V modules, one descriptor set layout for all its resources, and the CPU copy of each stage's
/// loose uniforms (the default uniform block), uploaded per draw when changed.
/// </summary>
internal partial class ProgramObject
{
    public readonly List<uint> Attached = [];
    public bool Linked, IsCompute;
    public string Log = "";
    public ShaderType[] Stages = [];
    public VkShaderModule[] Modules = [];
    public VkDescriptorSetLayout SetLayout;
    public VkPipelineLayout Layout;
    public SpirvInput[] Inputs = [];
    public int Version;
    /// <summary>The vertex stage reads images that an earlier pass may have drawn into.</summary>
    public bool VertexReadsResources;
    /// <summary>A fragment stage writes storage buffers or images (which later vertex work or indirect draws may read).</summary>
    public bool FragmentWritesStorage;

    /// <summary>One Vulkan binding of the program's set.</summary>
    public sealed class Binding
    {
        public int Index;
        public SpirvResourceKind Kind;
        public VkShaderStageFlags Stages;
        public int Count = 1;
        /// <summary>OpenGL's binding point: the uniform/storage block binding or image unit.</summary>
        public int GlBinding;
        /// <summary>Samplers: index of the first unit value in <see cref="SamplerUnits"/>.</summary>
        public int FirstUnit;
        public SpirvDim Dim;
        public bool Arrayed, Writable, Depth;
        public UniformScalar SampledType;
        /// <summary>Default uniform blocks: which stage block.</summary>
        public int Block = -1;
    }

    public Binding[] Bindings = [];
    /// <summary>Descriptor sets made for this program, by the resources they hold (see <see cref="VulkanGpu.FlushDescriptorSets"/>).</summary>
    public Dictionary<ulong[], VkDescriptorSet>? DescriptorSets;
    /// <summary>The set the last draw or dispatch with this program found, and its key: most draws repeat it, and comparing
    /// the key costs less than hashing it.</summary>
    public ulong[] LastSetKey = [];
    public VkDescriptorSet LastSet;
    public long LastSetFlush = -1;
    /// <summary>Texture unit of each sampler (array element), as set through the sampler uniforms.</summary>
    public int[] SamplerUnits = [];

    /// <summary>A stage's loose uniforms.</summary>
    public sealed class Block
    {
        public byte[] Data = [];
        /// <summary>The byte ranges of <see cref="Data"/> holding members the stage reads: all an upload copies.</summary>
        public (int Offset, int Length)[] Ranges = [];
        public bool Dirty = true;
        public Allocation Uploaded;
        public ulong UploadedSerial;
        /// <summary>Direct3D 12: the GPU address of the uploaded copy.</summary>
        public ulong D3D12Address;
    }
    public Block[] Blocks = [];

    /// <summary>Where a uniform location writes: block members or sampler units.</summary>
    public readonly record struct Target(int Block, SpirvMember? Member, int Element, int Sampler);
    public readonly List<Target[]> Locations = [];
    public readonly Dictionary<string, int> LocationsByName = new(StringComparer.Ordinal);
    public (int X, int Y, int Z) LocalSize;

    public void Destroy(VulkanGpu gpu)
    {
        var device = gpu.Device;
        var modules = Modules;
        var setLayout = SetLayout;
        var layout = Layout;
        gpu.Defer(() =>
        {
            foreach (var module in modules)
                device.DestroyShaderModule(module, null);
            if (!layout.IsNull())
                device.DestroyPipelineLayout(layout, null);
            if (!setLayout.IsNull())
                device.DestroyDescriptorSetLayout(setLayout, null);
        });
        Modules = [];
        SetLayout = default;
        Layout = default;
        // Sets made with the old layout stay in their pools until the cache is flushed.
        DescriptorSets?.Clear();
        LastSetKey = [];
        LastSet = default;
        LastSetFlush = -1;
        gpu.ForgetPipelines(this);
    }

    [GeneratedRegex(@"layout\s*\(([^)]*)\)\s*(?:(?:readonly|writeonly|coherent|restrict|volatile|highp|mediump|lowp|flat)\s+)*(uniform|buffer)\s+(?:(?:readonly|writeonly|coherent|restrict|volatile|highp|mediump|lowp)\s+)*(\w+)\s+(\w+)?")]
    private static partial Regex LayoutDeclaration();
    [GeneratedRegex(@"\bbinding\s*=\s*(\d+)")]
    private static partial Regex BindingQualifier();

    /// <summary>OpenGL binding points written in the sources: block name or variable name -> binding.</summary>
    private static Dictionary<string, int> ExplicitBindings(IEnumerable<string> sources)
    {
        var bindings = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var source in sources)
            foreach (Match match in LayoutDeclaration().Matches(source))
            {
                var binding = BindingQualifier().Match(match.Groups[1].Value);
                if (!binding.Success)
                    continue;
                var value = int.Parse(binding.Groups[1].Value);
                // "uniform sampler2D name" -> name; "uniform Block { ... }" / "buffer Block {" -> Block.
                var second = match.Groups[3].Value;
                var third = match.Groups[4].Value;
                bindings[third.Length > 0 && !second.Contains('{') && IsTypeName(second) ? third : second] = value;
            }
        return bindings;
    }

    /// <summary>The byte ranges the used members cover, merged (ranges closer than 64 bytes join).</summary>
    private static (int Offset, int Length)[] UsedRanges(List<SpirvMember> members, int size)
    {
        var ranges = new List<(int Start, int End)>();
        foreach (var member in members.Where(m => m.Used).OrderBy(m => m.Offset))
        {
            var start = Math.Clamp(member.Offset, 0, size);
            var end = Math.Clamp(member.Offset + member.Span, start, size);
            if (ranges.Count > 0 && start <= ranges[^1].End + 64)
                ranges[^1] = (ranges[^1].Start, Math.Max(ranges[^1].End, end));
            else
                ranges.Add((start, end));
        }
        return ranges.Where(r => r.End > r.Start).Select(r => (r.Start, r.End - r.Start)).ToArray();
    }

    private static bool IsTypeName(string word) => word.Contains("sampler") || word.Contains("image") || word.StartsWith("atomic_uint", StringComparison.Ordinal)
        || word is "float" or "int" or "uint" or "bool" or "vec2" or "vec3" or "vec4" or "mat4" or "mat3";

    /// <summary>
    /// Reads what the stages bind and lays the program out as one descriptor set (binding i = <see cref="Bindings"/>[i]),
    /// rewriting the SPIR-V's bindings and stage input locations; fills the uniform locations and blocks. Returns the
    /// reflections, whose words are the stages' final SPIR-V.
    /// </summary>
    public SpirvReflection[] Reflect((ShaderType Type, string Source)[] stages, uint[][] spirv)
    {
        var program = this;
        var explicitBindings = ExplicitBindings(stages.Select(stage => stage.Source));
        var reflections = spirv.Select(words => new SpirvReflection(words)).ToArray();
        // OpenGL matches a stage's inputs to the previous stage's outputs by name: give each input its output's location.
        for (var s = 1; s < reflections.Length; s++)
        {
            var outputs = reflections[s - 1].Interface.Where(v => v.Output).GroupBy(v => v.Name).ToDictionary(g => g.Key, g => g.First().Location);
            foreach (var input in reflections[s].Interface.Where(v => !v.Output))
                if (outputs.TryGetValue(input.Name, out var location))
                    reflections[s].Words[input.Word] = (uint)location;
        }
        program.IsCompute = stages.Length == 1 && stages[0].Type == ShaderType.Compute;
        program.Stages = stages.Select(stage => stage.Type).ToArray();
        program.LocalSize = program.IsCompute ? reflections[0].LocalSize : (1, 1, 1);
        program.Inputs = stages.Length > 0 && stages[0].Type == ShaderType.Vertex ? reflections[0].Inputs.ToArray() : [];
        var bindings = new List<ProgramObject.Binding>();
        var byResource = new Dictionary<(SpirvResourceKind, string), ProgramObject.Binding>();
        var blocks = new List<ProgramObject.Block>();
        var samplerCount = 0;
        var samplerInitial = new List<int>();
        var samplerNames = new List<(string Name, int First, int Count)>();
        var blockMembers = new List<List<SpirvMember>>();
        for (var s = 0; s < reflections.Length; s++)
        {
            var stageFlag = stages[s].Type switch
            {
                ShaderType.Vertex => VkShaderStageFlags.VertexBit,
                ShaderType.Fragment => VkShaderStageFlags.FragmentBit,
                ShaderType.Compute => VkShaderStageFlags.ComputeBit,
                ShaderType.Geometry => VkShaderStageFlags.GeometryBit,
                _ => VkShaderStageFlags.All
            };
            foreach (var resource in reflections[s].Resources)
            {
                ProgramObject.Binding binding;
                if (resource.Kind == SpirvResourceKind.DefaultUniforms)
                {
                    // Each stage's loose uniforms are its own block.
                    binding = new ProgramObject.Binding { Index = bindings.Count, Kind = resource.Kind, Stages = stageFlag, Block = blocks.Count };
                    var data = new byte[Math.Max(16, (resource.Size + 15) & ~15)];
                    blocks.Add(new ProgramObject.Block { Data = data, Ranges = UsedRanges(resource.Members, data.Length) });
                    blockMembers.Add(resource.Members);
                    bindings.Add(binding);
                }
                else if (byResource.TryGetValue((resource.Kind, ResourceName(resource)), out var shared))
                {
                    binding = shared;
                    binding.Stages |= stageFlag;
                    binding.Writable |= resource.Writable;
                }
                else
                {
                    var name = resource.Kind is SpirvResourceKind.UniformBuffer or SpirvResourceKind.StorageBuffer ? resource.BlockName : resource.Name;
                    binding = new ProgramObject.Binding
                    {
                        Index = bindings.Count,
                        Kind = resource.Kind,
                        Stages = stageFlag,
                        Count = resource.ArraySize,
                        GlBinding = explicitBindings.GetValueOrDefault(name, explicitBindings.GetValueOrDefault(resource.Name, 0)),
                        Dim = resource.Dim,
                        Arrayed = resource.Arrayed,
                        Writable = resource.Writable,
                        Depth = resource.Depth,
                        SampledType = resource.SampledType
                    };
                    if (resource.Kind is SpirvResourceKind.Sampler or SpirvResourceKind.TexelBuffer)
                    {
                        binding.FirstUnit = samplerCount;
                        for (var i = 0; i < resource.ArraySize; i++)
                            samplerInitial.Add(binding.GlBinding + i);
                        samplerNames.Add((resource.Name, samplerCount, resource.ArraySize));
                        samplerCount += resource.ArraySize;
                    }
                    byResource[(resource.Kind, ResourceName(resource))] = binding;
                    bindings.Add(binding);
                }
                reflections[s].Rebind(resource, 0, binding.Index);
            }
        }
        program.Bindings = bindings.ToArray();
        // Images only: render passes write attachments (images), and a pass whose fragments wrote buffers ends with a full barrier.
        program.VertexReadsResources = bindings.Any(b => (b.Stages & VkShaderStageFlags.VertexBit) != 0
            && b.Kind is SpirvResourceKind.Sampler or SpirvResourceKind.StorageImage);
        program.FragmentWritesStorage = bindings.Any(b => (b.Stages & VkShaderStageFlags.FragmentBit) != 0 && b.Writable);
        program.Blocks = blocks.ToArray();
        program.SamplerUnits = samplerInitial.ToArray();
        // Locations: one per uniform name (array elements get consecutive locations, as in OpenGL).
        program.Locations.Clear();
        program.LocationsByName.Clear();
        var members = new Dictionary<string, List<(int Block, SpirvMember Member)>>(StringComparer.Ordinal);
        for (var b = 0; b < blockMembers.Count; b++)
            foreach (var member in blockMembers[b])
            {
                if (!members.TryGetValue(member.Name, out var list))
                    members[member.Name] = list = [];
                list.Add((b, member));
            }
        foreach (var (name, list) in members)
        {
            var length = list[0].Member.ArrayLength;
            for (var element = 0; element < length; element++)
            {
                var location = program.Locations.Count;
                program.Locations.Add(list.Select(target => new ProgramObject.Target(target.Block, target.Member, element, -1)).ToArray());
                if (element == 0)
                {
                    program.LocationsByName[name] = location;
                    if (length > 1)
                        program.LocationsByName[name + "[0]"] = location;
                }
                else
                    program.LocationsByName[$"{name}[{element}]"] = location;
            }
        }
        foreach (var (name, first, count) in samplerNames)
            for (var element = 0; element < count; element++)
            {
                var location = program.Locations.Count;
                program.Locations.Add([new ProgramObject.Target(-1, null, element, first + element)]);
                if (element == 0)
                {
                    program.LocationsByName[name] = location;
                    if (count > 1)
                        program.LocationsByName[name + "[0]"] = location;
                }
                else
                    program.LocationsByName[$"{name}[{element}]"] = location;
            }
        return reflections;
    }

    /// <summary>What a resource is called in the source; the same resource in two stages is one binding.</summary>
    private static string ResourceName(SpirvResource resource)
        => resource.Kind is SpirvResourceKind.UniformBuffer or SpirvResourceKind.StorageBuffer && resource.BlockName.Length > 0 ? resource.BlockName : resource.Name;


    internal static (int Components, int Columns, bool Integer) Shape(UniformType type) => type switch
    {
        UniformType.Int or UniformType.UInt => (1, 1, true),
        UniformType.Int2 or UniformType.UInt2 => (2, 1, true),
        UniformType.Int3 or UniformType.UInt3 => (3, 1, true),
        UniformType.Int4 or UniformType.UInt4 => (4, 1, true),
        UniformType.Float => (1, 1, false),
        UniformType.Float2 => (2, 1, false),
        UniformType.Float3 => (3, 1, false),
        UniformType.Float4 => (4, 1, false),
        UniformType.Mat2 => (2, 2, false),
        UniformType.Mat3 => (3, 3, false),
        _ => (4, 4, false)
    };

    /// <summary>Sets <paramref name="count"/> values from <paramref name="location"/> (see <see cref="GpuApi.SetUniform"/>).</summary>
    public unsafe void SetUniform(int location, UniformType type, int count, void* data, bool transpose)
    {
        var item = this;
        if (location < 0 || location >= item.Locations.Count)
            return;
        var (components, columns, integer) = Shape(type);
        var valueSize = components * columns * 4;
        var before = stackalloc byte[256];
        for (var i = 0; i < count && location + i < item.Locations.Count; i++)
        {
            var source = (byte*)data + i * valueSize;
            foreach (var target in item.Locations[location + i])
            {
                if (target.Sampler >= 0)
                {
                    item.SamplerUnits[target.Sampler] = integer ? *(int*)source : (int)*(float*)source;
                    continue;
                }
                var member = target.Member!;
                var block = item.Blocks[target.Block];
                var offset = member.Offset + target.Element * member.ArrayStride;
                var region = member.ElementSize;
                fixed (byte* blockData = block.Data)
                {
                    var at = blockData + offset;
                    if (offset + Math.Max(region, member.Columns > 1 ? member.Columns * member.MatrixStride : member.Components * 4) > block.Data.Length)
                        continue;
                    // The values written are kept (GetUniform reads them) even where the stage does not read them; the block
                    // only needs uploading again when a value it reads changes.
                    var compare = member.Used && region <= 256;
                    if (compare)
                        new ReadOnlySpan<byte>(at, region).CopyTo(new Span<byte>(before, region));
                    if (member.Columns > 1)
                    {
                        // Column-major source (OpenGL's), written column by column at the block's matrix stride.
                        var rows = member.Components;
                        for (var c = 0; c < Math.Min(columns, member.Columns); c++)
                            for (var r = 0; r < Math.Min(components, rows); r++)
                            {
                                var value = transpose ? ((float*)source)[r * columns + c] : ((float*)source)[c * components + r];
                                if (member.RowMajor)
                                    ((float*)(blockData + member.Offset + target.Element * member.ArrayStride + r * member.MatrixStride))[c] = value;
                                else
                                    ((float*)(at + c * member.MatrixStride))[r] = value;
                            }
                    }
                    else if (member.Scalar == UniformScalar.Float && integer)
                        for (var c = 0; c < Math.Min(components, member.Components); c++)
                            ((float*)at)[c] = ((int*)source)[c];
                    else if (member.Scalar != UniformScalar.Float && !integer)
                        for (var c = 0; c < Math.Min(components, member.Components); c++)
                            ((int*)at)[c] = (int)((float*)source)[c];
                    else
                        Buffer.MemoryCopy(source, at, Math.Min(components, member.Components) * 4, Math.Min(components, member.Components) * 4);
                    if (member.Used && (!compare || !new ReadOnlySpan<byte>(at, region).SequenceEqual(new ReadOnlySpan<byte>(before, region))))
                        block.Dirty = true;
                }
            }
        }
    }

    /// <summary>Reads the value at <paramref name="location"/> (see <see cref="GpuApi.GetUniform"/>).</summary>
    public unsafe void GetUniform(int location, UniformType type, void* data)
    {
        var item = this;
        if (location < 0 || location >= item.Locations.Count)
            return;
        var target = item.Locations[location][0];
        if (target.Sampler >= 0)
        {
            *(int*)data = item.SamplerUnits[target.Sampler];
            return;
        }
        var member = target.Member!;
        var size = member.Columns > 1 ? member.Columns * member.MatrixStride : member.Components * 4;
        var offset = member.Offset + target.Element * member.ArrayStride;
        var (components, columns, _) = Shape(type);
        fixed (byte* blockData = item.Blocks[target.Block].Data)
        {
            if (member.Columns > 1)
            {
                for (var c = 0; c < Math.Min(columns, member.Columns); c++)
                    for (var r = 0; r < Math.Min(components, member.Components); r++)
                        ((float*)data)[c * components + r] = ((float*)(blockData + offset + c * member.MatrixStride))[r];
            }
            else
                Buffer.MemoryCopy(blockData + offset, data, components * columns * 4, Math.Min(size, components * 4));
        }
    }
}

internal sealed unsafe partial class VulkanGpu
{
    public override GpuShader CreateShader(ShaderType type) => new(Shaders.Add(new ShaderObject { Type = type }));
    public override void ShaderSource(GpuShader shader, string source)
    {
        if (Shaders[shader.Id] is { } item)
            item.Source = source;
    }
    // Stages compile together when their program links (Vulkan's relaxed rules match stage interfaces by name then).
    public override void CompileShader(GpuShader shader) { }
    public override ShaderType GetShaderType(GpuShader shader) => Shaders[shader.Id]?.Type ?? ShaderType.Vertex;
    public override void DeleteShader(GpuShader shader) => Shaders.Remove(shader.Id);

    public override GpuProgram CreateProgram() => new(Programs.Add(new ProgramObject()));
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
        uint[][] spirv;
        try
        {
            spirv = SpirvCompiler.Compile(stages);
        }
        catch (GpuShaderException error)
        {
            item.Linked = false;
            item.Log = error.Message;
            throw;
        }
        if (item.Linked)
            item.Destroy(this);
        Link(item, stages, spirv.Select(words => (uint[])words.Clone()).ToArray());
        item.Version++;
    }

    private void Link(ProgramObject program, (ShaderType Type, string Source)[] stages, uint[][] spirv)
    {
        var reflections = program.Reflect(stages, spirv);
        var bindings = program.Bindings;
        // Modules and layouts.
        program.Modules = new VkShaderModule[spirv.Length];
        for (var s = 0; s < spirv.Length; s++)
            fixed (uint* words = reflections[s].Words)
            {
                var info = new VkShaderModuleCreateInfo { CodeSize = new ByteSize64((ulong)reflections[s].Words.Length * 4), Code = (int*)words };
                program.Modules[s] = Device.CreateShaderModule(in info, null);
            }
        var layoutBindings = new VkDescriptorSetLayoutBinding[bindings.Length];
        for (var i = 0; i < bindings.Length; i++)
            layoutBindings[i] = new VkDescriptorSetLayoutBinding
            {
                Binding = i,
                DescriptorType = DescriptorType(bindings[i].Kind),
                DescriptorCount = bindings[i].Count,
                StageFlags = bindings[i].Stages
            };
        fixed (VkDescriptorSetLayoutBinding* pointer = layoutBindings)
        {
            var info = new VkDescriptorSetLayoutCreateInfo { BindingCount = layoutBindings.Length, Bindings = pointer };
            program.SetLayout = Device.CreateDescriptorSetLayout(in info, null);
        }
        var setLayout = program.SetLayout;
        var layoutInfo = new VkPipelineLayoutCreateInfo { SetLayoutCount = 1, SetLayouts = &setLayout };
        program.Layout = Device.CreatePipelineLayout(in layoutInfo, null);
        program.Linked = true;
        program.Log = "";
    }

    internal static VkDescriptorType DescriptorType(SpirvResourceKind kind) => kind switch
    {
        SpirvResourceKind.DefaultUniforms => VkDescriptorType.UniformBufferDynamic,
        SpirvResourceKind.UniformBuffer => VkDescriptorType.UniformBuffer,
        SpirvResourceKind.StorageBuffer => VkDescriptorType.StorageBuffer,
        SpirvResourceKind.TexelBuffer => VkDescriptorType.UniformTexelBuffer,
        SpirvResourceKind.StorageImage => VkDescriptorType.StorageImage,
        SpirvResourceKind.StorageTexelBuffer => VkDescriptorType.StorageTexelBuffer,
        _ => VkDescriptorType.CombinedImageSampler
    };

    public override int GetUniformLocation(GpuProgram program, string name)
    {
        if (Programs[program.Id] is not { } item)
            return -1;
        if (item.LocationsByName.TryGetValue(name, out var location))
            return location;
        // "name[i]" past the declared elements, or a struct path the block flattened differently.
        return -1;
    }

    public override void SetUniform(uint program, int location, UniformType type, int count, void* data, bool transpose = false)
        => Programs[program == 0 ? CurrentProgramId : program]?.SetUniform(location, type, count, data, transpose);

    public override void GetUniform(uint program, int location, UniformType type, void* data)
        => Programs[program == 0 ? CurrentProgramId : program]?.GetUniform(location, type, data);
}

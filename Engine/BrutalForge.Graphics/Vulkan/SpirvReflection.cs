namespace BrutalForge.Graphics.Vulkan;

/// <summary>What a shader resource is, as Vulkan binds it.</summary>
internal enum SpirvResourceKind
{
    /// <summary>The loose uniforms of one stage (Vulkan's relaxed rules put them in one block).</summary>
    DefaultUniforms,
    UniformBuffer,
    StorageBuffer,
    /// <summary>A sampler (combined image sampler).</summary>
    Sampler,
    /// <summary>A texture buffer (<c>samplerBuffer</c>).</summary>
    TexelBuffer,
    /// <summary>An image read and written by the shader (<c>image2D</c>).</summary>
    StorageImage,
    /// <summary>An image buffer (<c>imageBuffer</c>).</summary>
    StorageTexelBuffer
}

/// <summary>Dimensionality of a sampler or image (which texture target it reads).</summary>
internal enum SpirvDim { Dim1D, Dim2D, Dim3D, Cube, Rect, Buffer, SubpassData }

/// <summary>A uniform value inside a uniform block: where it is and how it is laid out.</summary>
internal sealed record SpirvMember(string Name, int Offset, UniformScalar Scalar, int Components, int Columns, int MatrixStride,
    int ArrayLength, int ArrayStride, bool RowMajor)
{
    /// <summary>Whether the stage reads it (glslang keeps every declared uniform in a stage's default block).</summary>
    public bool Used { get; set; } = true;

    /// <summary>Bytes from <see cref="Offset"/> one array element covers.</summary>
    public int ElementSize => Columns > 1 ? (RowMajor ? Components : Columns) * MatrixStride : Components * 4;

    /// <summary>Bytes from <see cref="Offset"/> the whole member (all elements) covers.</summary>
    public int Span => ArrayLength > 1 ? (ArrayLength - 1) * ArrayStride + ElementSize : ElementSize;
}

/// <summary>Scalar type of a uniform value.</summary>
internal enum UniformScalar { Float, Int, UInt, Bool }

/// <summary>One resource a shader stage binds, with the decoration words to patch when it is given its Vulkan binding.</summary>
internal sealed class SpirvResource
{
    public required string Name;
    public required string BlockName;
    public required SpirvResourceKind Kind;
    public int Set, Binding;
    public int SetWord = -1, BindingWord = -1;
    public int ArraySize = 1;
    public SpirvDim Dim;
    public bool Arrayed, Depth, Writable;
    /// <summary>Scalar type sampled (integer samplers read integer textures).</summary>
    public UniformScalar SampledType;
    /// <summary>Uniform blocks: the members (flattened), and the block's size in bytes.</summary>
    public List<SpirvMember> Members = [];
    public int Size;
}

/// <summary>A vertex stage input.</summary>
internal readonly record struct SpirvInput(int Location, UniformScalar Scalar, int Components);

/// <summary>
/// Reads what a SPIR-V module binds (uniform blocks and their members, samplers, images, storage buffers, vertex inputs)
/// and rewrites descriptor set and binding decorations. Enough of SPIR-V for glslang's output; not a validator.
/// </summary>
internal sealed class SpirvReflection
{
    private const uint Magic = 0x07230203;
    private const int OpName = 5, OpMemberName = 6, OpEntryPoint = 15, OpExecutionMode = 16, OpTypeVoid = 19, OpTypeBool = 20,
        OpTypeInt = 21, OpTypeFloat = 22, OpTypeVector = 23, OpTypeMatrix = 24, OpTypeImage = 25, OpTypeSampler = 26,
        OpTypeSampledImage = 27, OpTypeArray = 28, OpTypeRuntimeArray = 29, OpTypeStruct = 30, OpTypePointer = 32,
        OpConstant = 43, OpVariable = 59, OpAccessChain = 65, OpInBoundsAccessChain = 66, OpDecorate = 71, OpMemberDecorate = 72;
    private const int DecorationBlock = 2, DecorationBufferBlock = 3, DecorationRowMajor = 4, DecorationArrayStride = 6,
        DecorationMatrixStride = 7, DecorationBuiltIn = 11, DecorationNonWritable = 24, DecorationLocation = 30,
        DecorationBinding = 33, DecorationDescriptorSet = 34, DecorationOffset = 35;
    private const int StorageUniformConstant = 0, StorageInput = 1, StorageUniform = 2, StorageOutput = 3, StorageStorageBuffer = 12;

    public readonly uint[] Words;
    public readonly List<SpirvResource> Resources = [];
    public readonly List<SpirvInput> Inputs = [];
    /// <summary>Stage inputs and outputs with a location: name, location and the word holding it.</summary>
    public readonly List<(string Name, int Location, int Word, bool Output)> Interface = [];
    /// <summary>Compute shaders: the work group size.</summary>
    public (int X, int Y, int Z) LocalSize = (1, 1, 1);

    private readonly Dictionary<uint, string> names = [];
    private readonly Dictionary<(uint, int), string> memberNames = [];
    private readonly Dictionary<uint, Dictionary<int, int>> decorations = [];
    private readonly Dictionary<uint, (int Set, int Binding)> decorationWords = [];
    private readonly Dictionary<uint, int> locationWords = [];
    private readonly Dictionary<(uint, int), Dictionary<int, int>> memberDecorations = [];
    private readonly Dictionary<uint, uint[]> types = [];
    private readonly Dictionary<uint, uint> constants = [];
    /// <summary>Access chains: base variable and first index (a constant's id), to tell which block members a stage reads.</summary>
    private readonly List<(uint Base, uint FirstIndex)> accessChains = [];

    public SpirvReflection(uint[] words)
    {
        Words = words;
        if (words.Length < 5 || words[0] != Magic)
            throw new GpuShaderException("Not a SPIR-V module.");
        var variables = new List<(uint Type, uint Id, int Storage)>();
        for (var at = 5; at < words.Length;)
        {
            var count = (int)(words[at] >> 16);
            var op = (int)(words[at] & 0xFFFF);
            if (count == 0)
                break;
            var operands = new ReadOnlySpan<uint>(words, at + 1, count - 1);
            switch (op)
            {
                case OpName:
                    names[operands[0]] = Text(operands[1..]);
                    break;
                case OpMemberName:
                    memberNames[(operands[0], (int)operands[1])] = Text(operands[2..]);
                    break;
                case OpExecutionMode when operands.Length >= 5 && operands[1] == 17: // LocalSize
                    LocalSize = ((int)operands[2], (int)operands[3], (int)operands[4]);
                    break;
                case OpDecorate:
                {
                    var target = operands[0];
                    var decoration = (int)operands[1];
                    if (!decorations.TryGetValue(target, out var list))
                        decorations[target] = list = [];
                    list[decoration] = operands.Length > 2 ? (int)operands[2] : 1;
                    if (decoration == DecorationLocation)
                        locationWords[target] = at + 3;
                    if (decoration is DecorationBinding or DecorationDescriptorSet)
                    {
                        var (set, binding) = decorationWords.GetValueOrDefault(target, (-1, -1));
                        if (decoration == DecorationBinding) binding = at + 3;
                        else set = at + 3;
                        decorationWords[target] = (set, binding);
                    }
                    break;
                }
                case OpMemberDecorate:
                {
                    var key = (operands[0], (int)operands[1]);
                    if (!memberDecorations.TryGetValue(key, out var list))
                        memberDecorations[key] = list = [];
                    list[(int)operands[2]] = operands.Length > 3 ? (int)operands[3] : 1;
                    break;
                }
                case >= OpTypeVoid and <= OpTypePointer:
                    types[operands[0]] = operands.ToArray().Prepend((uint)op).ToArray();
                    break;
                case OpConstant:
                    constants[operands[1]] = operands[2];
                    break;
                case OpVariable:
                    variables.Add((operands[0], operands[1], (int)operands[2]));
                    break;
                case OpAccessChain or OpInBoundsAccessChain when operands.Length >= 4:
                    accessChains.Add((operands[2], operands[3]));
                    break;
            }
            at += count;
        }
        foreach (var (pointerType, id, storage) in variables)
            Add(pointerType, id, storage);
    }

    private static string Text(ReadOnlySpan<uint> words)
    {
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(words);
        var end = bytes.IndexOf((byte)0);
        return System.Text.Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }

    private int Decoration(uint id, int decoration, int fallback = -1)
        => decorations.TryGetValue(id, out var list) && list.TryGetValue(decoration, out var value) ? value : fallback;

    private int MemberDecoration(uint id, int member, int decoration, int fallback = -1)
        => memberDecorations.TryGetValue((id, member), out var list) && list.TryGetValue(decoration, out var value) ? value : fallback;

    private void Add(uint pointerType, uint id, int storage)
    {
        if (!types.TryGetValue(pointerType, out var pointer) || pointer[0] != OpTypePointer)
            return;
        var type = pointer[3];
        var name = names.GetValueOrDefault(id, "");
        if (storage is StorageInput or StorageOutput && locationWords.TryGetValue(id, out var word) && Decoration(id, DecorationBuiltIn) < 0)
            Interface.Add((name, (int)Words[word], word, storage == StorageOutput));
        if (storage == StorageInput)
        {
            if (Decoration(id, DecorationBuiltIn) >= 0 || Decoration(id, DecorationLocation) < 0)
                return;
            var (scalar, components, _) = Scalar(type);
            Inputs.Add(new SpirvInput(Decoration(id, DecorationLocation), scalar, components));
            return;
        }
        if (storage is not (StorageUniformConstant or StorageUniform or StorageStorageBuffer))
            return;
        var arraySize = 1;
        while (types.TryGetValue(type, out var arrayType) && arrayType[0] is OpTypeArray or OpTypeRuntimeArray)
        {
            if (arrayType[0] == OpTypeArray)
                arraySize *= (int)constants.GetValueOrDefault(arrayType[3], 1u);
            type = arrayType[2];
        }
        if (!types.TryGetValue(type, out var shape))
            return;
        var (setWord, bindingWord) = decorationWords.GetValueOrDefault(id, (-1, -1));
        var resource = new SpirvResource
        {
            Name = name,
            BlockName = names.GetValueOrDefault(type, ""),
            Kind = SpirvResourceKind.Sampler,
            Set = Decoration(id, DecorationDescriptorSet, 0),
            Binding = Decoration(id, DecorationBinding, 0),
            SetWord = setWord,
            BindingWord = bindingWord,
            ArraySize = arraySize
        };
        switch (shape[0])
        {
            case OpTypeStruct:
            {
                var bufferBlock = Decoration(type, DecorationBufferBlock) >= 0;
                resource.Kind = storage == StorageStorageBuffer || bufferBlock ? SpirvResourceKind.StorageBuffer
                    : resource.Set == 1 && resource.Binding == 0 && resource.BlockName == "gl_DefaultUniformBlock" ? SpirvResourceKind.DefaultUniforms
                    : SpirvResourceKind.UniformBuffer;
                resource.Writable = resource.Kind == SpirvResourceKind.StorageBuffer && !AllMembersReadOnly(type, id);
                resource.Size = StructSize(type);
                if (resource.Kind == SpirvResourceKind.DefaultUniforms)
                {
                    // Members the stage reads: those an access chain from the block starts with.
                    var used = new HashSet<int>();
                    foreach (var (chainBase, firstIndex) in accessChains)
                        if (chainBase == id)
                            used.Add(constants.TryGetValue(firstIndex, out var index) ? (int)index : -1);
                    Flatten(type, "", 0, resource.Members, used.Contains(-1) ? null : used);
                }
                break;
            }
            case OpTypeSampledImage:
            {
                var image = types[shape[2]];
                Image(resource, image);
                resource.Kind = resource.Dim == SpirvDim.Buffer ? SpirvResourceKind.TexelBuffer : SpirvResourceKind.Sampler;
                break;
            }
            case OpTypeImage:
                Image(resource, shape);
                // Sampled 2 means a storage image.
                resource.Kind = shape[7] == 2
                    ? resource.Dim == SpirvDim.Buffer ? SpirvResourceKind.StorageTexelBuffer : SpirvResourceKind.StorageImage
                    : resource.Dim == SpirvDim.Buffer ? SpirvResourceKind.TexelBuffer : SpirvResourceKind.Sampler;
                resource.Writable = resource.Kind is SpirvResourceKind.StorageImage or SpirvResourceKind.StorageTexelBuffer
                    && Decoration(id, DecorationNonWritable) < 0;
                break;
            default:
                return;
        }
        Resources.Add(resource);
    }

    private bool AllMembersReadOnly(uint structType, uint variable)
    {
        if (Decoration(variable, DecorationNonWritable) >= 0)
            return true;
        var count = types[structType].Length - 2;
        for (var i = 0; i < count; i++)
            if (MemberDecoration(structType, i, DecorationNonWritable) < 0)
                return false;
        return count > 0;
    }

    private void Image(SpirvResource resource, uint[] image)
    {
        // OpTypeImage: result, sampled type, dim, depth, arrayed, ms, sampled, format.
        resource.SampledType = Scalar(image[2]).Scalar;
        resource.Dim = (SpirvDim)image[3];
        resource.Depth = image[4] == 1;
        resource.Arrayed = image[5] == 1;
    }

    private (UniformScalar Scalar, int Components, int Columns) Scalar(uint type)
    {
        if (!types.TryGetValue(type, out var shape))
            return (UniformScalar.Float, 1, 1);
        return shape[0] switch
        {
            OpTypeFloat => (UniformScalar.Float, 1, 1),
            OpTypeInt => (shape[3] == 1 ? UniformScalar.Int : UniformScalar.UInt, 1, 1),
            OpTypeBool => (UniformScalar.Bool, 1, 1),
            OpTypeVector => (Scalar(shape[2]).Scalar, (int)shape[3], 1),
            OpTypeMatrix => (Scalar(shape[2]).Scalar, Scalar(shape[2]).Components, (int)shape[3]),
            _ => (UniformScalar.Float, 1, 1)
        };
    }

    /// <summary>Lists a block's leaf members with full names ("light.color", "values[2]") and absolute offsets. With
    /// <paramref name="used"/>, the top-level members not in it are marked unused.</summary>
    private void Flatten(uint structType, string prefix, int baseOffset, List<SpirvMember> members, HashSet<int>? used = null)
    {
        var shape = types[structType];
        var count = shape.Length - 2;
        for (var i = 0; i < count; i++)
        {
            var memberType = shape[i + 2];
            var name = prefix + memberNames.GetValueOrDefault((structType, i), $"_{i}");
            var offset = baseOffset + MemberDecoration(structType, i, DecorationOffset, 0);
            var matrixStride = MemberDecoration(structType, i, DecorationMatrixStride, 16);
            var rowMajor = MemberDecoration(structType, i, DecorationRowMajor) >= 0;
            var first = members.Count;
            Member(memberType, name, offset, matrixStride, rowMajor, members);
            if (used != null && !used.Contains(i))
                for (var m = first; m < members.Count; m++)
                    members[m].Used = false;
        }
    }

    private void Member(uint type, string name, int offset, int matrixStride, bool rowMajor, List<SpirvMember> members)
    {
        var shape = types[type];
        if (shape[0] == OpTypeStruct)
        {
            Flatten(type, name + ".", offset, members);
            return;
        }
        if (shape[0] is OpTypeArray)
        {
            var length = (int)constants.GetValueOrDefault(shape[3], 1u);
            var stride = Decoration(type, DecorationArrayStride, 16);
            var element = types[shape[2]];
            if (element[0] == OpTypeStruct || element[0] == OpTypeArray)
            {
                for (var i = 0; i < length; i++)
                    Member(shape[2], $"{name}[{i}]", offset + i * stride, matrixStride, rowMajor, members);
                return;
            }
            var (scalar, components, columns) = Scalar(shape[2]);
            members.Add(new SpirvMember(name, offset, scalar, components, columns, matrixStride, length, stride, rowMajor));
            return;
        }
        var (s, c, cols) = Scalar(type);
        members.Add(new SpirvMember(name, offset, s, c, cols, matrixStride, 1, 0, rowMajor));
    }

    private int StructSize(uint structType)
    {
        var shape = types[structType];
        var size = 0;
        for (var i = 0; i < shape.Length - 2; i++)
        {
            var offset = MemberDecoration(structType, i, DecorationOffset, 0);
            size = Math.Max(size, offset + TypeSize(shape[i + 2], MemberDecoration(structType, i, DecorationMatrixStride, 16)));
        }
        return size;
    }

    private int TypeSize(uint type, int matrixStride)
    {
        var shape = types[type];
        switch (shape[0])
        {
            case OpTypeStruct:
                return (StructSize(type) + 15) & ~15;
            case OpTypeArray:
                return (int)constants.GetValueOrDefault(shape[3], 1u) * Decoration(type, DecorationArrayStride, 16);
            case OpTypeRuntimeArray:
                return 0;
            case OpTypeMatrix:
                return (int)shape[3] * matrixStride;
            case OpTypeVector:
                return (int)shape[3] * 4;
            default:
                return 4;
        }
    }

    /// <summary>Rewrites a resource's descriptor set and binding.</summary>
    public void Rebind(SpirvResource resource, int set, int binding)
    {
        if (resource.SetWord >= 0)
            Words[resource.SetWord] = (uint)set;
        if (resource.BindingWord >= 0)
            Words[resource.BindingWord] = (uint)binding;
        resource.Set = set;
        resource.Binding = binding;
    }
}

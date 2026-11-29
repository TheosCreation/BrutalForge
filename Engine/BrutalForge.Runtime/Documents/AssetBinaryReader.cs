using System.Buffers.Binary;
using System.Text;

namespace BrutalForge.Runtime.Documents;

// The verifier checks every offset before this reader touches it. Shared FlatBuffer
// string offsets are decoded once per document; strings remain immutable across copies.
internal sealed class AssetBinaryReader(byte[] bytes)
{
    private readonly Dictionary<int, string> strings = [];
    private int Int(int position) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(position, 4));
    private int Follow(int position) => position + Int(position);
    private int Field(int table, int slot)
    {
        var vtable = table - Int(table);
        var index = 4 + slot * 2;
        var offset = index + 2 <= BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(vtable, 2))
            ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(vtable + index, 2)) : 0;
        return offset == 0 ? -1 : table + offset;
    }
    private string? String(int table, int slot)
    {
        var field = Field(table, slot);
        if (field < 0)
            return null;
        var target = Follow(field);
        if (strings.TryGetValue(target, out var value))
            return value;
        value = Encoding.UTF8.GetString(bytes, target + 4, Int(target));
        strings.Add(target, value);
        return value;
    }
    internal AssetNode Read(string? expectedHash)
    {
        AssetBufferValidation.Verify(bytes);
        var root = Follow(0);
        var version = Field(root, 0);
        if ((version < 0 ? 1 : Int(version)) != 1 || String(root, 2) != AssetDocument.CompilerVersion
            || expectedHash != null && String(root, 1) != expectedHash)
            throw new InvalidDataException("Compiled asset is out of date.");
        var elements = Follow(Field(root, 3));
        var count = Int(elements);
        var nodes = new AssetNode[count];
        var depths = new int[count];
        for (var i = 0; i < count; i++)
        {
            var entry = Follow(elements + 4 + i * 4);
            var node = new AssetNode(String(entry, 0)!);
            nodes[i] = node;
            var attributesField = Field(entry, 2);
            if (attributesField >= 0)
            {
                var attributes = Follow(attributesField);
                var length = Int(attributes);
                for (var a = 0; a < length; a++)
                {
                    var attribute = Follow(attributes + 4 + a * 4);
                    node.AddLoadedProperty(String(attribute, 0)!, String(attribute, 1)!);
                }
            }
            if (String(entry, 3) is { } value)
                node.Value = value;
            var parentField = Field(entry, 1);
            var parent = parentField < 0 ? -1 : Int(parentField);
            if (i == 0)
            {
                if (parent != -1)
                    throw new InvalidDataException("Compiled root has a parent.");
            }
            else
            {
                if (parent < 0 || parent >= i)
                    throw new InvalidDataException("Invalid compiled parent index.");
                depths[i] = depths[parent] + 1;
                if (depths[i] > 512)
                    throw new InvalidDataException("Compiled hierarchy is too deep.");
                nodes[parent].AppendLoaded(node);
            }
        }
        return nodes[0];
    }
}

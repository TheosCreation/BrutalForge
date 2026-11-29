using System.Buffers.Binary;

namespace BrutalForge.Runtime.Documents;

// Schema-specific validation uses 32-bit positions throughout. The pinned upstream
// C# verifier narrows absolute vtable positions to Int16 and rejects large assets.
internal static class AssetBufferValidation
{
    internal static void Verify(byte[] bytes)
    {
        void Check(long position, long length)
        {
            if (position < 0 || length < 0 || position + length > bytes.Length)
                throw new InvalidDataException("Compiled asset offset is outside the buffer.");
        }
        int Int(int position)
        {
            Check(position, 4);
            return BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(position, 4));
        }
        ushort Short(int position)
        {
            Check(position, 2);
            return BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(position, 2));
        }
        int Follow(int position)
        {
            Check(position, 4);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position, 4));
            var target = (long)position + offset;
            Check(target, 4);
            return (int)target;
        }
        int Field(int table, int slot, bool required = false, int size = 4)
        {
            Check(table, 4);
            var vtable = (long)table - Int(table);
            Check(vtable, 4);
            var address = (int)vtable;
            var length = Short(address);
            var objectSize = Short(address + 2);
            if (length < 4 || (length & 1) != 0 || objectSize < 4)
                throw new InvalidDataException("Malformed compiled asset table.");
            Check(address, length);
            Check(table, objectSize);
            var index = 4 + slot * 2;
            var offset = index + 2 <= length ? Short(address + index) : 0;
            if (offset == 0)
            {
                if (required)
                    throw new InvalidDataException("Compiled asset lacks a required field.");
                return -1;
            }
            if (offset < 4 || offset + size > objectSize)
                throw new InvalidDataException("Compiled asset field is outside its table.");
            Check((long)table + offset, size);
            return table + offset;
        }
        void String(int field)
        {
            if (field < 0)
                return;
            var start = Follow(field);
            var length = Int(start);
            Check((long)start + 4, (long)length + 1);
            if (length < 0 || bytes[start + 4 + length] != 0)
                throw new InvalidDataException("Invalid compiled asset string.");
        }
        (int Start, int Count) Vector(int field)
        {
            if (field < 0)
                return (0, 0);
            var start = Follow(field);
            var length = Int(start);
            if (length is < 0 or > 2_000_000)
                throw new InvalidDataException("Invalid compiled asset vector count.");
            Check((long)start + 4, (long)length * 4);
            return (start + 4, length);
        }
        Check(0, 12);
        if (!bytes.AsSpan(4, 4).SequenceEqual("BFAS"u8))
            throw new InvalidDataException("Incorrect compiled asset identifier.");
        var root = Follow(0);
        Field(root, 0);
        String(Field(root, 1, true));
        String(Field(root, 2, true));
        var nodes = Vector(Field(root, 3, true));
        if (nodes.Count == 0)
            throw new InvalidDataException("Compiled asset has no root element.");
        long attributeCount = 0;
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = Follow(nodes.Start + i * 4);
            String(Field(node, 0, true));
            Field(node, 1);
            String(Field(node, 3));
            var attributes = Vector(Field(node, 2));
            attributeCount += attributes.Count;
            if (attributeCount > 4_000_000)
                throw new InvalidDataException("Compiled asset exceeds the attribute budget.");
            for (var j = 0; j < attributes.Count; j++)
            {
                var attr = Follow(attributes.Start + j * 4);
                String(Field(attr, 0, true));
                String(Field(attr, 1, true));
            }
        }
    }
}

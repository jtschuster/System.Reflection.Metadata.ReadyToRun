// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Internal.Runtime;

using Xunit;

namespace System.Reflection.Metadata.ReadyToRun.Tests;

public sealed class FixupCellHandleTests
{
    private static readonly byte[] Fixups = [0x21, 0x43, 0x20, 0x04, 0x00];

    public static TheoryData<ReadyToRunSectionType> EntrySections => new()
    {
        ReadyToRunSectionType.MethodDefEntryPoints,
        ReadyToRunSectionType.InstanceMethodEntryPoints,
    };

    [Theory]
    [MemberData(nameof(EntrySections))]
    public void EntryHandlesPreserveImageOffsetsAndNibbles(ReadyToRunSectionType type)
    {
        (byte[] content, int[] offsets) = BuildContent(type, [Id(7, fixups: true), .. Fixups]);
        using ReadyToRunReader reader = CreateReader(type, content);
        ReadyToRunSection section = Assert.Single(reader.GetSections());
        EntryAccess entry = GetEntries(reader, type)[0];
        int sectionOffset = (int)reader.GetOffsetForRVA(section.RelativeVirtualAddress);
        int listOffset = sectionOffset + offsets[0] + 1;
        var listHandle = (FixupCellListHandle)(uint)offsets[0];

        Assert.Equal(listHandle, entry.List);
        Assert.Equal((FixupCellListImageOffset)listOffset, reader.GetFixupCellListImageOffset(section, listHandle));
        FixupCellHandle[] handles = entry.GetHandles().ToArray();
        Assert.Equal(
            [Handle(listOffset, 1), Handle(listOffset + 1, 0), Handle(listOffset + 1, 1), Handle(listOffset + 3, 0)],
            handles);
        Assert.Equal(4, handles.Distinct().Count());
        Assert.Equal(entry.GetHandles().ToArray(), handles);
        Assert.Equal([(1u, 2u), (1u, 5u), (1u, 9u), (3u, 4u)], handles.Select(handle => Values(entry.Resolve(reader, handle))).ToArray());
        Assert.Equal([(1u, 2u), (1u, 5u), (1u, 9u), (3u, 4u)], reader.GetFixupCells(section, listHandle).Select(Values).ToArray());
        Assert.Equal((RuntimeFunctionIndex)7, GetRuntimeIndex(reader, type, 0));
    }

    [Theory]
    [MemberData(nameof(EntrySections))]
    public void BackReferencesSharePhysicalHandlesBetweenDistinctEntries(ReadyToRunSectionType type)
    {
        (byte[] content, int[] offsets) = BuildContent(type,
            [Id(1, fixups: true), .. Fixups],
            [Id(2, fixups: true, backReference: true), 0],
            [Id(3, fixups: true, backReference: true), 0],
            [Id(4, fixups: false)]);
        for (int i = 1; i <= 2; i++)
            content[offsets[i] + 1] = EncodeUnsigned((uint)(offsets[i] - offsets[0]))[0];

        using ReadyToRunReader reader = CreateReader(type, content);
        ReadyToRunSection section = Assert.Single(reader.GetSections());
        EntryAccess[] entries = GetEntries(reader, type);
        Assert.Equal(4, entries.Length);
        Assert.Equal((FixupCellListHandle)offsets[0], entries[0].List);
        Assert.Equal((FixupCellListHandle)offsets[1], entries[1].List);
        Assert.Equal((FixupCellListHandle)offsets[2], entries[2].List);
        Assert.Null(entries[3].List);
        Assert.Empty(entries[3].GetHandles());
        Assert.Throws<ArgumentException>(() => entries[3].Resolve(reader, default));

        FixupCellHandle[] handles = entries[0].GetHandles().ToArray();
        for (int i = 1; i <= 2; i++)
        {
            Assert.Equal(handles, entries[i].GetHandles().ToArray());
            Assert.Equal((FixupCellListImageOffset)((int)reader.GetOffsetForRVA(section.RelativeVirtualAddress) + offsets[0] + 1),
                reader.GetFixupCellListImageOffset(section, entries[i].List!.Value));
            for (int j = 0; j < handles.Length; j++)
                Assert.Equal(Values(entries[0].Resolve(reader, handles[j])), Values(entries[i].Resolve(reader, handles[j])));
            Assert.Equal(reader.GetFixupCells(section, entries[0].List!.Value).Select(Values), reader.GetFixupCells(section, entries[i].List!.Value).Select(Values));
        }
    }

    [Theory]
    [MemberData(nameof(EntrySections))]
    public void BackReferencesCanHaveMultiByteDeltas(ReadyToRunSectionType type)
    {
        byte[] first = [Id(1, fixups: true), .. Fixups, .. new byte[135]];
        (byte[] content, int[] offsets) = BuildContent(type, first,
            [Id(2, fixups: true, backReference: true), 0, 0]);
        byte[] delta = EncodeUnsigned((uint)(offsets[1] - offsets[0]));
        Assert.Equal(2, delta.Length);
        delta.CopyTo(content, offsets[1] + 1);

        using ReadyToRunReader reader = CreateReader(type, content);
        ReadyToRunSection section = Assert.Single(reader.GetSections());
        EntryAccess[] entries = GetEntries(reader, type);
        Assert.Equal(entries[0].GetHandles().ToArray(), entries[1].GetHandles().ToArray());
        Assert.Equal((FixupCellListImageOffset)((int)reader.GetOffsetForRVA(section.RelativeVirtualAddress) + offsets[0] + 1),
            reader.GetFixupCellListImageOffset(section, entries[1].List!.Value));
        Assert.Equal((1u, 9u), Values(entries[1].Resolve(reader, entries[1].GetHandles().ElementAt(2))));
    }

    [Theory]
    [MemberData(nameof(EntrySections))]
    public void RejectsForeignEntriesAndNonCellPositions(ReadyToRunSectionType type)
    {
        (byte[] content, int[] offsets) = BuildContent(type,
            [Id(1, fixups: true), .. Fixups],
            [Id(2, fixups: true), 0x04, 0x00, 0x00]);
        using ReadyToRunReader reader = CreateReader(type, content);
        using ReadyToRunReader foreignReader = CreateReader(type, content);
        ReadyToRunSection section = Assert.Single(reader.GetSections());
        int sectionOffset = (int)reader.GetOffsetForRVA(section.RelativeVirtualAddress);
        EntryAccess[] entries = GetEntries(reader, type);
        EntryAccess foreign = GetEntries(foreignReader, type)[0];
        FixupCellHandle first = entries[0].GetHandles().First();
        FixupCellHandle otherList = entries[1].GetHandles().Single();

        Assert.Throws<ArgumentException>(() => entries[0].Resolve(foreignReader, first));
        Assert.Throws<ArgumentException>(() => foreign.Resolve(reader, first));
        Assert.Throws<ArgumentException>(() => entries[0].Resolve(reader, otherList));
        Assert.Throws<ArgumentOutOfRangeException>(() => entries[1].Resolve(reader, first));
        Assert.Throws<ArgumentException>(() => entries[0].Resolve(reader, Handle(sectionOffset + offsets[0] + 1, 0))); // table index
        Assert.Throws<ArgumentException>(() => entries[0].Resolve(reader, Handle(sectionOffset + offsets[0] + 3, 0))); // cell terminator
        Assert.Throws<ArgumentException>(() => entries[0].Resolve(reader, Handle(sectionOffset + offsets[0] + 3, 1))); // table delta
        Assert.Throws<ArgumentException>(() => entries[0].Resolve(reader, Handle(sectionOffset + offsets[0] + 5, 1))); // padding after terminators
        Assert.Throws<ArgumentOutOfRangeException>(() => entries[0].Resolve(reader, Handle(sectionOffset - 1, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => entries[0].Resolve(reader, Handle(sectionOffset + section.Size, 0)));
        Assert.Throws<BadImageFormatException>(() => reader.GetFixupCellListImageOffset(section, (FixupCellListHandle)uint.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixupCellHandle((ImageOffset)0, 2));

        using ReadyToRunReader wrongSectionReader = CreateReader(ReadyToRunSectionType.CompilerIdentifier, [0]);
        Assert.Throws<ArgumentException>(() => wrongSectionReader.GetFixupCells(Assert.Single(wrongSectionReader.GetSections()), entries[0].List!.Value));
    }

    [Theory]
    [MemberData(nameof(EntrySections))]
    public void EntryHandlesAreLazyAndResolutionStopsAtTheMatchingCell(ReadyToRunSectionType type)
    {
        (byte[] content, _) = BuildContent(type, [Id(1, fixups: true), 0x21]);
        using ReadyToRunReader reader = CreateReader(type, content);
        ReadyToRunSection section = Assert.Single(reader.GetSections());
        EntryAccess entry = GetEntries(reader, type)[0];
        IEnumerable<FixupCellHandle> handles = entry.GetHandles();
        using IEnumerator<FixupCellHandle> enumerator = handles.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        Assert.Equal((1u, 2u), Values(entry.Resolve(reader, enumerator.Current)));
        Assert.Throws<BadImageFormatException>(() => enumerator.MoveNext());
        Assert.Throws<BadImageFormatException>(() => reader.GetFixupCells(section, entry.List!.Value));
    }

    [Theory]
    [MemberData(nameof(EntrySections))]
    public void CumulativeOverflowIsRejected(ReadyToRunSectionType type)
    {
        foreach (byte[] data in new[]
        {
            Nibbles(1, uint.MaxValue, 1),
            Nibbles(uint.MaxValue, 1, 0, 1),
        })
        {
            (byte[] content, _) = BuildContent(type, [Id(1, fixups: true), .. data]);
            using ReadyToRunReader reader = CreateReader(type, content);
            ReadyToRunSection section = Assert.Single(reader.GetSections());
            EntryAccess entry = GetEntries(reader, type)[0];
            using IEnumerator<FixupCellHandle> handles = entry.GetHandles().GetEnumerator();
            Assert.True(handles.MoveNext());
            Assert.NotNull(entry.Resolve(reader, handles.Current));
            Assert.Throws<BadImageFormatException>(() => handles.MoveNext());
            Assert.Throws<BadImageFormatException>(() => reader.GetFixupCells(section, entry.List!.Value));
        }
    }

    [Fact]
    public void PublicHandleHasValueEqualityAndExplicitNibblePosition()
    {
        FixupCellHandle handle = new((ImageOffset)123, 1);
        Assert.Equal((ImageOffset)123, handle.ImageOffset);
        Assert.Equal(1, handle.NibbleIndex);
        Assert.Equal(handle, new FixupCellHandle((ImageOffset)123, 1));
        Assert.NotEqual(handle, new FixupCellHandle((ImageOffset)123, 0));
        Assert.NotEqual(handle, new FixupCellHandle((ImageOffset)124, 1));
        Assert.Equal(0, default(FixupCellHandle).NibbleIndex);
    }

    private static FixupCellHandle Handle(int offset, int nibble) => new((ImageOffset)offset, nibble);

    private static (uint, uint) Values(FixupCellRef cell) => ((uint)cell.TableIndex, (uint)cell.CellIndex);

    private static byte Id(uint index, bool fixups, bool backReference = false)
        => (byte)(fixups ? (index << 3) | (backReference ? 6u : 2u) : index << 2);

    private static ReadyToRunReader CreateReader(ReadyToRunSectionType type, byte[] content)
        => new(WebcilImageBuilder.BuildRawWebcil(24, 0, [new WebcilImageBuilder.R2RSectionSpec(type, content)]));

    private static RuntimeFunctionIndex GetRuntimeIndex(ReadyToRunReader reader, ReadyToRunSectionType type, int index)
    {
        ReadyToRunSection section = Assert.Single(reader.GetSections());
        if (type == ReadyToRunSectionType.MethodDefEntryPoints)
            return reader.EnumerateMethodDefEntryPoints(reader.GetMethodDefEntryPointsTable(section)).ElementAt(index).Entry.EntryPointIndex;
        InstanceMethodHashTableHandle table = reader.GetInstanceMethodEntryPointsTable(section);
        return reader.GetInstanceMethodEntry(table, reader.EnumerateInstanceMethodEntries(table).ElementAt(index).Handle).EntryPointIndex;
    }

    private static EntryAccess[] GetEntries(ReadyToRunReader reader, ReadyToRunSectionType type)
    {
        ReadyToRunSection section = Assert.Single(reader.GetSections());
        if (type == ReadyToRunSectionType.MethodDefEntryPoints)
        {
            MethodDefEntryPointsTable table = reader.GetMethodDefEntryPointsTable(section);
            MethodDefEntry[] entries = reader.EnumerateMethodDefEntryPoints(table).Select(item => item.Entry).ToArray();
            for (int i = 0; i < entries.Length; i++)
            {
                Assert.True(reader.TryGetMethodDefEntryPoint(table, (MethodRid)(i * 16 + 1), out MethodDefEntry found));
                Assert.Equal(entries[i].FixupCellList, found.FixupCellList);
            }
            return entries.Select(entry => new EntryAccess(entry.FixupCellList, entry.GetFixupCells, (owner, handle) => owner.GetFixupCell(entry, handle))).ToArray();
        }

        InstanceMethodHashTableHandle instanceTable = reader.GetInstanceMethodEntryPointsTable(section);
        InstanceMethodEntry[] instanceEntries = reader.EnumerateInstanceMethodEntries(instanceTable)
            .Select(item => reader.GetInstanceMethodEntry(instanceTable, item.Handle)).ToArray();
        for (int i = 0; i < instanceEntries.Length; i++)
        {
            InstanceMethodEntryHandle? found = reader.LookupInstanceMethodEntry(instanceTable, i, signature => (uint)signature.Rid == (uint)i + 1);
            Assert.NotNull(found);
            Assert.Equal(instanceEntries[i].FixupCellList, reader.GetInstanceMethodEntry(instanceTable, found!.Value).FixupCellList);
        }
        return instanceEntries.Select(entry => new EntryAccess(entry.FixupCellList, entry.GetFixupCells, (owner, handle) => owner.GetFixupCell(entry, handle))).ToArray();
    }

    private static (byte[] Content, int[] IdOffsets) BuildContent(ReadyToRunSectionType type, params byte[][] payloads)
    {
        var content = new List<byte>();
        var offsets = new int[payloads.Length];
        if (type == ReadyToRunSectionType.MethodDefEntryPoints)
        {
            // One NativeArray block per entry: local slot 0 is a single leaf node.
            int count = (payloads.Length - 1) * 16 + 1;
            byte[] header = EncodeUnsigned((uint)count << 2);
            content.AddRange(header);
            int baseOffset = header.Length;
            content.AddRange(new byte[payloads.Length]);
            for (int i = 0; i < payloads.Length; i++)
            {
                content[baseOffset + i] = (byte)(content.Count - baseOffset);
                content.Add(0);
                offsets[i] = content.Count;
                content.AddRange(payloads[i]);
            }
        }
        else
        {
            // A single NativeHashtable bucket; each record uses a two-byte positive signed delta.
            int dataStart = 3 + 3 * payloads.Length;
            content.AddRange([(byte)0, (byte)2, (byte)(dataStart - 1)]);
            content.AddRange(new byte[3 * payloads.Length]);
            int nextOffset = dataStart;
            for (int i = 0; i < payloads.Length; i++)
            {
                int origin = 4 + 3 * i;
                content[3 + 3 * i] = (byte)i;
                int delta = nextOffset - origin;
                content[origin] = (byte)((delta << 2) | 1);
                content[origin + 1] = (byte)(delta >> 6);
                content.AddRange([0, (byte)(i + 1)]);
                offsets[i] = content.Count;
                content.AddRange(payloads[i]);
                nextOffset = content.Count;
            }
        }
        return (content.ToArray(), offsets);
    }

    private static byte[] Nibbles(params uint[] values)
    {
        var nibbles = new List<byte>();
        foreach (uint value in values)
        {
            uint remainder = value;
            var chunks = new List<byte>();
            do
            {
                chunks.Add((byte)(remainder & 7));
                remainder >>= 3;
            } while (remainder != 0);
            for (int i = chunks.Count - 1; i >= 0; i--)
                nibbles.Add((byte)(chunks[i] | (i == 0 ? 0 : 8)));
        }

        byte[] bytes = new byte[(nibbles.Count + 1) / 2];
        for (int i = 0; i < nibbles.Count; i++)
            bytes[i / 2] |= (byte)(nibbles[i] << (4 * (i % 2)));
        return bytes;
    }

    private static byte[] EncodeUnsigned(uint value)
    {
        if (value <= 0x7F)
            return [(byte)(value << 1)];
        if (value <= 0x3FFF)
            return [(byte)((value << 2) | 1), (byte)(value >> 6)];
        throw new ArgumentOutOfRangeException(nameof(value));
    }

    private sealed record EntryAccess(
        FixupCellListHandle? List,
        Func<IEnumerable<FixupCellHandle>> GetHandles,
        Func<ReadyToRunReader, FixupCellHandle, FixupCellRef> Resolve);
}

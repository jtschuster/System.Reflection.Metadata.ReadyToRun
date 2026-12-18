// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;


namespace System.Reflection.Metadata.ReadyToRun
{
    /// <summary>
    /// Structural projection of the MethodDefEntryPoints NativeArray section.
    /// Each entry maps a MethodDef RID to its RuntimeFunction index and the
    /// fixup cell references (import section table + cell index pairs) it needs
    /// resolved before execution.
    /// </summary>
    /// <remarks>
    /// <code>
    /// NativeArray: MethodDef RID - 1 -> payload
    /// payload:     DecodeUnsigned(id) [optional fixup-list back-reference]
    /// </code>
    /// Crossgen2 emitter: <c>MethodEntryPointTableNode</c>.
    /// </remarks>
    public sealed class MethodDefEntryPointsTable
    {
        /// <summary>
        /// NativeArray whose slot <c>rowId - 1</c> stores the MethodDef entry payload for MethodDef row ID <c>rowId</c>.
        /// </summary>
        public NativeArrayHandle Entries { get; }

        /// <summary>
        /// Number of MethodDef row ID slots represented by the underlying NativeArray.
        /// </summary>
        public int EntryCount => Entries.Count;

        internal int SectionSize { get; }

        internal MethodDefEntryPointsTable(NativeArrayHandle entries, int sectionSize)
        {
            Entries = entries;
            SectionSize = sectionSize;
        }
    }

    public partial class ReadyToRunReader
    {
        public MethodDefEntryPointsTable GetMethodDefEntryPointsTable(ReadyToRunSection section)
        {
            int sectionOffset = ValidateAndGetSectionOffset(
                section,
                Internal.Runtime.ReadyToRunSectionType.MethodDefEntryPoints,
                nameof(GetMethodDefEntryPointsTable));
            uint sectionEndOffset = checked((uint)(sectionOffset + section.Size));
            NativeArray methodEntryPoints = new NativeArray(_nativeReader, (uint)sectionOffset, sectionEndOffset);
            uint encodedCount = methodEntryPoints.GetCount();
            if (encodedCount > int.MaxValue)
                throw new BadImageFormatException("MethodDefEntryPoints count exceeds the supported range.");

            var entries = new NativeArrayHandle(sectionOffset, (int)encodedCount);
            return new MethodDefEntryPointsTable(entries, section.Size);
        }

        public bool TryGetMethodDefEntryPoint(MethodDefEntryPointsTable table, MethodRid methodRid, out MethodDefEntry entry)
        {
            EnsureSemanticDecodingSupported(nameof(TryGetMethodDefEntryPoint));
            ArgumentNullException.ThrowIfNull(table);
            int rowId = (int)methodRid;
            if (rowId <= 0 || rowId > table.EntryCount)
                throw new ArgumentOutOfRangeException(nameof(methodRid));

            NativeArray methodEntryPoints = GetNativeArray(table);
            int offset = 0;
            if (!methodEntryPoints.TryGetAt((uint)(rowId - 1), ref offset))
            {
                entry = null;
                return false;
            }

            entry = DecodeMethodDefEntryPoint(offset, table);
            return true;
        }

        public IEnumerable<(MethodRid MethodRid, MethodDefEntry Entry)> EnumerateMethodDefEntryPoints(MethodDefEntryPointsTable table)
        {
            EnsureSemanticDecodingSupported(nameof(EnumerateMethodDefEntryPoints));
            ArgumentNullException.ThrowIfNull(table);
            NativeArray methodEntryPoints = GetNativeArray(table);
            for (int rowId = 1; rowId <= table.EntryCount; rowId++)
            {
                int offset = 0;
                if (methodEntryPoints.TryGetAt((uint)(rowId - 1), ref offset))
                    yield return ((MethodRid)rowId, DecodeMethodDefEntryPoint(offset, table));
            }
        }

        private NativeArray GetNativeArray(MethodDefEntryPointsTable table)
            => new NativeArray(_nativeReader, (uint)table.Entries.Offset, checked((uint)(table.Entries.Offset + table.SectionSize)));

        private MethodDefEntry DecodeMethodDefEntryPoint(int offset, MethodDefEntryPointsTable table)
        {
            int sectionOffset = table.Entries.Offset;
            int sectionEndOffset = sectionOffset + table.SectionSize;
            (RuntimeFunctionIndex runtimeFunctionIndex, FixupCellListHandle? fixupCellListHandle) =
                DecodeRuntimeFunctionIdAndFixupCellList(offset, sectionOffset, sectionEndOffset);
            return new MethodDefEntry(runtimeFunctionIndex, fixupCellListHandle,
                new FixupCellListContext(this, sectionOffset, sectionEndOffset, offset, fixupCellListHandle));
        }
    }

    /// <summary>
    /// One MethodDefEntryPoints payload containing the runtime function index and optional fixup-list handle.
    /// </summary>
    /// <remarks>
    /// <code>
    /// id bit 0 = has fixups; bit 1 = fixup list is back-referenced
    /// runtime-function index = id shifted right by 1 (or 2 when fixups are present)
    /// </code>
    /// </remarks>
    public sealed class MethodDefEntry
    {
        /// <summary>Index into the RuntimeFunctions array.</summary>
        public RuntimeFunctionIndex EntryPointIndex { get; }

        /// <summary>
        /// Handle to the encoded fixup-list reference, relative to the MethodDefEntryPoints section.
        /// </summary>
        public FixupCellListHandle? FixupCellList { get; }

        internal FixupCellListContext FixupContext { get; }

        /// <summary>Lazily enumerates handles to encoded fixup cells; resolve each with the owning reader and this entry.</summary>
        public IEnumerable<FixupCellHandle> GetFixupCells() => FixupContext.GetFixupCells();

        internal MethodDefEntry(RuntimeFunctionIndex entryPointIndex, FixupCellListHandle? fixupCellListHandle, FixupCellListContext fixupContext)
        {
            EntryPointIndex = entryPointIndex;
            FixupCellList = fixupCellListHandle;
            FixupContext = fixupContext;
        }
    }

    /// <summary>
    /// A reference to a single fixup cell: identifies the import section and
    /// entry index within that section.
    /// </summary>
    public sealed class FixupCellRef
    {
        /// <summary>Index of the import section in the ImportSections array.</summary>
        public ImportSectionIndex TableIndex { get; }

        /// <summary>Index of the entry within the import section.</summary>
        public ImportCellIndex CellIndex { get; }

        internal FixupCellRef(ImportSectionIndex tableIndex, ImportCellIndex cellIndex)
        {
            TableIndex = tableIndex;
            CellIndex = cellIndex;
        }
    }

    /// <summary>Opaque handle representing an index into the RuntimeFunctions table.</summary>
}

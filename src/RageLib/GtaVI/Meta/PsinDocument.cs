/**********************************************************************\

 RageLib - SparkIV
 GTA VI binary metadata ("PSIN" members, .zmt): the table form.

 Sections, each framed by a big-endian {ident, length}: PSIN LSCH LENM LSNS LGID LRSC CHKS; the records inside are
 little-endian. LRSC (0x40 bytes, marker "0DRP") states the root block (+0x10), the class, enum and block counts
 (+0x38 / +0x3A / +0x3C). LSCH: per class a 32-byte header {u32 name hash, u32 signature, u8 flags, u8 align, 6 pad,
 u64, u32 size, u16 version, u16 member count}, then all members, 16 bytes each {u32 name hash, u32 offset, u8 type,
 u8, u16, u32}. LENM: 24-byte enum headers {u32 name hash, ..., u32 value count at +0x10}, then 16-byte values
 {i64 value, u32 name hash, u32}. PSIN: at +8 one 16-byte row per block {u32 type, u32 size}, then the blocks, each
 on 16 bytes. A pointer names a block (bits 0-11, from 1) and an offset (bits 20-31 of the low word, then the high
 word's top byte as bits 12-19). Layout as also read by OpenRage (MIT; its table_form reader); names are joaat hashes.

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU General Public License for more details.

\**********************************************************************/

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

#nullable enable

namespace RageLib.GtaVI.Meta
{
  public sealed class PsinDocument
  {
    public sealed class Member
    {
      public uint Name;
      public uint Offset;
      public byte Type;
      public byte Sub;
      public ushort Index;
      public uint Ref;
    }

    public sealed class Class
    {
      public uint Name;
      public uint Size;
      public readonly List<Member> Members = new List<Member>();
      /// <summary>The member called <paramref name="name"/>, or null.</summary>
      public Member? this[uint name] => Members.FirstOrDefault(m => m.Name == name);
    }

    public sealed class Enum
    {
      public uint Name;
      public readonly List<(long Value, uint Name)> Values = new List<(long, uint)>();
    }

    public sealed class Block
    {
      public uint Type;
      public byte[] Data = Array.Empty<byte>();
    }

    public readonly Dictionary<uint, Class> Classes = new Dictionary<uint, Class>();
    public readonly Dictionary<uint, Enum> Enums = new Dictionary<uint, Enum>();
    public readonly List<Block> Blocks = new List<Block>();
    /// <summary>The block that holds the root structure, from 1.</summary>
    public int RootBlock;
    /// <summary>The idents of the sections in file order.</summary>
    public readonly List<string> Sections = new List<string>();

    public Block? Root => RootBlock >= 1 && RootBlock <= Blocks.Count ? Blocks[RootBlock - 1] : null;

    /// <summary>True if <paramref name="data"/> starts with a PSIN section followed by LSCH (the table form).</summary>
    public static bool IsTableForm(ReadOnlySpan<byte> data)
    {
      if (data.Length < 16 || BinaryPrimitives.ReadUInt32BigEndian(data) != 0x5053494E) return false;
      uint len = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4));
      return len >= 8 && len + 8 <= data.Length && BinaryPrimitives.ReadUInt32BigEndian(data.Slice((int)len)) == 0x4C534348;
    }

    public static PsinDocument Read(byte[] data)
    {
      if (!IsTableForm(data)) throw new InvalidDataException("This is not GTA VI table-form metadata (PSIN, LSCH …).");
      var doc = new PsinDocument();
      var sections = new Dictionary<string, (int start, int length)>();
      for (int at = 0; at + 8 <= data.Length;)
      {
        string ident = System.Text.Encoding.ASCII.GetString(data, at, 4);
        int length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at + 4));
        if (length < 8 || at + length > data.Length) throw new InvalidDataException($"Section {ident} runs past the file.");
        doc.Sections.Add(ident);
        sections.TryAdd(ident, (at, length));
        at += length;
      }
      if (!sections.TryGetValue("LRSC", out var lrscAt) || lrscAt.length < 8 + 0x40)
        throw new InvalidDataException("The metadata has no LRSC section.");
      var lrsc = data.AsSpan(lrscAt.start + 8, lrscAt.length - 8);
      doc.RootBlock = (int)BinaryPrimitives.ReadUInt32LittleEndian(lrsc.Slice(0x10));
      int classCount = BinaryPrimitives.ReadUInt16LittleEndian(lrsc.Slice(0x38));
      int enumCount = BinaryPrimitives.ReadUInt16LittleEndian(lrsc.Slice(0x3A));
      int blockCount = BinaryPrimitives.ReadUInt16LittleEndian(lrsc.Slice(0x3C));

      // classes
      var lschAt = sections["LSCH"];
      var lsch = data.AsSpan(lschAt.start + 8, lschAt.length - 8);
      int m = 32 * classCount;
      for (int c = 0; c < classCount; c++)
      {
        var h = lsch.Slice(32 * c, 32);
        var cls = new Class { Name = BinaryPrimitives.ReadUInt32LittleEndian(h), Size = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(24)) };
        int count = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(30));
        for (int k = 0; k < count; k++, m += 16)
        {
          var r = lsch.Slice(m, 16);
          cls.Members.Add(new Member
          {
            Name = BinaryPrimitives.ReadUInt32LittleEndian(r),
            Offset = BinaryPrimitives.ReadUInt32LittleEndian(r.Slice(4)),
            Type = r[8],
            Sub = r[9],
            Index = BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(10)),
            Ref = BinaryPrimitives.ReadUInt32LittleEndian(r.Slice(12)),
          });
        }
        doc.Classes[cls.Name] = cls;
      }

      // enums
      if (sections.TryGetValue("LENM", out var lenmAt))
      {
        var lenm = data.AsSpan(lenmAt.start + 8, lenmAt.length - 8);
        int v = 24 * enumCount;
        for (int e = 0; e < enumCount; e++)
        {
          var h = lenm.Slice(24 * e, 24);
          var en = new Enum { Name = BinaryPrimitives.ReadUInt32LittleEndian(h) };
          int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(0x10));
          for (int k = 0; k < count; k++, v += 16)
            en.Values.Add((BinaryPrimitives.ReadInt64LittleEndian(lenm.Slice(v)), BinaryPrimitives.ReadUInt32LittleEndian(lenm.Slice(v + 8))));
          doc.Enums[en.Name] = en;
        }
      }

      // blocks
      var psinAt = sections["PSIN"];
      var psin = data.AsSpan(psinAt.start, psinAt.length);
      int dataAt = 8 + 16 * blockCount;
      for (int b = 0; b < blockCount; b++)
      {
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(psin.Slice(8 + 16 * b));
        int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(psin.Slice(12 + 16 * b));
        dataAt = (dataAt + 15) & ~15;
        if (size < 0 || dataAt + size > psin.Length) throw new InvalidDataException($"Block {b + 1} runs past the PSIN section.");
        doc.Blocks.Add(new Block { Type = type, Data = psin.Slice(dataAt, size).ToArray() });
        dataAt += size;
      }
      return doc;
    }

    /// <summary>The block (from 1) and offset a stored pointer names; block 0 = null.</summary>
    public static (int block, int offset) Pointer(ulong raw)
    {
      uint low = (uint)raw, high = (uint)(raw >> 32);
      return ((int)(low & 0xFFF), (int)((low >> 20) | ((high >> 24) << 12)));
    }

    /// <summary>The bytes from the place a pointer names, or an empty span.</summary>
    public ReadOnlySpan<byte> At(ulong raw)
    {
      var (block, offset) = Pointer(raw);
      if (block < 1 || block > Blocks.Count) return ReadOnlySpan<byte>.Empty;
      var data = Blocks[block - 1].Data;
      return offset <= data.Length ? data.AsSpan(offset) : ReadOnlySpan<byte>.Empty;
    }

    /// <summary>joaat as RAGE's parser hashes member and type names (case kept).</summary>
    public static uint Joaat(string s)
    {
      uint h = 0;
      foreach (char c in s)
      {
        h += (byte)c; h += h << 10; h ^= h >> 6;
      }
      h += h << 3; h ^= h >> 11; h += h << 15;
      return h;
    }

    /// <summary>A summary of the document for types SparkIV does not show yet: its root, classes and blocks.</summary>
    public string Summary(Func<uint, string?> name)
    {
      string N(uint h) => name(h) ?? "hash_" + h.ToString("X8");
      var sb = new System.Text.StringBuilder();
      sb.Append("<!-- GTA VI binary metadata (table form): sections ").Append(string.Join(" ", Sections)).Append(" -->\n");
      sb.Append("<!-- SparkIV shows the values of rage::sysParsedDataFile documents; for this type only its layout. -->\n");
      sb.Append("<metadata root=\"").Append(Root != null ? N(Root.Type) : "?").Append("\" blocks=\"").Append(Blocks.Count).Append("\">\n");
      foreach (var c in Classes.Values)
      {
        sb.Append("  <class name=\"").Append(N(c.Name)).Append("\" size=\"0x").Append(c.Size.ToString("X")).Append("\">\n");
        foreach (var mem in c.Members)
          sb.Append("    <member name=\"").Append(mem.Name == 0x100 ? "(array element)" : N(mem.Name)).Append("\" offset=\"0x").Append(mem.Offset.ToString("X"))
            .Append("\" type=\"0x").Append(mem.Type.ToString("X2")).Append("\"").Append(mem.Ref != 0 ? " ref=\"" + N(mem.Ref) + "\"" : "").Append(" />\n");
        sb.Append("  </class>\n");
      }
      foreach (var e in Enums.Values)
      {
        sb.Append("  <enum name=\"").Append(N(e.Name)).Append("\">\n");
        foreach (var (value, vn) in e.Values)
          sb.Append("    <value name=\"").Append(N(vn)).Append("\" value=\"").Append(value).Append("\" />\n");
        sb.Append("  </enum>\n");
      }
      for (int b = 0; b < Blocks.Count; b++)
        sb.Append("  <block id=\"").Append(b + 1).Append("\" type=\"").Append(N(Blocks[b].Type)).Append("\" size=\"").Append(Blocks[b].Data.Length).Append("\" />\n");
      sb.Append("</metadata>\n");
      return sb.ToString();
    }
  }
}

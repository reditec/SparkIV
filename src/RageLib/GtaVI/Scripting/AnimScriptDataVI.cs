/**********************************************************************\

 RageLib - SparkIV
 GTA VI anim script data (.zasd): a saved heap of objects of the anim script program's classes.

 Layout (docs/GtaVI/XboxSeries/formats/zasd.md): +0x14 u32 record count, +0x28 the u64 offsets of the records.
 A record is a u64 key (the joaat name of a root object, else 0) followed by an object; pointers are
 0x71717171_00000000 | file offset of an object. An object starts with its type: joaat(lower-case type name) of a
 class of the script program, or 0x14 for an array (+0x08 count, +0x0C capacity, +0x10 element size, +0x20 element
 type, +0x28 the elements). Every object hangs under one keyed root.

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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

#nullable enable

namespace RageLib.GtaVI.Scripting
{
  public sealed class AnimScriptDataVI
  {
    private const ulong PointerTag = 0x7171717100000000;
    /// <summary>The type of an array object: the engine's Array type (engine type 20).</summary>
    public const uint ArrayType = 0x14;
    /// <summary>The element type of a float array: the engine's float type (engine type 15).</summary>
    public const uint FloatType = 0x0F;
    private const uint Vector3 = 0xC92CDECA;  // joaat("vector3")

    /// <summary>One object: where it is in the file (the record starts 8 bytes before), its size and type.</summary>
    public sealed class Node
    {
      public int Index;
      public long Offset;
      public int Size;
      public uint Key;
      public uint Type;
      public bool IsArray => Type == ArrayType;
    }

    private readonly byte[] _data;
    public readonly List<Node> Nodes = new List<Node>();
    private readonly Dictionary<long, Node> _byOffset = new Dictionary<long, Node>();

    private AnimScriptDataVI(byte[] data) => _data = data;

    public IEnumerable<Node> Roots => Nodes.Where(n => n.Key != 0);

    /// <summary>True if <paramref name="data"/> has the layout of an anim script data file.</summary>
    public static bool LooksLike(byte[] data)
    {
      if (data.Length < 0x30) return false;
      uint n = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x14));
      if (n == 0 || 0x28 + (long)n * 8 > data.Length) return false;
      return BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(0x28)) == 0x28 + (ulong)n * 8;
    }

    public static AnimScriptDataVI Read(byte[] data)
    {
      if (!LooksLike(data)) throw new InvalidDataException("This is not a GTA VI anim script data file.");
      var r = new AnimScriptDataVI(data);
      int n = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x14));
      for (int i = 0; i < n; i++)
      {
        long rec = (long)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(0x28 + 8 * i));
        long next = i + 1 < n ? (long)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(0x28 + 8 * (i + 1))) : data.Length;
        if (rec < 0x28 || rec + 16 > data.Length || next < rec + 16 || next > data.Length)
          throw new InvalidDataException($"Record {i} lies outside the file.");
        var node = new Node
        {
          Index = i,
          Offset = rec + 8,
          Size = (int)(next - rec - 8),
          Key = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)rec)),
          Type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)rec + 8)),
        };
        r.Nodes.Add(node);
        r._byOffset[node.Offset] = node;
      }
      return r;
    }

    private uint U32(long at) => BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan((int)at));
    private ulong U64(long at) => BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan((int)at));

    /// <summary>The object a 64-bit value points to, or null if it is no pointer.</summary>
    private Node? Target(ulong v) =>
      (v & 0xFFFFFFFF00000000) == PointerTag && _byOffset.TryGetValue((long)(v & 0xFFFFFFFF), out var n) ? n : null;

    private (int count, int elementSize, uint elementType, long first) ArrayInfo(Node a)
    {
      int count = (int)U32(a.Offset + 0x08);
      int size = (int)U32(a.Offset + 0x10);
      uint type = U32(a.Offset + 0x20);
      long first = a.Offset + 0x28;
      if (size <= 0 || count < 0 || first + (long)count * size > a.Offset + a.Size) count = 0;
      return (count, size, type, first);
    }

    // ── what a field holds, judged over every instance of its class ───────────────────────

    private enum Kind { Zero, Pointer, PointerHigh, Name, Float, Int, Hash }

    /// <summary>
    /// The kind of each 4-byte word of a layout (a class, or the element struct of an array type), from all its
    /// instances: a word that is a pointer anywhere is a pointer; otherwise names win if most values are known names,
    /// then floats, small numbers, and hashes.
    /// </summary>
    private Kind[] Layout(List<long> instances, int size, Func<uint, string?> name)
    {
      int words = size / 4;
      var kinds = new Kind[words];
      for (int w = 0; w + 1 < words; w += 2)
        if (instances.Any(o => Target(U64(o + w * 4)) != null))
        {
          kinds[w] = Kind.Pointer;
          kinds[w + 1] = Kind.PointerHigh;
        }
      for (int w = 0; w < words; w++)
      {
        if (kinds[w] != Kind.Zero) continue;
        var values = instances.Select(o => U32(o + w * 4)).Where(v => v != 0).ToList();
        if (values.Count == 0) continue;
        int named = values.Count(v => name(v) != null);
        if (named * 2 >= values.Count) kinds[w] = Kind.Name;
        else if (values.Count(LooksFloat) * 20 >= values.Count * 19) kinds[w] = Kind.Float;
        else if (values.All(v => v < 0x100000)) kinds[w] = Kind.Int;
        else kinds[w] = Kind.Hash;
      }
      return kinds;
    }

    private static bool LooksFloat(uint v)
    {
      float f = BitConverter.Int32BitsToSingle((int)v);
      float a = Math.Abs(f);
      return !float.IsNaN(f) && a >= 1e-7f && a <= 1e7f;
    }

    // ── text ──────────────────────────────────────────────────────────────────────────────

    /// <param name="typeName">Display name of a type hash (the script's class name or T_XXX), or null if unknown.</param>
    /// <param name="name">The text whose joaat is a hash (bones, controls, models), or null.</param>
    /// <param name="header">Lines put first, as comments (where the names come from).</param>
    public string ToText(Func<uint, string?> typeName, Func<uint, string?> name, IEnumerable<string>? header = null)
    {
      // layouts per class and per element type of struct arrays
      var classLayouts = new Dictionary<uint, Kind[]>();
      foreach (var g in Nodes.Where(n => !n.IsArray).GroupBy(n => n.Type))
        classLayouts[g.Key] = Layout(g.Select(n => n.Offset).ToList(), g.Min(n => n.Size), name);
      var structLayouts = new Dictionary<uint, Kind[]>();
      foreach (var g in Nodes.Where(n => n.IsArray).Select(n => (node: n, info: ArrayInfo(n)))
                            .Where(x => !IsPointerArray(x.info) && x.info.elementType != Vector3 && x.info.elementSize % 4 == 0 && x.info.elementSize >= 4)
                            .GroupBy(x => (x.info.elementType, x.info.elementSize)))
      {
        var elements = g.SelectMany(x => Enumerable.Range(0, x.info.count).Select(k => x.info.first + (long)k * x.info.elementSize)).ToList();
        structLayouts[g.Key.elementType] = Layout(elements, g.Key.elementSize, name);
      }

      string TypeText(uint t)
      {
        if (t == ArrayType) return "Array";
        if (t == FloatType) return "float";
        return typeName(t) ?? name(t) ?? "0x" + t.ToString("X8", CultureInfo.InvariantCulture);
      }
      string HashText(uint h) => name(h) is string s ? "joaat(\"" + s + "\")" : "0x" + h.ToString("X8", CultureInfo.InvariantCulture);
      string KeyText(uint h) => name(h) ?? "0x" + h.ToString("X8", CultureInfo.InvariantCulture);

      var sb = new StringBuilder(_data.Length * 2);
      int roots = Nodes.Count(n => n.Key != 0);
      sb.Append("// GTA VI anim script data: ").Append(roots.ToString("N0", CultureInfo.InvariantCulture)).Append(" roots, ")
        .Append(Nodes.Count.ToString("N0", CultureInfo.InvariantCulture)).Append(" objects\n");
      if (header != null)
        foreach (var line in header) sb.Append("// ").Append(line).Append('\n');
      sb.Append("// +XX = byte offset of a field in its object; values are judged over all objects of a class (name, float, number, hash).\n");

      void Indent(int depth) => sb.Append(' ', depth * 4);

      // from = the first word shown (2 for class objects: their first 8 bytes are the type)
      void Words(long at, Kind[] kinds, int depth, int from)
      {
        for (int w = from; w < kinds.Length; w++)
        {
          long o = at + w * 4;
          switch (kinds[w])
          {
            case Kind.Zero:
            case Kind.PointerHigh:
              continue;
            case Kind.Pointer:
              {
                var t = Target(U64(o));
                Indent(depth);
                sb.Append('+').Append((w * 4).ToString("X2", CultureInfo.InvariantCulture)).Append("  ");
                if (t == null) sb.Append("null\n");
                else Object(t, depth, true);
                continue;
              }
          }
          uint v = U32(o);
          Indent(depth);
          sb.Append('+').Append((w * 4).ToString("X2", CultureInfo.InvariantCulture)).Append("  ");
          sb.Append(kinds[w] switch
          {
            Kind.Name => v == 0 ? "0" : HashText(v),
            Kind.Float => BitConverter.Int32BitsToSingle((int)v).ToString("0.######", CultureInfo.InvariantCulture),
            Kind.Int => ((int)v).ToString(CultureInfo.InvariantCulture),
            _ => v == 0 ? "0" : HashText(v),
          }).Append('\n');
        }
      }

      // the object's type line has been started by the caller ("+10  " or "[3]  ") when inline is true
      void Object(Node node, int depth, bool inline)
      {
        if (!inline) Indent(depth);
        if (node.IsArray)
        {
          var info = ArrayInfo(node);
          sb.Append(TypeText(info.elementType)).Append('[').Append(info.count.ToString(CultureInfo.InvariantCulture)).Append("]\n");
          if (info.count == 0) return;
          Indent(depth); sb.Append("{\n");
          if (info.elementType == FloatType && info.elementSize == 4)
          {
            for (int k = 0; k < info.count; k += 8)
            {
              Indent(depth + 1);
              sb.Append('[').Append(k.ToString(CultureInfo.InvariantCulture)).Append("]  ");
              for (int j = k; j < Math.Min(info.count, k + 8); j++)
              {
                if (j > k) sb.Append(", ");
                sb.Append(BitConverter.Int32BitsToSingle((int)U32(info.first + j * 4L)).ToString("0.######", CultureInfo.InvariantCulture));
              }
              sb.Append('\n');
            }
          }
          else
          {
            structLayouts.TryGetValue(info.elementType, out var layout);
            for (int k = 0; k < info.count; k++)
            {
              long e = info.first + (long)k * info.elementSize;
              Indent(depth + 1);
              sb.Append('[').Append(k.ToString(CultureInfo.InvariantCulture)).Append("]  ");
              if (IsPointerArray(info))
              {
                var t = Target(U64(e));
                if (t == null) sb.Append("null\n");
                else Object(t, depth + 1, true);
              }
              else if (info.elementType == Vector3 && info.elementSize >= 12)
              {
                sb.Append('(').Append(F(e)).Append(", ").Append(F(e + 4)).Append(", ").Append(F(e + 8)).Append(")\n");
              }
              else if (layout != null)
              {
                sb.Append(TypeText(info.elementType)).Append('\n');
                Indent(depth + 1); sb.Append("{\n");
                Words(e, layout, depth + 2, 0);
                Indent(depth + 1); sb.Append("}\n");
              }
              else
              {
                sb.Append(Convert.ToHexString(_data, (int)e, info.elementSize)).Append('\n');
              }
            }
          }
          Indent(depth); sb.Append("}\n");
          return;
        }
        sb.Append(TypeText(node.Type)).Append('\n');
        Indent(depth); sb.Append("{\n");
        if (classLayouts.TryGetValue(node.Type, out var kinds))
          Words(node.Offset, kinds.Take(Math.Min(kinds.Length, node.Size / 4)).ToArray(), depth + 1, 2);
        Indent(depth); sb.Append("}\n");
      }

      // roots grouped by type, the largest groups first; named keys first, by name
      foreach (var g in Roots.GroupBy(n => n.Type).OrderByDescending(g => g.Count()).ThenBy(g => TypeText(g.Key), StringComparer.Ordinal))
      {
        sb.Append("\n// ").Append(TypeText(g.Key)).Append(": ").Append(g.Count().ToString(CultureInfo.InvariantCulture))
          .Append(g.Count() == 1 ? " root\n" : " roots\n");
        foreach (var root in g.OrderBy(n => name(n.Key) == null).ThenBy(n => KeyText(n.Key), StringComparer.OrdinalIgnoreCase))
        {
          sb.Append('\n').Append(KeyText(root.Key)).Append(" : ");
          Object(root, 0, true);
        }
      }
      return sb.ToString();
    }

    private string F(long at) => BitConverter.Int32BitsToSingle((int)U32(at)).ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>Arrays of class objects hold 8-byte pointers.</summary>
    private bool IsPointerArray((int count, int elementSize, uint elementType, long first) info) =>
      info.elementSize == 8 && info.count > 0 && Target(U64(info.first)) != null;
  }
}

/**********************************************************************\

 RageLib - SparkIV
 GTA VI rage::sysParsedDataFile: a tree of named nodes with parameters, compiled from XML (shop and location setups
 in script.rpf\levels\americas\script\parseddata_final.rpf, …), read from its table-form metadata (PsinDocument).

 Data: arrays attributes (Attribute), attributeValueStringStore, a vector store (AttribContentVec {x, y, z}),
 attributeValueInt64Store and dataNodes (DataNode), each {u32 count, u32 capacity, pointer}. A node: name (joaat of
 the lower-case name), parentIndex, childIndex (first child), siblingIndex (next), previousSiblingIndex, the index of
 its first attribute, attributeCount, isEnabled. An attribute: name, valueHash (joaat of the value's text), a value
 that is the number itself (int, float, bool) or an index into a store (string, vector, int64), contentType, isEnabled.
 A text value is kept as its two hashes: the 32-bit valueHash and a 64-bit hash in the int64 store.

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

namespace RageLib.GtaVI.Meta
{
  public sealed class ParsedDataFileVI
  {
    // type and member names (joaat as the parser writes them, case kept)
    private static readonly uint DataType = PsinDocument.Joaat("rage__sysParsedDataFile__Data");
    private static readonly uint NodeType = PsinDocument.Joaat("rage__sysParsedDataFile__DataNode");
    private static readonly uint AttributeType = PsinDocument.Joaat("rage__sysParsedDataFile__Attribute");
    private static readonly uint VectorType = PsinDocument.Joaat("rage__sysParsedDataFile__AttribContentVec");
    private static readonly uint MAttributes = PsinDocument.Joaat("attributes");
    private static readonly uint MNodes = PsinDocument.Joaat("dataNodes");
    private static readonly uint MStrings = PsinDocument.Joaat("attributeValueStringStore");
    private static readonly uint MInt64 = PsinDocument.Joaat("attributeValueInt64Store");
    private static readonly uint MName = PsinDocument.Joaat("name");
    private static readonly uint MValueHash = PsinDocument.Joaat("valueHash");
    private static readonly uint MContentType = PsinDocument.Joaat("contentType");
    private static readonly uint MIsEnabled = PsinDocument.Joaat("isEnabled");
    private static readonly uint MParent = PsinDocument.Joaat("parentIndex");
    private static readonly uint MChild = PsinDocument.Joaat("childIndex");
    private static readonly uint MSibling = PsinDocument.Joaat("siblingIndex");
    private static readonly uint MAttributeCount = PsinDocument.Joaat("attributeCount");
    // members whose names are not known: the attribute's value and the node's first attribute
    private const uint MValue = 0x93BAB68E;
    private const uint MFirstAttribute = 0x03341D59;
    private const byte ArrayCode = 0x5C;
    private const ushort None = 0xFFFF;

    public enum ContentType { String = 0, Vector = 1, Float = 2, Int = 3, Bool = 4, Int64 = 5 }

    public sealed class Attribute
    {
      public uint Name;
      public uint ValueHash;
      public uint Value;
      public int Content;
      public bool Enabled;
    }

    public sealed class Node
    {
      public uint Name;
      public int Parent = -1, Child = -1, Sibling = -1, FirstAttribute = -1, AttributeCount;
      public bool Enabled;
    }

    public readonly List<Node> Nodes = new List<Node>();
    public readonly List<Attribute> Attributes = new List<Attribute>();
    public readonly List<ulong> Int64Store = new List<ulong>();
    public readonly List<(float X, float Y, float Z)> VectorStore = new List<(float, float, float)>();
    public readonly List<string> StringStore = new List<string>();
    /// <summary>The names of the content types by enum value, from the document's own enum.</summary>
    private readonly Dictionary<int, uint> _contentNames = new Dictionary<int, uint>();

    /// <summary>True if the document's root is a rage::sysParsedDataFile.</summary>
    public static bool Is(PsinDocument doc) => doc.Root?.Type == DataType && doc.Classes.ContainsKey(DataType);

    public static ParsedDataFileVI Read(PsinDocument doc)
    {
      if (!Is(doc)) throw new InvalidDataException("The metadata is not a rage::sysParsedDataFile.");
      var r = new ParsedDataFileVI();
      var data = doc.Classes[DataType];
      byte[] root = doc.Root!.Data;
      foreach (var e in doc.Enums.Values)
        if (e.Values.Count > 0 && e.Values.Exists(v => v.Name == PsinDocument.Joaat("CONTENT_TYPE_INT")))
          foreach (var (value, name) in e.Values) r._contentNames[(int)value] = name;

      // the arrays of the root structure: each array member follows its element description (name 0x100)
      PsinDocument.Member? elementOf(PsinDocument.Member array)
      {
        int i = data.Members.IndexOf(array);
        return i > 0 && data.Members[i - 1].Name == 0x100 ? data.Members[i - 1] : null;
      }
      (int count, ulong pointer) header(PsinDocument.Member m) =>
        m.Offset + 16 > root.Length ? (0, 0UL) :
        ((int)BinaryPrimitives.ReadUInt32LittleEndian(root.AsSpan((int)m.Offset)), BinaryPrimitives.ReadUInt64LittleEndian(root.AsSpan((int)m.Offset + 8)));

      foreach (var m in data.Members.Where(m => m.Type == ArrayCode))
      {
        var (count, pointer) = header(m);
        if (count <= 0) continue;
        var bytes = doc.At(pointer);
        var element = elementOf(m);
        if (m.Name == MAttributes && doc.Classes.TryGetValue(AttributeType, out var ac))
          for (int i = 0; i < count && (i + 1) * ac.Size <= bytes.Length; i++)
            r.Attributes.Add(ReadAttribute(bytes.Slice(i * (int)ac.Size), ac));
        else if (m.Name == MNodes && doc.Classes.TryGetValue(NodeType, out var nc))
          for (int i = 0; i < count && (i + 1) * nc.Size <= bytes.Length; i++)
            r.Nodes.Add(ReadNode(bytes.Slice(i * (int)nc.Size), nc));
        else if (m.Name == MInt64)
          for (int i = 0; i < count && (i + 1) * 8 <= bytes.Length; i++)
            r.Int64Store.Add(BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(i * 8)));
        else if (element?.Ref == VectorType && doc.Classes.TryGetValue(VectorType, out var vc))
          for (int i = 0; i < count && (i + 1) * vc.Size <= bytes.Length; i++)
          {
            var v = bytes.Slice(i * (int)vc.Size);
            r.VectorStore.Add((BinaryPrimitives.ReadSingleLittleEndian(v), BinaryPrimitives.ReadSingleLittleEndian(v.Slice(4)), BinaryPrimitives.ReadSingleLittleEndian(v.Slice(8))));
          }
        else if (m.Name == MStrings)
          for (int i = 0; i < count && (i + 1) * 8 <= bytes.Length; i++)
          {
            var s = doc.At(BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(i * 8)));
            int end = s.IndexOf((byte)0);
            r.StringStore.Add(Encoding.UTF8.GetString(end >= 0 ? s.Slice(0, end) : s));
          }
      }
      return r;
    }

    private static uint U32(ReadOnlySpan<byte> s, PsinDocument.Class c, uint member, uint fallback = 0)
    {
      var m = c[member];
      if (m == null) return fallback;
      return m.Type switch
      {
        0x13 => BinaryPrimitives.ReadUInt16LittleEndian(s.Slice((int)m.Offset)),
        0x11 or 0x01 or 0x60 => s[(int)m.Offset],
        _ => BinaryPrimitives.ReadUInt32LittleEndian(s.Slice((int)m.Offset)),
      };
    }

    private static Attribute ReadAttribute(ReadOnlySpan<byte> s, PsinDocument.Class c) => new Attribute
    {
      Name = U32(s, c, MName),
      ValueHash = U32(s, c, MValueHash),
      Value = U32(s, c, MValue),
      Content = (int)U32(s, c, MContentType),
      Enabled = U32(s, c, MIsEnabled, 1) != 0,
    };

    private static Node ReadNode(ReadOnlySpan<byte> s, PsinDocument.Class c)
    {
      uint parent = U32(s, c, MParent, None), child = U32(s, c, MChild, None), sibling = U32(s, c, MSibling, None);
      uint first = U32(s, c, MFirstAttribute, None);
      return new Node
      {
        Name = U32(s, c, MName),
        Parent = parent == None ? -1 : (int)parent,
        Child = child == None ? -1 : (int)child,
        Sibling = sibling == None ? -1 : (int)sibling,
        FirstAttribute = first == None ? -1 : (int)first,
        AttributeCount = (int)U32(s, c, MAttributeCount),
        Enabled = U32(s, c, MIsEnabled, 1) != 0,
      };
    }

    // ── XML ───────────────────────────────────────────────────────────────────────────────

    /// <summary>How <see cref="ToXml"/> writes the tree.</summary>
    public enum XmlForm
    {
      /// <summary>As the source XML was: an element per node, named by the node, its parameters as attributes, the
      /// values in their text form (floats as %f, vectors "x,y,z").</summary>
      Original,
      /// <summary>Generic: &lt;node name&gt; and &lt;parameter name type value value64&gt;, every stored field.</summary>
      NodesAndParameters,
    }

    /// <param name="name32">The text whose joaat (of the lower-case text) is a node, parameter or value hash, or null.</param>
    /// <param name="name64">The text whose 64-bit hash (MurmurHash3 x64 low 64 of the lower-case text) is a value of the
    /// int64 store, or null.</param>
    public string ToXml(Func<uint, string?> name32, Func<ulong, string?> name64, XmlForm form = XmlForm.Original)
    {
      var sb = new StringBuilder();
      var visited = new bool[Nodes.Count];
      var roots = Enumerable.Range(0, Nodes.Count).Where(i => Nodes[i].Parent < 0 || Nodes[i].Parent >= Nodes.Count).ToList();
      if (form == XmlForm.Original)
      {
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<!-- GTA VI parsed data (rage::sysParsedDataFile), written back as XML. Names and text values are hashes in the\n");
        sb.Append("     file: hash_XXXXXXXX where SparkIV knows no text. Numbers are written in the form whose hash the file stores. -->\n");
        bool wrap = roots.Count != 1;
        if (wrap) sb.Append("<parsedData>\n");
        foreach (int i in roots) WriteElement(sb, i, wrap ? 1 : 0, name32, name64, visited);
        for (int i = 0; i < Nodes.Count; i++)
          if (!visited[i])
          {
            sb.Append("<!-- not reached from a root: -->\n");
            WriteElement(sb, i, wrap ? 1 : 0, name32, name64, visited);
          }
        if (wrap) sb.Append("</parsedData>\n");
        return sb.ToString();
      }
      sb.Append("<!-- GTA VI parsed data (rage::sysParsedDataFile). Names are hashes in the file: hash_XXXXXXXX where SparkIV knows no text. -->\n");
      sb.Append("<!-- A text value is stored as its 32-bit hash (value) and a 64-bit hash (value64). -->\n");
      sb.Append("<parsedData nodes=\"").Append(Nodes.Count.ToString(CultureInfo.InvariantCulture))
        .Append("\" parameters=\"").Append(Attributes.Count.ToString(CultureInfo.InvariantCulture)).Append("\">\n");
      foreach (int i in roots) WriteNode(sb, i, 1, name32, name64, visited);
      // nodes no chain reaches (should not happen): shown at the end so nothing is hidden
      for (int i = 0; i < Nodes.Count; i++)
        if (!visited[i])
        {
          sb.Append("  <!-- not reached from a root: -->\n");
          WriteNode(sb, i, 1, name32, name64, visited);
        }
      sb.Append("</parsedData>\n");
      return sb.ToString();
    }

    private static string Hex(uint h) => "hash_" + h.ToString("X8", CultureInfo.InvariantCulture);

    private static string Name(uint h, Func<uint, string?> name32) => h == 0 ? "" : name32(h) ?? Hex(h);

    /// <summary>A node or parameter name usable as an XML name: the text, or hash_XXXXXXXX.</summary>
    private static string XmlName(uint h, Func<uint, string?> name32)
    {
      string? text = h == 0 ? null : name32(h);
      if (text != null)
        try { return System.Xml.XmlConvert.VerifyName(text); }
        catch (System.Xml.XmlException) { }
      return Hex(h);
    }

    private static string Escape(string s) => s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string F(float f) => f.ToString("0.######", CultureInfo.InvariantCulture);

    private static uint LowerJoaat(string s) => PsinDocument.Joaat(s.ToLowerInvariant());

    /// <summary>The first candidate whose joaat (lower case) is <paramref name="hash"/>, else the first candidate.</summary>
    private static string Pick(uint hash, params string[] candidates)
    {
      if (hash != 0)
        foreach (var c in candidates)
          if (LowerJoaat(c) == hash) return c;
      return candidates[0];
    }

    private static string[] FloatForms(float f) => new[]
    {
      f.ToString("F6", CultureInfo.InvariantCulture),                  // %f, as the tools write them
      F(f),
      f.ToString("R", CultureInfo.InvariantCulture),
      f.ToString("F1", CultureInfo.InvariantCulture),
      f.ToString("F2", CultureInfo.InvariantCulture),
      f.ToString("F3", CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// The text of a parameter's value. A number is written in the form whose joaat the file keeps as valueHash, so
    /// it reads as in the source. A text value (int64 store) is taken from a name list only if the name's other hash
    /// matches too: joaat against valueHash, MurmurHash3 against the 64-bit value. Null if the value is not known.
    /// </summary>
    private string? ValueText(Attribute a, Func<uint, string?> name32, Func<ulong, string?> name64)
    {
      switch ((ContentType)a.Content)
      {
        case ContentType.Int:
          {
            int v = (int)a.Value;
            return Pick(a.ValueHash, v.ToString(CultureInfo.InvariantCulture), "0x" + a.Value.ToString("X", CultureInfo.InvariantCulture),
              "0x" + a.Value.ToString("x", CultureInfo.InvariantCulture), a.Value.ToString(CultureInfo.InvariantCulture));
          }
        case ContentType.Float:
          return Pick(a.ValueHash, FloatForms(BitConverter.Int32BitsToSingle((int)a.Value)));
        case ContentType.Bool:
          return a.Value != 0 ? Pick(a.ValueHash, "true", "1", "True", "TRUE", "yes") : Pick(a.ValueHash, "false", "0", "False", "FALSE", "no");
        case ContentType.Vector when a.Value < VectorStore.Count:
          {
            var (x, y, z) = VectorStore[(int)a.Value];
            var fx = FloatForms(x); var fy = FloatForms(y); var fz = FloatForms(z);
            var forms = new List<string>();
            foreach (var sep in new[] { ",", ", ", " " })
              for (int k = 0; k < fx.Length; k++)
                forms.Add(fx[k] + sep + fy[k] + sep + fz[k]);
            return Pick(a.ValueHash, forms.ToArray());
          }
        case ContentType.String when a.Value < StringStore.Count:
          return StringStore[(int)a.Value];
        case ContentType.Int64 when a.Value < Int64Store.Count:
          {
            ulong v = Int64Store[(int)a.Value];
            if (a.ValueHash == 0 && v == 0) return "";       // an empty text is stored as zero
            string? text = a.ValueHash != 0 ? name32(a.ValueHash) : null;
            if (text != null && (v == 0 || RageLib.GtaVI.Pc.Rpf9NameDictionary.Hash(text) == v)) return text;
            text = v != 0 ? name64(v) : null;
            if (text != null && (a.ValueHash == 0 || LowerJoaat(text) == a.ValueHash)) return text;
            return null;
          }
        default:
          return null;
      }
    }

    private void WriteElement(StringBuilder sb, int index, int depth, Func<uint, string?> name32, Func<ulong, string?> name64, bool[] visited)
    {
      if (visited[index]) return;
      visited[index] = true;
      var node = Nodes[index];
      string pad = new string(' ', depth * 2);
      string element = XmlName(node.Name, name32);
      if (!node.Enabled) sb.Append(pad).Append("<!-- disabled: -->\n");
      sb.Append(pad).Append('<').Append(element);
      var later = new List<string>();                         // parameters that can't be attributes
      var used = new HashSet<string>(StringComparer.Ordinal);
      if (node.AttributeCount > 0 && node.FirstAttribute >= 0)
        for (int i = node.FirstAttribute; i < node.FirstAttribute + node.AttributeCount && i < Attributes.Count; i++)
        {
          var a = Attributes[i];
          string name = XmlName(a.Name, name32);
          string value = ValueText(a, name32, name64) ?? (a.Content == (int)ContentType.Int64 || a.Content == (int)ContentType.String
            ? Hex(a.ValueHash) : a.Value.ToString(CultureInfo.InvariantCulture));
          string pair = name + "=\"" + Escape(value) + "\"";
          if (!a.Enabled) later.Add("disabled: " + pair);
          else if (!used.Add(name)) later.Add("again: " + pair);
          else sb.Append(' ').Append(pair);
        }
      bool hasChildren = node.Child >= 0 && node.Child < Nodes.Count;
      if (!hasChildren && later.Count == 0)
      {
        sb.Append(" />\n");
        return;
      }
      sb.Append(">\n");
      foreach (var l in later) sb.Append(pad).Append("  <!-- ").Append(l.Replace("--", "- -")).Append(" -->\n");
      for (int c = node.Child, guard = 0; c >= 0 && c < Nodes.Count && guard < Nodes.Count; c = Nodes[c].Sibling, guard++)
        WriteElement(sb, c, depth + 1, name32, name64, visited);
      sb.Append(pad).Append("</").Append(element).Append(">\n");
    }

    private void WriteNode(StringBuilder sb, int index, int depth, Func<uint, string?> name32, Func<ulong, string?> name64, bool[] visited)
    {
      if (visited[index]) return;
      visited[index] = true;
      var node = Nodes[index];
      string pad = new string(' ', depth * 2);
      sb.Append(pad).Append("<node name=\"").Append(Escape(Name(node.Name, name32))).Append('"');
      if (!node.Enabled) sb.Append(" enabled=\"false\"");
      bool hasAttributes = node.AttributeCount > 0 && node.FirstAttribute >= 0;
      if (!hasAttributes && node.Child < 0)
      {
        sb.Append(" />\n");
        return;
      }
      sb.Append(">\n");
      if (hasAttributes)
        for (int a = node.FirstAttribute; a < node.FirstAttribute + node.AttributeCount && a < Attributes.Count; a++)
          WriteParameter(sb, Attributes[a], pad + "  ", name32, name64);
      for (int c = node.Child, guard = 0; c >= 0 && c < Nodes.Count && guard < Nodes.Count; c = Nodes[c].Sibling, guard++)
        WriteNode(sb, c, depth + 1, name32, name64, visited);
      sb.Append(pad).Append("</node>\n");
    }

    private void WriteParameter(StringBuilder sb, Attribute a, string pad, Func<uint, string?> name32, Func<ulong, string?> name64)
    {
      sb.Append(pad).Append("<parameter name=\"").Append(Escape(Name(a.Name, name32))).Append('"');
      switch ((ContentType)a.Content)
      {
        case ContentType.Int:
          sb.Append(" type=\"int\" value=\"").Append(((int)a.Value).ToString(CultureInfo.InvariantCulture)).Append('"');
          break;
        case ContentType.Float:
          sb.Append(" type=\"float\" value=\"").Append(F(BitConverter.Int32BitsToSingle((int)a.Value))).Append('"');
          break;
        case ContentType.Bool:
          sb.Append(" type=\"bool\" value=\"").Append(a.Value != 0 ? "true" : "false").Append('"');
          break;
        case ContentType.Vector when a.Value < VectorStore.Count:
          {
            var (x, y, z) = VectorStore[(int)a.Value];
            sb.Append(" type=\"vector3\" x=\"").Append(F(x)).Append("\" y=\"").Append(F(y)).Append("\" z=\"").Append(F(z)).Append('"');
            break;
          }
        case ContentType.String when a.Value < StringStore.Count:
          sb.Append(" type=\"string\" value=\"").Append(Escape(StringStore[(int)a.Value])).Append('"');
          break;
        case ContentType.Int64 when a.Value < Int64Store.Count:
          {
            ulong v = Int64Store[(int)a.Value];
            string? text = ValueText(a, name32, name64);
            sb.Append(" type=\"string\" value=\"").Append(Escape(text ?? Hex(a.ValueHash)))
              .Append("\" value64=\"0x").Append(v.ToString("X16", CultureInfo.InvariantCulture)).Append('"');
            break;
          }
        default:
          sb.Append(" type=\"").Append(_contentNames.TryGetValue(a.Content, out uint cn) ? Escape(Name(cn, name32)) : "content " + a.Content.ToString(CultureInfo.InvariantCulture))
            .Append("\" value=\"").Append(a.Value.ToString(CultureInfo.InvariantCulture)).Append('"');
          break;
      }
      if (!a.Enabled) sb.Append(" enabled=\"false\"");
      sb.Append(" />\n");
    }

    /// <summary>How many values have a known text, and how many of the numbers are in a form whose hash matches.</summary>
    public (int Values, int Named, int Numbers, int Exact) Coverage(Func<uint, string?> name32, Func<ulong, string?> name64)
    {
      int values = 0, named = 0, numbers = 0, exact = 0;
      foreach (var a in Attributes)
      {
        var t = ValueText(a, name32, name64);
        if (a.Content == (int)ContentType.Int64 || a.Content == (int)ContentType.String)
        {
          values++;
          if (t != null) named++;
        }
        else if (t != null)
        {
          numbers++;
          if (a.ValueHash != 0 && LowerJoaat(t) == a.ValueHash) exact++;
        }
      }
      return (values, named, numbers, exact);
    }

    /// <summary>Every 32-bit name and value hash and every 64-bit value of the file (for name searches).</summary>
    public IEnumerable<uint> Hashes32() =>
      Nodes.Select(n => n.Name).Concat(Attributes.Select(a => a.Name)).Concat(Attributes.Where(a => a.ValueHash != 0).Select(a => a.ValueHash));
  }
}

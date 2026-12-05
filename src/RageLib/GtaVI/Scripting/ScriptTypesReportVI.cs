/**********************************************************************\

 RageLib - SparkIV
 GTA VI script programs (.zscript): the type table as text.

 One block per type: its id, name and name hash, its parent, the interfaces
 it implements (with the first vtable slot of each), its methods (slot, name,
 code offset) and its vtable. A type of an imported library ("shared",
 "native" ...) is found through the program's imports.

 First written by dot-mike for a command line tool (reditec/SparkIV#165).

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU General Public License for more details.

\**********************************************************************/

#nullable enable

using System;
using System.Globalization;
using System.Text;

namespace RageLib.GtaVI.Scripting
{
  /// <summary>The type table of a script program as text.</summary>
  public static class ScriptTypesReportVI
  {
    /// <summary>
    /// The program's types, or with <paramref name="only"/> the one type of that (global) id, also when it belongs
    /// to an imported library (<paramref name="load"/> finds a library by program id, as for the decompiler).
    /// </summary>
    public static string Report(ScriptProgramVI program, ScriptCodecVI codec, Func<uint, (ScriptProgramVI, string)?>? load, uint? only = null)
    {
      var types = ScriptTypesVI.Read(program, codec.ExecutablePath);
      var linker = new ScriptLinkerVI(program, codec, load);
      types.External = id => linker.ResolveType(id);
      var sb = new StringBuilder();
      sb.Append("// ").Append(types.Types.Count.ToString(CultureInfo.InvariantCulture)).Append(" types in this program");
      if (program.Imports.Count > 1)
      {
        sb.Append("; imports:");
        for (int i = 1; i < program.Imports.Count; i++)
        {
          var (id, typeBase, typeLimit) = program.Imports[i];
          sb.Append(' ').Append(i.ToString(CultureInfo.InvariantCulture)).Append(" = ")
            .Append(linker.Import(i)?.Name ?? "program " + Hex(id) + " (not found)")
            .Append(" (types ").Append(Hex(typeBase)).Append("..").Append(Hex(typeLimit == 0 ? 0 : typeLimit - 1)).Append(')');
          if (i + 1 < program.Imports.Count) sb.Append(',');
        }
      }
      sb.Append('\n');
      sb.Append("// vtable: \"@offset\" = code in this program, \"import N @offset\" = code in import N, \"engine method\" = the\n");
      sb.Append("// runtime's own, \"empty\" = no method in that slot.\n");

      if (only == null)
      {
        foreach (var t in types.Types)
        {
          AppendType(sb, types, t, (uint)t.Id, null, linker, program);
        }
        return sb.ToString();
      }

      uint wanted = only.Value;
      if (wanted < types.Types.Count && types.Type(wanted) is ScriptTypeVI own)
      {
        AppendType(sb, types, own, wanted, null, linker, program);
        return sb.ToString();
      }
      for (int i = 1; i < program.Imports.Count; i++)
      {
        var (_, typeBase, typeLimit) = program.Imports[i];
        if (wanted < typeBase || wanted >= typeLimit) continue;
        var library = linker.Import(i);
        if (library == null)
        {
          return sb.Append("// type ").Append(Hex(wanted)).Append(" belongs to import ").Append(i.ToString(CultureInfo.InvariantCulture))
                   .Append(" (program ").Append(Hex(program.Imports[i].Id)).Append("), which was not found: put the library next to the script\n").ToString();
        }
        uint local = wanted - typeBase;
        if (library.Types.Type(local) is not ScriptTypeVI t)
        {
          return sb.Append("// type ").Append(Hex(wanted)).Append(" is not in ").Append(library.Name).Append('\n').ToString();
        }
        AppendType(sb, library.Types, t, wanted, library.Name, linker, program);
        return sb.ToString();
      }
      return sb.Append("// type ").Append(Hex(wanted)).Append(" is not in this program or its imports\n").ToString();
    }

    private static void AppendType(StringBuilder sb, ScriptTypesVI types, ScriptTypeVI t, uint id, string? library,
                                   ScriptLinkerVI linker, ScriptProgramVI program)
    {
      // A library's own name for an unnamed type uses its local index; the caller knows the type by its global id.
      string name = types.TypeName((uint)t.Id);
      if (name.StartsWith("T_", StringComparison.Ordinal)) name = "T_" + id.ToString("X", CultureInfo.InvariantCulture);
      sb.Append('\n').Append(Hex(id)).Append(' ').Append(name)
        .Append("  // joaat ").Append(t.NameHash.ToString("X8", CultureInfo.InvariantCulture));
      if (t.Parent != ScriptTypesVI.Void) sb.Append(", parent ").Append(types.TypeName(t.Parent));
      sb.Append('\n');
      if (library != null)
      {
        sb.Append("  // defined in ").Append(library).Append(" as its type ").Append(Hex((uint)t.Id))
          .Append("; the type ids below are that library's own, \"@offset\" is code in it\n");
      }
      foreach (var (iface, first) in t.Interfaces)
      {
        sb.Append("  implements ").Append(types.TypeName(iface)).Append(" (").Append(Hex(iface)).Append(") at slot ")
          .Append(first.ToString(CultureInfo.InvariantCulture)).Append('\n');
      }
      foreach (var m in t.Methods)
      {
        sb.Append("  ");
        sb.Append(m.Slot >= 0 ? "slot " + m.Slot.ToString(CultureInfo.InvariantCulture).PadLeft(3) : "        ");
        sb.Append("  ").Append(types.MethodDisplay(m));
        if (m.CodeOffset >= 0) sb.Append("  @").Append(m.CodeOffset.ToString("X", CultureInfo.InvariantCulture));
        sb.Append('\n');
      }
      for (int k = 0; k < t.Vtable.Count; k++)
      {
        var (target, prog) = t.Vtable[k];
        sb.Append("  vtable ").Append(k.ToString(CultureInfo.InvariantCulture).PadLeft(3)).Append(" -> ");
        if ((prog & 0xFF) == 0xFF)
        {
          if (target == 0xFFFFFFFF) sb.Append("empty");
          else sb.Append("engine method ").Append(Hex(target));
        }
        else if ((prog & 0xFF) == 0)
        {
          sb.Append('@').Append(target.ToString("X", CultureInfo.InvariantCulture));
        }
        else
        {
          int import = (int)(prog & 0xFF);
          sb.Append("import ").Append(import.ToString(CultureInfo.InvariantCulture));
          // Only the program's own imports are named; a library's imports are numbered as in the library.
          if (library == null && import < program.Imports.Count && linker.Import(import) is LinkedProgramVI li)
            sb.Append(" (").Append(li.Name).Append(')');
          sb.Append(" @").Append(target.ToString("X", CultureInfo.InvariantCulture));
        }
        sb.Append('\n');
      }
    }

    private static string Hex(uint v) => "0x" + v.ToString("X", CultureInfo.InvariantCulture);
  }
}

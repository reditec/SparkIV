/**********************************************************************\

 ScruffVI - GTA VI script decompiler and disassembler (command line)
 Copyright (C) 2026  reditec

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU General Public License for more details.

 You should have received a copy of the GNU General Public License
 along with this program.  If not, see <http://www.gnu.org/licenses/>.

\**********************************************************************/

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RageLib.GtaVI.Pc;
using RageLib.GtaVI.Scripting;

namespace ScruffVI
{
  static class Program
  {
    private const string Usage =
      "ScruffVI <command> <script or folder>... [options]\n" +
      "\n" +
      "Commands:\n" +
      "  decompile   pseudo-code (.c)\n" +
      "  disasm      disassembly (.txt)\n" +
      "  natives     the natives the script calls, with counts (.txt)\n" +
      "  summary     header, sizes and imports (.txt)\n" +
      "  types       the type table: classes, interfaces, vtable slots and method names (.txt)\n" +
      "\n" +
      "Options:\n" +
      "  --exe <file>    the game executable (game_scarlett_master.exe or eboot.bin); default: RPF9_EXE\n" +
      "  --libs <dir>    folder with the libraries the scripts import; default: each script's folder\n" +
      "  -o <path>       output file (one script) or folder; default: standard output for one script\n" +
      "  --type <id>     types: only this type id (hex), resolved through the imports\n" +
      "\n" +
      "A script is a .zscript or .pscript resource, or its system block as other tools extract it\n" +
      "(.#script). A folder means every script in it.";

    private static readonly string[] Extensions = { ".zscript", ".pscript", ".#script" };

    static int Main(string[] args)
    {
      if (args.Length < 2 || args[0] is "-h" or "--help")
      {
        Console.Error.WriteLine(Usage);
        return args.Length == 0 ? 1 : 0;
      }
      string command = args[0];
      if (command is not ("decompile" or "disasm" or "natives" or "summary" or "types"))
      {
        Console.Error.WriteLine("Unknown command: " + command + "\n\n" + Usage);
        return 1;
      }

      var inputs = new List<string>();
      string? exe = Environment.GetEnvironmentVariable("RPF9_EXE"), libs = null, output = null;
      uint? onlyType = null;
      for (int i = 1; i < args.Length; i++)
      {
        string a = args[i];
        string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException(a + " needs a value");
        try
        {
          switch (a)
          {
            case "--exe": exe = Next(); break;
            case "--libs": libs = Next(); break;
            case "-o": output = Next(); break;
            case "--type": onlyType = ParseHex(Next()); break;
            default:
              if (a.StartsWith("-", StringComparison.Ordinal)) throw new ArgumentException("Unknown option: " + a);
              inputs.Add(a);
              break;
          }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
          Console.Error.WriteLine(ex.Message);
          return 1;
        }
      }

      if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
      {
        Console.Error.WriteLine("The game executable is needed to decode scripts: give --exe or set RPF9_EXE.");
        return 1;
      }

      var files = new List<string>();
      foreach (var input in inputs)
      {
        if (Directory.Exists(input))
          files.AddRange(Directory.GetFiles(input).Where(IsScriptFile).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        else if (File.Exists(input))
          files.Add(input);
        else
        {
          Console.Error.WriteLine("Not found: " + input);
          return 1;
        }
      }
      if (files.Count == 0)
      {
        Console.Error.WriteLine("No scripts found.");
        return 1;
      }
      bool toFolder = output != null && (files.Count > 1 || Directory.Exists(output));
      if (toFolder) Directory.CreateDirectory(output!);

      var codec = ScriptCodecVI.FromExecutable(exe);
      var libraries = new Libraries();
      int failed = 0;
      foreach (var file in files)
      {
        try
        {
          var program = Open(file) ?? throw new InvalidDataException("not a GTA VI script");
          string folder = Path.GetDirectoryName(Path.GetFullPath(file)) ?? ".";
          Func<uint, (ScriptProgramVI, string)?>? load =
            program.Imports.Count > 1 ? id => libraries.Find(libs ?? folder, id) : null;
          string text = command switch
          {
            "decompile" => ScriptDecompilerVI.Decompile(program, codec, load),
            "disasm" => ScriptDisassemblerVI.Disassemble(program, codec),
            "natives" => ScriptDisassemblerVI.NativesReport(program, codec),
            "summary" => ScriptDisassemblerVI.Summary(program, codec),
            _ => Types(program, codec, load, onlyType),
          };
          if (output == null)
            Console.Out.Write(text);
          else
          {
            string path = toFolder ? Path.Combine(output, ScriptName(file) + (command == "decompile" ? ".c" : ".txt")) : output;
            File.WriteAllText(path, text);
            if (toFolder) Console.Error.WriteLine(path);
          }
        }
        catch (Exception ex)
        {
          failed++;
          Console.Error.WriteLine($"{file}: {ex.Message}");
        }
      }
      return failed == 0 ? 0 : 2;
    }

    private static bool IsScriptFile(string file) =>
      Extensions.Any(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static string ScriptName(string file)
    {
      string name = Path.GetFileName(file);
      foreach (var e in Extensions)
        if (name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) return name.Substring(0, name.Length - e.Length);
      return Path.GetFileNameWithoutExtension(file);
    }

    private static uint ParseHex(string s) =>
      uint.Parse(s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s.Substring(2) : s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>A script resource (RSC9 header) or a bare system block.</summary>
    private static ScriptProgramVI? Open(string file)
    {
      byte[] data = File.ReadAllBytes(file);
      if (Rpf9Resource.TryOpen(data, out _, out var system, out _))
        return ScriptProgramVI.FromSystem(system.ToArray());
      if (data.Length < 0x150 || BitConverter.ToUInt32(data, 0) == Rpf9Resource.Magic) return null;
      try { return ScriptProgramVI.FromSystem(data); }
      catch (InvalidDataException) { return null; }
    }

    /// <summary>Program id -> script, per library folder, read once.</summary>
    private sealed class Libraries
    {
      private readonly Dictionary<string, Dictionary<uint, (string file, ScriptProgramVI program)>> _folders =
        new Dictionary<string, Dictionary<uint, (string, ScriptProgramVI)>>(StringComparer.OrdinalIgnoreCase);

      public (ScriptProgramVI, string)? Find(string folder, uint id)
      {
        if (!_folders.TryGetValue(folder, out var map))
        {
          map = new Dictionary<uint, (string, ScriptProgramVI)>();
          foreach (var f in Directory.GetFiles(folder).Where(IsScriptFile))
          {
            var program = Open(f);
            if (program != null) map.TryAdd(program.ProgramId, (f, program));
          }
          _folders[folder] = map;
        }
        if (!map.TryGetValue(id, out var hit)) return null;
        return (hit.program, ScriptName(hit.file));
      }
    }

    /// <summary>The type table: one block per type with its interfaces, methods and vtable.</summary>
    private static string Types(ScriptProgramVI program, ScriptCodecVI codec, Func<uint, (ScriptProgramVI, string)?>? load, uint? only)
    {
      var types = ScriptTypesVI.Read(program, codec.ExecutablePath);
      var linker = new ScriptLinkerVI(program, codec, load);
      types.External = id => linker.ResolveType(id);
      var sb = new StringBuilder();
      sb.Append("// ").Append(types.Types.Count).Append(" types\n");
      if (only != null)
      {
        var hit = linker.ResolveType(only.Value);
        var owner = only.Value < types.Types.Count ? (types, only.Value) : hit;
        if (owner == null)
          return sb.Append("// type ").Append(Hex(only.Value)).Append(" is not in this program or its imports\n").ToString();
        var t = owner.Value.Item1.Type(owner.Value.Item2);
        if (t == null)
          return sb.Append("// type ").Append(Hex(only.Value)).Append(" not found\n").ToString();
        AppendType(sb, owner.Value.Item1, t, only.Value);
        return sb.ToString();
      }
      foreach (var t in types.Types) AppendType(sb, types, t, (uint)t.Id);
      return sb.ToString();
    }

    private static void AppendType(StringBuilder sb, ScriptTypesVI types, ScriptTypeVI t, uint id)
    {
      // A library's own name for the type uses its local index; show the id the caller knows instead.
      string name = types.TypeName((uint)t.Id);
      if (name.StartsWith("T_", StringComparison.Ordinal)) name = "T_" + id.ToString("X", CultureInfo.InvariantCulture);
      sb.Append('\n').Append(Hex(id)).Append(' ').Append(name)
        .Append("  // joaat ").Append(t.NameHash.ToString("X8", CultureInfo.InvariantCulture));
      if (t.Parent != ScriptTypesVI.Void) sb.Append(", parent ").Append(types.TypeName(t.Parent));
      sb.Append('\n');
      foreach (var (iface, first) in t.Interfaces)
        sb.Append("  implements ").Append(types.TypeName(iface)).Append(" (").Append(Hex(iface)).Append(") at slot ").Append(first).Append('\n');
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
        if (prog == 0xFF) sb.Append("engine method ").Append(Hex(target));
        else if ((prog & 0xFF) == 0) sb.Append("@").Append(target.ToString("X", CultureInfo.InvariantCulture));
        else sb.Append("import ").Append(prog & 0xFF).Append(" @").Append(target.ToString("X", CultureInfo.InvariantCulture));
        sb.Append('\n');
      }
    }

    private static string Hex(uint v) => "0x" + v.ToString("X", CultureInfo.InvariantCulture);
  }
}

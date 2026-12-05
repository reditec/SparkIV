/**********************************************************************\

 SparkIV
 GTA VI compiled scripts (.zscript): pseudo-code, disassembly, natives and summary.

 The script bytecode is decoded with constants read from the user's own game
 executable (the one the archive was opened with); SparkIV ships no keys.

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
using System.Collections.Generic;
using System.IO;
using Microsoft.UI.Xaml;
using RageLib.FileSystem;
using RageLib.GtaVI.Pc;
using RageLib.GtaVI.Scripting;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>GTA VI compiled scripts (.zscript).</summary>
  internal sealed class GtaVIScriptViewer : IViewer, IViewerExports
  {
    private static readonly string[] FormatNames = { "Decompiled", "Disassembly", "Natives", "Summary", "Types" };
    private static readonly string[] FormatIds = { "decompiled", "disasm", "natives", "summary", "types" };
    private static readonly string[] FormatDescriptions =
    {
      "pseudo-code", "disassembly", "the natives it calls, with counts", "header, sizes and opcode statistics",
      "the type table: classes, interfaces, methods and vtables",
    };

    private sealed class Script
    {
      public ScriptProgramVI Program = null!;
      public ScriptCodecVI Codec = null!;
      public File File = null!;
      public readonly string?[] Texts = new string?[5];
    }

    /// <summary>The text of one format (see <see cref="FormatNames"/>), made on first use.</summary>
    private static string Render(Script script, int index)
    {
      lock (script)
      {
        Func<uint, (ScriptProgramVI, string)?>? load = script.Program.Imports.Count > 1 ? id => LoadImport(script.File, id) : null;
        return script.Texts[index] ??= index switch
        {
          0 => ScriptDecompilerVI.Decompile(script.Program, script.Codec, load),
          1 => ScriptDisassemblerVI.Disassemble(script.Program, script.Codec),
          2 => ScriptDisassemblerVI.NativesReport(script.Program, script.Codec),
          3 => ScriptDisassemblerVI.Summary(script.Program, script.Codec),
          _ => ScriptTypesReportVI.Report(script.Program, script.Codec, load),
        };
      }
    }

    public IReadOnlyList<ViewerExport> Exports(object loaded)
    {
      var list = new List<ViewerExport>();
      for (int i = 0; i < FormatNames.Length; i++)
      {
        int index = i;
        list.Add(ViewerExport.Text(FormatIds[i], FormatDescriptions[i], ".txt", l => Render((Script)l, index)));
      }
      return list;
    }

    /// <summary>Program id -> (program, name) of the .zscript members of one archive folder (filled on first use).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RageLib.FileSystem.Common.Directory, Dictionary<uint, (File file, ScriptProgramVI? program)>> Folders = new();

    /// <summary>
    /// Finds an imported program (a library such as "shared" or "native") near <paramref name="file"/>: in its folder,
    /// then in up to three enclosing folders (searched two levels deep). Story scripts each sit in their own nested
    /// archive, so the libraries are found next to that archive rather than next to the script.
    /// </summary>
    private static (ScriptProgramVI, string)? LoadImport(File file, uint id)
    {
      var dir = file.ParentDirectory;
      for (int up = 0; dir != null && up < 4; up++, dir = dir.ParentDirectory)
      {
        var map = ScriptsIn(dir);
        if (map.TryGetValue(id, out var hit) && hit.program != null)
        {
          string name = Path.GetFileNameWithoutExtension(hit.file.Name);
          if (name.Length > 6 && name[5] == '_') name = name.Substring(6);
          return (hit.program, name);
        }
      }
      return null;
    }

    /// <summary>Program id -> script for the .zscript members of a folder and its sub folders (two levels), cached.</summary>
    private static Dictionary<uint, (File file, ScriptProgramVI? program)> ScriptsIn(RageLib.FileSystem.Common.Directory dir)
    {
      lock (Folders)
      {
        if (Folders.TryGetValue(dir, out var map)) return map;
        map = new Dictionary<uint, (File, ScriptProgramVI?)>();
        void Scan(RageLib.FileSystem.Common.Directory d, int depth)
        {
          foreach (var o in d)
          {
            if (o is RageLib.FileSystem.Common.Directory sub) { if (depth > 0) Scan(sub, depth - 1); continue; }
            if (o is not File f || !IsScriptName(f.Name)) continue;
            try
            {
              if (ProgramOf(f.Name, f.GetData()) is ScriptProgramVI p)
                map.TryAdd(p.ProgramId, (f, p));
            }
            catch (Exception) { /* not a readable script: skip */ }
          }
        }
        Scan(dir, 2);
        Folders.AddOrUpdate(dir, map);
        return map;
      }
    }

    /// <summary>The bare program as other tools extract it (the system section without the RSC9 header).</summary>
    internal const string BareExtension = ".#script";

    internal static bool IsScriptName(string name) =>
      name.EndsWith(".zscript", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".pscript", StringComparison.OrdinalIgnoreCase) ||
      name.EndsWith(BareExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The program of a script file: an RSC9 resource (.zscript, .pscript) or, for <see cref="BareExtension"/>, the
    /// program itself. Null when it is neither.
    /// </summary>
    internal static ScriptProgramVI? ProgramOf(string name, byte[] data)
    {
      if (Rpf9Resource.TryOpen(data, out _, out var system, out _))
        return system.Length < 0x118 ? null : ScriptProgramVI.FromSystem(system.ToArray());
      if (!name.EndsWith(BareExtension, StringComparison.OrdinalIgnoreCase) || data.Length < 0x118 ||
          BitConverter.ToUInt32(data, 0) == Rpf9Resource.Magic)
        return null;
      try
      {
        return ScriptProgramVI.FromSystem(data);
      }
      catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
      {
        return null;
      }
    }

    public object Load(File file, byte[] data)
    {
      var program = ProgramOf(file.Name, data) ?? throw new InvalidDataException("This is not a GTA VI script resource.");
      string? exe = GtaVIFileSystem.LoadedExecutable;
      if (string.IsNullOrEmpty(exe))
      {
        string? env = Environment.GetEnvironmentVariable("RPF9_EXE");
        exe = !string.IsNullOrEmpty(env) && System.IO.File.Exists(env) ? env : null;
      }
      if (exe == null)
        throw new FileNotFoundException($"The GTA VI executable ({GtaVIFileSystem.ExecutableName}, or {GtaVIFileSystem.Ps5ExecutableName} for the PlayStation 5) is needed to decode scripts. Open a GTA VI archive first.");
      return new Script
      {
        Codec = ScriptCodecVI.FromExecutable(exe),
        Program = program,
        File = file,
      };
    }

    public FrameworkElement CreateView(ViewerContext context, object loaded)
    {
      var script = (Script)loaded;
      var view = new TextDocumentView(context, "", "script");
      // Names that are not confirmed: from the native list (by name without namespace) and the script name lists.
      view.MarkSource = () =>
      {
        var ids = new Dictionary<string, RageLib.Common.NameConfidence>(ScriptTypesVI.UncertainIdentifiers, StringComparer.Ordinal);
        foreach (var (name, level) in ScriptDisassemblerVI.UncertainNativeNames) ids.TryAdd(name, level);
        return (ids, ScriptTypesVI.UncertainStrings);
      };
      view.SetFormats(FormatNames, 0, index => Render(script, index), ".txt");
      return view;
    }
  }
}

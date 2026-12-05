/**********************************************************************\

 SparkIV
 GTA VI anim script data (.zasd): the saved objects of the anim script program, as text.

 The objects' types are classes of the script program next to the file (animscript_master's .zscript); hashes are
 named from SparkIV's script name list (bones, controls) and from the file names (vehicle and prop models).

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
  /// <summary>GTA VI anim script data (.zasd, the PS5 build's .pasd).</summary>
  internal sealed class GtaVIAnimScriptDataViewer : IViewer, IViewerExports
  {
    public IReadOnlyList<ViewerExport> Exports(object loaded) =>
      new[] { ViewerExport.Text("text", "the saved objects as text", ".txt", l => (string)l) };

    public object Load(File file, byte[] data)
    {
      var zasd = AnimScriptDataVI.Read(data);
      var (types, scriptName) = TypesOfScriptNextTo(file);
      var typeNames = new Dictionary<uint, string>();
      if (types != null)
        foreach (var t in types.Types)
          typeNames.TryAdd(t.NameHash, types.TypeName((uint)t.Id));
      var models = ModelNames();

      var header = new List<string>
      {
        types != null
          ? "Types: classes of the anim script program " + scriptName + " next to this file (T_XXX = its type id; the game keeps no class names)."
          : "Types: the anim script program (.zscript) was not found next to this file, so types are shown as hashes.",
        "Names: bones and controls from SparkIV's script name list, root keys of vehicles and props from the file names.",
      };
      return zasd.ToText(
        h => typeNames.TryGetValue(h, out var n) ? n : null,
        h => ScriptTypesVI.LookupHashString(h) ?? (models.TryGetValue(h, out var m) ? m : null),
        header);
    }

    public FrameworkElement CreateView(ViewerContext context, object loaded)
    {
      var view = new TextDocumentView(context, (string)loaded, "script");
      // Names that are not confirmed (Settings → Names), as in the script viewer.
      view.MarkSource = () => (ScriptTypesVI.UncertainIdentifiers, ScriptTypesVI.UncertainStrings);
      return view;
    }

    /// <summary>The type table of the script program in the same folder (the anim script the data belongs to).</summary>
    private static (ScriptTypesVI? types, string name) TypesOfScriptNextTo(File file)
    {
      string? exe = GtaVIFileSystem.LoadedExecutable;
      if (file.ParentDirectory == null)
        return (null, "");
      foreach (var o in file.ParentDirectory)
      {
        if (o is not File f || !(f.Name.EndsWith(".zscript", StringComparison.OrdinalIgnoreCase) ||
                                 f.Name.EndsWith(".pscript", StringComparison.OrdinalIgnoreCase)))
          continue;
        try
        {
          if (!Rpf9Resource.TryOpen(f.GetData(), out _, out var system, out _) || system.Length < 0x118)
            continue;
          var program = ScriptProgramVI.FromSystem(system.ToArray());
          var types = ScriptTypesVI.Read(program, exe);
          if (types.Types.Count > 0)
            return (types, f.Name);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
          // not a readable script: the types stay hashes
        }
      }
      return (null, "");
    }

    /// <summary>joaat of the model file names (vehicles, props) -> name: the root keys of the data are model names.</summary>
    private static Dictionary<uint, string> ModelNames()
    {
      var map = new Dictionary<uint, string>();
      foreach (string ext in new[] { ".zft", ".zdr", ".zdd", ".pft", ".pdr", ".pdd" })
        foreach (string path in Rpf9NameDictionary.PathsWithExtension(ext))
        {
          string stem = path.Substring(path.LastIndexOfAny(new[] { '/', '\\' }) + 1);
          map.TryAdd(ScriptTypesVI.Joaat(stem.ToLowerInvariant()), stem);
        }
      return map;
    }
  }
}

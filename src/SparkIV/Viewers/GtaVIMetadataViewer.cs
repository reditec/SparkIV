/**********************************************************************\

 SparkIV
 GTA VI binary metadata (.zmt / .pmt in the table form, "PSIN metadata"): the parsed-data files (rage::sysParsedDataFile,
 shop and location setups) as XML, either as the source was (an element per node, parameters as attributes) or as a
 generic tree of nodes and parameters; other types as a summary of their layout.

 Node, parameter and value names are hashes in the files; they are named from SparkIV's script name list (joaat of the
 lower-case text) and, for text values, from the file names (their 64-bit hash is the one of the archive paths). A text
 value is named only if both its hashes match the text.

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
using RageLib.GtaVI.Meta;
using RageLib.GtaVI.Pc;
using RageLib.GtaVI.Scripting;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>GTA VI table-form metadata (.zmt, the PS5 build's .pmt).</summary>
  internal sealed class GtaVIMetadataViewer : IViewer, IViewerExports
  {
    public IReadOnlyList<ViewerExport> Exports(object loaded) => loaded switch
    {
      Parsed => new[]
      {
        ViewerExport.Text("xml", "the parsed data as XML", ".xml", l => Render((Parsed)l, 0)),
        ViewerExport.Text("nodes", "the nodes and their parameters", ".xml", l => Render((Parsed)l, 1)),
      },
      string => new[] { ViewerExport.Text("summary", "a summary of the metadata", ".xml", l => (string)l) },
      _ => Array.Empty<ViewerExport>(),
    };

    /// <summary>A file of another form (an RBM resource …): shown as bytes, like "Open as binary".</summary>
    private sealed record Bytes(object Loaded);

    /// <summary>A parsed-data file, with its renderings made on first use.</summary>
    private sealed class Parsed
    {
      public ParsedDataFileVI File = null!;
      public readonly string?[] Texts = new string?[2];
    }

    private static readonly string[] FormatNames = { "XML", "Nodes and parameters" };

    public object Load(File file, byte[] data)
    {
      if (!PsinDocument.IsTableForm(data))
        return new Bytes(ViewerRegistry.Binary.Load(file, data));
      var doc = PsinDocument.Read(data);
      if (!ParsedDataFileVI.Is(doc))
        return doc.Summary(h => ScriptTypesVI.LookupHashString(h));
      return new Parsed { File = ParsedDataFileVI.Read(doc) };
    }

    private static string Render(Parsed parsed, int index)
    {
      lock (parsed)
        return parsed.Texts[index] ??= parsed.File.ToXml(
          h => ScriptTypesVI.LookupHashString(h),
          h => Rpf9NameDictionary.TryGet(h, out var name) ? name.Path : null,
          index == 0 ? ParsedDataFileVI.XmlForm.Original : ParsedDataFileVI.XmlForm.NodesAndParameters);
    }

    public FrameworkElement CreateView(ViewerContext context, object loaded)
    {
      if (loaded is Bytes bytes)
        return ViewerRegistry.Binary.CreateView(context, bytes.Loaded);
      if (loaded is string summary)
      {
        var plain = new TextDocumentView(context, summary, "xml");
        plain.MarkSource = () => (ScriptTypesVI.UncertainIdentifiers, ScriptTypesVI.UncertainStrings);
        return plain;
      }
      var parsed = (Parsed)loaded;
      var view = new TextDocumentView(context, "", "xml");
      // Names that are not confirmed (Settings → Names), as in the script viewer.
      view.MarkSource = () => (ScriptTypesVI.UncertainIdentifiers, ScriptTypesVI.UncertainStrings);
      view.SetFormats(FormatNames, 0, index => Render(parsed, index), ".xml");
      return view;
    }
  }
}

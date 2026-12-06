/**********************************************************************\

 SparkIV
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
using System.IO;
using System.Text;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>
  /// One way a viewer writes a file out in a readable form, as a command of its view does ("Save text", "Export all
  /// as PNG", "Export model"). The command line (<see cref="Cli.CommandLine"/>) writes files through these, so it
  /// writes what the view would.
  /// </summary>
  internal sealed class ViewerExport
  {
    public ViewerExport(string id, string description, string extension, Func<object, string, int> write, bool isText = false)
    {
      Id = id;
      Description = description;
      Extension = extension;
      Write = write;
      IsText = isText;
    }

    /// <summary>Whether it writes one text file (which can also go to the console).</summary>
    public bool IsText { get; }

    /// <summary>The name on the command line ("decompiled", "png").</summary>
    public string Id { get; }

    /// <summary>What it writes, for the help.</summary>
    public string Description { get; }

    /// <summary>
    /// The extension of the file written (".txt", ".obj"); empty when a folder of files is written (the textures of a
    /// dictionary, the tracks of an audio bank).
    /// </summary>
    public string Extension { get; }

    public bool IsFolder => Extension.Length == 0;

    /// <summary>
    /// Writes what <c>IViewer.Load</c> returned to a file (or, for <see cref="IsFolder"/>, into a folder that exists).
    /// Returns the number of files written.
    /// </summary>
    public Func<object, string, int> Write { get; }

    /// <summary>A text, written as the text view saves it (UTF-8, no byte order mark).</summary>
    public static ViewerExport Text(string id, string description, string extension, Func<object, string> render) =>
      new ViewerExport(id, description, extension, (loaded, path) =>
      {
        System.IO.File.WriteAllText(path, render(loaded), new UTF8Encoding(false));
        return 1;
      }, isText: true);

    /// <summary>A file name without the characters Windows does not allow in one.</summary>
    public static string SafeFileName(string name)
    {
      foreach (char c in Path.GetInvalidFileNameChars())
      {
        name = name.Replace(c, '_');
      }
      return name;
    }

    /// <summary><paramref name="name"/> + <paramref name="extension"/> in <paramref name="folder"/>, numbered when the name is taken.</summary>
    public static string UniquePath(string folder, string name, string extension, ISet<string> used)
    {
      string path = Path.Combine(folder, name + extension);
      for (int i = 2; !used.Add(path); i++)
      {
        path = Path.Combine(folder, name + "~" + i + extension);
      }
      return path;
    }
  }

  /// <summary>
  /// An export that wrote some files but not all (tracks that can't be converted yet, a shader that does not unpack):
  /// <see cref="Written"/> files are there, the message says what is missing.
  /// </summary>
  internal sealed class ViewerExportIncompleteException : Exception
  {
    public ViewerExportIncompleteException(int written, string message) : base(message)
    {
      Written = written;
    }

    public int Written { get; }
  }

  /// <summary>A viewer whose view can write the file out in a readable form (see <see cref="ViewerExport"/>).</summary>
  internal interface IViewerExports
  {
    /// <summary>The forms a loaded file can be written in; the first is the one the view shows first.</summary>
    IReadOnlyList<ViewerExport> Exports(object loaded);
  }
}

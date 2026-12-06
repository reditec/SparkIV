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

using RageLib.FileSystem.Common;

namespace SparkIV.WinUI.Services
{
  /// <summary>"Export" of the main window: files as they are stored in the archive, folders with everything in them.</summary>
  internal static class Extraction
  {
    /// <summary>Writes a file, or a folder with everything in it, into <paramref name="folder"/>. Returns the number of files.</summary>
    public static int ExportEntry(FSObject entry, string folder)
    {
      if (entry is File file)
      {
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, file.Name), file.GetData());
        return 1;
      }

      var dir = (Directory)entry;
      string path = System.IO.Path.Combine(folder, dir.Name);
      System.IO.Directory.CreateDirectory(path);
      int count = 0;
      foreach (var child in dir)
      {
        count += ExportEntry(child, path);
      }
      return count;
    }
  }
}

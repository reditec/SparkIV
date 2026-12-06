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
using System.IO;
using System.Threading.Tasks;
using RageLib.FileSystem;
using SparkIV.WinUI.Viewers;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Services
{
  /// <summary>
  /// A file SparkIV is started with ("Open with" in Explorer): an archive opens in the main window, any
  /// other file straight in the viewer for its type.
  /// </summary>
  internal static class FileLaunch
  {
    /// <summary>The file given on the command line, if there is one.</summary>
    public static string? FileFromCommandLine()
    {
      string[] args = Environment.GetCommandLineArgs();
      for (int i = 1; i < args.Length; i++)
      {
        if (System.IO.File.Exists(args[i]))
        {
          return Path.GetFullPath(args[i]);
        }
      }
      return null;
    }

    public static bool IsArchive(string path) => Volumes.IsArchiveName(path);


    /// <summary>
    /// A file on disk as RageLib's file, in a folder opened as a file system around it (the viewers and the command
    /// line work on those). <paramref name="root"/>: the folder opened.
    /// </summary>
    public static File OpenOnDisk(string path, GameInstall? install, out RealFileSystem fs, out string root)
    {
      root = RootFor(path, install);
      fs = new RealFileSystem();
      fs.Open(root);
      return FindOnDisk(fs, root, path) as File ?? throw new FileNotFoundException("Could not open " + path, path);
    }

    /// <summary>
    /// The folder opened around a file on disk: for a file in its game the game's folder, so the viewer finds what is
    /// around it as in the main window (a page its texts and the sites of the episodes, a model its textures in
    /// pc\textures); else the file's folder, for a web page copied out of the game the folder above its site, so its
    /// links reach the sites next to it.
    /// </summary>
    public static string RootFor(string path, GameInstall? install)
    {
      string folder = Path.GetDirectoryName(path)!;
      if (install != null && IsBelow(path, install.Folder))
      {
        return install.Folder;
      }
      if (Path.GetExtension(path).Equals(".whm", StringComparison.OrdinalIgnoreCase) &&
          Path.GetFileName(folder).Contains('.') && Path.GetDirectoryName(folder) is string above)
      {
        return above;
      }
      return folder;
    }

    /// <summary>The file or folder at <paramref name="path"/> in <paramref name="fs"/>, opened at <paramref name="root"/>; null if it isn't there.</summary>
    public static RageLib.FileSystem.Common.FSObject? FindOnDisk(RealFileSystem fs, string root, string path)
    {
      RageLib.FileSystem.Common.FSObject current = fs.RootDirectory;
      foreach (var name in Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
      {
        if (name == ".")
        {
          continue;
        }
        if (current is not RageLib.FileSystem.Common.Directory directory || directory.FindByName(name) is not RageLib.FileSystem.Common.FSObject next)
        {
          return null;
        }
        current = next;
      }
      return current;
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or lies in it.</summary>
    public static bool IsBelowOrAt(string path, string folder) => IsBelow(path, folder);

    /// <summary>
    /// Opens a file that isn't an archive in its viewer, in a window of its own. <paramref name="install"/>:
    /// the game it is from (where it lies, or as asked), or null.
    /// </summary>
    public static void OpenInViewer(string path, GameInstall? install)
    {
      string folder = Path.GetDirectoryName(path)!;

      // Models find their textures through the game's .ide files, web pages its texts.
      Games.SetCurrent(install);

      // The viewers work on RageLib's files: a folder is opened as a file system.
      var file = OpenOnDisk(path, install, out var fs, out string root);

      var viewer = ViewerRegistry.Find(file.Name) ?? ViewerRegistry.Binary;

      // There is no archive to save into: a change goes straight into the file, after its original is
      // kept in the backup folder.
      // In a protected folder Windows asks for administrator rights to write it. The same for the files
      // next to it a viewer opens (the pages a web page links to).
      string parentOfRoot = new DirectoryInfo(root).Parent?.FullName ?? root;
      Func<byte[], Task<string>>? ReplaceOf(File changed)
      {
        if (!ReferenceEquals(MainWindow.RootOf(changed), fs.RootDirectory))
        {
          return null;
        }
        // FullName starts with the name of the folder opened, so it is relative to the one above it.
        string target = Path.Combine(parentOfRoot, changed.FullName);
        return async data =>
        {
          string? backup = await Task.Run(() => Saving.WriteFile(target, data));
          changed.SetData(data);
          FileChanges.Raise(changed);
          return "Written into " + target + (backup != null ? " (the original is kept in " + backup + ")." : ".");
        };
      }

      var window = new ViewerWindow(file, viewer, folder, ReplaceOf);
      window.Activate();
      window.BringToFront();
    }

    private static bool IsBelow(string path, string folder)
    {
      string relative = Path.GetRelativePath(folder, path);
      return !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }
  }
}

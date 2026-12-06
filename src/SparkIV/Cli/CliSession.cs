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
using System.Linq;
using System.Text.RegularExpressions;
using RageLib.FileSystem;
using RageLib.FileSystem.Common;
using SparkIV.WinUI.Model;
using SparkIV.WinUI.Services;
using Directory = RageLib.FileSystem.Common.Directory;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Cli
{
  /// <summary>
  /// A file or folder a command works on: on disk or in an archive, as RageLib's file system object. <see cref="Path"/>
  /// is the way to it as it is written on the command line (archives in the path like folders).
  /// </summary>
  internal sealed class CliEntry
  {
    public CliEntry(Volume volume, FSObject entry, string path)
    {
      Volume = volume;
      Entry = entry;
      Path = path;
    }

    public Volume Volume { get; }
    public FSObject Entry { get; }
    public string Path { get; }

    public File? File => Entry as File;
    public Directory? Directory => Entry as Directory;

    /// <summary>The folder of an archive's or the folder's top: what is in it is written, not the folder itself.</summary>
    public bool IsVolumeRoot => Entry is Directory d && d.ParentDirectory == null;

    /// <summary>The folder it lies in (for a folder: the folder itself), for opening archives in it.</summary>
    public Location Location => Entry is Directory d ? new Location(Volume, d) : new Location(Volume, Entry.ParentDirectory!);

    /// <summary>What it is called when written out: a volume's top is called after the archive or folder.</summary>
    public string Name => IsVolumeRoot ? Volume.Name : Entry.Name;

    public CliEntry Child(FSObject child) => new CliEntry(Volume, child, Path + "\\" + child.Name);
  }

  /// <summary>
  /// What one run of the command line has opened: folders on disk, archives (their keys loaded as the main window
  /// does), archives in archives. Finds what a path on the command line stands for.
  /// </summary>
  internal sealed class CliSession : IDisposable
  {
    private readonly Volumes _volumes = new Volumes();
    private readonly Dictionary<string, (RealFileSystem fs, Volume volume)> _folders = new Dictionary<string, (RealFileSystem, Volume)>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Volume> _archives = new Dictionary<string, Volume>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<GameInstall> _prepared = new HashSet<GameInstall>();

    public CliSession(GameInstall? game)
    {
      Game = game;
    }

    /// <summary>The game given with --game: its keys open archives that do not lie in it.</summary>
    public GameInstall? Game { get; }

    public Volumes Volumes => _volumes;

    private static bool HasWildcard(string s) => s.IndexOfAny(new[] { '*', '?' }) >= 0;

    private static Regex WildcardPattern(string pattern) =>
      new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// What <paramref name="argument"/> stands for: a file or folder on disk, or (after an archive in the path) in the
    /// archive, as deep as archives are nested. * and ? match names in any part after the folders on disk that exist.
    /// Throws <see cref="CliException"/> when nothing is found.
    /// </summary>
    public List<CliEntry> Resolve(string argument)
    {
      string full = System.IO.Path.GetFullPath(argument.Replace('/', '\\'));
      string root = System.IO.Path.GetPathRoot(full) ?? "";
      string[] parts = full.Substring(root.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries);

      // The longest part that is on disk: folders, then perhaps a file (an archive, or the file itself).
      string disk = root;
      int i = 0;
      while (i < parts.Length && !HasWildcard(parts[i]))
      {
        string next = System.IO.Path.Combine(disk, parts[i]);
        if (System.IO.Directory.Exists(next))
        {
          disk = next;
          i++;
          continue;
        }
        if (System.IO.File.Exists(next))
        {
          disk = next;
          i++;
        }
        break;
      }

      // A folder on disk with a name after it that isn't there (and is no pattern): not found, without reading the folder.
      if (!System.IO.File.Exists(disk) && i < parts.Length && !HasWildcard(parts[i]))
      {
        throw new CliException("Not found: " + argument + " (nothing called " + parts[i] + " in " + disk + ")");
      }

      CliEntry start;
      if (System.IO.File.Exists(disk))
      {
        if (IsArchiveFile(disk))
        {
          var volume = OpenArchive(disk);
          start = new CliEntry(volume, volume.FileSystem.RootDirectory, disk);
        }
        else
        {
          if (i < parts.Length)
          {
            throw new CliException(disk + " is not an archive, so " + string.Join("\\", parts.Skip(i)) + " can't be in it.");
          }
          start = OnDisk(disk);
        }
      }
      else
      {
        start = OnDisk(disk);
      }

      var current = new List<CliEntry> { start };
      for (; i < parts.Length; i++)
      {
        string part = parts[i];
        var next = new List<CliEntry>();
        foreach (var entry in current)
        {
          // A part after a file: the file is an archive, the rest is in it.
          var at = entry;
          if (at.File != null)
          {
            if (!Volumes.IsArchiveName(at.File.Name))
            {
              continue;
            }
            at = OpenNested(at);
          }
          if (at.Directory is not Directory directory)
          {
            continue;
          }
          if (HasWildcard(part))
          {
            var pattern = WildcardPattern(part);
            next.AddRange(directory.Where(o => pattern.IsMatch(o.Name)).OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).Select(at.Child));
          }
          else if (directory.FindByName(part) is FSObject found)
          {
            next.Add(at.Child(found));
          }
        }
        if (next.Count == 0)
        {
          throw new CliException("Not found: " + argument +
                                 (current.Count == 1 ? " (nothing called " + part + " in " + current[0].Path + ")" : ""));
        }
        current = next;
      }

      // An archive named in full (not matched by * or ?) stands for what is in it, as one on disk does.
      if (parts.Length > 0 && !HasWildcard(parts[^1]))
      {
        current = current.Select(e => e.File is File f && Volumes.IsArchiveName(f.Name) && !e.IsVolumeRoot ? OpenNested(e) : e).ToList();
      }
      return current;
    }

    /// <summary>An archive file in the path (in an archive or a folder): opened as the main window does on a double-click.</summary>
    public CliEntry OpenNested(CliEntry archive)
    {
      if (archive.File is not File file)
      {
        throw new CliException(archive.Path + " is not an archive.");
      }
      PrepareForArchives(archive.Volume);
      var volume = _volumes.OpenNested(archive.Location, file);
      return new CliEntry(volume, volume.FileSystem.RootDirectory, archive.Path);
    }

    /// <summary>Whether a file on disk is opened as an archive (by its name, as the main window does).</summary>
    private static bool IsArchiveFile(string path) => Volumes.IsArchiveName(path);

    /// <summary>A file or folder on disk, in a folder opened as a file system (one per folder, kept for the run).</summary>
    private CliEntry OnDisk(string path)
    {
      bool folder = System.IO.Directory.Exists(path);
      // The game a folder is of: the folders above it, and the folder itself.
      var install = Game ?? Games.ForFile(folder ? System.IO.Path.Combine(path, "x") : path);
      string root = folder ? (install != null && FileLaunch.IsBelowOrAt(path, install.Folder) ? install.Folder : path) : FileLaunch.RootFor(path, install);
      if (install != null)
      {
        Games.SetCurrent(install);
      }
      // A folder is read with everything in it (as the window reads a game's folder): not a whole drive.
      if (string.Equals(System.IO.Path.GetPathRoot(root)?.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
      {
        throw new CliException("SparkIV reads a folder with everything in it, so it doesn't read a whole drive (" + root +
                               "). Give a folder on it.");
      }
      if (!_folders.TryGetValue(root, out var opened))
      {
        var fs = new RealFileSystem();
        fs.Open(root);
        opened = (fs, new Volume(fs, new DirectoryInfo(root).Name, null, null));
        _folders[root] = opened;
      }
      var found = FileLaunch.FindOnDisk(opened.fs, root, path) ?? throw new CliException("Not found: " + path);
      return new CliEntry(opened.volume, found, path.TrimEnd('\\'));
    }

    /// <summary>An archive on disk, its game's keys loaded first (the game it lies in, or --game).</summary>
    private Volume OpenArchive(string path)
    {
      if (_archives.TryGetValue(path, out var open))
      {
        return open;
      }
      var install = Games.ForFile(path) ?? Game;
      if (install != null)
      {
        Prepare(install);
      }
      else if (Games.NeedsGame(path) && !GtaVIFileSystem.IsRpf9File(path) && !RageLib.Rdr2.Pc.Rpf8Archive.IsRpf8File(path))
      {
        throw new CliException(System.IO.Path.GetFileName(path) + " does not lie in a game folder, so its key is not known: give the game with --game <folder>.");
      }
      Volume volume;
      try
      {
        volume = _volumes.OpenArchive(path);
      }
      catch (FileNotFoundException ex) when (GtaVIFileSystem.IsRpf9File(path))
      {
        throw new CliException(ex.Message + " Give it with --exe <" + GtaVIFileSystem.ExecutableName + " or " + GtaVIFileSystem.Ps5ExecutableName + ">.");
      }
      Games.SetCurrent(install);
      _archives[path] = volume;
      return volume;
    }

    /// <summary>The keys of the game an archive in <paramref name="volume"/> is of, before it is opened.</summary>
    private void PrepareForArchives(Volume volume)
    {
      var install = Games.Current ?? Game;
      if (install != null)
      {
        Prepare(install);
      }
    }

    /// <summary>Before archives in <paramref name="entry"/> are opened by code that opens them itself (the WAV export).</summary>
    public void PrepareGameOf(CliEntry entry) => PrepareForArchives(entry.Volume);

    /// <summary>What the main window does when a game is opened: its keys, the readers' settings.</summary>
    private void Prepare(GameInstall install)
    {
      if (!_prepared.Add(install))
      {
        return;
      }
      if (install.Game == Games.Rdr2)
      {
        var secrets = Rdr2Support.LoadSecrets(install.Folder)
          ?? throw new CliException("Red Dead Redemption 2 is not set up yet: open it once in SparkIV's window, which reads its keys from the running game.");
        if (Rdr2Support.Activate(install.Folder, secrets) is string warning)
        {
          CommandLine.Warn(warning);
        }
      }
      else if (install.Game != Games.GtaVI)
      {
        if (GameKeys.LoadGtaIV(install) is string error)
        {
          throw new CliException(error);
        }
      }
      Games.SetCurrent(install);
    }

    public void Dispose()
    {
      _volumes.Dispose();
    }
  }

  /// <summary>A problem the user can fix (a path, an option): shown as it is, without a stack trace.</summary>
  internal sealed class CliException : Exception
  {
    public CliException(string message) : base(message)
    {
    }
  }
}

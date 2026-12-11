/**********************************************************************\

 SparkIV
 Copyright (C) 2026  reditec

 GTA VI's interactive music of the game folder SparkIV has open: the music chunk and the sounds chunk from
 audio.rpf\core.metadata.rpf\config, read once, and which score and mission a Core.Score bank belongs to. The audio
 viewer uses it for the banks, the .rel viewer has the music chunk itself.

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
using System.Threading.Tasks;
using RageLib.FileSystem;
using RageLib.GtaVI.Audio;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Services
{
  /// <summary>What the music does with one track of a bank.</summary>
  internal sealed class MusicTrackUse
  {
    /// <summary>The stems the track plays on (usually one).</summary>
    public List<MusicStem> Stems { get; } = new List<MusicStem>();
    /// <summary>The sections that start it as a layer.</summary>
    public List<MusicSection> Sections { get; } = new List<MusicSection>();
    /// <summary>The sections that reach it only later (after another clip on its stem, or a follow section).</summary>
    public List<MusicSection> Later { get; } = new List<MusicSection>();
    /// <summary>A clip of the track (for playing it).</summary>
    public MusicClip Clip { get; set; } = null!;
  }

  /// <summary>A Core.Score bank as the music sees it.</summary>
  internal sealed class MusicBank
  {
    public MusicBank(MusicScore score, string bank, uint container, Dictionary<uint, MusicTrackUse> tracks)
    {
      Score = score;
      Bank = bank;
      Container = container;
      Tracks = tracks;
    }

    public MusicScore Score { get; }
    /// <summary>The bank's name without the pack ("om_mc8_093025_master_owm_om_mc8").</summary>
    public string Bank { get; }
    public uint Container { get; }
    /// <summary>By AWC stream id.</summary>
    public Dictionary<uint, MusicTrackUse> Tracks { get; }
  }

  internal sealed class GameMusic
  {
    private static readonly object s_gate = new object();
    private static Task<(GameMusic? music, string? why)>? s_loading;
    private static string? s_root;

    private readonly Dictionary<uint, MusicScore> _scoreOf = new Dictionary<uint, MusicScore>();
    private readonly Dictionary<uint, uint> _containerOfStream = new Dictionary<uint, uint>();

    private GameMusic(MusicData music, ScoreAudio audio)
    {
      Music = music;
      Audio = audio;
      foreach (var score in music.Scores)
        foreach (var clip in score.Sections.SelectMany(s => s.Layers.Concat(s.Reachable)))
        {
          if (!clip.HasTrack) continue;
          _scoreOf.TryAdd(clip.Container, score);
          _containerOfStream.TryAdd(clip.StreamId, clip.Container);
        }
    }

    public MusicData Music { get; }
    public ScoreAudio Audio { get; }
    /// <summary>The music events the mission scripts trigger (a story pack's music chunk), or null if there is none.</summary>
    public MusicStory? Story { get; private set; }

    /// <summary>
    /// The story pack's music chunk: pack\&lt;name&gt;\&lt;name&gt;.rpf (PS5: &lt;name&gt;_concat.rpf), in it
    /// audio\&lt;name&gt;.metadata.rpf, in that dlc&lt;name&gt;_music_common.dat&lt;n&gt;.rel. The pack with the most events wins.
    /// </summary>
    private static MusicStory? LoadStory(MusicData music)
    {
      string? root = GameRoot();
      string packs = root != null ? Path.Combine(root, "pack") : "";
      if (root == null || !System.IO.Directory.Exists(packs)) return null;
      MusicStory? best = null;
      foreach (var dir in System.IO.Directory.GetDirectories(packs))
      {
        string name = Path.GetFileName(dir);
        foreach (var archive in new[] { name + ".rpf", name + "_concat.rpf" })
        {
          string path = Path.Combine(dir, archive);
          if (!System.IO.File.Exists(path)) continue;
          try
          {
            var top = new GtaVIFileSystem();
            top.Open(path);
            foreach (var metadata in ScoreAudio.AllFiles(top.RootDirectory)
                       .Where(f => f.Name.EndsWith(".metadata.rpf", StringComparison.OrdinalIgnoreCase)))
            {
              var nested = new GtaVIFileSystem();
              nested.OpenNested(top.ArchivePath, metadata.Offset, metadata.CompressedSize);
              var file = ScoreAudio.AllFiles(nested.RootDirectory).FirstOrDefault(f => MusicStory.Handles(f.Name));
              if (file == null) continue;
              var story = MusicStory.Parse(file.GetData(), music);
              if (best == null || story.Events.Count > best.Events.Count) best = story;
            }
          }
          catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or IndexOutOfRangeException or UnauthorizedAccessException)
          {
            // a pack that cannot be read: the music plays without its story events
          }
        }
      }
      return best;
    }
    /// <summary>The music chunk in audio.rpf\core.metadata.rpf (to open it in its viewer).</summary>
    public File? MusicFile { get; private set; }

    /// <summary>
    /// The music of the game SparkIV has open (read once per game folder, a few seconds the first time), or null and
    /// why not.
    /// </summary>
    public static Task<(GameMusic? music, string? why)> ForGameAsync()
    {
      lock (s_gate)
      {
        string? root = GameRoot();
        // a failure is tried again next time (the game folder may have been opened since)
        if (s_loading != null && string.Equals(root, s_root, StringComparison.OrdinalIgnoreCase) &&
            !(s_loading.IsCompleted && s_loading.Result.music == null)) return s_loading;
        s_root = root;
        s_loading = Task.Run(Load);
        return s_loading;
      }
    }

    private static string? GameRoot()
    {
      string? exe = GtaVIFileSystem.LoadedExecutable;
      if (string.IsNullOrEmpty(exe)) exe = Environment.GetEnvironmentVariable("RPF9_EXE");
      return string.IsNullOrEmpty(exe) ? null : Path.GetDirectoryName(exe);
    }

    private static (GameMusic?, string?) Load()
    {
      var audio = ScoreAudio.ForGame(out string? why);
      if (audio?.Top == null) return (null, why ?? "audio.rpf could not be read.");
      try
      {
        var metadata = ScoreAudio.AllFiles(audio.Top.RootDirectory)
          .FirstOrDefault(f => f.Name.Equals("core.metadata.rpf", StringComparison.OrdinalIgnoreCase));
        if (metadata == null) return (null, "audio.rpf has no core.metadata.rpf.");
        var nested = new GtaVIFileSystem();
        nested.OpenNested(audio.Top.ArchivePath, metadata.Offset, metadata.CompressedSize);
        var files = ScoreAudio.AllFiles(nested.RootDirectory).ToList();
        File? Find(string start) => files.FirstOrDefault(f => f.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase) &&
                                                              f.Name.EndsWith(".rel", StringComparison.OrdinalIgnoreCase));
        var musicFile = Find("music_common");
        var soundsFile = Find("sounds_common");
        if (musicFile == null || soundsFile == null) return (null, "core.metadata.rpf has no music_common or sounds_common chunk.");
        var music = MusicData.Parse(musicFile.GetData(), soundsFile.GetData(), audio.BankName);
        return (new GameMusic(music, audio) { MusicFile = musicFile, Story = LoadStory(music) }, null);
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or IndexOutOfRangeException)
      {
        return (null, "The music metadata could not be read: " + ex.Message);
      }
    }

    /// <summary>
    /// The score and mission of a bank: by its name ("&lt;bank&gt;.awc" in Core.Score or Core.Score.Stems), else by its
    /// tracks (a bank whose name is not known). Null for a bank the music does not use.
    /// </summary>
    public MusicBank? Identify(string fileName, AwcFile awc)
    {
      string stem = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
      uint container = 0;
      foreach (var pack in new[] { "core.score/", "core.score.stems/" })
      {
        uint c = AwcNames.Joaat(pack + stem);
        if (_scoreOf.ContainsKey(c)) { container = c; break; }
      }
      if (container == 0)
      {
        // most of its tracks are clips of one bank
        var votes = awc.Streams.Where(s => s.Id != 0 && _containerOfStream.ContainsKey(s.Id))
          .GroupBy(s => _containerOfStream[s.Id]).OrderByDescending(g => g.Count()).FirstOrDefault();
        int tracks = awc.Streams.Count(s => s.Id != 0);
        if (votes == null || votes.Count() < Math.Max(2, tracks / 2)) return null;
        container = votes.Key;
      }
      var score = _scoreOf[container];
      var uses = new Dictionary<uint, MusicTrackUse>();
      MusicTrackUse Use(MusicClip clip)
      {
        if (!uses.TryGetValue(clip.StreamId, out var use)) uses[clip.StreamId] = use = new MusicTrackUse { Clip = clip };
        if (clip.Stem != null && !use.Stems.Contains(clip.Stem)) use.Stems.Add(clip.Stem);
        return use;
      }
      foreach (var section in score.Sections)
      {
        foreach (var clip in section.Layers.Where(c => c.Container == container))
        {
          var use = Use(clip);
          if (!use.Sections.Contains(section)) use.Sections.Add(section);
        }
        foreach (var clip in section.Reachable.Where(c => c.Container == container))
        {
          var use = Use(clip);
          if (!use.Sections.Contains(section) && !use.Later.Contains(section)) use.Later.Add(section);
        }
      }
      foreach (var use in uses.Values) use.Later.RemoveAll(s => use.Sections.Contains(s));
      string bank = MusicData.ShortBank(Audio.BankName(container)) ?? stem;
      return new MusicBank(score, bank, container, uses);
    }
  }
}

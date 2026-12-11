/**********************************************************************\

 SparkIV
 Copyright (C) 2026  reditec

 The tracks of GTA VI's interactive music: the banks of audio.rpf\sfx\Core.Score.rpf and Core.Score.Stems.rpf,
 opened from the game folder (where the executable is), and the clips decoded from them, kept while SparkIV runs.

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
using RageLib.FileSystem;
using RageLib.GtaVI.Audio;
using Directory = RageLib.FileSystem.Common.Directory;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Services
{
  /// <summary>The score banks of the game and the decoded clips (one instance per game folder).</summary>
  internal sealed class ScoreAudio
  {
    /// <summary>Decoded clips are kept up to this many bytes (16-bit stereo: about 1.5 hours of music).</summary>
    private const long CacheBytes = 1L << 30;
    private const int BanksKept = 4;

    private static readonly object s_gate = new object();
    private static ScoreAudio? s_shared;
    private static string? s_root;

    private readonly Dictionary<uint, File> _banks = new Dictionary<uint, File>();
    private readonly Dictionary<uint, string> _bankNames = new Dictionary<uint, string>();

    /// <summary>audio.rpf as opened (for the metadata archive next to the score archives).</summary>
    internal GtaVIFileSystem? Top { get; private set; }

    /// <summary>"core.score/&lt;bank&gt;" for a container hash, or null.</summary>
    public string? BankName(uint container) => _bankNames.TryGetValue(container, out var name) ? name : null;

    /// <summary>Every file of a folder and its folders.</summary>
    internal static IEnumerable<File> AllFiles(Directory directory) => Files(directory);

    /// <summary>A bank a viewer has read already: used instead of reading it again.</summary>
    public void UseLoadedBank(uint container, byte[] data, AwcFile awc)
    {
      lock (_bankLock)
      {
        if (_openBanks.Any(b => b.container == container)) return;
        _openBanks.AddFirst((container, data, awc));
        while (_openBanks.Count > BanksKept) _openBanks.RemoveLast();
      }
    }

    // Two locks, so that the audio device's thread never waits for the disk or a decoder: _lock guards only the
    // decoded clips (held for a look-up), _bankLock the open banks (held while a bank is read from the archive).
    private readonly object _lock = new object();
    private readonly object _bankLock = new object();
    // clips being decoded right now: a second request for one waits for the same work instead of doing it again
    private readonly Dictionary<(uint, uint), Lazy<MusicClipAudio?>> _decoding = new Dictionary<(uint, uint), Lazy<MusicClipAudio?>>();
    private readonly LinkedList<(uint container, byte[] data, AwcFile awc)> _openBanks = new LinkedList<(uint, byte[], AwcFile)>();
    private readonly Dictionary<(uint, uint), LinkedListNode<((uint, uint) key, MusicClipAudio? audio)>> _clips =
      new Dictionary<(uint, uint), LinkedListNode<((uint, uint), MusicClipAudio?)>>();
    private readonly LinkedList<((uint, uint) key, MusicClipAudio? audio)> _lru = new LinkedList<((uint, uint), MusicClipAudio?)>();
    private long _bytes;

    /// <summary>How many banks were found (Core.Score and Core.Score.Stems).</summary>
    public int BankCount => _banks.Count;

    /// <summary>
    /// The score banks of the game SparkIV has open (its executable's folder, else RPF9_EXE). Opens audio.rpf the
    /// first time (a few seconds). Null with a reason when there is no game or no score archive.
    /// </summary>
    public static ScoreAudio? ForGame(out string? why)
    {
      why = null;
      string? exe = GtaVIFileSystem.LoadedExecutable;
      if (string.IsNullOrEmpty(exe))
      {
        string? env = Environment.GetEnvironmentVariable("RPF9_EXE");
        exe = !string.IsNullOrEmpty(env) && System.IO.File.Exists(env) ? env : null;
      }
      string? root = exe != null ? Path.GetDirectoryName(exe) : null;
      if (root == null || !System.IO.Directory.Exists(root))
      {
        why = "The game folder is not known: open GTA VI's folder (or audio.rpf in it) in SparkIV first.";
        return null;
      }
      lock (s_gate)
      {
        if (s_shared != null && string.Equals(s_root, root, StringComparison.OrdinalIgnoreCase)) return s_shared;
        // The PlayStation 5 build keeps its nested archives in X_concat.rpf (audio_concat.rpf), the Xbox build in X.rpf.
        string path = Path.Combine(root, "audio.rpf");
        if (!System.IO.File.Exists(path)) path = Path.Combine(root, "audio_concat.rpf");
        if (!System.IO.File.Exists(path))
        {
          why = "There is no audio.rpf (or audio_concat.rpf) in " + root + ".";
          return null;
        }
        var audio = new ScoreAudio();
        try
        {
          var top = new GtaVIFileSystem();
          top.Open(path);
          foreach (var (archive, pack) in new[] { ("core.score.rpf", "core.score/"), ("core.score.stems.rpf", "core.score.stems/") })
          {
            var file = Files(top.RootDirectory).FirstOrDefault(f => f.Name.Equals(archive, StringComparison.OrdinalIgnoreCase));
            if (file == null) continue;
            var nested = new GtaVIFileSystem();
            nested.OpenNested(top.ArchivePath, file.Offset, file.CompressedSize);
            foreach (var bank in Files(nested.RootDirectory))
            {
              if (!bank.Name.EndsWith(".awc", StringComparison.OrdinalIgnoreCase)) continue;
              string name = pack + Path.GetFileNameWithoutExtension(bank.Name).ToLowerInvariant();
              uint container = AwcNames.Joaat(name);
              audio._banks.TryAdd(container, bank);
              audio._bankNames.TryAdd(container, name);
            }
          }
          audio.Top = top;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
          why = "audio.rpf could not be read: " + ex.Message;
          return null;
        }
        if (audio._banks.Count == 0)
        {
          why = "audio.rpf has no Core.Score banks (or their names are not known).";
          return null;
        }
        s_shared = audio;
        s_root = root;
        return audio;
      }
    }

    private static IEnumerable<File> Files(Directory directory)
    {
      foreach (var item in directory)
      {
        if (item is Directory sub)
        {
          foreach (var file in Files(sub)) yield return file;
        }
        else if (item is File file)
        {
          yield return file;
        }
      }
    }

    /// <summary>Whether the clip's bank is there.</summary>
    public bool HasBank(MusicClip clip) => clip.HasTrack && _banks.ContainsKey(clip.Container);

    /// <summary>The clip's audio if it is decoded already (for the audio device's thread), else null.</summary>
    public MusicClipAudio? Cached(MusicClip clip)
    {
      lock (_lock)
      {
        if (!_clips.TryGetValue((clip.Container, clip.StreamId), out var node)) return null;
        _lru.Remove(node);
        _lru.AddFirst(node);
        return node.Value.audio;
      }
    }

    /// <summary>
    /// Decodes the clip (or takes it from the cache); null if its bank or track is missing. Safe to call from several
    /// threads at once (each track is decoded once); the decoding runs outside the lock that <see cref="Cached"/> takes.
    /// </summary>
    public MusicClipAudio? Load(MusicClip clip)
    {
      if (!clip.HasTrack) return null;
      var key = (clip.Container, clip.StreamId);
      Lazy<MusicClipAudio?>? work;
      lock (_lock)
      {
        if (_clips.TryGetValue(key, out var node))
        {
          _lru.Remove(node);
          _lru.AddFirst(node);
          return node.Value.audio;
        }
        if (!_decoding.TryGetValue(key, out work))
        {
          work = new Lazy<MusicClipAudio?>(() => Decode(clip), System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
          _decoding[key] = work;
        }
      }
      var audio = work.Value;
      lock (_lock)
      {
        // the first one back files it; a second waiter finds it filed already
        if (_decoding.Remove(key) && !_clips.ContainsKey(key))
        {
          _clips[key] = _lru.AddFirst((key, audio));
          _bytes += audio?.Bytes ?? 0;
          while (_bytes > CacheBytes && _lru.Count > 1)
          {
            var last = _lru.Last!;
            _lru.RemoveLast();
            _clips.Remove(last.Value.key);
            _bytes -= last.Value.audio?.Bytes ?? 0;
          }
        }
      }
      return audio;
    }

    /// <summary>Decodes clips on several cores (not all of them: the audio device's thread must keep its share).</summary>
    public int LoadAll(IReadOnlyCollection<MusicClip> clips)
    {
      int threads = Math.Clamp(Environment.ProcessorCount - 2, 1, 6);
      int failed = 0;
      System.Threading.Tasks.Parallel.ForEach(clips.DistinctBy(c => (c.Container, c.StreamId)), new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = threads },
        c => { if (Load(c) == null) System.Threading.Interlocked.Increment(ref failed); });
      // a track several clips share counts once above: count each clip that has no audio
      return failed == 0 ? 0 : clips.Count(c => Cached(c) == null);
    }

    private MusicClipAudio? Decode(MusicClip clip)
    {
      var bank = OpenBank(clip.Container);
      if (bank == null) return null;
      var stream = bank.Value.awc.Streams.FirstOrDefault(s => s.Id == clip.StreamId && s.IsDecodable);
      if (stream == null) return null;
      try
      {
        var decoded = AwcDecoder.Decode(stream, bank.Value.data);
        short[] pcm = decoded.Pcm;
        if (decoded.Channels == 1)
        {
          pcm = new short[decoded.Pcm.Length * 2];
          for (int i = 0; i < decoded.Pcm.Length; i++) pcm[2 * i] = pcm[2 * i + 1] = decoded.Pcm[i];
        }
        else if (decoded.Channels != 2)
        {
          return null;
        }
        // the run-in's end (for a seamless loop), in the same form as the track
        short[]? runIn = decoded.RunIn;
        if (runIn != null && decoded.Channels == 1)
        {
          var stereo = new short[runIn.Length * 2];
          for (int i = 0; i < runIn.Length; i++) stereo[2 * i] = stereo[2 * i + 1] = runIn[i];
          runIn = stereo;
        }
        if (decoded.SampleRate != MusicMixer.Rate)
        {
          pcm = Resample(pcm, decoded.SampleRate);
          runIn = null;
        }
        long loop = stream.LoopStart;
        if (loop > 0 && decoded.SampleRate != MusicMixer.Rate) loop = loop * MusicMixer.Rate / decoded.SampleRate;
        return new MusicClipAudio(pcm, loop, runIn);
      }
      catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or IndexOutOfRangeException or ArgumentException)
      {
        return null;
      }
    }

    /// <summary>Linear resampling of 16-bit stereo to 48 kHz (the score tracks are Opus, already 48 kHz).</summary>
    private static short[] Resample(short[] pcm, int rate)
    {
      if (rate <= 0) return pcm;
      long frames = pcm.Length / 2;
      long outFrames = frames * MusicMixer.Rate / rate;
      var result = new short[outFrames * 2];
      for (long i = 0; i < outFrames; i++)
      {
        double src = (double)i * rate / MusicMixer.Rate;
        long a = (long)src;
        long b = Math.Min(frames - 1, a + 1);
        double t = src - a;
        for (int c = 0; c < 2; c++)
          result[2 * i + c] = (short)(pcm[2 * a + c] * (1 - t) + pcm[2 * b + c] * t);
      }
      return result;
    }

    private (byte[] data, AwcFile awc)? OpenBank(uint container)
    {
      lock (_bankLock) return OpenBankLocked(container);
    }

    private (byte[] data, AwcFile awc)? OpenBankLocked(uint container)
    {
      for (var node = _openBanks.First; node != null; node = node.Next)
      {
        if (node.Value.container != container) continue;
        _openBanks.Remove(node);
        _openBanks.AddFirst(node);
        return (node.Value.data, node.Value.awc);
      }
      if (!_banks.TryGetValue(container, out var file)) return null;
      try
      {
        var data = file.GetData();
        var awc = AwcFile.Parse(data);
        _openBanks.AddFirst((container, data, awc));
        while (_openBanks.Count > BanksKept) _openBanks.RemoveLast();
        return (data, awc);
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
      {
        return null;
      }
    }
  }
}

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
using System.Threading;
using RageLib.Audio.Playback;
using RageLib.GtaVI.Audio;

namespace SparkIV.WinUI.Services
{
  /// <summary>
  /// Converts audio wave containers (.awc of GTA VI and RDR2) to WAV files: every track of a bank, and every bank
  /// of a folder or archive, each bank in a folder of its own. Music is written while it is decoded, a piece at a
  /// time, so an hour-long track needs no more memory than a short one.
  /// </summary>
  internal static class AwcWaveExport
  {
    /// <summary>What an export wrote and what it could not.</summary>
    public sealed class Result
    {
      public int Banks;
      public int Tracks;
      /// <summary>Tracks that can't be converted yet (more than two channels, codecs not supported).</summary>
      public int Skipped;
      public int Failed;
      public readonly List<string> Errors = new List<string>();

      /// <summary>The bank being converted (for a progress line).</summary>
      public volatile string Current = "";

      public void AddError(string message)
      {
        lock (Errors)
        {
          if (Errors.Count < 20) Errors.Add(message);
        }
      }
    }

    /// <summary>
    /// One entry of "Export as WAV": an .awc bank (a folder of WAV files named after it), or a folder or archive searched
    /// through for them (up to four archives deep), its structure kept.
    /// </summary>
    public static void ExportEntry(Volumes volumes, Model.Location host, RageLib.FileSystem.Common.FSObject entry, string folder,
                                   Result result, int depth)
    {
      if (entry is RageLib.FileSystem.Common.Directory dir)
      {
        string path = Path.Combine(folder, SafeFileName(dir.Name));
        var inside = new Model.Location(host.Volume, dir);
        foreach (var child in dir)
        {
          ExportEntry(volumes, inside, child, path, result, depth);
        }
        return;
      }

      var file = (RageLib.FileSystem.Common.File)entry;
      string name = file.Name;
      try
      {
        if (name.EndsWith(".awc", StringComparison.OrdinalIgnoreCase))
        {
          result.Current = name;
          byte[] data = file.GetData();
          if (!IsAwc(data))
          {
            return;
          }
          var awc = Viewers.AudioViewer.ParseNamed(file, data);
          ExportBank(awc, data, Path.Combine(folder, SafeFileName(Path.GetFileNameWithoutExtension(name))), result);
        }
        else if (depth < 4 && name.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase))
        {
          // An archive inside the one open: opened like a double-click, then searched through.
          var nested = volumes.OpenNested(host, file).Root;
          string path = Path.Combine(folder, SafeFileName(name));
          foreach (var child in nested.Directory)
          {
            ExportEntry(volumes, nested, child, path, result, depth + 1);
          }
        }
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
      {
        result.Failed++;
        result.AddError(name + ": " + ex.Message);
      }
    }

    /// <summary>Whether the data is an audio wave container ("ADAT").</summary>
    public static bool IsAwc(byte[] data) =>
      data.Length >= 4 && data[0] == 'A' && data[1] == 'D' && data[2] == 'A' && data[3] == 'T';

    /// <summary>
    /// Writes every track of a bank into <paramref name="folder"/> as "&lt;track name&gt;.wav" (the name the viewer
    /// shows, or the track's id). The multichannel source of a music bank is left out: its channels are the tracks.
    /// </summary>
    public static void ExportBank(AwcFile awc, byte[] data, string folder, Result result, CancellationToken cancel = default)
    {
      Directory.CreateDirectory(folder);
      var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      foreach (var stream in awc.Streams)
      {
        cancel.ThrowIfCancellationRequested();
        if (stream.IsMultichannelSource)
        {
          continue;
        }
        if (!stream.IsDecodable)
        {
          result.Skipped++;
          continue;
        }

        string name = SafeFileName(stream.Name);
        string unique = name;
        for (int i = 2; !used.Add(unique); i++)
        {
          unique = name + " (" + i + ")";
        }
        string path = Path.Combine(folder, unique + ".wav");
        try
        {
          using (var output = new FileStream(path, FileMode.Create, FileAccess.Write))
          {
            WriteTrack(stream, data, output);
          }
          result.Tracks++;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
          result.Failed++;
          result.AddError(path + ": " + ex.Message);
          try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
      }
      result.Banks++;
    }

    /// <summary>One track as a WAV file: music decoded while it is written, other sounds decoded whole.</summary>
    public static void WriteTrack(AwcStream stream, byte[] data, Stream output)
    {
      var pcm = AwcDecoder.OpenStream(stream, data);
      if (pcm == null)
      {
        var audio = AwcDecoder.Decode(stream, data);
        pcm = new MemoryPcmStream(audio.Pcm, audio.Channels, audio.SampleRate);
      }
      WriteWav(output, pcm, LoopStartOf(stream, data));
    }

    /// <summary>
    /// Where a track loops from, in frames: the loop start of its format chunk (a sound effect, a Core.Score piece),
    /// 0 for streamed music whose run-in repeats its end (<see cref="AwcDecoder.IsSeamlessLoop"/>), -1 if it does not loop.
    /// </summary>
    public static long LoopStartOf(AwcStream stream, byte[] data) =>
      stream.Loops ? stream.LoopStart : AwcDecoder.IsSeamlessLoop(stream, data) ? 0 : -1;

    /// <summary>
    /// 16-bit PCM WAV of a stream, written a piece at a time. <paramref name="loopStart"/> &gt;= 0 adds a sampler chunk
    /// ("smpl") with a loop from that frame to the end: programs that read it (samplers, audio middleware, some
    /// editors) then repeat it without a gap, as the game does. The audio itself is the same either way; simple
    /// players ignore the chunk and start every repeat from silence, which clicks on music that ends mid-wave.
    /// </summary>
    public static void WriteWav(Stream stream, IPcmStream pcm, long loopStart = -1, int channelMask = 0)
    {
      int channels = pcm.Channels;
      long dataBytes = pcm.Frames * channels * 2;
      const int SmplSize = 36 + 24;        // sampler header + one loop
      bool loop = loopStart >= 0 && loopStart < pcm.Frames - 1 && pcm.Frames <= uint.MaxValue;
      // More than two channels: WAVE_FORMAT_EXTENSIBLE, so players know which speaker each channel is for.
      bool extensible = channels > 2 && channelMask != 0;
      int extra = (loop ? 8 + SmplSize : 0) + (extensible ? 24 : 0);
      if (dataBytes > uint.MaxValue - 36 - extra)
      {
        throw new NotSupportedException("The track is too long for a WAV file (more than 4 GB).");
      }
      var w = new BinaryWriter(stream);
      int rate = pcm.SampleRate;
      w.Write(0x46464952);                 // "RIFF"
      w.Write((uint)(36 + extra + dataBytes));
      w.Write(0x45564157);                 // "WAVE"
      w.Write(0x20746D66);                 // "fmt "
      w.Write(extensible ? 40 : 16);
      w.Write(extensible ? unchecked((short)0xFFFE) : (short)1);  // WAVE_FORMAT_EXTENSIBLE or PCM
      w.Write((short)channels);
      w.Write(rate);
      w.Write(rate * channels * 2);        // byte rate
      w.Write((short)(channels * 2));      // block align
      w.Write((short)16);                  // bits per sample
      if (extensible)
      {
        w.Write((short)22);                // extension size
        w.Write((short)16);                // valid bits per sample
        w.Write(channelMask);              // speakers, in channel order
        w.Write(new Guid("00000001-0000-0010-8000-00aa00389b71").ToByteArray());  // KSDATAFORMAT_SUBTYPE_PCM
      }
      if (loop)
      {
        w.Write(0x6C706D73);               // "smpl"
        w.Write(SmplSize);
        w.Write(0);                        // manufacturer
        w.Write(0);                        // product
        w.Write((uint)(1000000000L / rate)); // sample period in ns
        w.Write(60);                       // MIDI unity note (middle C: played at its own pitch)
        w.Write(0);                        // MIDI pitch fraction
        w.Write(0);                        // SMPTE format
        w.Write(0);                        // SMPTE offset
        w.Write(1);                        // loops
        w.Write(0);                        // sampler data
        w.Write(0);                        // cue point id
        w.Write(0);                        // type: forward
        w.Write((uint)loopStart);          // start (first frame of the loop)
        w.Write((uint)(pcm.Frames - 1));   // end (last frame, inclusive)
        w.Write(0);                        // fraction
        w.Write(0);                        // play count: endless
      }
      w.Write(0x61746164);                 // "data"
      w.Write((uint)dataBytes);

      const int Chunk = 65536;
      var samples = new short[Chunk * channels];
      var bytes = new byte[samples.Length * 2];
      pcm.Seek(0);
      int n;
      while ((n = pcm.Read(samples, Chunk)) > 0)
      {
        Buffer.BlockCopy(samples, 0, bytes, 0, n * channels * 2);
        w.Write(bytes, 0, n * channels * 2);
      }
      w.Flush();
    }

    /// <summary>A name that is allowed as a file or folder name.</summary>
    public static string SafeFileName(string name)
    {
      foreach (char c in Path.GetInvalidFileNameChars())
      {
        name = name.Replace(c, '_');
      }
      name = name.Trim().TrimEnd('.');
      return name.Length == 0 ? "_" : name;
    }
  }
}

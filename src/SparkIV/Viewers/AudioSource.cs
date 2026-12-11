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
using System.Threading.Tasks;
using RageLib.Audio;
using RageLib.Audio.Playback;
using RageLib.Audio.WaveFile;
using RageLib.GtaVI.Audio;
using SparkIV.WinUI.Model;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>A track as the audio viewer lists and plays it, whatever game it comes from.</summary>
  public interface IAudioTrack
  {
    string Name { get; }
    TimeSpan Length { get; }
    int SamplesPerSecond { get; }

    /// <summary>"Mono", "Stereo", "5.0", ...</summary>
    string LayoutName { get; }

    /// <summary>How many channels it plays with.</summary>
    int ChannelCount { get; }

    /// <summary>Null if it can be played and exported as WAV, else why not.</summary>
    string? NotPlayable { get; }

    /// <summary>How sure a recovered name is (marked in yellow when Settings → Names asks for it).</summary>
    RageLib.Common.NameConfidence NameConfidence => RageLib.Common.NameConfidence.Sure;
  }

  /// <summary>
  /// An audio bank as the audio viewer shows it: its tracks in groups, the player for them, and the
  /// exports. GTA IV's .ivaud and GTA VI's .awc each have one.
  /// </summary>
  internal interface IAudioBank : IDisposable
  {
    List<AudioTrackGroup> BuildGroups();

    /// <summary>Whether the whole bank exports as one multichannel WAV.</summary>
    bool SupportsMultichannelExport { get; }

    /// <summary>Whether a track's stored data can be exported as it is (not converted).</summary>
    bool SupportsRawExport { get; }

    // Playback of one track at a time.
    IAudioTrack? Track { get; }

    /// <summary>Makes <paramref name="track"/> the one played (may decode it first).</summary>
    Task LoadAsync(IAudioTrack track);

    void Play();
    void Pause();
    void Stop();
    void Seek(TimeSpan position);
    TimeSpan Position { get; }
    TimeSpan Length { get; }
    bool IsPlaying { get; }
    bool IsPaused { get; }
    bool HasEnded { get; }
    bool Looped { set; }
    float Volume { set; }
    bool Downmix { set; }

    void ExportWave(IAudioTrack track, Stream output);
    void ExportAll(Stream output);
    byte[] ExportRaw(IAudioTrack track);
  }

  #region GTA IV (.ivaud)

  internal sealed class IvaudTrack : IAudioTrack
  {
    public IvaudTrack(AudioTrack track) => Track = track;

    public AudioTrack Track { get; }
    public string Name => Track.Name;
    public TimeSpan Length => Track.Length;
    public int SamplesPerSecond => Track.SamplesPerSecond;
    public string LayoutName => Track.LayoutName;
    public int ChannelCount => Track.Waves.Length;
    public string? NotPlayable => null;
  }

  /// <summary>A GTA IV audio bank. Waves named NAME_LEFT / NAME_RIGHT (/ _CENTRE / _LS / _RS) also play as one track.</summary>
  internal sealed class IvaudBank : IAudioBank
  {
    private readonly AudioFile _file;
    private readonly AudioPlayer _player = new AudioPlayer();
    private readonly Dictionary<AudioTrack, IvaudTrack> _tracks = new Dictionary<AudioTrack, IvaudTrack>();

    public IvaudBank(AudioFile file) => _file = file;

    private IvaudTrack Wrap(AudioTrack track)
    {
      if (!_tracks.TryGetValue(track, out var wrapped))
      {
        _tracks[track] = wrapped = new IvaudTrack(track);
      }
      return wrapped;
    }

    public List<AudioTrackGroup> BuildGroups()
    {
      var groupTracks = AudioTrack.FindChannelGroups(_file);
      var monoTracks = _file.Select(AudioTrack.FromMono).ToList();
      var monoOfWave = monoTracks.ToDictionary(t => t.Waves[0]);
      var grouped = new HashSet<AudioTrack>();
      var groups = new List<AudioTrackGroup>();

      foreach (var track in groupTracks)
      {
        int count = track.Waves.Length;
        var group = new AudioTrackGroup(track.Name + "  –  " + track.LayoutName + ", stored as " + count + " mono tracks", isMultichannel: true);
        group.Add(new AudioTrackRow(Wrap(track), track.LayoutName + " (" + count + " × Mono)", AudioRowKind.Multichannel));
        // Members in speaker order: L, R, C, LS, RS
        for (int i = 0; i < count; i++)
        {
          if (monoOfWave.TryGetValue(track.Waves[i], out var mono))
          {
            group.Add(new AudioTrackRow(Wrap(mono), "Mono (" + AudioTrack.GetChannelName(track.Channels[i]) + ")", AudioRowKind.Member));
            grouped.Add(mono);
          }
        }
        groups.Add(group);
      }

      var rest = new AudioTrackGroup(groupTracks.Count > 0 ? "Mono tracks" : "Tracks", isMultichannel: false);
      foreach (var track in monoTracks.Where(t => !grouped.Contains(t)))
      {
        rest.Add(new AudioTrackRow(Wrap(track), "Mono", AudioRowKind.Mono));
      }
      if (rest.Count > 0)
      {
        groups.Add(rest);
      }
      return groups;
    }

    public bool SupportsMultichannelExport => _file.SupportsMultichannelExport;
    public bool SupportsRawExport => false;

    public IAudioTrack? Track => _player.Track == null ? null : Wrap(_player.Track);

    public Task LoadAsync(IAudioTrack track)
    {
      _player.Initialize(_file, ((IvaudTrack)track).Track);
      return Task.CompletedTask;
    }

    public void Play() => _player.Play();
    public void Pause() => _player.Pause();
    public void Stop() => _player.Stop();
    public void Seek(TimeSpan position) => _player.Seek(position);
    public TimeSpan Position => _player.Position;
    public TimeSpan Length => _player.Length;
    public bool IsPlaying => _player.IsPlaying;
    public bool IsPaused => _player.IsPaused;
    public bool HasEnded => _player.HasEnded;
    public bool Looped { set => _player.Looped = value; }
    public float Volume { set => _player.Volume = value; }
    public bool Downmix { set => _player.Downmix = value; }

    public void ExportWave(IAudioTrack track, Stream output)
    {
      var t = ((IvaudTrack)track).Track;
      if (t.IsMultichannel)
      {
        WaveExport.ExportChannels(_file, t, output);
      }
      else
      {
        WaveExport.Export(_file, t.Waves[0], output);
      }
    }

    public void ExportAll(Stream output) => WaveExport.ExportMultichannel(_file, output);

    public byte[] ExportRaw(IAudioTrack track) => throw new NotSupportedException();

    public void Dispose()
    {
      _player.Stop();
      _file.Dispose();
    }
  }

  #endregion

  #region GTA VI (.awc)

  internal sealed class AwcTrack : IAudioTrack
  {
    public AwcTrack(AwcStream stream) => Stream = stream;

    public AwcStream Stream { get; }
    public string Name => Stream.Name;
    public RageLib.Common.NameConfidence NameConfidence =>
      string.IsNullOrEmpty(Stream.KnownName) ? RageLib.Common.NameConfidence.Sure : Stream.NameConfidence;
    public TimeSpan Length => TimeSpan.FromSeconds(Math.Max(0, Stream.DurationSeconds));
    public int SamplesPerSecond => Stream.EffectiveSampleRate;
    public int ChannelCount => Math.Max(1, Stream.Channels);
    public string LayoutName => ChannelCount switch { 1 => "Mono", 2 => "Stereo", _ => ChannelCount + " channels" };

    public string? NotPlayable =>
      Stream.IsDecodable ? null
      : Stream.IsMultichannelSource ? "The multichannel source holds the shared data; play its channels instead."
      : Stream.DataOffset < 0 || Stream.DataSize == 0 ? Name + " has no audio data."
      : Stream.Channels > 2 ? Name + ": " + Stream.Channels + "-channel audio can't be played yet (export the stored data)."
      : Name + ": " + Stream.CodecName + " can't be played yet (export the stored data).";
  }

  /// <summary>
  /// Mono music channels of one GTA VI music stream that together form one surround track: their names give the
  /// speakers (SLO_MO_BED_FRONT_L, _FRONT_R, _LOW_END, _REAR_L, _REAR_R is a 4.1 mix). The .awc itself stores
  /// them as equally long channels of the same interleaved blocks, without a speaker layout.
  /// </summary>
  internal sealed class AwcSurroundTrack : IAudioTrack
  {
    public AwcSurroundTrack(string name, IReadOnlyList<AwcStream> channels, IReadOnlyList<int> speakers)
    {
      Name = name;
      Channels = channels;
      Speakers = speakers;
      ChannelMask = speakers.Aggregate(0, (m, s) => m | s);
    }

    public string Name { get; }
    public IReadOnlyList<AwcStream> Channels { get; }
    /// <summary>The speaker of each channel (WAVE_FORMAT_EXTENSIBLE bits), in channel order.</summary>
    public IReadOnlyList<int> Speakers { get; }
    public int ChannelMask { get; }

    public RageLib.Common.NameConfidence NameConfidence =>
      Channels.Select(c => string.IsNullOrEmpty(c.KnownName) ? RageLib.Common.NameConfidence.Sure : c.NameConfidence)
              .OrderByDescending(c => (int)c).First();  // the least sure channel name
    public TimeSpan Length => TimeSpan.FromSeconds(Math.Max(0, Channels.Min(c => c.DurationSeconds)));
    public int SamplesPerSecond => Channels[0].EffectiveSampleRate;
    public int ChannelCount => Channels.Count;
    public string LayoutName => RageLib.Audio.Playback.Speakers.LayoutName(ChannelMask);
    public string? NotPlayable => Channels.Select(c => new AwcTrack(c).NotPlayable).FirstOrDefault(n => n != null);
  }

  /// <summary>A GTA VI audio wave container: its streams decode (Opus, PCM) to PCM that is played from memory.</summary>
  internal sealed class AwcBank : IAudioBank
  {
    private readonly AwcFile _awc;
    private readonly byte[] _data;
    private readonly PcmBufferPlayer _player = new PcmBufferPlayer();
    private readonly Dictionary<AwcStream, AwcDecodedAudio> _decoded = new Dictionary<AwcStream, AwcDecodedAudio>();
    private bool _downmix = true;

    /// <summary>The parsed bank and its bytes (the music view plays from them instead of reading the bank again).</summary>
    internal AwcFile Awc => _awc;
    /// <summary>The bank's file name and game (to find its interactive music).</summary>
    internal string FileName { get; init; } = "";
    internal string? SourceGame { get; init; }
    internal byte[] Data => _data;

    public AwcBank(AwcFile awc, byte[] data)
    {
      _awc = awc;
      _data = data;
    }

    /// <summary>
    /// Music channels of the same interleaved stream whose names end in speaker words (_FRONT_L, _REAR_R, _LOW_END,
    /// _LEFT, _RIGHT ...) and share the rest of the name: each such set with a left and a right channel.
    /// </summary>
    private List<AwcSurroundTrack> FindSurroundTracks()
    {
      var result = new List<AwcSurroundTrack>();
      foreach (var source in _awc.Streams.Where(s => s.IsStreamed).GroupBy(s => s.DataOffset))
      {
        var sets = new Dictionary<string, List<(AwcStream stream, int speaker)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in source.OrderBy(s => s.MusicChannel))
        {
          if (string.IsNullOrEmpty(s.KnownName) || s.Channels != 1) continue;
          int speaker = Speakers.FromName(s.KnownName, out string baseName);
          if (speaker == 0) continue;
          if (!sets.TryGetValue(baseName, out var set)) sets[baseName] = set = new List<(AwcStream, int)>();
          if (set.All(x => x.speaker != speaker)) set.Add((s, speaker));
        }
        foreach (var (baseName, set) in sets)
        {
          if (set.Count < 2 || set.All(x => x.speaker != Speakers.FrontLeft) || set.All(x => x.speaker != Speakers.FrontRight)) continue;
          if (set.Select(x => x.stream.EffectiveSampleRate).Distinct().Count() != 1) continue;
          var ordered = set.OrderBy(x => x.speaker).ToList();  // WAV channel order is the order of the speaker bits
          result.Add(new AwcSurroundTrack(baseName, ordered.Select(x => x.stream).ToList(), ordered.Select(x => x.speaker).ToList()));
        }
      }
      return result;
    }

    public List<AudioTrackGroup> BuildGroups()
    {
      // The multichannel "source" stream is the raw block-interleaved container; its channels stand for it.
      bool hasChannels = _awc.Streams.Any(s => s.IsStreamed);
      var groups = new List<AudioTrackGroup>();
      var grouped = new HashSet<AwcStream>();
      foreach (var surround in FindSurroundTracks())
      {
        var group = new AudioTrackGroup(surround.Name + "  –  " + surround.LayoutName + ", stored as " + surround.ChannelCount +
                                        " channels of one music stream", isMultichannel: true);
        group.Add(new AudioTrackRow(surround, surround.LayoutName + " (" + surround.ChannelCount + " × Mono)", AudioRowKind.Multichannel));
        for (int i = 0; i < surround.ChannelCount; i++)
        {
          var channel = surround.Channels[i];
          group.Add(new AudioTrackRow(new AwcTrack(channel), "Mono (" + Speakers.Name(surround.Speakers[i]) + ")  ·  " + channel.CodecName,
                                      AudioRowKind.Member));
          grouped.Add(channel);
        }
        groups.Add(group);
      }
      var music = new AudioTrackGroup("Music channels", isMultichannel: false);
      var sounds = new AudioTrackGroup(hasChannels ? "Streams" : "Tracks", isMultichannel: false);
      foreach (var s in _awc.Streams)
      {
        if (s.IsMultichannelSource && hasChannels || grouped.Contains(s))
        {
          continue;
        }
        var track = new AwcTrack(s);
        var row = new AudioTrackRow(track, track.LayoutName + "  ·  " + s.CodecName + LoopText(s), AudioRowKind.Mono);
        (s.IsStreamed ? music : sounds).Add(row);
      }
      groups.AddRange(new[] { music, sounds }.Where(g => g.Count > 0));
      return groups;
    }

    /// <summary>The loop of a sound from its format chunk, for its row: "loops", or "loops from 0:01.791".</summary>
    private static string LoopText(AwcStream s)
    {
      if (!s.Loops) return "";
      if (s.LoopStart == 0) return "  ·  loops";
      var at = TimeSpan.FromSeconds((double)s.LoopStart / Math.Max(1, s.EffectiveSampleRate));
      return "  ·  loops from " + at.ToString(at.TotalHours >= 1 ? @"h\:mm\:ss\.fff" : @"m\:ss\.fff");
    }

    /// <summary>One channel as PCM: music decoded while it plays, other sounds decoded whole (and kept).</summary>
    private IPcmStream OpenChannel(AwcStream stream)
    {
      var pcm = AwcDecoder.OpenStream(stream, _data);
      if (pcm != null) return pcm;
      AwcDecodedAudio? audio;
      lock (_decoded)
      {
        if (!_decoded.TryGetValue(stream, out audio))
        {
          _decoded[stream] = audio = AwcDecoder.Decode(stream, _data);
        }
      }
      return new MemoryPcmStream(audio.Pcm, audio.Channels, audio.SampleRate);
    }

    /// <summary>A surround track's channels interleaved, or mixed down to stereo.</summary>
    private IPcmStream OpenSurround(AwcSurroundTrack track, bool downmix)
    {
      IPcmStream pcm = new InterleavedPcmStream(track.Channels.Select(OpenChannel).ToList());
      return downmix && track.ChannelCount > 2 ? new StereoDownmixPcmStream(pcm, track.Speakers) : pcm;
    }

    public bool SupportsMultichannelExport => false;
    public bool SupportsRawExport => true;

    public IAudioTrack? Track { get; private set; }

    public async Task LoadAsync(IAudioTrack track)
    {
      if (track.NotPlayable != null)
      {
        throw new NotSupportedException(track.NotPlayable);
      }
      if (track is AwcSurroundTrack surround)
      {
        bool downmix = _downmix;
        var mixed = await Task.Run(() => OpenSurround(surround, downmix));
        _player.Stop();
        _player.Load(mixed, mixed.Channels > 2 ? surround.ChannelMask : 0);
        Track = track;
        return;
      }
      var stream = ((AwcTrack)track).Stream;
      // Music is decoded while it plays (an hour-long track starts at once); short sounds are decoded whole.
      var pcm = await Task.Run(() => AwcDecoder.OpenStream(stream, _data));
      if (pcm != null)
      {
        _player.Stop();
        _player.Load(pcm);
        Track = track;
        return;
      }
      AwcDecodedAudio? audio;
      lock (_decoded)
      {
        _decoded.TryGetValue(stream, out audio);
      }
      if (audio == null)
      {
        audio = await Task.Run(() => AwcDecoder.Decode(stream, _data));
        lock (_decoded)
        {
          _decoded[stream] = audio;
        }
      }
      _player.Stop();
      _player.Load(audio.Pcm, audio.Channels, audio.SampleRate);
      // With Loop on, a sound that loops from a later point (an intro, then the looped part) repeats from there.
      _player.LoopStart = stream.Loops ? stream.LoopStart : 0;
      Track = track;
    }

    public void Play() => _player.Play();
    public void Pause() => _player.Pause();
    public void Stop() => _player.Stop();
    public void Seek(TimeSpan position) => _player.Seek(position);
    public TimeSpan Position => _player.Position;
    public TimeSpan Length => _player.Length;
    public bool IsPlaying => _player.IsPlaying;
    public bool IsPaused => _player.IsPaused;
    public bool HasEnded => _player.HasEnded;
    public bool Looped { set => _player.Looped = value; }
    public float Volume { set => _player.Volume = value; }
    /// <summary>
    /// Surround tracks: mix down to stereo, or send every channel to its own speaker. A track that is loaded is
    /// opened again in the new form, at the same position.
    /// </summary>
    public bool Downmix
    {
      set
      {
        if (_downmix == value) return;
        _downmix = value;
        if (Track is not AwcSurroundTrack surround) return;
        bool playing = _player.IsPlaying, paused = _player.IsPaused;
        var position = _player.Position;
        var mixed = OpenSurround(surround, value);
        _player.Load(mixed, mixed.Channels > 2 ? surround.ChannelMask : 0);
        _player.Seek(position);
        if (playing || paused)
        {
          _player.Play();
          if (paused) _player.Pause();
        }
      }
    }

    public void ExportWave(IAudioTrack track, Stream output)
    {
      if (track.NotPlayable != null)
      {
        throw new NotSupportedException(track.NotPlayable);
      }
      if (track is AwcSurroundTrack surround)
      {
        // All channels in one WAV, each with its speaker (WAVE_FORMAT_EXTENSIBLE).
        Services.AwcWaveExport.WriteWav(output, OpenSurround(surround, downmix: false),
                                        AwcDecoder.IsSeamlessLoop(surround.Channels[0], _data) ? 0 : -1, surround.ChannelMask);
        return;
      }
      var stream = ((AwcTrack)track).Stream;
      // Music is written while it is decoded, a piece at a time (not all of it in memory first).
      var pcm = AwcDecoder.OpenStream(stream, _data);
      if (pcm == null)
      {
        AwcDecodedAudio audio;
        lock (_decoded)
        {
          if (!_decoded.TryGetValue(stream, out audio!))
          {
            audio = AwcDecoder.Decode(stream, _data);
          }
        }
        pcm = new MemoryPcmStream(audio.Pcm, audio.Channels, audio.SampleRate);
      }
      Services.AwcWaveExport.WriteWav(output, pcm, Services.AwcWaveExport.LoopStartOf(stream, _data));
    }

    /// <summary>Every track of the bank as a WAV file in <paramref name="folder"/>.</summary>
    public void ExportAllTracks(string folder, Services.AwcWaveExport.Result result) =>
      Services.AwcWaveExport.ExportBank(_awc, _data, folder, result);

    public void ExportAll(Stream output) => throw new NotSupportedException();

    public byte[] ExportRaw(IAudioTrack track)
    {
      var s = ((AwcTrack)track).Stream;
      if (s.DataOffset < 0 || s.DataSize <= 0 || s.DataOffset + s.DataSize > _data.Length)
      {
        throw new InvalidDataException("This stream carries no stored audio data.");
      }
      return _data.AsSpan((int)s.DataOffset, (int)s.DataSize).ToArray();
    }

    public void Dispose() => _player.Dispose();
  }

  #endregion
}

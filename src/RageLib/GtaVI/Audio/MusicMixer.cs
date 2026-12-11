/**********************************************************************\

 RageLib
 Copyright (C) 2026  reditec

 Plays GTA VI's interactive music (MusicData) as the score describes it: a section starts all its layers (one clip
 per stem) together; a clip loops if its track loops (the AWC loop start), else it plays once; a clip with a follow
 goes on with the next clip on its stem after that many beats; a section with a follow goes on with that section
 after that many beats. A change asked for by hand waits for the next bar (or beat) of the playing section - how
 the game times it is not decoded. A clip that is playing and is in the next section too (same stem, same track)
 keeps playing instead of starting again. Output in stereo, 5.1 or 7.1: each stem has a level, a left/right balance
 and a front/back place (the game's files give no positions; the listener sets them); levels are measured per
 stem and channel.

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
using System.Linq;
using RageLib.Audio.Playback;

namespace RageLib.GtaVI.Audio
{
  /// <summary>A clip's decoded audio: 16-bit stereo at 48 kHz, and where it loops from (-1 = it does not loop).</summary>
  public sealed class MusicClipAudio
  {
    public MusicClipAudio(short[] stereo, long loopStart, short[] runIn = null)
    {
      Pcm = stereo ?? Array.Empty<short>();
      Frames = Pcm.Length / 2;
      LoopStart = loopStart >= 0 && loopStart < Frames ? loopStart : -1;
      // what comes before the loop target, for the fade at the loop: from the start, the encoder's run-in (the same
      // sound as the track's end); from a later loop start, the track's own frames before it
      if (LoopStart == 0 && runIn != null && runIn.Length >= 2 * LoopFadeFrames)
      {
        PreLoop = new short[2 * LoopFadeFrames];
        Array.Copy(runIn, runIn.Length - 2 * LoopFadeFrames, PreLoop, 0, 2 * LoopFadeFrames);
        PreLoopMatches = true;
      }
      else if (LoopStart >= LoopFadeFrames && Frames > 2 * LoopFadeFrames)
      {
        PreLoop = new short[2 * LoopFadeFrames];
        Array.Copy(Pcm, (LoopStart - LoopFadeFrames) * 2, PreLoop, 0, 2 * LoopFadeFrames);
      }
    }

    /// <summary>Frames of the fade at a loop (10 ms).</summary>
    public const int LoopFadeFrames = 480;
    /// <summary>
    /// The frames before the loop target (stereo, <see cref="LoopFadeFrames"/>): in the track's last frames the voice
    /// fades into them, so that the loop joins as encoded (from the start) or without a hard edge (from a later point).
    /// </summary>
    public short[] PreLoop { get; }
    /// <summary>Whether <see cref="PreLoop"/> is the same sound as the track's end (the run-in): then the fade is linear.</summary>
    public bool PreLoopMatches { get; }

    public short[] Pcm { get; }
    public long Frames { get; }
    public long LoopStart { get; }
    public bool Loops => LoopStart >= 0;
    public long Bytes => Pcm.LongLength * 2;
  }

  /// <summary>How a change of section asked for by hand is timed.</summary>
  public enum MusicSwitchTiming { NextBar, NextBeat, Now }

  /// <summary>The speakers the music is mixed for.</summary>
  public enum MusicOutput { Stereo, Surround51, Surround71 }

  /// <summary>How a stem sits in the mix: level, left/right and front/back.</summary>
  public struct MusicStemMix
  {
    /// <summary>Linear gain (its bus volumes, the fader, mute and solo already in it).</summary>
    public float Gain;
    /// <summary>-1 left .. 0 centre .. 1 right (a balance: a stereo stem keeps its own width).</summary>
    public float Pan;
    /// <summary>0 front .. 1 back (5.1 and 7.1 only; 7.1 has the sides at 0.5).</summary>
    public float Depth;
    /// <summary>Not heard (muted, or another stem is soloed); its level is still measured.</summary>
    public bool Muted;
  }

  /// <summary>What plays on a stem: the clip, where in it, how long it is, since when it plays.</summary>
  public readonly struct MusicVoiceInfo
  {
    public MusicVoiceInfo(MusicClip clip, double seconds, double length, bool loops, double started, bool fading)
    {
      Clip = clip; Seconds = seconds; Length = length; Loops = loops; Started = started; Fading = fading;
    }
    public MusicClip Clip { get; }
    /// <summary>Where in the clip (seconds).</summary>
    public double Seconds { get; }
    public double Length { get; }
    public bool Loops { get; }
    /// <summary>When it started, in seconds after the section started (negative: before).</summary>
    public double Started { get; }
    public bool Fading { get; }
  }

  /// <summary>What can be heard at one moment (for the view): section, position, clips and levels.</summary>
  public sealed class MusicMoment
  {
    public MusicSection Section { get; init; }
    /// <summary>Seconds since the section started.</summary>
    public double Seconds { get; init; }
    public MusicSection Next { get; init; }
    /// <summary>Seconds until <see cref="Next"/> starts.</summary>
    public double NextIn { get; init; }
    public List<MusicVoiceInfo> Voices { get; init; } = new List<MusicVoiceInfo>();
    /// <summary>Peak per stem (left, right; linear 0..1 of full scale, after its gain and pan).</summary>
    public Dictionary<uint, (float left, float right)> Stems { get; init; } = new Dictionary<uint, (float, float)>();
    /// <summary>Peak per output channel (after the master and the limit).</summary>
    public float[] Master { get; init; } = Array.Empty<float>();
  }

  /// <summary>Mixes the clips of the playing section into one stream (read by the audio device's thread).</summary>
  public sealed class MusicMixer : IPcmStream
  {
    public const int Rate = 48000;
    private const int FadeFrames = 480;   // 10 ms, so that a clip that is cut off does not click

    private sealed class Voice
    {
      public MusicClip Clip;
      public MusicClipAudio Audio;
      public long Start;       // mixer frame it started at
      public long Pos;         // frame in the clip
      public bool Done;
      public long FadeLeft = -1;   // frames of the fade-out left, -1 = not fading
      public bool IsHit;           // played by hand on top: not cut by a change of section
      public long FadeIn;          // frames of a fade-in left (after a jump into the middle of a clip)
    }

    private sealed class LevelBlock
    {
      public long Start, End;
      public Dictionary<uint, (float, float)> Stems;
      public float[] Master;
    }

    private readonly object _gate = new object();
    private readonly Func<MusicClip, MusicClipAudio> _audio;
    private readonly List<Voice> _voices = new List<Voice>();
    private readonly List<(long frame, MusicSection section)> _sectionQueue = new List<(long, MusicSection)>();
    private readonly List<(long frame, Voice voice, MusicClip next)> _clipQueue = new List<(long, Voice, MusicClip)>();
    private readonly List<(long frame, MusicSection section)> _history = new List<(long, MusicSection)>();
    private readonly LinkedList<LevelBlock> _levels = new LinkedList<LevelBlock>();
    private readonly int _channels;
    private long _now;
    private MusicSection _section;
    private long _sectionStart;
    private float[] _mix = Array.Empty<float>();
    private Dictionary<uint, (float, float)> _blockStems = new Dictionary<uint, (float, float)>();
    private volatile Dictionary<uint, MusicStemMix> _stemMix = new Dictionary<uint, MusicStemMix>();
    private volatile bool _followSections = true;
    private volatile float _master = 1f;
    private volatile float _headroom = 0.5f;

    /// <param name="audio">The decoded audio of a clip, or null; called on the device's thread, so decode the clips
    /// first (<see cref="ClipsFor"/>) and hand out only decoded ones.</param>
    public MusicMixer(Func<MusicClip, MusicClipAudio> audio, MusicOutput output = MusicOutput.Stereo)
    {
      _audio = audio;
      Output = output;
      _channels = output switch { MusicOutput.Surround51 => 6, MusicOutput.Surround71 => 8, _ => 2 };
    }

    public MusicOutput Output { get; }
    public int Channels => _channels;
    /// <summary>The speakers of the channels (WAVE_FORMAT_EXTENSIBLE), 0 for stereo.</summary>
    public int ChannelMask => Output switch
    {
      MusicOutput.Surround51 => Speakers.FrontLeft | Speakers.FrontRight | Speakers.FrontCenter | Speakers.LowFrequency | Speakers.BackLeft | Speakers.BackRight,
      MusicOutput.Surround71 => Speakers.FrontLeft | Speakers.FrontRight | Speakers.FrontCenter | Speakers.LowFrequency | Speakers.BackLeft | Speakers.BackRight |
                                Speakers.SideLeft | Speakers.SideRight,
      _ => 0,
    };
    /// <summary>Short names of the output channels, in order.</summary>
    public string[] ChannelNames => Output switch
    {
      MusicOutput.Surround51 => new[] { "L", "R", "C", "LFE", "Ls", "Rs" },
      MusicOutput.Surround71 => new[] { "L", "R", "C", "LFE", "Lb", "Rb", "Ls", "Rs" },
      _ => new[] { "L", "R" },
    };
    public int SampleRate => Rate;
    /// <summary>Endless (a day).</summary>
    public long Frames => (long)Rate * 86400;
    public void Seek(long frame) { }

    /// <summary>The level of the whole mix (linear, default 1 = 0 dB).</summary>
    public float Master { get => _master; set => _master = Math.Clamp(value, 0f, 4f); }

    /// <summary>
    /// The gain every stem gets before it is mixed (linear, default 0.5 = -6 dB): the stems are mastered close to full
    /// scale each, so their sum would go over.
    /// </summary>
    public float StemHeadroom { get => _headroom; set => _headroom = Math.Clamp(value, 0f, 1f); }

    /// <summary>Whether a section goes on with its follow section by itself (as in the game); else it keeps playing.</summary>
    public bool FollowSections { get => _followSections; set => _followSections = value; }

    /// <summary>Each stem's place in the mix; stems not in it play at full level in the middle, in front.</summary>
    public void SetStemMix(Dictionary<uint, MusicStemMix> mix) => _stemMix = mix ?? new Dictionary<uint, MusicStemMix>();

    /// <summary>How far the mixer has rendered (frames).</summary>
    public long RenderedFrames { get { lock (_gate) return _now; } }

    /// <summary>
    /// What is heard at mixer frame <paramref name="audible"/> (the device plays what was rendered a little earlier):
    /// the section then, the clips (as rendered now, shifted back by the difference) and the levels of that moment.
    /// </summary>
    public MusicMoment Moment(long audible)
    {
      lock (_gate)
      {
        if (audible > _now || audible < 0) audible = _now;
        long lag = _now - audible;
        MusicSection section = null;
        long start = 0;
        foreach (var (frame, s) in _history)
          if (frame <= audible) { section = s; start = frame; }
        MusicSection next = null;
        double nextIn = 0;
        var upcoming = _history.Where(h => h.frame > audible).Select(h => (h.frame, h.section))
          .Concat(_sectionQueue).OrderBy(q => q.frame).FirstOrDefault();
        if (upcoming.section != null)
        {
          next = upcoming.section;
          nextIn = (double)(upcoming.frame - audible) / Rate;
        }
        var voices = new List<MusicVoiceInfo>();
        foreach (var v in _voices)
        {
          if (v.Done || v.Start > audible) continue;
          long pos = v.Pos - lag;
          if (pos < 0)
          {
            if (!v.Audio.Loops || v.Audio.LoopStart >= v.Audio.Frames) continue;
            long loop = v.Audio.Frames - v.Audio.LoopStart;
            pos = v.Audio.LoopStart + ((pos - v.Audio.LoopStart) % loop + loop) % loop;
          }
          voices.Add(new MusicVoiceInfo(v.Clip, (double)pos / Rate, (double)v.Audio.Frames / Rate, v.Audio.Loops,
                                        (double)(v.Start - start) / Rate, v.FadeLeft >= 0));
        }
        LevelBlock block = null;
        foreach (var b in _levels)
          if (b.Start <= audible && audible < b.End) { block = b; break; }
        if (block == null && _levels.Last != null && audible >= _levels.Last.Value.End - 1) block = _levels.Last.Value;
        return new MusicMoment
        {
          Section = section, Seconds = section == null ? 0 : (double)(audible - start) / Rate, Next = next, NextIn = nextIn,
          Voices = voices, Stems = block?.Stems ?? new Dictionary<uint, (float, float)>(), Master = block?.Master ?? new float[_channels],
        };
      }
    }

    /// <summary>Stops everything (the next Read is silence).</summary>
    // the clips that have started since the last Reset (what the story events' conditions ask about)
    private readonly HashSet<MusicClip> _played = new HashSet<MusicClip>();

    /// <summary>Whether <paramref name="clip"/> has started since playing began (the story events ask this).</summary>
    public bool HasPlayed(MusicClip clip)
    {
      lock (_gate) return _played.Contains(clip);
    }

    public void Reset()
    {
      lock (_gate)
      {
        _voices.Clear();
        _played.Clear();
        _sectionQueue.Clear();
        _clipQueue.Clear();
        _history.Clear();
        _levels.Clear();
        _section = null;
        _now = 0;
      }
    }

    /// <summary>
    /// The clips <paramref name="section"/> can reach by following (its layers, their next clips, the follow sections
    /// up to <paramref name="maxSections"/>), for decoding before the change.
    /// </summary>
    public static List<MusicClip> ClipsFor(MusicSection section, int maxSections = 64)
    {
      var clips = new List<MusicClip>();
      var seenClips = new HashSet<MusicClip>();
      var seenSections = new HashSet<MusicSection>();
      var s = section;
      while (s != null && seenSections.Count < maxSections && seenSections.Add(s))
      {
        foreach (var layer in s.Layers)
          for (var c = layer; c != null && seenClips.Add(c); c = c.Next)
            if (c.HasTrack) clips.Add(c);
        s = s.Follow;
      }
      return clips;
    }

    /// <summary>
    /// Changes to <paramref name="section"/>: now if nothing plays, else at the next bar or beat of the playing section
    /// (<paramref name="timing"/>). Decode its clips first (<see cref="ClipsFor"/>).
    /// </summary>
    public void Change(MusicSection section, MusicSwitchTiming timing)
    {
      if (section == null) return;
      lock (_gate)
      {
        long at = _now;
        if (_section != null && timing != MusicSwitchTiming.Now && _voices.Any(v => !v.Done))
        {
          double unit = timing == MusicSwitchTiming.NextBeat ? _section.SecondsPerBeat : _section.SecondsPerBar;
          long step = Math.Max(1, (long)Math.Round(unit * Rate));
          long since = _now - _sectionStart;
          at = _sectionStart + (since + step - 1) / step * step;
        }
        // a change by hand replaces the follow that was waiting
        _sectionQueue.Clear();
        _sectionQueue.Add((at, section));
      }
    }

    /// <summary>
    /// Changes to <paramref name="section"/> on a grid of the playing section: at bar <paramref name="at"/> (1-based) of
    /// every <paramref name="cycle"/> bars counted from its start (a story action's sync). Now if nothing plays.
    /// </summary>
    public void ChangeOnGrid(MusicSection section, int cycle, int at)
    {
      if (section == null) return;
      lock (_gate)
      {
        long when = _now;
        if (_section != null && cycle > 0 && _voices.Any(v => !v.Done))
        {
          long bar = Math.Max(1, (long)Math.Round(_section.SecondsPerBar * Rate));
          long since = Math.Max(0, _now - _sectionStart);
          long k = (since + bar - 1) / bar;
          int target = Math.Clamp(at, 1, cycle) - 1;
          while (k % cycle != target) k++;
          when = _sectionStart + k * bar;
        }
        _sectionQueue.Clear();
        _sectionQueue.Add((when, section));
      }
    }

    /// <summary>The playing section's length up to its follow (seconds), or 0 when it loops without one.</summary>
    public double SectionLength
    {
      get { lock (_gate) return _section?.Follow != null && _followSections ? _section.FollowBeats * _section.SecondsPerBeat : 0; }
    }

    /// <summary>
    /// Jumps to <paramref name="seconds"/> after the start of the playing section: every layer plays from where it would
    /// be then (its loops and the clips that follow on its stem counted), a clip that would have ended is silent, and the
    /// follow section comes when it would. The clips that play now fade out, the new ones fade in (10 ms).
    /// </summary>
    public void Jump(double seconds)
    {
      lock (_gate)
      {
        var section = _section;
        if (section == null) return;
        double length = _followSections && section.Follow != null ? section.FollowBeats * section.SecondsPerBeat : double.MaxValue;
        long t = (long)(Math.Clamp(seconds, 0, Math.Max(0, length - 0.05)) * Rate);
        foreach (var v in _voices)
          if (!v.Done && !v.IsHit && v.FadeLeft < 0) v.FadeLeft = FadeFrames;
        _sectionStart = _now - t;
        for (int i = _history.Count - 1; i >= 0; i--)
          if (_history[i].section == section) { _history.RemoveAt(i); break; }
        _history.Add((_sectionStart, section));
        _clipQueue.Clear();
        _sectionQueue.Clear();
        foreach (var layer in section.Layers)
        {
          if (!layer.HasTrack) continue;
          // the clip on this stem at that time, and since when it plays
          var clip = layer;
          long start = 0;
          var seen = new HashSet<MusicClip>();
          while (clip.Next != null && seen.Add(clip))
          {
            long next = start + BeatsToFrames(clip.NextBeats);
            if (next > t) break;
            start = next;
            clip = clip.Next;
          }
          var audio = _audio(clip);
          if (audio == null || audio.Frames == 0) continue;
          long into = t - start, pos;
          if (into < audio.Frames) pos = into;
          else if (audio.Loops) pos = audio.LoopStart + (into - audio.Frames) % Math.Max(1, audio.Frames - audio.LoopStart);
          else continue;
          var voice = new Voice { Clip = clip, Audio = audio, Start = _now - into, Pos = pos, FadeIn = FadeFrames };
          _played.Add(clip);
          _voices.Add(voice);
          if (clip.Next != null) _clipQueue.Add((_sectionStart + start + BeatsToFrames(clip.NextBeats), voice, clip.Next));
        }
        if (_followSections && section.Follow != null)
          _sectionQueue.Add((_sectionStart + BeatsToFrames(section.FollowBeats), section.Follow));
      }
    }

    /// <summary>Plays a clip once on top, at the next beat (a hit).</summary>
    public void Hit(MusicClip clip)
    {
      var audio = clip == null ? null : _audio(clip);
      if (audio == null) return;
      lock (_gate)
      {
        long at = _now;
        if (_section != null)
        {
          long step = Math.Max(1, (long)Math.Round(_section.SecondsPerBeat * Rate));
          at = _sectionStart + (_now - _sectionStart + step - 1) / step * step;
        }
        _voices.Add(new Voice { Clip = clip, Audio = new MusicClipAudio(audio.Pcm, -1), Start = at, IsHit = true });
      }
    }

    // ── the device's thread ─────────────────────────────────────────────

    public int Read(Span<short> buffer, int frames)
    {
      lock (_gate)
      {
        int ch = _channels;
        if (_mix.Length < frames * ch) _mix = new float[frames * ch];
        Array.Clear(_mix, 0, frames * ch);
        _blockStems = new Dictionary<uint, (float, float)>();
        var mix = _stemMix;
        long blockStart = _now;
        int done = 0;
        while (done < frames)
        {
          // what is due now happens first (a section asked for 'now' starts on this very frame)
          RunEvents();
          // render up to the next scheduled change
          long end = _now + (frames - done);
          long next = NextEventFrame();
          if (next > _now && next < end) end = next;
          int n = (int)(end - _now);
          if (n > 0)
          {
            Render(done, n, mix);
            done += n;
            _now += n;
          }
          RunEvents();
        }
        // What still goes over after the stems' headroom: a soft limit above 85 % instead of hard clipping.
        float master = _master;
        const float Knee = 0.85f * 32767f, Room = 32767f - Knee;
        var peaks = new float[ch];
        for (int i = 0; i < frames * ch; i++)
        {
          float v = _mix[i] * master;
          float a = Math.Abs(v);
          if (a > Knee) v = Math.Sign(v) * (Knee + Room * MathF.Tanh((a - Knee) / Room));
          short s = (short)Math.Clamp(v, -32768f, 32767f);
          buffer[i] = s;
          float p = Math.Abs(s) / 32768f;
          if (p > peaks[i % ch]) peaks[i % ch] = p;
        }
        _voices.RemoveAll(v => v.Done);
        _levels.AddLast(new LevelBlock { Start = blockStart, End = _now, Stems = _blockStems, Master = peaks });
        while (_levels.Count > 64) _levels.RemoveFirst();
        while (_history.Count > 64) _history.RemoveAt(0);
        return frames;
      }
    }

    private long NextEventFrame()
    {
      long next = long.MaxValue;
      foreach (var q in _sectionQueue) next = Math.Min(next, q.frame);
      foreach (var q in _clipQueue) next = Math.Min(next, q.frame);
      return next;
    }

    private void RunEvents()
    {
      for (int i = 0; i < _clipQueue.Count; i++)
      {
        var (frame, voice, clip) = _clipQueue[i];
        if (frame > _now) continue;
        _clipQueue.RemoveAt(i--);
        if (voice.Done || voice.FadeLeft >= 0) continue;
        var audio = _audio(clip);
        if (audio == null) continue;
        voice.Clip = clip;
        _played.Add(clip);
        voice.Audio = audio;
        voice.Start = _now;
        voice.Pos = 0;
        if (clip.Next != null) _clipQueue.Add((_now + BeatsToFrames(clip.NextBeats), voice, clip.Next));
      }
      for (int i = 0; i < _sectionQueue.Count; i++)
      {
        var (frame, section) = _sectionQueue[i];
        if (frame > _now) continue;
        _sectionQueue.RemoveAt(i--);
        StartSection(section);
      }
    }

    private long BeatsToFrames(float beats)
    {
      double spb = _section?.SecondsPerBeat ?? 0.5;
      return Math.Max(1, (long)Math.Round(beats * spb * Rate));
    }

    private void StartSection(MusicSection section)
    {
      _section = section;
      _sectionStart = _now;
      _history.Add((_now, section));
      _clipQueue.Clear();
      var keep = new HashSet<Voice>();
      foreach (var clip in section.Layers)
      {
        if (!clip.HasTrack) continue;
        // the same track on the same stem goes on
        var voice = _voices.FirstOrDefault(v => !v.Done && v.FadeLeft < 0 && !keep.Contains(v) && v.Clip.Stem == clip.Stem &&
                                                v.Clip.Container == clip.Container && v.Clip.StreamId == clip.StreamId);
        if (voice != null)
        {
          voice.Clip = clip;
          _played.Add(clip);
        }
        else
        {
          var audio = _audio(clip);
          if (audio == null) continue;
          voice = new Voice { Clip = clip, Audio = audio, Start = _now };
          _played.Add(clip);
          _voices.Add(voice);
        }
        keep.Add(voice);
        if (clip.Next != null) _clipQueue.Add((_now + BeatsToFrames(clip.NextBeats), voice, clip.Next));
      }
      foreach (var v in _voices)
        if (!keep.Contains(v) && !v.Done && v.FadeLeft < 0 && !v.IsHit) v.FadeLeft = FadeFrames;
      if (_followSections && section.Follow != null)
        _sectionQueue.Add((_now + BeatsToFrames(section.FollowBeats), section.Follow));
    }

    /// <summary>
    /// Where the left and right channel of a stem go: a balance for left/right (each side keeps its own channel), then
    /// front and back (5.1: front pair to back pair; 7.1: front, sides at 0.5, back) with equal power. Centre and LFE
    /// get nothing: the stems are stereo mixes.
    /// </summary>
    private void Gains(MusicStemMix m, float[] left, float[] right)
    {
      Array.Clear(left, 0, left.Length);
      Array.Clear(right, 0, right.Length);
      float pan = Math.Clamp(m.Pan, -1f, 1f);
      float gl = m.Gain * (pan > 0 ? 1 - pan : 1), gr = m.Gain * (pan < 0 ? 1 + pan : 1);
      if (_channels == 2)
      {
        left[0] = gl;
        right[1] = gr;
        return;
      }
      float d = Math.Clamp(m.Depth, 0f, 1f);
      if (_channels == 6)
      {
        float front = MathF.Cos(d * MathF.PI / 2), back = MathF.Sin(d * MathF.PI / 2);
        left[0] = gl * front; left[4] = gl * back;
        right[1] = gr * front; right[5] = gr * back;
        return;
      }
      // 7.1: L R C LFE Lb Rb Ls Rs
      if (d <= 0.5f)
      {
        float t = d * 2, a = MathF.Cos(t * MathF.PI / 2), b = MathF.Sin(t * MathF.PI / 2);
        left[0] = gl * a; left[6] = gl * b;
        right[1] = gr * a; right[7] = gr * b;
      }
      else
      {
        float t = (d - 0.5f) * 2, a = MathF.Cos(t * MathF.PI / 2), b = MathF.Sin(t * MathF.PI / 2);
        left[6] = gl * a; left[4] = gl * b;
        right[7] = gr * a; right[5] = gr * b;
      }
    }

    private void Render(int offset, int n, Dictionary<uint, MusicStemMix> mixes)
    {
      int ch = _channels;
      var gl = new float[ch];
      var gr = new float[ch];
      var defaultMix = new MusicStemMix { Gain = 1f };
      float head = _headroom;
      foreach (var v in _voices)
      {
        if (v.Done) continue;
        uint key = v.Clip.Stem?.Key ?? 0;
        var m = v.Clip.Stem != null && mixes.TryGetValue(key, out var found) ? found : defaultMix;
        m.Gain *= head;
        // a muted stem is not heard, but its meter goes on (the view shows it grey)
        var heard = m;
        if (m.Muted) heard.Gain = 0f;
        Gains(heard, gl, gr);
        float pan = Math.Clamp(m.Pan, -1f, 1f);
        float ml = m.Gain * (pan > 0 ? 1 - pan : 1), mr = m.Gain * (pan < 0 ? 1 + pan : 1);
        int i = 0;
        // a hit waits for its beat
        if (v.Start > _now)
        {
          long wait = v.Start - _now;
          if (wait >= n) continue;
          i = (int)wait;
        }
        var pcm = v.Audio.Pcm;
        long frames = v.Audio.Frames;
        float peakL = 0, peakR = 0;
        for (; i < n; i++)
        {
          if (v.Pos >= frames)
          {
            if (v.Audio.Loops) v.Pos = v.Audio.LoopStart;
            else { v.Done = true; break; }
          }
          float f = 1f;
          if (v.FadeIn > 0)
          {
            f = 1f - (float)v.FadeIn / FadeFrames;
            v.FadeIn--;
          }
          if (v.FadeLeft >= 0)
          {
            if (v.FadeLeft == 0) { v.Done = true; break; }
            f = (float)v.FadeLeft / FadeFrames;
            v.FadeLeft--;
          }
          long src = v.Pos * 2;
          float l = pcm[src] * f, r = pcm[src + 1] * f;
          // the track's last frames before a loop: fade into what comes before the loop target
          var pre = v.Audio.PreLoop;
          if (pre != null && v.Audio.Loops && v.Pos >= frames - MusicClipAudio.LoopFadeFrames)
          {
            long j = v.Pos - (frames - MusicClipAudio.LoopFadeFrames);
            float a = (j + 0.5f) / MusicClipAudio.LoopFadeFrames, keep, take;
            if (v.Audio.PreLoopMatches) { keep = 1 - a; take = a; }
            else { keep = MathF.Cos(a * MathF.PI / 2); take = MathF.Sin(a * MathF.PI / 2); }
            l = (pcm[src] * keep + pre[2 * j] * take) * f;
            r = (pcm[src + 1] * keep + pre[2 * j + 1] * take) * f;
          }
          int k = (offset + i) * ch;
          for (int c = 0; c < ch; c++)
          {
            float g1 = gl[c], g2 = gr[c];
            if (g1 != 0 || g2 != 0) _mix[k + c] += l * g1 + r * g2;
          }
          float al = Math.Abs(l * ml), ar = Math.Abs(r * mr);
          if (al > peakL) peakL = al;
          if (ar > peakR) peakR = ar;
          v.Pos++;
        }
        // the stem's level: after its fader and pan, before the master
        if (v.Clip.Stem != null)
        {
          _blockStems.TryGetValue(key, out var old);
          _blockStems[key] = (Math.Max(old.Item1, peakL / 32768f), Math.Max(old.Item2, peakR / 32768f));
        }
      }
    }
  }
}

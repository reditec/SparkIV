/**********************************************************************\

 RageLib - SparkIV
 Multichannel playback of mono channels that belong together: the channel
 a name stands for (FRONT_L, REAR_R, LOW_END ...), several mono streams read
 as one interleaved stream, and a stereo downmix of it.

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
using System.Linq;

namespace RageLib.Audio.Playback
{
  /// <summary>
  /// Speakers as the bits of a WAVE_FORMAT_EXTENSIBLE channel mask. Interleaved channels go in the order of their
  /// bits (front left, front right, centre, LFE, back left, back right, side left, side right).
  /// </summary>
  public static class Speakers
  {
    public const int FrontLeft = 0x1, FrontRight = 0x2, FrontCenter = 0x4, LowFrequency = 0x8,
                     BackLeft = 0x10, BackRight = 0x20, SideLeft = 0x200, SideRight = 0x400;

    // Name endings, longest first: "_FRONT_L" must win over "_L".
    private static readonly (string suffix, int speaker)[] Suffixes =
    {
      ("_front_left", FrontLeft), ("_front_right", FrontRight), ("_front_l", FrontLeft), ("_front_r", FrontRight),
      ("_rear_left", BackLeft), ("_rear_right", BackRight), ("_rear_l", BackLeft), ("_rear_r", BackRight),
      ("_back_left", BackLeft), ("_back_right", BackRight), ("_back_l", BackLeft), ("_back_r", BackRight),
      ("_surround_left", BackLeft), ("_surround_right", BackRight), ("_surround_l", BackLeft), ("_surround_r", BackRight),
      ("_side_left", SideLeft), ("_side_right", SideRight), ("_side_l", SideLeft), ("_side_r", SideRight),
      ("_low_end", LowFrequency), ("_lowend", LowFrequency), ("_lfe", LowFrequency), ("_sub", LowFrequency),
      ("_centre", FrontCenter), ("_center", FrontCenter),
      ("_left", FrontLeft), ("_right", FrontRight),
      ("_fl", FrontLeft), ("_fr", FrontRight), ("_ls", BackLeft), ("_rs", BackRight), ("_rl", BackLeft), ("_rr", BackRight),
      ("_l", FrontLeft), ("_r", FrontRight), ("_c", FrontCenter),
    };

    /// <summary>The speaker a channel's name ends with (0 if none) and the name without that ending.</summary>
    public static int FromName(string name, out string baseName)
    {
      baseName = name ?? "";
      if (string.IsNullOrEmpty(name)) return 0;
      foreach (var (suffix, speaker) in Suffixes)
      {
        if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
          baseName = name.Substring(0, name.Length - suffix.Length);
          return speaker;
        }
      }
      return 0;
    }

    public static string Name(int speaker) => speaker switch
    {
      FrontLeft => "Front left",
      FrontRight => "Front right",
      FrontCenter => "Centre",
      LowFrequency => "LFE (bass)",
      BackLeft => "Rear left",
      BackRight => "Rear right",
      SideLeft => "Side left",
      SideRight => "Side right",
      _ => "Mono",
    };

    /// <summary>"Stereo", "LCR", "Quad", "4.1", "5.1" ... for a set of speakers.</summary>
    public static string LayoutName(int mask)
    {
      bool lfe = (mask & LowFrequency) != 0;
      int main = System.Numerics.BitOperations.PopCount((uint)(mask & ~LowFrequency));
      int fronts = mask & (FrontLeft | FrontRight | FrontCenter);
      if (!lfe && main == 2 && fronts == (FrontLeft | FrontRight)) return "Stereo";
      if (!lfe && main == 3 && fronts == (FrontLeft | FrontRight | FrontCenter)) return "LCR";
      if (!lfe && main == 4 && (mask & (BackLeft | BackRight)) == (BackLeft | BackRight)) return "Quad";
      return main + "." + (lfe ? "1" : "0");
    }
  }

  /// <summary>Mono streams of the same length and rate read as one interleaved stream.</summary>
  public sealed class InterleavedPcmStream : IPcmStream
  {
    private readonly IPcmStream[] _sources;
    private short[] _scratch = Array.Empty<short>();

    public InterleavedPcmStream(IReadOnlyList<IPcmStream> sources)
    {
      if (sources == null || sources.Count == 0 || sources.Any(s => s == null || s.Channels != 1))
      {
        throw new ArgumentException("Every channel must be a mono stream.", nameof(sources));
      }
      _sources = sources.ToArray();
      SampleRate = _sources[0].SampleRate;
      Frames = _sources.Min(s => s.Frames);
    }

    public int Channels => _sources.Length;
    public int SampleRate { get; }
    public long Frames { get; }

    public void Seek(long frame)
    {
      foreach (var s in _sources) s.Seek(Math.Clamp(frame, 0, Frames));
    }

    public int Read(Span<short> buffer, int frames)
    {
      if (_scratch.Length < frames) _scratch = new short[frames];
      int n = frames;
      for (int c = 0; c < _sources.Length; c++)
      {
        // Each channel decodes on its own; a short read (the end) shortens the frame for all.
        int got = 0;
        while (got < n)
        {
          int r = _sources[c].Read(_scratch.AsSpan(got, n - got), n - got);
          if (r <= 0) break;
          got += r;
        }
        if (got < n)
        {
          n = got;
        }
        for (int f = 0; f < n; f++) buffer[f * _sources.Length + c] = _scratch[f];
      }
      return n;
    }
  }

  /// <summary>
  /// A multichannel stream mixed down to stereo: the centre (and LFE) to both sides, each rear or side channel to its
  /// side, all at -3 dB; normalized so full scale on every channel can't clip (the way GTA IV's 5.0 tracks are mixed).
  /// </summary>
  public sealed class StereoDownmixPcmStream : IPcmStream
  {
    private const float MinusThreeDb = 0.70710678f;
    private readonly IPcmStream _source;
    private readonly float[] _left, _right;
    private short[] _scratch = Array.Empty<short>();

    public StereoDownmixPcmStream(IPcmStream source, IReadOnlyList<int> speakers)
    {
      _source = source;
      int n = source.Channels;
      _left = new float[n];
      _right = new float[n];
      float extra = 0f;
      if (speakers.Contains(Speakers.FrontCenter)) extra += MinusThreeDb;
      if (speakers.Contains(Speakers.LowFrequency)) extra += MinusThreeDb;
      if (speakers.Contains(Speakers.BackLeft)) extra += MinusThreeDb;
      if (speakers.Contains(Speakers.SideLeft)) extra += MinusThreeDb;
      float gain = 1f / (1f + extra);
      for (int i = 0; i < n; i++)
      {
        switch (i < speakers.Count ? speakers[i] : 0)
        {
          case Speakers.FrontLeft: _left[i] = gain; break;
          case Speakers.FrontRight: _right[i] = gain; break;
          case Speakers.FrontCenter:
          case Speakers.LowFrequency: _left[i] = _right[i] = gain * MinusThreeDb; break;
          case Speakers.BackLeft:
          case Speakers.SideLeft: _left[i] = gain * MinusThreeDb; break;
          case Speakers.BackRight:
          case Speakers.SideRight: _right[i] = gain * MinusThreeDb; break;
          default: _left[i] = _right[i] = gain * MinusThreeDb; break;
        }
      }
    }

    public int Channels => 2;
    public int SampleRate => _source.SampleRate;
    public long Frames => _source.Frames;
    public void Seek(long frame) => _source.Seek(frame);

    public int Read(Span<short> buffer, int frames)
    {
      int n = _source.Channels;
      if (_scratch.Length < frames * n) _scratch = new short[frames * n];
      int got = _source.Read(_scratch.AsSpan(0, frames * n), frames);
      for (int f = 0; f < got; f++)
      {
        float l = 0f, r = 0f;
        for (int c = 0; c < n; c++)
        {
          float v = _scratch[f * n + c];
          l += v * _left[c];
          r += v * _right[c];
        }
        buffer[f * 2] = (short)Math.Clamp(l, short.MinValue, short.MaxValue);
        buffer[f * 2 + 1] = (short)Math.Clamp(r, short.MinValue, short.MaxValue);
      }
      return got;
    }
  }
}

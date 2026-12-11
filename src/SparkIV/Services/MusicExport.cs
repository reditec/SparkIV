/**********************************************************************\

 SparkIV
 Copyright (C) 2026  reditec

 GTA VI's interactive music written out (the exports of the .rel and .awc viewers, also on the command line): the
 scores as text, and the sections of a score bank rendered to WAV as the player plays them.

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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RageLib.Audio.Playback;
using RageLib.GtaVI.Audio;

namespace SparkIV.WinUI.Services
{
  internal static class MusicExport
  {
    /// <summary>A section is rendered up to this long (its follow chain, or its longest clip twice).</summary>
    public const double MaxSeconds = 120;

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// The scores as text: stems as a tree, then each section with its events, tempo, the clips that start together
    /// (stem: bank / track id) and what follows. <paramref name="bank"/>: only the sections of that bank.
    /// </summary>
    public static string Text(MusicData music, MusicScore? only = null, string? bank = null, MusicStory? story = null)
    {
      string text = TextOfSections(music, only, bank);
      if (story == null) return text;
      // the steps the mission scripts trigger (the story pack's music chunk), with their choices
      var sb = new StringBuilder(text);
      var scores = only != null ? new[] { only } : music.Scores;
      var sections = new HashSet<MusicSection>(scores.SelectMany(s => s.Sections));
      var events = story.Events.Where(e => e.Sections.Any(sections.Contains) && (bank == null || e.Bank == bank))
                               .OrderBy(e => e.Bank, StringComparer.Ordinal).ThenBy(e => e.Sections.Min(s => s.Number)).ToList();
      sb.Append("\n== steps the mission scripts trigger (").Append(events.Count).Append("; the key is what the script passes)\n");
      foreach (var e in events)
      {
        sb.Append("  0x").Append(e.Key.ToString("X8")).Append(" [").Append(e.Bank).Append("]\n");
        foreach (var line in MusicStory.Describe(e)) sb.Append("      ").Append(line).Append('\n');
      }
      return sb.ToString();
    }

    private static string TextOfSections(MusicData music, MusicScore? only, string? bank)
    {
      var sb = new StringBuilder();
      sb.Append("# GTA VI interactive music: ").Append(music.Scores.Count).Append(" scores, ").Append(music.EventCount.ToString("N0", CultureInfo.InvariantCulture))
        .Append(" event names (").Append(music.EventsMatched.ToString("N0", CultureInfo.InvariantCulture)).Append(" with their section)\n");
      sb.Append("# A section starts its layers together; \"then X after N beats\" is its follow (FA_ = follow action).\n");
      foreach (var score in only != null ? new[] { only } : music.Scores)
      {
        sb.Append("\n== ").Append(score.Name).Append("   (").Append(score.Events.Count).Append(" events, ").Append(score.Stems.Count).Append(" stems)\n");
        sb.Append("banks: ").Append(string.Join(", ", score.Banks)).Append('\n');
        sb.Append("stems:\n");
        foreach (var stem in score.Stems)
          sb.Append("  ").Append(new string(' ', 2 * stem.Depth)).Append(stem.Name)
            .Append(stem.VolumeDb != 0 ? "  (" + stem.VolumeDb.ToString("+0.#;-0.#", CultureInfo.InvariantCulture) + " dB)" : "").Append('\n');
        sb.Append("sections:\n");
        foreach (var s in score.Sections.Where(s => bank == null || s.Bank == bank).OrderBy(s => s.Bank, StringComparer.Ordinal).ThenBy(s => s.Number))
        {
          sb.Append("  #").Append(s.Number).Append(' ').Append(s.Title).Append("   [").Append(s.Bank).Append("]   ")
            .Append(N(s.Tempo)).Append(" BPM ").Append(s.BeatsPerBar).Append("/4\n");
          if (s.Events.Count > 1) sb.Append("      events: ").Append(string.Join(", ", s.Events)).Append('\n');
          foreach (var clip in s.Layers.Where(c => c.HasTrack))
          {
            sb.Append("      ").Append(clip.Stem?.Name ?? "?").Append(": ").Append(MusicData.ShortBank(clip.Bank) ?? clip.Container.ToString("X8"))
              .Append(" / 0x").Append(clip.StreamId.ToString("X8"));
            var seen = new HashSet<MusicClip> { clip };
            for (var next = clip.Next; next != null && seen.Add(next); next = next.Next)
              sb.Append(" > 0x").Append(next.StreamId.ToString("X8"));
            sb.Append('\n');
          }
          if (s.Follow != null) sb.Append("      then ").Append(s.Follow.Title).Append(" after ").Append(N(s.FollowBeats)).Append(" beats\n");
        }
      }
      return sb.ToString();
    }

    /// <summary>
    /// Renders <paramref name="section"/> as the player plays it, from its start: its follow chain until it comes back
    /// or ends (then its longest clip once more), at most <see cref="MaxSeconds"/>. Null if no clip could be decoded.
    /// </summary>
    public static short[]? Render(ScoreAudio audio, MusicSection section, float master = 1f)
    {
      var clips = MusicMixer.ClipsFor(section);
      if (clips.Count(c => audio.Load(c) != null) == 0) return null;
      double seconds = 0;
      var seen = new HashSet<MusicSection>();
      var s = section;
      while (s != null && seen.Add(s) && seconds < MaxSeconds)
      {
        if (s.Follow != null)
        {
          seconds += s.FollowBeats * s.SecondsPerBeat;
          s = s.Follow;
          continue;
        }
        double longest = s.Layers.Select(c => audio.Cached(c)?.Frames ?? 0).DefaultIfEmpty(0).Max() / (double)MusicMixer.Rate;
        seconds += Math.Max(longest, 4 * s.SecondsPerBar);
        break;
      }
      seconds = Math.Min(MaxSeconds, Math.Max(seconds, section.SecondsPerBar));
      var mixer = new MusicMixer(audio.Cached) { Master = master };
      mixer.Change(section, MusicSwitchTiming.Now);
      long frames = (long)(seconds * MusicMixer.Rate);
      var pcm = new short[frames * 2];
      for (long at = 0; at < frames;)
      {
        int n = (int)Math.Min(4096, frames - at);
        mixer.Read(pcm.AsSpan((int)(at * 2), n * 2), n);
        at += n;
      }
      // 50 ms fade at the end (the music goes on in the game)
      int fade = Math.Min((int)frames, MusicMixer.Rate / 20);
      for (int i = 0; i < fade; i++)
      {
        long f = frames - fade + i;
        float g = 1f - (float)i / fade;
        pcm[2 * f] = (short)(pcm[2 * f] * g);
        pcm[2 * f + 1] = (short)(pcm[2 * f + 1] * g);
      }
      return pcm;
    }

    /// <summary>
    /// Each section of the bank that an event starts (FA_ steps only where the bank has nothing else), as a WAV named
    /// after its first event, in <paramref name="folder"/>. Returns the number of files.
    /// </summary>
    public static int RenderBank(GameMusic music, MusicBank bank, string folder)
    {
      var sections = bank.Score.Sections.Where(s => s.Bank == bank.Bank).OrderBy(s => s.Number).ToList();
      if (sections.Any(s => !s.IsFollowUp)) sections = sections.Where(s => !s.IsFollowUp).ToList();
      var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      int written = 0, failed = 0;
      foreach (var section in sections)
      {
        var pcm = Render(music.Audio, section);
        if (pcm == null) { failed++; continue; }
        string path = Viewers.ViewerExport.UniquePath(folder, Viewers.ViewerExport.SafeFileName(section.Title), ".wav", used);
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
          AwcWaveExport.WriteWav(stream, new MemoryPcmStream(pcm, 2, MusicMixer.Rate));
        written++;
      }
      if (failed > 0)
        throw new Viewers.ViewerExportIncompleteException(written, failed + " sections had no clip that could be decoded.");
      return written;
    }
  }
}

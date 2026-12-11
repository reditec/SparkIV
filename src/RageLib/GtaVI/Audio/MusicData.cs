/**********************************************************************\

 RageLib
 Copyright (C) 2026  reditec

 GTA VI interactive music: audio.rpf\core.metadata.rpf\config\music_common.dat86.rel, read together with the sounds
 chunk next to it (sounds_common.dat166.rel), which leads to the tracks in sfx\Core.Score.rpf and Core.Score.Stems.rpf.

 What is decoded (all 87 scores with sections; docs/gtavi-interactive-music.md has the evidence):

   References. A field that points to another object holds a u32 index into a name table after the object index:
     u32 n, n x u32 (data offsets), u32 0, u32 0, u32 n, n x (u32 name hash, u32 chunk) - chunk 4 = this music
     chunk, 2 = the sounds, 256 = curves, 64 = dynamic mixer, 1 = game objects.
   Type 95, score: one per composer project. Its objects follow it in data order up to the next score.
   Type 105, stem: u8 type, u32 flags, char[64] name, u24 pad, ref parent stem (+72), f32 volume in dB (+76) ...
     The stems form a bus tree (2BUS > DRUMS > KICKS, KICKS_ALERT ...).
   Type 104, section: +8 its own name hash, +12 f32 tempo (beats per minute), +16 u32 beats per bar, +20 ref follow
     (type 109, or -1), +24 u32 section number, +36 u32 n, n x (ref stem, u32 2 = has a clip / 0, ref clip or -1) =
     the layers that start together; then u32 n, n x ref clip: every clip the section can reach.
   Type 109, follow: +8 f32 beats, +12 u8 1, +16 u32 name hash of a section or clip, +20 u8 (4, 9, 3, 1: not known),
     +24 f32 1.0. "After this many beats go on with that section / clip": the FA_ ("follow action") events are the
     sections such chains go through (8 bars of a playlist each, WANTED_3_A > FA_WANTED_3_B > ... ).
   Type 107, clip: +5 ref sound (a wrapper; the sound after it holds container + track), +21 ref follow (109: the
     next clip on the same stem) or -1, +25 ref stem.
   Type 103, event names: +6 u16 n, n x (char[64] name, u32 section number). These are the names the mission
     scripts trigger (KA_COMPOUND2_SNEAKLO, ..._ALERT, ..._ALLDEAD_A ...); 98 % name a section of their score.

 Not decoded: the actions (types 99-102), what the other 2 % of the event names point to, transitions (106), the
 curves on clips (112), the stem fields after the volume, and when a change of section happens in the game (the
 player here waits for the next bar).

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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace RageLib.GtaVI.Audio
{
  /// <summary>A stem (an instrument layer or a group of them) of a score.</summary>
  public sealed class MusicStem
  {
    public uint Key { get; init; }
    public string Name { get; init; } = "";
    public MusicStem Parent { get; internal set; }
    /// <summary>The stem's own volume in dB (0 for most).</summary>
    public float VolumeDb { get; init; }
    /// <summary>How deep it is in the bus tree (0 = the top bus).</summary>
    public int Depth => Parent == null ? 0 : Parent.Depth + 1;
    /// <summary>The volume of the stem and all buses above it, in dB.</summary>
    public float TotalDb => VolumeDb + (Parent?.TotalDb ?? 0f);
    public override string ToString() => Name;
  }

  /// <summary>One audio track that plays in a section, on a stem.</summary>
  public sealed class MusicClip
  {
    public uint Key { get; init; }
    public MusicStem Stem { get; internal set; }
    /// <summary>The bank: joaat("core.score/&lt;bank&gt;") (or core.score.stems).</summary>
    public uint Container { get; init; }
    /// <summary>The track's full 32-bit hash; the AWC stream id is its low 29 bits.</summary>
    public uint Wave { get; init; }
    public uint StreamId => Wave & 0x1FFFFFFF;
    /// <summary>The bank's name ("core.score/om_mc8_093025_master_owm_om_mc8"), when known.</summary>
    public string Bank { get; internal set; }
    public bool HasTrack => Container != 0;
    /// <summary>The clip that follows on the same stem after <see cref="NextBeats"/> beats, or null.</summary>
    public MusicClip Next { get; internal set; }
    public float NextBeats { get; internal set; }
    internal uint NextRef;
    /// <summary>
    /// The clip's play-state object (type 108, one per clip): what the story events' conditions ask about ("has this
    /// clip played").
    /// </summary>
    public uint Handle { get; init; }
  }

  /// <summary>A section: tempo, metre, the clips that start together and what follows.</summary>
  public sealed class MusicSection
  {
    public uint Key { get; init; }
    /// <summary>The number the event table refers to.</summary>
    public int Number { get; init; }
    public float Tempo { get; init; }
    public int BeatsPerBar { get; init; }
    /// <summary>The clips that start together, one per stem.</summary>
    public IReadOnlyList<MusicClip> Layers { get; internal set; } = Array.Empty<MusicClip>();
    /// <summary>Every clip the section can reach (its layers and what follows them).</summary>
    public IReadOnlyList<MusicClip> Reachable { get; internal set; } = Array.Empty<MusicClip>();
    /// <summary>The section the music goes on with after <see cref="FollowBeats"/> beats, or null.</summary>
    public MusicSection Follow { get; internal set; }
    public float FollowBeats { get; internal set; }
    internal uint FollowRef;
    /// <summary>The events that start this section.</summary>
    public List<string> Events { get; } = new List<string>();
    /// <summary>The bank most of its clips come from (short name, without the pack).</summary>
    public string Bank { get; internal set; } = "";
    public double SecondsPerBeat => Tempo > 1 ? 60.0 / Tempo : 0.5;
    public double SecondsPerBar => SecondsPerBeat * Math.Max(1, BeatsPerBar);
    public string Title => Events.Count > 0 ? Events[0] : $"section {Number}";
    /// <summary>A section only reached by following ("FA_" names, no own event).</summary>
    public bool IsFollowUp => Events.Count == 0 || Events.TrueForAll(e => e.StartsWith("FA_", StringComparison.Ordinal));
    public override string ToString() => Title;
  }

  /// <summary>A name a mission script triggers, and the section it starts.</summary>
  public sealed class MusicEvent
  {
    public string Name { get; init; } = "";
    public int SectionNumber { get; init; }
    public MusicSection Section { get; internal set; }
  }

  /// <summary>A composer project with its stems, sections and events.</summary>
  public sealed class MusicScore
  {
    public uint Key { get; init; }
    /// <summary>The common start of its banks' names ("100g_gta4_psmaster_032024"), else the key.</summary>
    public string Name { get; internal set; } = "";
    public List<MusicStem> Stems { get; } = new List<MusicStem>();
    public List<MusicSection> Sections { get; } = new List<MusicSection>();
    public List<MusicEvent> Events { get; } = new List<MusicEvent>();
    /// <summary>The banks its clips use (short names).</summary>
    public List<string> Banks { get; } = new List<string>();
    public override string ToString() => Name;
  }

  /// <summary>The interactive music of GTA VI (music_common.dat86.rel).</summary>
  public sealed class MusicData
  {
    public IReadOnlyList<MusicScore> Scores { get; private set; } = Array.Empty<MusicScore>();
    /// <summary>How many event names point to a section of their score.</summary>
    public int EventsMatched { get; private set; }
    public int EventCount { get; private set; }

    private (uint hash, uint chunk)[] _names = Array.Empty<(uint, uint)>();
    private Dictionary<uint, MusicSection> _sections = new Dictionary<uint, MusicSection>();
    private readonly Dictionary<uint, MusicClip> _clipsOfHandle = new Dictionary<uint, MusicClip>();
    private readonly Dictionary<uint, uint[]> _sets = new Dictionary<uint, uint[]>();
    private readonly Dictionary<uint, (int cycle, int at)> _syncs = new Dictionary<uint, (int, int)>();

    /// <summary>A sync grid (type 124: cycle, position) by key, or null.</summary>
    public (int cycle, int at)? SyncOf(uint key) => _syncs.TryGetValue(key, out var s) ? s : null;

    /// <summary>A section by its key (the story events refer to sections by key), or null.</summary>
    public MusicSection SectionOf(uint key) => _sections.TryGetValue(key, out var s) ? s : null;

    /// <summary>The clip a play-state object belongs to, or null.</summary>
    public MusicClip ClipOfHandle(uint handle) => _clipsOfHandle.TryGetValue(handle, out var c) ? c : null;

    /// <summary>The play-state objects of a set (type 2), its sets resolved; null when the key is no set.</summary>
    public IReadOnlyCollection<uint> HandlesOfSet(uint key)
    {
      if (!_sets.ContainsKey(key)) return null;
      var result = new HashSet<uint>();
      var todo = new Stack<uint>();
      var seen = new HashSet<uint>();
      todo.Push(key);
      while (todo.Count > 0)
      {
        uint k = todo.Pop();
        if (!seen.Add(k)) continue;
        if (_sets.TryGetValue(k, out var members)) foreach (var m in members) todo.Push(m);
        else result.Add(k);
      }
      return result;
    }

    /// <summary>Whether a file is the music chunk (music_common.dat&lt;n&gt;.rel).</summary>
    public static bool Handles(string fileName) => fileName.StartsWith("music", StringComparison.OrdinalIgnoreCase) &&
                                                  fileName.EndsWith(".rel", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the music chunk; <paramref name="soundsFile"/> is the sounds chunk next to it, <paramref name="bankName"/>
    /// names a container hash ("core.score/...") or returns null.
    /// </summary>
    public static MusicData Parse(byte[] musicFile, byte[] soundsFile, Func<uint, string> bankName)
    {
      var music = new MusicData();
      music.Read(musicFile, soundsFile, bankName);
      return music;
    }

    private static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));
    private static float F32(byte[] b, int at) => BitConverter.ToSingle(b, at);

    private void Read(byte[] musicFile, byte[] soundsFile, Func<uint, string> bankName)
    {
      var rel = RelFile.Parse(musicFile);

      // The name table after the object index: references are indices into it.
      int p = musicFile.Length - rel.UndecodedTail;
      for (int skip = 0; skip < 3; skip++)
      {
        long count = U32(musicFile, p);
        if (count < 0 || p + 4 + 4 * count > musicFile.Length) throw new InvalidOperationException("the music chunk's tables do not fit");
        p += 4 + 4 * (int)count;
      }
      int n = (int)U32(musicFile, p); p += 4;
      if (n < 0 || p + 8L * n > musicFile.Length) throw new InvalidOperationException("the music chunk's name table does not fit");
      _names = new (uint, uint)[n];
      for (int i = 0; i < n; i++) _names[i] = (U32(musicFile, p + 8 * i), U32(musicFile, p + 8 * i + 4));

      var sounds = RelFile.Parse(soundsFile);
      var soundIndex = new Dictionary<uint, int>();
      for (int i = 0; i < sounds.Objects.Count; i++) soundIndex.TryAdd(sounds.Objects[i].NameHash, i);

      var data = rel.Data;
      var scores = new List<MusicScore>();
      MusicScore score = null;
      var stems = new Dictionary<uint, MusicStem>();
      var clips = new Dictionary<uint, MusicClip>();
      var sections = new Dictionary<uint, MusicSection>();
      var stemParents = new List<(MusicStem stem, uint parent)>();
      var clipStems = new List<(MusicClip clip, uint stem)>();
      var layerKeys = new Dictionary<MusicSection, List<uint>>();
      var reachKeys = new Dictionary<MusicSection, List<uint>>();
      var follows = new Dictionary<uint, (float beats, uint target)>();   // type 109

      foreach (var o in rel.Objects)
      {
        int at = o.Offset, size = o.Size;
        switch (o.Type)
        {
          case 95:
            score = new MusicScore { Key = o.NameHash };
            scores.Add(score);
            break;
          case 105 when size >= 80:
          {
            if (stems.ContainsKey(o.NameHash)) break;
            string name = Encoding.ASCII.GetString(data, at + 5, 64).Split('\0')[0];
            float db = F32(data, at + 76);
            var stem = new MusicStem { Key = o.NameHash, Name = name, VolumeDb = float.IsFinite(db) && Math.Abs(db) <= 60 ? db : 0f };
            stems[o.NameHash] = stem;
            score?.Stems.Add(stem);
            stemParents.Add((stem, U32(data, at + 72)));
            break;
          }
          case 107 when size >= 29:
          {
            if (clips.ContainsKey(o.NameHash)) break;
            uint container = 0, wave = 0;
            var (hash, chunk) = Name(U32(data, at + 5));
            if ((chunk == 2 || chunk == 66) && soundIndex.TryGetValue(hash, out int si))
            {
              // the wrapper (type 6 or 8) is followed by the sound that names bank and track (type 12)
              for (int k = si; k <= si + 1 && k < sounds.Objects.Count; k++)
              {
                var so = sounds.Objects[k];
                if (so.Type == 12 && so.Size >= 10)
                {
                  container = U32(sounds.Data, so.Offset + 2);
                  wave = U32(sounds.Data, so.Offset + 6);
                  break;
                }
              }
            }
            var (handle, handleChunk) = Name(U32(data, at + 9));
            var clip = new MusicClip
            {
              Key = o.NameHash, Container = container, Wave = wave, Bank = container != 0 ? bankName?.Invoke(container) : null,
              NextRef = U32(data, at + 21), Handle = handleChunk == 4 ? handle : 0,
            };
            clips[o.NameHash] = clip;
            clipStems.Add((clip, U32(data, at + 25)));
            break;
          }
          case 109 when size >= 20:
            follows.TryAdd(o.NameHash, (F32(data, at + 8), U32(data, at + 16)));
            break;
          case 124 when size >= 16:
            // a sync grid (cycle, position) the story events' actions refer to
            _syncs.TryAdd(o.NameHash, ((int)Math.Min(U32(data, at + 8), 64u), (int)Math.Min(U32(data, at + 12), 64u)));
            break;
          case 2 when size >= 12:
          {
            // a set of play-state objects (or of other sets): what a story condition can ask about at once
            int count = (int)U32(data, at + 8);
            var members = new List<uint>();
            for (int i = 0; i < count && 12 + 4 * i + 4 <= size; i++)
            {
              var (mh, mc) = Name(U32(data, at + 12 + 4 * i));
              if (mc == 4) members.Add(mh);
            }
            _sets.TryAdd(o.NameHash, members.ToArray());
            break;
          }
          case 104 when size >= 40 && score != null:
          {
            if (sections.ContainsKey(o.NameHash)) break;
            var section = new MusicSection
            {
              Key = o.NameHash, Tempo = F32(data, at + 12), BeatsPerBar = (int)U32(data, at + 16), Number = (int)U32(data, at + 24),
              FollowRef = U32(data, at + 20),
            };
            int count = (int)U32(data, at + 36);
            var layers = new List<uint>();
            int q = at + 40;
            for (int i = 0; i < count && q + 12 <= at + size; i++, q += 12)
            {
              if (U32(data, q + 4) != 2) continue;
              var (ch, cc) = Name(U32(data, q + 8));
              if (cc == 4) layers.Add(ch);
            }
            var reach = new List<uint>();
            if (q + 4 <= at + size)
            {
              int m = (int)U32(data, q);
              for (int i = 0; i < m && q + 8 + 4 * i <= at + size; i++)
              {
                var (ch, cc) = Name(U32(data, q + 4 + 4 * i));
                if (cc == 4) reach.Add(ch);
              }
            }
            layerKeys[section] = layers;
            reachKeys[section] = reach;
            sections[o.NameHash] = section;
            score.Sections.Add(section);
            break;
          }
          case 103 when size >= 8 && score != null:
          {
            int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 6));
            for (int i = 0; i < count && 8 + 68 * i + 68 <= size; i++)
            {
              int r = at + 8 + 68 * i;
              string name = Encoding.ASCII.GetString(data, r, 64).Split('\0')[0];
              score.Events.Add(new MusicEvent { Name = name, SectionNumber = (int)U32(data, r + 64) });
            }
            break;
          }
        }
      }

      foreach (var (stem, parent) in stemParents)
      {
        var (h, c) = Name(parent);
        if (c == 4 && stems.TryGetValue(h, out var ps) && ps != stem) stem.Parent = ps;
      }
      foreach (var (clip, stem) in clipStems)
      {
        var (h, c) = Name(stem);
        if (c == 4 && stems.TryGetValue(h, out var s)) clip.Stem = s;
        if (Follow(clip.NextRef, follows) is (float beats, uint target) && clips.TryGetValue(target, out var next) && next != clip)
        {
          clip.Next = next;
          clip.NextBeats = beats;
        }
      }

      int matched = 0, total = 0;
      foreach (var sc in scores)
      {
        foreach (var s in sc.Sections)
        {
          s.Layers = layerKeys[s].Select(k => clips.TryGetValue(k, out var c) ? c : null).Where(c => c != null).ToList();
          s.Reachable = reachKeys[s].Select(k => clips.TryGetValue(k, out var c) ? c : null).Where(c => c != null).ToList();
          if (Follow(s.FollowRef, follows) is (float beats, uint target) && sections.TryGetValue(target, out var f))
          {
            s.Follow = f;
            s.FollowBeats = beats;
          }
          s.Bank = s.Layers.Concat(s.Reachable).Where(c => c.Bank != null).GroupBy(c => ShortBank(c.Bank))
                    .OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? "";
        }
        var byNumber = new Dictionary<int, MusicSection>();
        foreach (var s in sc.Sections) byNumber.TryAdd(s.Number, s);
        foreach (var e in sc.Events)
        {
          total++;
          if (byNumber.TryGetValue(e.SectionNumber, out var s))
          {
            e.Section = s;
            s.Events.Add(e.Name);
            matched++;
          }
        }
        foreach (var bank in sc.Sections.SelectMany(s => s.Reachable.Concat(s.Layers)).Select(c => c.Bank).Where(b => b != null)
                   .Select(ShortBank).Distinct().OrderBy(b => b, StringComparer.Ordinal))
          sc.Banks.Add(bank);
        sc.Name = CommonName(sc.Banks) ?? $"score {sc.Key:X8}";
      }
      foreach (var g in scores.GroupBy(s => s.Name).Where(g => g.Count() > 1))
      {
        int i = 1;
        foreach (var s in g) s.Name += " (" + i++ + ")";
      }
      EventsMatched = matched;
      EventCount = total;
      _sections = sections;
      foreach (var c in clips.Values)
        if (c.Handle != 0) _clipsOfHandle.TryAdd(c.Handle, c);
      Scores = scores.Where(s => s.Sections.Count > 0).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private (uint hash, uint chunk) Name(uint index) => index < (uint)_names.Length ? _names[index] : (0u, 0u);

    /// <summary>A type 109 reference: (beats, target name hash), or null.</summary>
    private (float, uint)? Follow(uint reference, Dictionary<uint, (float beats, uint target)> follows)
    {
      var (h, c) = Name(reference);
      if (c != 4 || !follows.TryGetValue(h, out var f) || !float.IsFinite(f.beats) || f.beats <= 0) return null;
      return (f.beats, f.target);
    }

    /// <summary>"core.score/om_mc8_093025_master_owm_om_mc8" -> "om_mc8_093025_master_owm_om_mc8".</summary>
    public static string ShortBank(string bank) => bank?.Substring(bank.LastIndexOf('/') + 1);

    /// <summary>The common start of the bank names (without "_master" and the like), else the first bank.</summary>
    private static string CommonName(List<string> banks)
    {
      if (banks.Count == 0) return null;
      string prefix = banks[0];
      foreach (var b in banks.Skip(1))
      {
        int i = 0;
        while (i < prefix.Length && i < b.Length && prefix[i] == b[i]) i++;
        prefix = prefix.Substring(0, i);
      }
      if (banks.Count == 1)
      {
        int m = prefix.IndexOf("_master", StringComparison.Ordinal);
        if (m > 0) prefix = prefix.Substring(0, m);
      }
      prefix = prefix.TrimEnd('_');
      foreach (var tail in new[] { "_master", "_mstr", "_psmaster" })
        if (prefix.EndsWith(tail, StringComparison.Ordinal)) prefix = prefix.Substring(0, prefix.Length - tail.Length);
      return prefix.Length >= 3 ? prefix : banks[0];
    }
  }
}

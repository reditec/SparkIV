/**********************************************************************\

 RageLib - GTA VI
 Copyright (C) 2026  reditec

 The music events the mission scripts trigger. A story pack has a music chunk of its own
 (story000.rpf\audio\story000.metadata.rpf\config\dlcstory000_music_common.dat86.rel): its objects
 are what AUDIO::_TRIGGER_MUSIC_EVENT gets (a 32-bit key), and they lead, through choices, to the
 sections of the common music chunk. A choice asks what played before ("has this clip played",
 "was the last part one of these") and starts one part or another.

 What is known of its objects (references are indices into the chunk's own name table, which names
 the common chunk's sections by their keys):
   88   event: the actions it runs (from +8, (size - 8) / 4 of them)
   67   trigger: an action at +44           69  trigger: an action at +40
   60   choice: condition +20, then +24, else +28
   100  choice: condition +136, then +140, else +164
   102  sequence: a count at +136, then (action, value, float) entries of 12 bytes
   99   action: starts a section of the common chunk (count at +152, keys from +156)
   143  condition: the last part started was one of a list (count +8, actions from +12)
   185  condition: a clip has played (+8: its play-state object, or a set of them)
 129/130 condition: several conditions (count +8, from +12), all or any of them
 170  condition: a chance (float +8; 0 and 1 seen)
 124  sync: (cycle +8, position +12), on an action at +26 when +25 is 1: the change waits for a point of
      that grid (read as bars; not confirmed)
 4    named slots (count +8, then name hash, index): a mission's stages ("introcs", "outrocs",
      "boatchase" ...) and the event each starts; the mission's script names the table
 Other condition types ask the game's state (the mission, the player): the player offers both ways.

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

namespace RageLib.GtaVI.Audio
{
  /// <summary>A step of a story music event: an action, a choice, a sequence, or one not known.</summary>
  public abstract class MusicStoryNode
  {
    public uint Key { get; init; }
    public int Type { get; init; }
  }

  /// <summary>Starts a section (the first one when there are several).</summary>
  public sealed class MusicStoryAction : MusicStoryNode
  {
    public List<MusicSection> Sections { get; } = new List<MusicSection>();
    /// <summary>
    /// The grid the change waits for: at bar <see cref="SyncAt"/> of every <see cref="SyncCycle"/> bars of the playing
    /// section (0: no grid of its own). Read from the data as bars; not confirmed.
    /// </summary>
    public int SyncCycle { get; internal set; }
    public int SyncAt { get; internal set; }
    /// <summary>Text for the grid ("on the next bar", "on bar 1 of 4"), or null.</summary>
    public string SyncText => SyncCycle <= 0 ? null : SyncCycle == 1 ? "on the next bar" : $"on bar {SyncAt} of {SyncCycle}";
  }

  /// <summary>If <see cref="Condition"/> holds, <see cref="Then"/>, else <see cref="Else"/> (either may be null).</summary>
  public sealed class MusicStoryChoice : MusicStoryNode
  {
    public MusicStoryCondition Condition { get; internal set; }
    public MusicStoryNode Then { get; internal set; }
    public MusicStoryNode Else { get; internal set; }
  }

  /// <summary>Several steps (an event with more than one action, or a type 102 list).</summary>
  public sealed class MusicStorySequence : MusicStoryNode
  {
    public List<MusicStoryNode> Steps { get; } = new List<MusicStoryNode>();
  }

  /// <summary>A step of a type this reader does not know.</summary>
  public sealed class MusicStoryUnknown : MusicStoryNode
  {
  }

  public enum MusicStoryConditionKind
  {
    /// <summary>Not known (mission state): the player offers both ways.</summary>
    Unknown,
    /// <summary>The section the last event started is one of <see cref="MusicStoryCondition.Sections"/>.</summary>
    LastSectionIn,
    /// <summary>One of the clips of <see cref="MusicStoryCondition.Clips"/> has played.</summary>
    ClipPlayed,
    /// <summary>Several conditions (<see cref="MusicStoryCondition.Parts"/>): known when "all" and "any" agree.</summary>
    Combined,
    /// <summary>A chance (<see cref="MusicStoryCondition.Chance"/>): known when it is 0 or 1.</summary>
    Chance,
  }

  public sealed class MusicStoryCondition
  {
    public uint Key { get; init; }
    public int Type { get; init; }
    public MusicStoryConditionKind Kind { get; internal set; }
    public HashSet<MusicSection> Sections { get; } = new HashSet<MusicSection>();
    public HashSet<MusicClip> Clips { get; } = new HashSet<MusicClip>();
    public List<MusicStoryCondition> Parts { get; } = new List<MusicStoryCondition>();
    public float Chance { get; internal set; }

    /// <summary>
    /// Whether it holds, from what played (<paramref name="played"/>) and the section the last step started; null when
    /// the music files cannot tell (the game's state).
    /// </summary>
    public bool? Holds(Func<MusicClip, bool> played, MusicSection lastSection)
    {
      switch (Kind)
      {
        case MusicStoryConditionKind.LastSectionIn:
          return lastSection != null && Sections.Contains(lastSection);
        case MusicStoryConditionKind.ClipPlayed:
          return Clips.Any(played);
        case MusicStoryConditionKind.Chance:
          return Chance >= 1 ? true : Chance <= 0 ? false : null;
        case MusicStoryConditionKind.Combined:
        {
          // three-valued "all" and "any": the answer is taken only when both readings give the same
          var values = Parts.Select(x => x.Holds(played, lastSection)).ToList();
          bool? all = values.Any(v => v == false) ? false : values.All(v => v == true) ? true : null;
          bool? any = values.Any(v => v == true) ? true : values.All(v => v == false) ? false : null;
          return all == any ? all : null;
        }
        default:
          return null;
      }
    }

    /// <summary>A short text ("if FIAH_LAST_BAR has played").</summary>
    public string Describe()
    {
      switch (Kind)
      {
        case MusicStoryConditionKind.Chance:
          return "if a chance of " + (Chance * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " % comes up";
        case MusicStoryConditionKind.Combined:
          return "if " + string.Join(Type == 129 ? " and/or " : " or/and ", Parts.Select(x => x.Describe().StartsWith("if ", StringComparison.Ordinal) ? x.Describe().Substring(3) : x.Describe()));
        case MusicStoryConditionKind.LastSectionIn:
          return "if the music came from " + string.Join(" / ", Sections.Select(s => s.Title).Distinct().Take(4)) + (Sections.Count > 4 ? " ..." : "");
        case MusicStoryConditionKind.ClipPlayed:
          var names = Clips.Select(c => MusicStory.SectionOfClip(c)?.Title ?? c.Stem?.Name ?? $"{c.Key:X8}").Distinct().ToList();
          return "if " + string.Join(" / ", names.Take(3)) + (names.Count > 3 ? " ..." : "") + " has played";
        default:
          return "if (game state)";
      }
    }
  }

  /// <summary>An entry a mission script triggers.</summary>
  public sealed class MusicStoryEvent
  {
    public uint Key { get; init; }
    public int Type { get; init; }
    public MusicStoryNode Root { get; init; }
    /// <summary>Every section it can start, in the order of its branches.</summary>
    public List<MusicSection> Sections { get; } = new List<MusicSection>();
    /// <summary>The bank of its sections (short name).</summary>
    public string Bank { get; internal set; } = "";
    /// <summary>Whether it chooses (has a condition on its way).</summary>
    public bool Chooses { get; internal set; }
    /// <summary>The mission stages that start it (slots of a type 4 table: name hashes).</summary>
    public List<uint> Stages { get; } = new List<uint>();
    public override string ToString() => $"{Key:X8}: " + string.Join(" / ", Sections.Select(s => s.Title));
  }

  /// <summary>The story music events of a pack, resolved against the common music chunk.</summary>
  public sealed class MusicStory
  {
    public IReadOnlyList<MusicStoryEvent> Events { get; private set; } = Array.Empty<MusicStoryEvent>();
    /// <summary>Events by key (what the scripts pass).</summary>
    public IReadOnlyDictionary<uint, MusicStoryEvent> ByKey { get; private set; } = new Dictionary<uint, MusicStoryEvent>();

    private static readonly Dictionary<MusicClip, MusicSection> s_sectionOfClip = new Dictionary<MusicClip, MusicSection>();

    /// <summary>A section the clip is a layer of (for texts).</summary>
    internal static MusicSection SectionOfClip(MusicClip clip)
    {
      lock (s_sectionOfClip) return s_sectionOfClip.TryGetValue(clip, out var s) ? s : null;
    }

    /// <summary>Whether a file is a pack's music chunk ("dlcstory000_music_common.dat86.rel").</summary>
    public static bool Handles(string fileName) => fileName.StartsWith("dlc", StringComparison.OrdinalIgnoreCase) &&
                                                  fileName.Contains("_music", StringComparison.OrdinalIgnoreCase) &&
                                                  fileName.EndsWith(".rel", StringComparison.OrdinalIgnoreCase);

    public static MusicStory Parse(byte[] file, MusicData music)
    {
      var story = new MusicStory();
      story.Read(file, music);
      return story;
    }

    private RelFile _rel;
    private (uint hash, uint chunk)[] _names = Array.Empty<(uint, uint)>();
    private readonly Dictionary<uint, RelObject> _objects = new Dictionary<uint, RelObject>();
    private readonly Dictionary<uint, MusicStoryNode> _nodes = new Dictionary<uint, MusicStoryNode>();
    private readonly Dictionary<uint, MusicStoryCondition> _conditions = new Dictionary<uint, MusicStoryCondition>();
    private MusicData _music;

    // the two names of the (value, next) pairs that chain type 4 objects into lists
    private const uint ListValue = 0x7E2BDCF6, ListNext = 0xF0632B4A;

    private static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));
    private float F32(RelObject o, int at) => o.Size >= at + 4 ? BitConverter.ToSingle(_rel.Data, o.Offset + at) : float.NaN;
    private uint U32(RelObject o, int at) => o.Size >= at + 4 ? U32(_rel.Data, o.Offset + at) : uint.MaxValue;

    private void Read(byte[] file, MusicData music)
    {
      _music = music;
      _rel = RelFile.Parse(file);
      int p = file.Length - _rel.UndecodedTail;
      for (int skip = 0; skip < 3; skip++)
      {
        long count = U32(file, p);
        if (count < 0 || p + 4 + 4 * count > file.Length) throw new InvalidOperationException("the story music chunk's tables do not fit");
        p += 4 + 4 * (int)count;
      }
      int n = (int)U32(file, p); p += 4;
      if (n < 0 || p + 8L * n > file.Length) throw new InvalidOperationException("the story music chunk's name table does not fit");
      _names = new (uint, uint)[n];
      for (int i = 0; i < n; i++) _names[i] = (U32(file, p + 8 * i), U32(file, p + 8 * i + 4));
      foreach (var o in _rel.Objects) _objects.TryAdd(o.NameHash, o);

      lock (s_sectionOfClip)
        foreach (var sc in music.Scores)
          foreach (var s in sc.Sections)
            foreach (var c in s.Layers) s_sectionOfClip.TryAdd(c, s);

      // the missions' stage tables (type 4): named slots and the event each starts
      var stagesOf = new Dictionary<uint, List<uint>>();
      foreach (var o in _rel.Objects.Where(o => o.Type == 4))
      {
        int count = (int)Math.Min(U32(o, 8), 256);
        for (int i = 0; i < count && 16 + 8 * i + 4 <= o.Size; i++)
        {
          uint slot = U32(o, 12 + 8 * i);
          uint target = Ref(U32(o, 16 + 8 * i));
          // the pairs of a list ("value", "next") are no stages
          if (slot == 0 || slot == ListValue || slot == ListNext || target == 0 || !_objects.ContainsKey(target)) continue;
          if (!stagesOf.TryGetValue(target, out var list)) stagesOf[target] = list = new List<uint>();
          if (!list.Contains(slot)) list.Add(slot);
        }
      }

      // every object a script can trigger; the ones no other step refers to are the events (and the stages' targets)
      var referenced = new HashSet<uint>();
      var candidates = _rel.Objects.Where(o => o.Type is 88 or 67 or 69 or 60 or 100 or 102 or 99).Select(o => o.NameHash).Distinct().ToList();
      foreach (var key in candidates)
      {
        var node = Node(key, 0);
        foreach (var child in Children(node)) referenced.Add(child.Key);
      }
      var events = new List<MusicStoryEvent>();
      foreach (var key in candidates)
      {
        if (referenced.Contains(key) && !stagesOf.ContainsKey(key)) continue;
        var root = Node(key, 0);
        var ev = new MusicStoryEvent { Key = key, Type = _objects[key].Type, Root = root };
        if (stagesOf.TryGetValue(key, out var stages)) ev.Stages.AddRange(stages);
        Collect(root, ev, new HashSet<MusicStoryNode>());
        if (ev.Sections.Count == 0) continue;
        ev.Bank = ev.Sections.GroupBy(s => s.Bank).OrderByDescending(g => g.Count()).First().Key;
        events.Add(ev);
      }
      Events = events;
      ByKey = events.ToDictionary(e => e.Key);
    }

    private static IEnumerable<MusicStoryNode> Children(MusicStoryNode node)
    {
      switch (node)
      {
        case MusicStoryChoice c:
          if (c.Then != null) yield return c.Then;
          if (c.Else != null) yield return c.Else;
          break;
        case MusicStorySequence s:
          foreach (var x in s.Steps) yield return x;
          break;
      }
    }

    private static void Collect(MusicStoryNode node, MusicStoryEvent ev, HashSet<MusicStoryNode> seen)
    {
      if (node == null || !seen.Add(node)) return;
      if (node is MusicStoryAction a)
      {
        foreach (var s in a.Sections) if (!ev.Sections.Contains(s)) ev.Sections.Add(s);
        return;
      }
      if (node is MusicStoryChoice) ev.Chooses = true;
      foreach (var c in Children(node)) Collect(c, ev, seen);
    }

    /// <summary>The key an index refers to, or 0.</summary>
    private uint Ref(uint index) => index < (uint)_names.Length && _names[index].chunk == 4 ? _names[index].hash : 0;

    private MusicStoryNode Node(uint key, int depth)
    {
      if (key == 0 || !_objects.TryGetValue(key, out var o)) return null;
      if (_nodes.TryGetValue(key, out var known)) return known;
      if (depth > 24) return new MusicStoryUnknown { Key = key, Type = o.Type };
      MusicStoryNode Child(int at) => Node(Ref(U32(o, at)), depth + 1);
      switch (o.Type)
      {
        case 99:
        {
          var action = new MusicStoryAction { Key = key, Type = 99 };
          _nodes[key] = action;
          int count = (int)Math.Min(U32(o, 152), 16);
          for (int i = 0; i < count; i++)
            if (_music.SectionOf(Ref(U32(o, 156 + 4 * i))) is MusicSection s) action.Sections.Add(s);
          // a sync grid of its own (type 124, in this chunk or the common one)
          if (o.Size > 30 && _rel.Data[o.Offset + 25] == 1 && SyncOf(Ref(U32(o, 26))) is (int cycle, int at) && cycle > 0)
          {
            action.SyncCycle = cycle;
            action.SyncAt = Math.Clamp(at, 1, cycle);
          }
          return action;
        }
        case 88:
        {
          var seq = new MusicStorySequence { Key = key, Type = 88 };
          _nodes[key] = seq;
          for (int at = 8; at + 4 <= o.Size; at += 4)
            if (Child(at) is MusicStoryNode c) seq.Steps.Add(c);
          return seq;
        }
        case 67:
        case 69:
        {
          var seq = new MusicStorySequence { Key = key, Type = o.Type };
          _nodes[key] = seq;
          if (Child(o.Type == 67 ? 44 : 40) is MusicStoryNode c) seq.Steps.Add(c);
          return seq;
        }
        case 60:
        case 100:
        {
          var choice = new MusicStoryChoice { Key = key, Type = o.Type };
          _nodes[key] = choice;
          bool small = o.Type == 60;
          choice.Condition = Condition(Ref(U32(o, small ? 20 : 136)));
          choice.Then = Child(small ? 24 : 140);
          choice.Else = Child(small ? 28 : 164);
          return choice;
        }
        case 102:
        {
          var seq = new MusicStorySequence { Key = key, Type = 102 };
          _nodes[key] = seq;
          int count = (int)Math.Min(U32(o, 136), 32);
          for (int i = 0; i < count; i++)
            if (Child(140 + 12 * i) is MusicStoryNode c) seq.Steps.Add(c);
          return seq;
        }
        default:
          return _nodes[key] = new MusicStoryUnknown { Key = key, Type = o.Type };
      }
    }

    private MusicStoryCondition Condition(uint key)
    {
      if (key == 0) return new MusicStoryCondition { Kind = MusicStoryConditionKind.Unknown };
      if (_conditions.TryGetValue(key, out var known)) return known;
      _objects.TryGetValue(key, out var o);
      var c = new MusicStoryCondition { Key = key, Type = o?.Type ?? -1 };
      _conditions[key] = c;
      if (o == null)
      {
        // a condition of the common chunk: not known
        return c;
      }
      if (o.Type == 143)
      {
        int count = (int)Math.Min(U32(o, 8), 32);
        for (int i = 0; i < count; i++)
        {
          var node = Node(Ref(U32(o, 12 + 4 * i)), 1);
          var ev = new MusicStoryEvent { Root = node };
          Collect(node, ev, new HashSet<MusicStoryNode>());
          foreach (var s in ev.Sections) c.Sections.Add(s);
        }
        if (c.Sections.Count > 0) c.Kind = MusicStoryConditionKind.LastSectionIn;
      }
      else if (o.Type is 129 or 130)
      {
        int count = (int)Math.Min(U32(o, 8), 16);
        for (int i = 0; i < count; i++) c.Parts.Add(Condition(Ref(U32(o, 12 + 4 * i))));
        if (c.Parts.Count > 0) c.Kind = MusicStoryConditionKind.Combined;
      }
      else if (o.Type == 170)
      {
        float chance = F32(o, 8);
        if (float.IsFinite(chance) && chance >= 0 && chance <= 1)
        {
          c.Chance = chance;
          c.Kind = MusicStoryConditionKind.Chance;
        }
      }
      else if (o.Type == 185)
      {
        uint target = Ref(U32(o, 8));
        var handles = _music.HandlesOfSet(target) ?? new[] { target };
        foreach (var h in handles)
          if (_music.ClipOfHandle(h) is MusicClip clip) c.Clips.Add(clip);
        if (c.Clips.Count > 0) c.Kind = MusicStoryConditionKind.ClipPlayed;
      }
      return c;
    }

    /// <summary>The (cycle, position) of a sync object (type 124) of this chunk or the common one.</summary>
    private (int, int)? SyncOf(uint key)
    {
      if (key == 0) return null;
      if (_objects.TryGetValue(key, out var o))
        return o.Type == 124 && o.Size >= 16 ? ((int)Math.Min(U32(o, 8), 64), (int)Math.Min(U32(o, 12), 64)) : null;
      return _music.SyncOf(key);
    }

    /// <summary>One way an event can go: the action it ends at (null: the music stays) and why.</summary>
    public sealed class Outcome
    {
      public MusicStoryAction Action { get; init; }
      public MusicSection Section => Action?.Sections.FirstOrDefault();
      public List<string> Why { get; } = new List<string>();
      /// <summary>Whether a condition the music files cannot tell was taken one way.</summary>
      public bool Guessed { get; internal set; }
    }

    /// <summary>
    /// The ways an event can go as the game would run it now: its choices decided by what played
    /// (<paramref name="played"/>: the clips that have started; <paramref name="lastSection"/>: the section the last
    /// step started). A condition the music files cannot tell (the game's state) gives both ways; at most
    /// <paramref name="max"/> of them.
    /// </summary>
    public static List<Outcome> Outcomes(MusicStoryEvent ev, Func<MusicClip, bool> played, MusicSection lastSection, int max = 8)
    {
      var result = new List<Outcome>();
      void Walk(MusicStoryNode node, List<string> why, bool guessed, HashSet<MusicStoryNode> seen)
      {
        if (result.Count >= max) return;
        if (node == null)
        {
          var stay = new Outcome { Guessed = guessed };
          stay.Why.AddRange(why);
          result.Add(stay);
          return;
        }
        if (!seen.Add(node)) return;
        switch (node)
        {
          case MusicStoryAction a:
          {
            var o = new Outcome { Action = a, Guessed = guessed };
            o.Why.AddRange(why);
            result.Add(o);
            break;
          }
          case MusicStoryChoice ch:
          {
            bool? holds = ch.Condition.Holds(played, lastSection);
            string text = ch.Condition.Describe();
            if (holds != false) Walk(ch.Then, new List<string>(why) { text + (holds == true ? ": yes" : ": taken as yes") }, guessed || holds == null, new HashSet<MusicStoryNode>(seen));
            if (holds != true) Walk(ch.Else, new List<string>(why) { text + (holds == false ? ": no" : ": taken as no") }, guessed || holds == null, new HashSet<MusicStoryNode>(seen));
            break;
          }
          case MusicStorySequence s:
            // the first step that starts something (a later one is mostly where the first one goes on to by itself)
            Walk(s.Steps.FirstOrDefault(x => x is not MusicStoryUnknown) ?? s.Steps.FirstOrDefault(), why, guessed, seen);
            break;
        }
      }
      Walk(ev.Root, new List<string>(), false, new HashSet<MusicStoryNode>());
      return result;
    }

    /// <summary>The first way <see cref="Outcomes"/> gives (a condition it cannot tell taken as yes).</summary>
    public static (MusicSection section, List<string> why) Run(MusicStoryEvent ev, Func<MusicClip, bool> played, MusicSection lastSection)
    {
      var first = Outcomes(ev, played, lastSection, 1).FirstOrDefault();
      return (first?.Section, first?.Why ?? new List<string>());
    }

    /// <summary>The event's branches as text lines ("if ... -> A", "else -> B").</summary>
    public static List<string> Describe(MusicStoryEvent ev)
    {
      var lines = new List<string>();
      void Walk(MusicStoryNode node, string indent, HashSet<MusicStoryNode> seen)
      {
        if (node == null || !seen.Add(node)) return;
        switch (node)
        {
          case MusicStoryAction a:
            lines.Add(indent + "→ " + (a.Sections.Count > 0 ? string.Join(" / ", a.Sections.Select(s => s.Title)) : "(nothing)"));
            break;
          case MusicStoryChoice c:
            lines.Add(indent + c.Condition.Describe() + ":");
            if (c.Then == null) lines.Add(indent + "   → (the music stays)");
            Walk(c.Then, indent + "   ", seen);
            lines.Add(indent + "else:");
            if (c.Else == null) lines.Add(indent + "   → (the music stays)");
            Walk(c.Else, indent + "   ", seen);
            break;
          case MusicStorySequence s:
            foreach (var x in s.Steps) Walk(x, indent, seen);
            break;
        }
      }
      Walk(ev.Root, "", new HashSet<MusicStoryNode>());
      return lines;
    }
  }
}

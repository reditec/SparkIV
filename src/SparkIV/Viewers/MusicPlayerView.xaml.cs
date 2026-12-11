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
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RageLib.Audio.Playback;
using RageLib.GtaVI.Audio;
using SparkIV.WinUI.Services;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>
  /// GTA VI's interactive music as a small DAW: pads for the events a mission triggers (they start on the next bar),
  /// lanes that show which clip plays on which stem, and a mixer with a channel strip per stem group (meter, fader,
  /// pan, front / back in 5.1 and 7.1, mute, solo).
  /// </summary>
  public sealed partial class MusicPlayerView : UserControl, IDisposable
  {
    // Remembered while SparkIV runs.
    private static double s_master = 0;
    private static int s_timing;
    private static bool s_follow = true;
    private static string? s_score;
    private static MusicOutput s_output = MusicOutput.Stereo;
    private static bool s_introClosed;
    private static bool? s_mixerOpen;   // null: not chosen yet (open when the view is tall enough)

    private const double LaneHeight = 26;

    private readonly ViewerContext _context;
    private readonly MusicData _music;
    private readonly string? _bank;
    // 12 small device buffers instead of 3 large ones: the same delay (256 ms), more of it still queued at any time
    private readonly PcmBufferPlayer _player = new PcmBufferPlayer(1024, 12);
    private readonly DispatcherQueueTimer _timer;
    private readonly List<MusicPad> _pads = new List<MusicPad>();
    private readonly List<ChannelStrip> _strips = new List<ChannelStrip>();
    private readonly Dictionary<MusicStem, ChannelStrip> _stripOf = new Dictionary<MusicStem, ChannelStrip>();
    private readonly Dictionary<uint, MusicStem> _stemByKey = new Dictionary<uint, MusicStem>();
    private readonly List<Rectangle> _masterBars = new List<Rectangle>();
    private float[] _masterShown = Array.Empty<float>();
    private MusicMixer _mixer;
    private MusicScore? _score;
    private ScoreAudio? _audio;
    private MusicPad? _queued;
    private MusicPad? _current;
    private bool _playing, _paused;
    private int _request;
    private bool _disposed;
    private DateTime _lastTick = DateTime.UtcNow;

    /// <summary>The music started playing (the audio viewer then stops its own player).</summary>
    public event EventHandler? Started;

    /// <param name="score">The score to show first (else the one shown last).</param>
    /// <param name="bank">A bank that is open (short name): its events are shown, with a switch for the whole score.</param>
    internal MusicPlayerView(ViewerContext context, MusicData music, MusicScore? score = null, string? bank = null)
    {
      _mixer = NewMixer(s_output);
      InitializeComponent();
      _context = context;
      _music = music;
      _bank = bank;

      MasterSlider.Value = s_master;
      MasterText.Text = "Master " + s_master.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " dB";
      TimingBox.SelectedIndex = s_timing;
      FollowButton.IsChecked = s_follow;
      OutputBox.SelectedIndex = (int)s_output;
      BuildMasterMeter();
      if (bank != null) OnlyBankBox.Visibility = Visibility.Visible;
      IntroBar.IsOpen = !s_introClosed;
      ShowMixer();
      // a short window: the mixer starts folded, so that the pads have room (until it is opened or closed by hand)
      if (s_mixerOpen == null && context.Window.Bounds.Height > 0 && context.Window.Bounds.Height < 900) ShowMixer(false);
      foreach (var (kind, colour) in MusicPad.Legend)
      {
        var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        item.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(colour), VerticalAlignment = VerticalAlignment.Center });
        item.Children.Add(new TextBlock { Text = kind, FontSize = 11, Foreground = ThemeBrush("TextFillColorSecondaryBrush") });
        PadLegend.Children.Add(item);
      }
      // also when the list of rows has scrolled with the wheel (Ctrl + wheel zooms there too)
      LaneArea.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(Lanes_PointerWheelChanged), true);

      foreach (var each in music.Scores)
        ScoreBox.Items.Add(new ComboBoxItem { Content = each.Name, Tag = each });

      _timer = DispatcherQueue.CreateTimer();
      _timer.Interval = TimeSpan.FromMilliseconds(33);
      _timer.Tick += (s, e) => Tick();
      _timer.Start();

      int pick = music.Scores.Select((s, i) => (s, i)).FirstOrDefault(p => score != null ? p.s == score : p.s.Name == s_score).i;
      if (ScoreBox.Items.Count > 0) ScoreBox.SelectedIndex = Math.Max(0, pick);
    }

    private MusicMixer NewMixer(MusicOutput output) =>
      new MusicMixer(c => _audio?.Cached(c), output) { Master = DbToGain(s_master), FollowSections = s_follow };

    private static float DbToGain(double db) => db <= -60 ? 0f : (float)Math.Pow(10, db / 20);

    private static Brush ThemeBrush(string key) => (Brush)Application.Current.Resources[key];

    // ── score ────────────────────────────────────────────────────────────

    private void ScoreBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      if ((ScoreBox.SelectedItem as ComboBoxItem)?.Tag is not MusicScore score || score == _score) return;
      StopMusic();
      _score = score;
      s_score = score.Name;
      _stemByKey.Clear();
      foreach (var stem in score.Stems) _stemByKey.TryAdd(stem.Key, stem);
      ToolTipService.SetToolTip(ScoreBox, score.Name + ": " + score.Events.Count.ToString("N0", CultureInfo.InvariantCulture) + " events, " +
                                          score.Stems.Count.ToString("N0", CultureInfo.InvariantCulture) + " stems, banks: " + string.Join(", ", score.Banks));
      BuildPads();
      BuildFlow();
      BuildStrips();
      SectionText.Text = "Click a pad on the left to start the music";
      NextText.Text = "";
      DrawLanes(null);
    }

    // ── pads ─────────────────────────────────────────────────────────────

    private void BuildPads()
    {
      _pads.Clear();
      if (_score == null) return;
      string prefix = _score.Name.Split(" (")[0];
      // the parts a section goes through by itself (FA_ ...): they belong to its pad, not to pads of their own
      var reached = new HashSet<MusicSection>();
      var partsOf = new Dictionary<MusicSection, (List<MusicSection> parts, MusicSection? back)>();
      foreach (var s in _score.Sections.Where(s => !s.IsFollowUp))
      {
        var parts = new List<MusicSection>();
        MusicSection? back = null;
        for (var f = s.Follow; f != null && f.IsFollowUp; f = f.Follow)
        {
          if (parts.Contains(f) || f == s) { back = f; break; }
          parts.Add(f);
          reached.Add(f);
        }
        partsOf[s] = (parts, back);
      }
      foreach (var s in _score.Sections)
      {
        if (s.IsFollowUp && reached.Contains(s)) continue;
        var (parts, back) = partsOf.TryGetValue(s, out var p) ? p : (new List<MusicSection>(), null);
        _pads.Add(new MusicPad(s, MissionOf(s.Bank, prefix), parts, back));
      }
      // labels without what all events of a mission start with ("KA_COMPOUND2_")
      foreach (var group in _pads.GroupBy(p => p.Group))
      {
        // over every part of the mission (the FA_ parts too, without "FA_"), as the pads stand for all of them
        var names = group.SelectMany(p => p.Parts.Prepend(p.Section)).SelectMany(s => s.Events)
                         .Select(n => n.StartsWith("FA_", StringComparison.Ordinal) ? n.Substring(3) : n).Where(n => n.Length > 0).ToList();
        int cut = names.Count > 1 ? SharedPrefix(names) : 0;
        foreach (var pad in group) pad.SetLabel(cut);
      }
      ShowPads();
    }

    /// <summary>
    /// The length of the longest prefix up to a '_' that at least three quarters of the names share (a name with a
    /// typo, as FA_KA_COMPOUND_ALLDEAD_D among KA_COMPOUND2_..., does not shorten it), 0 if none.
    /// </summary>
    private static int SharedPrefix(List<string> names)
    {
      int best = 0;
      string first = names.GroupBy(n => n.Split('_')[0]).OrderByDescending(g => g.Count()).First().First();
      for (int i = first.IndexOf('_'); i > 0; i = first.IndexOf('_', i + 1))
      {
        string prefix = first.Substring(0, i + 1);
        if (names.Count(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.Length > prefix.Length) * 4 >= names.Count * 3) best = i + 1;
        else break;
      }
      return best;
    }

    private static string CommonPrefix(List<string> names)
    {
      string prefix = names[0];
      foreach (var n in names.Skip(1))
      {
        int i = 0;
        while (i < prefix.Length && i < n.Length && prefix[i] == n[i]) i++;
        prefix = prefix.Substring(0, i);
      }
      return prefix;
    }

    private static string MissionOf(string bank, string prefix)
    {
      if (string.IsNullOrEmpty(bank)) return "(no track)";
      string rest = bank.StartsWith(prefix, StringComparison.Ordinal) ? bank.Substring(prefix.Length).TrimStart('_') : bank;
      if (rest.StartsWith("master_", StringComparison.Ordinal)) rest = rest.Substring(7);
      return rest.Length == 0 ? bank : rest;
    }

    private void ShowPads()
    {
      string filter = FilterBox.Text.Trim();
      bool onlyBank = _bank != null && OnlyBankBox.IsChecked == true && _pads.Any(p => p.Section.Bank == _bank);
      var candidates = onlyBank ? _pads.Where(p => p.Section.Bank == _bank).ToList() : _pads;
      var shown = candidates.Where(p => filter.Length == 0 || p.Group.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                        p.Parts.Prepend(p.Section).Any(s => s.Events.Any(ev => ev.Contains(filter, StringComparison.OrdinalIgnoreCase))));
      PadSource.Source = shown.GroupBy(p => p.Group).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        .Select(g => new MusicPadGroup(g.Key, g.OrderBy(p => p.Section.Number))).ToList();
      PadGrid.ItemsSource = PadSource.View;
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
      ShowPads();
      if (_story != null) BuildFlow();
    }

    // ── mission flow: the story events the scripts trigger ──────────────

    private MusicStory? _story;
    private MusicSection? _lastStarted;          // what the last pad or step started (the choices ask about it)
    private List<MusicFlowStep> _flow = new List<MusicFlowStep>();

    /// <summary>The story events of the game's packs (null: none); the "Mission flow" switch shows them.</summary>
    internal void SetStory(MusicStory? story)
    {
      _story = story;
      FlowButton.Visibility = story != null ? Visibility.Visible : Visibility.Collapsed;
      if (story == null) FlowButton.IsChecked = false;
      BuildFlow();
      ShowFlow();
    }

    private void BuildFlow()
    {
      if (_story == null || _score == null) { _flow = new List<MusicFlowStep>(); FlowList.ItemsSource = null; return; }
      bool onlyBank = _bank != null && OnlyBankBox.IsChecked == true;
      var sections = new HashSet<MusicSection>(_score.Sections);
      string filter = FilterBox.Text.Trim();
      var all = _story.Events.Where(e => e.Sections.Any(sections.Contains) && (!onlyBank || e.Bank == _bank)).ToList();
      var events = all
        .Where(e => filter.Length == 0 || e.Sections.Any(s => s.Events.Any(n => n.Contains(filter, StringComparison.OrdinalIgnoreCase))))
        .OrderBy(e => e.Sections.Min(s => s.Number)).ThenBy(e => e.Chooses ? 0 : 1)
        // several entries that do the same (a script's trigger and the event behind it): one step
        .GroupBy(e => string.Join("\n", MusicStory.Describe(e))).Select(g => g.First()).ToList();
      // the labels lose what all of the mission's steps start with (not only the ones the filter shows)
      var names = all.SelectMany(e => e.Sections).SelectMany(s => s.Events)
                        .Select(n => n.StartsWith("FA_", StringComparison.Ordinal) ? n.Substring(3) : n).Where(n => n.Length > 0).ToList();
      int cut = names.Count > 1 ? SharedPrefix(names) : 0;
      _flow = events.Select(e => new MusicFlowStep(e, cut)).ToList();
      FlowList.ItemsSource = _flow;
      FlowStatus.Text = _flow.Count == 0
        ? "The scripts start none of this mission's parts through the story music."
        : _flow.Count.ToString("N0", CultureInfo.InvariantCulture) + " steps the mission's scripts start. Click one: where the game chooses, the choice is made from what played before.";
    }

    private void FlowButton_Click(object sender, RoutedEventArgs e) => ShowFlow();

    private void ShowFlow()
    {
      bool flow = FlowButton.IsChecked == true && _story != null;
      FlowList.Visibility = FlowStatus.Visibility = flow ? Visibility.Visible : Visibility.Collapsed;
      PadGrid.Visibility = PadLegend.Visibility = flow ? Visibility.Collapsed : Visibility.Visible;
      FilterBox.PlaceholderText = flow ? "Find a step" : "Find an event";
    }

    private void FlowList_ItemClick(object sender, ItemClickEventArgs e)
    {
      if (e.ClickedItem is not MusicFlowStep step) return;
      var outcomes = MusicStory.Outcomes(step.Event, _mixer.HasPlayed, _lastStarted);
      if (outcomes.Count <= 1)
      {
        RunOutcome(step, outcomes.FirstOrDefault());
        return;
      }
      // the game's state decides: the user picks the way
      var menu = new MenuFlyout();
      menu.Items.Add(new MenuFlyoutItem { Text = "The game decides this from its state: which way?", IsEnabled = false });
      foreach (var o in outcomes)
      {
        var item = new MenuFlyoutItem
        {
          Text = (o.Section != null ? "→ " + o.Section.Title : "→ the music stays") + "    (" + string.Join("; ", o.Why) + ")",
        };
        var chosen = o;
        item.Click += (s, a) => RunOutcome(step, chosen);
        menu.Items.Add(item);
      }
      var container = FlowList.ContainerFromItem(step) as FrameworkElement ?? FlowList;
      menu.ShowAt(container, new FlyoutShowOptions { Placement = FlyoutPlacementMode.RightEdgeAlignedTop });
    }

    private void RunOutcome(MusicFlowStep step, MusicStory.Outcome? outcome)
    {
      var section = outcome?.Section;
      string result = section != null ? "→ " + section.Title : "→ the music stays";
      if (outcome?.Action?.SyncText is string sync && section != null) result += ", " + sync;
      if (outcome != null && outcome.Why.Count > 0) result += "  (" + string.Join("; ", outcome.Why) + ")";
      foreach (var s in _flow) s.SetResult(s == step ? result : "", s == step);
      if (section != null) _ = StartAsync(section, null, outcome!.Action);
    }

    private void IntroBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) => s_introClosed = true;

    private void MixerButton_Click(object sender, RoutedEventArgs e)
    {
      s_mixerOpen = MixerButton.IsChecked == true;
      ShowMixer();
    }

    private void ShowMixer(bool? open = null)
    {
      bool shown = open ?? s_mixerOpen ?? true;
      MixerButton.IsChecked = shown;
      MixerScroller.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
      MixerChevron.Glyph = shown ? "\uE70D" : "\uE70E";
    }
    private void Pads_Click(object sender, RoutedEventArgs e)
    {
      ShowPads();
      BuildFlow();
    }

    /// <summary>The pad's parts as a list: where the music is now, and a click jumps to a part.</summary>
    private void Parts_Click(object sender, RoutedEventArgs e)
    {
      if ((sender as FrameworkElement)?.Tag is not MusicPad pad) return;
      var playing = _playing ? _mixer.Moment(AudibleFrame()).Section : null;
      var menu = new MenuFlyout();
      var all = pad.Parts.Prepend(pad.Section).ToList();
      for (int i = 0; i < all.Count; i++)
      {
        var part = all[i];
        string bars = part.Follow != null && part.FollowBeats > 0 && part.BeatsPerBar > 0
          ? "  ·  " + (part.FollowBeats / part.BeatsPerBar).ToString("0.#", CultureInfo.InvariantCulture) + " bars" : "";
        var item = new MenuFlyoutItem { Text = (i + 1).ToString(CultureInfo.InvariantCulture) + "   " + part.Title + bars };
        if (part == playing) item.Icon = new FontIcon { Glyph = "\uE768" };
        if (part == playing) item.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        item.Click += (s, a) => _ = StartAsync(part);
        menu.Items.Add(item);
      }
      menu.Items.Add(new MenuFlyoutSeparator());
      if (pad.LoopsBackTo is MusicSection back)
        menu.Items.Add(new MenuFlyoutItem { Text = "then back to part " + (all.IndexOf(back) + 1).ToString(CultureInfo.InvariantCulture), IsEnabled = false });
      else if (all[^1].Follow is MusicSection next)
        menu.Items.Add(new MenuFlyoutItem { Text = "then on to " + next.Title, IsEnabled = false });
      else
        menu.Items.Add(new MenuFlyoutItem { Text = "then the last part loops", IsEnabled = false });
      // opens to the right of the pad (the pads sit at the window's left edge)
      menu.ShowAt((FrameworkElement)sender, new FlyoutShowOptions { Placement = FlyoutPlacementMode.RightEdgeAlignedBottom });
    }

    private void PadGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
      if (e.ClickedItem is MusicPad pad) _ = StartAsync(pad.Section);
    }

    // ── mixer strips ─────────────────────────────────────────────────────

    /// <summary>
    /// A strip for each stem that has clips and each bus above such stems (not the top bus); a strip belongs to the
    /// strip of its nearest bus. Buses are closed at first: their strip stands for all under it.
    /// </summary>
    private void BuildStrips()
    {
      _strips.Clear();
      _stripOf.Clear();
      if (_score == null) return;
      var clips = _score.Sections.SelectMany(s => s.Layers.Concat(s.Reachable)).Where(c => c.Stem != null && c.HasTrack)
        .GroupBy(c => c.Stem!).ToDictionary(g => g.Key, g => g.GroupBy(c => (c.Container, c.StreamId)).Select(x => x.First()).ToList());
      var wanted = new HashSet<MusicStem>(clips.Keys);
      foreach (var stem in clips.Keys)
        for (var s = stem.Parent; s != null && s.Parent != null; s = s.Parent) wanted.Add(s);
      int colour = 0;
      foreach (var stem in _score.Stems.Where(wanted.Contains))
      {
        ChannelStrip? parent = null;
        for (var s = stem.Parent; s != null; s = s.Parent)
          if (_stripOf.TryGetValue(s, out parent)) break;
        bool isBus = _score.Stems.Any(s => s.Parent == stem && wanted.Contains(s));
        var strip = new ChannelStrip(stem, isBus, parent, clips.TryGetValue(stem, out var list) ? list : new List<MusicClip>(),
                                     parent?.Colour ?? ChannelStrip.Palette[colour++ % ChannelStrip.Palette.Length], this);
        parent?.Children.Add(strip);
        _strips.Add(strip);
        _stripOf[stem] = strip;
      }
      ChooseTopStrips();
      ShowStrips();
      UpdateMix();
    }

    /// <summary>The strips shown first: the score's groups of instruments, not the technical buses above them.</summary>
    private readonly List<ChannelStrip> _topStrips = new List<ChannelStrip>();

    /// <summary>
    /// Starts with the strips under the top bus and opens buses that are only routing (no clips of their own): one that
    /// is alone or has a single group under it always, else the largest while fewer than six strips show (at most ten).
    /// Opening keeps the order of the score's stem tree, so what belongs together (all drum stems) stays together. Each
    /// strip shown first gets its own colour; the strips under it share it.
    /// </summary>
    private void ChooseTopStrips()
    {
      var top = _strips.Where(s => s.Parent == null).ToList();
      static int Count(ChannelStrip s) => s.Children.Sum(c => 1 + Count(c));
      for (int guard = 0; guard < 64; guard++)
      {
        int open = top.FindIndex(s => s.IsBus && s.Clips.Count == 0 && (top.Count == 1 || s.Children.Count == 1));
        if (open < 0)
        {
          var largest = top.Where(s => s.IsBus && s.Clips.Count == 0).OrderByDescending(Count).FirstOrDefault();
          if (largest == null || top.Count >= 6 || top.Count - 1 + largest.Children.Count > 10) break;
          open = top.IndexOf(largest);
        }
        var bus = top[open];
        top.RemoveAt(open);
        top.InsertRange(open, bus.Children);
      }
      _topStrips.Clear();
      _topStrips.AddRange(top);
      for (int i = 0; i < top.Count; i++) top[i].SetColour(ChannelStrip.Palette[i % ChannelStrip.Palette.Length], topLevel: true);
    }

    internal void ShowStrips()
    {
      StripPanel.Children.Clear();
      bool surround = s_output != MusicOutput.Stereo;
      void Add(ChannelStrip strip)
      {
        strip.SetSurround(surround);
        StripPanel.Children.Add(strip.Root);
        if (strip.Expanded)
          foreach (var child in strip.Children) Add(child);
      }
      foreach (var strip in _topStrips) Add(strip);
    }

    private void ExpandAll_Click(object sender, RoutedEventArgs e)
    {
      bool open = _strips.Any(s => s.IsBus && !s.Expanded);
      foreach (var s in _strips.Where(s => s.IsBus)) s.Expanded = open;
      ((HyperlinkButton)sender).Content = open ? "Close all groups" : "Open all groups";
      ShowStrips();
    }

    private void ResetMix_Click(object sender, RoutedEventArgs e)
    {
      foreach (var s in _strips) s.Reset();
      UpdateMix();
    }

    /// <summary>Each stem's level, pan and depth: the score's volumes of it and its buses plus the strips above it, mute and solo.</summary>
    internal void UpdateMix()
    {
      if (_score == null) return;
      bool anySolo = _strips.Any(s => s.Solo);
      var mix = new Dictionary<uint, MusicStemMix>();
      foreach (var stem in _score.Stems)
      {
        double db = 0, pan = 0, depth = 0;
        bool muted = false, soloed = false;
        for (var s = stem; s != null; s = s.Parent)
        {
          db += s.VolumeDb;
          if (_stripOf.TryGetValue(s, out var strip))
          {
            db += strip.Db;
            pan += strip.Pan;
            depth += strip.Depth;
            muted |= strip.Muted;
            soloed |= strip.Solo;
          }
        }
        mix[stem.Key] = new MusicStemMix
        {
          Gain = DbToGain(db),
          Muted = muted || anySolo && !soloed,
          Pan = (float)Math.Clamp(pan, -1, 1),
          Depth = (float)Math.Clamp(depth, 0, 1),
        };
      }
      _mixer.SetStemMix(mix);
    }

    internal async void Hit(ChannelStrip strip)
    {
      if (strip.Clips.Count == 0 || !await EnsureAudioAsync()) return;
      var clip = strip.NextHit();
      var audio = _audio!;
      if (await Task.Run(() => audio.Load(clip)) == null || _disposed) return;
      _mixer.Hit(clip);
      EnsurePlaying();
    }

    // ── master ───────────────────────────────────────────────────────────

    private void BuildMasterMeter()
    {
      MasterMeter.Children.Clear();
      MasterMeter.ColumnDefinitions.Clear();
      _masterBars.Clear();
      var names = _mixer.ChannelNames;
      for (int i = 0; i < names.Length; i++)
      {
        MasterMeter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = new Grid { Width = 7, Height = 40, Background = new SolidColorBrush(ColorHelper.FromArgb(48, 128, 128, 128)), CornerRadius = new CornerRadius(2) };
        var bar = new Rectangle { VerticalAlignment = VerticalAlignment.Bottom, Height = 0, Fill = new SolidColorBrush(ChannelStrip.MeterGreen) };
        back.Children.Add(bar);
        ToolTipService.SetToolTip(back, names[i]);
        Grid.SetColumn(back, i);
        MasterMeter.Children.Add(back);
        _masterBars.Add(bar);
      }
      _masterShown = new float[names.Length];
    }

    private void MasterSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
      s_master = e.NewValue;
      _mixer.Master = DbToGain(e.NewValue);
      if (MasterText != null) MasterText.Text = "Master " + e.NewValue.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " dB";
    }

    private void OutputBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      var output = (MusicOutput)Math.Clamp(OutputBox.SelectedIndex, 0, 2);
      if (_mixer == null || output == _mixer.Output || MasterMeter == null) return;
      s_output = output;
      // a new mixer for the other channels; the section that plays starts again in it
      var section = _playing ? _mixer.Moment(AudibleFrame()).Section : null;
      _player.Stop();
      _playing = _paused = false;
      _mixer = NewMixer(output);
      BuildMasterMeter();
      ShowStrips();
      UpdateMix();
      if (section != null) _ = StartAsync(section, MusicSwitchTiming.Now);
    }

    private void TimingBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => s_timing = Math.Max(0, TimingBox.SelectedIndex);

    private void Follow_Click(object sender, RoutedEventArgs e)
    {
      s_follow = FollowButton.IsChecked == true;
      _mixer.FollowSections = s_follow;
    }

    // ── playing ──────────────────────────────────────────────────────────

    private async Task<bool> EnsureAudioAsync()
    {
      if (_audio != null) return true;
      SectionText.Text = "Opening the score banks ...";
      string? why = null;
      var audio = await Task.Run(() => ScoreAudio.ForGame(out why));
      if (_disposed) return false;
      _audio = audio;
      if (audio == null)
      {
        SectionText.Text = "The music can't play";
        NextText.Text = why ?? "";
        return false;
      }
      return true;
    }

    private async Task StartAsync(MusicSection section, MusicSwitchTiming? timing = null, MusicStoryAction? grid = null)
    {
      int request = ++_request;
      _queued = _pads.FirstOrDefault(p => p.Section == section);
      if (!await EnsureAudioAsync() || request != _request) return;
      var audio = _audio!;
      var clips = MusicMixer.ClipsFor(section);
      int missing = clips.Count(c => !audio.HasBank(c));
      if (clips.Count > 0 && audio.Cached(clips[0]) == null && !_playing)
        SectionText.Text = "Loading " + section.Title + " ...";
      int failed = await Task.Run(() => audio.LoadAll(clips));
      if (_disposed || request != _request) return;
      // a story step with a sync grid of its own changes on it; else as the timing box says
      if (grid != null && grid.SyncCycle > 0) _mixer.ChangeOnGrid(section, grid.SyncCycle, grid.SyncAt);
      else _mixer.Change(section, timing ?? (MusicSwitchTiming)Math.Clamp(TimingBox.SelectedIndex, 0, 2));
      _lastStarted = section;
      EnsurePlaying();
      if (failed > 0)
        _context.ShowMessage("Some clips are missing", failed.ToString("N0") + " of " + clips.Count.ToString("N0") + " clips of " + section.Title +
                             " could not be decoded" + (missing > 0 ? " (" + missing.ToString("N0") + " of their banks are not in the game's audio archive)" : "") + ".", false);
    }

    private void EnsurePlaying()
    {
      Started?.Invoke(this, EventArgs.Empty);
      if (_paused)
      {
        _player.Play();
        _paused = false;
      }
      if (_playing) return;
      _player.Load(_mixer, _mixer.ChannelMask);
      _player.Play();
      _playing = true;
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
      if (_playing && !_paused)
      {
        _player.Pause();
        _paused = true;
        return;
      }
      if (_paused)
      {
        EnsurePlaying();
        return;
      }
      var pad = _current ?? _pads.Where(p => !p.Section.IsFollowUp && (_bank == null || p.Section.Bank == _bank)).OrderBy(p => p.Section.Number).FirstOrDefault()
                         ?? _pads.FirstOrDefault();
      if (pad != null) _ = StartAsync(pad.Section);
    }

    /// <summary>
    /// Starts a section that plays <paramref name="clip"/>'s track: one that starts it (an event of its own first), else
    /// one that reaches it later. <paramref name="alone"/>: only its stem plays (solo).
    /// </summary>
    internal void PlayInContext(MusicClip clip, bool alone)
    {
      if (_score == null) return;
      bool Same(MusicClip c) => c.Container == clip.Container && c.StreamId == clip.StreamId;
      var section = _score.Sections.Where(s => s.Layers.Any(Same)).OrderBy(s => s.IsFollowUp).ThenBy(s => s.Number).FirstOrDefault()
                    ?? _score.Sections.Where(s => s.Reachable.Any(Same)).OrderBy(s => s.IsFollowUp).ThenBy(s => s.Number).FirstOrDefault();
      if (section == null) return;
      foreach (var s in _strips) s.Reset();
      if (alone && clip.Stem != null && _stripOf.TryGetValue(clip.Stem, out var strip))
      {
        strip.Solo = true;
        for (var p = strip.Parent; p != null; p = p.Parent) p.Expanded = true;
        ShowStrips();
      }
      UpdateMix();
      _ = StartAsync(section, MusicSwitchTiming.Now);
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => StopMusic();

    /// <summary>Stops the music (also when the audio viewer plays a track).</summary>
    public void StopMusic()
    {
      _request++;
      _player.Stop();
      _mixer.Reset();
      _lastStarted = null;
      foreach (var s in _flow) s.SetResult("", false);
      _playing = _paused = false;
      _queued = _current = null;
      Tick();
    }

    private long AudibleFrame() => (long)(_player.Position.TotalSeconds * MusicMixer.Rate);

    // ── what plays: transport, pads, lanes, meters (about 30 times a second) ──

    private void Tick()
    {
      if (_disposed || PositionText == null) return;
      var now = DateTime.UtcNow;
      double dt = Math.Clamp((now - _lastTick).TotalSeconds, 0, 0.2);
      _lastTick = now;
      var moment = _playing ? _mixer.Moment(AudibleFrame()) : null;
      var section = moment?.Section;

      PlayIcon.Glyph = _playing && !_paused ? "" : "";
      if (section != null)
      {
        double bar = section.SecondsPerBar;
        int bars = (int)(moment!.Seconds / bar);
        int beat = (int)((moment.Seconds - bars * bar) / section.SecondsPerBeat);
        PositionText.Text = (bars + 1).ToString(CultureInfo.InvariantCulture) + "." + (beat + 1).ToString(CultureInfo.InvariantCulture);
        TempoText.Text = section.Tempo.ToString("0.#", CultureInfo.InvariantCulture) + " BPM · " + section.BeatsPerBar + "/4" + (_paused ? " · paused" : "");
        SectionText.Text = section.Title;
        if (moment.Next != null)
        {
          int barsLeft = (int)Math.Ceiling(moment.NextIn / bar - 1e-6);
          NextText.Text = "Next: " + moment.Next.Title + "  in " + (barsLeft <= 1 ? moment.NextIn.ToString("0.0", CultureInfo.InvariantCulture) + " s" : barsLeft + " bars");
          NextBar.Visibility = Visibility.Visible;
          double total = section.Follow == moment.Next && section.FollowBeats > 0 ? section.FollowBeats * section.SecondsPerBeat : Math.Max(moment.NextIn, bar);
          NextBar.Value = Math.Clamp(1 - moment.NextIn / Math.Max(total, 1e-3), 0, 1);
        }
        else
        {
          NextText.Text = section.Follow == null ? "Loops until you pick the next event" : "Follow on is off: it loops";
          NextBar.Visibility = Visibility.Collapsed;
        }
      }
      else if (!_playing)
      {
        PositionText.Text = "1.1";
        TempoText.Text = "";
        NextBar.Visibility = Visibility.Collapsed;
      }

      // pads: the one that plays has a ring, the one that waits for its bar blinks
      if (section != null) _current = _pads.FirstOrDefault(p => p.Section == section) ?? _pads.FirstOrDefault(p => p.Parts.Contains(section)) ?? _current;
      if (_queued != null && section == _queued.Section) _queued = null;
      bool blink = now.Millisecond < 500;
      foreach (var pad in _pads) pad.SetState(_playing && pad == _current && section != null, pad == _queued, blink, pad == _current ? section : null);

      // meters and lanes
      var levels = StripLevels(moment);
      bool anySolo = _strips.Any(s => s.Solo);
      foreach (var strip in _strips)
        strip.ShowLevel(levels.TryGetValue(strip, out var level) ? level : (0f, 0f), dt, moment != null && moment.Voices.Any(v => !v.Fading && Under(v.Clip.Stem, strip.Stem)),
                        silent: IsSilenced(strip, anySolo));
      for (int i = 0; i < _masterBars.Count; i++)
      {
        float level = moment != null && i < moment.Master.Length ? moment.Master[i] : 0f;
        _masterShown[i] = ChannelStrip.Fall(_masterShown[i], level, dt);
        _masterBars[i].Height = 40 * ChannelStrip.MeterHeight(_masterShown[i]);
        ((SolidColorBrush)_masterBars[i].Fill).Color = ChannelStrip.MeterColour(_masterShown[i]);
      }
      DrawLanes(moment);
    }

    /// <summary>Each strip's level: that of its own stem and of every stem under it (the loudest).</summary>
    private Dictionary<ChannelStrip, (float, float)> StripLevels(MusicMoment? moment)
    {
      var result = new Dictionary<ChannelStrip, (float, float)>();
      if (moment == null) return result;
      foreach (var (key, level) in moment.Stems)
      {
        if (!_stemByKey.TryGetValue(key, out var stem)) continue;
        for (var s = stem; s != null; s = s.Parent)
        {
          if (!_stripOf.TryGetValue(s, out var strip)) continue;
          result.TryGetValue(strip, out var old);
          result[strip] = (Math.Max(old.Item1, level.left), Math.Max(old.Item2, level.right));
        }
      }
      return result;
    }

    private static bool Under(MusicStem? stem, MusicStem bus)
    {
      for (var s = stem; s != null; s = s.Parent) if (s == bus) return true;
      return false;
    }

    // ── lanes: zoom, scroll, follow ─────────────────────────────────────

    private double _barsShown = 8;
    private double _zoom;                     // 0 = everything in the lanes, 100 = one bar
    private bool _followView = true;
    private double _viewFrom;                 // seconds after the section's start, when not following
    private double _shownFrom, _shownSpan;    // what the lanes show now
    private MusicSection? _shownSection;
    private double? _dragX;
    private bool _dragged;
    private double _dragFrom;
    private readonly List<MusicStem> _laneStems = new List<MusicStem>();
    private readonly Dictionary<MusicStem, (ToggleButton mute, ToggleButton solo)> _laneButtons = new Dictionary<MusicStem, (ToggleButton, ToggleButton)>();

    private void Lanes_SizeChanged(object sender, SizeChangedEventArgs e) => DrawLanes(_playing ? _mixer.Moment(AudibleFrame()) : null);

    private void ZoomSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e) => _zoom = e.NewValue;

    /// <summary>
    /// How many bars hold everything the lanes show now: the section up to its follow (or up to where the next one
    /// starts), each clip to its end (a looping clip once round), and the next section's clips as far as they go.
    /// </summary>
    private static double FitBars(MusicMoment moment)
    {
      var section = moment.Section!;
      double end = 4 * section.SecondsPerBar;
      if (moment.Next != null) end = Math.Max(end, moment.Seconds + moment.NextIn);
      else if (section.Follow != null && section.FollowBeats > 0) end = Math.Max(end, section.FollowBeats * section.SecondsPerBeat);
      foreach (var v in moment.Voices.Where(v => !v.Fading)) end = Math.Max(end, v.Started + v.Length);
      end = Math.Max(end, moment.Seconds);
      return Math.Max(1, Math.Ceiling(end / section.SecondsPerBar - 1e-6));
    }

    private void FollowView_Click(object sender, RoutedEventArgs e) => _followView = FollowViewButton.IsChecked == true;

    private void Scroll(double seconds)
    {
      _followView = false;
      FollowViewButton.IsChecked = false;
      _viewFrom = Math.Max(0, (_shownSpan > 0 ? _shownFrom : _viewFrom) + seconds);
    }

    /// <summary>Ctrl + wheel zooms (around the pointer), Shift + wheel or the wheel over the bars scrolls along the bars.</summary>
    private void Lanes_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
      var point = e.GetCurrentPoint(RulerCanvas);
      int delta = point.Properties.MouseWheelDelta;
      var keys = e.KeyModifiers;
      bool overRuler = point.Position.Y >= 0 && point.Position.Y <= RulerCanvas.ActualHeight;
      if ((keys & Windows.System.VirtualKeyModifiers.Control) != 0)
      {
        ZoomSlider.Value = Math.Clamp(ZoomSlider.Value + (delta > 0 ? 8 : -8), 0, 100);
        e.Handled = true;
      }
      else if ((keys & Windows.System.VirtualKeyModifiers.Shift) != 0 || point.Properties.IsHorizontalMouseWheel || overRuler)
      {
        double bar = _shownSection?.SecondsPerBar ?? 2;
        Scroll((point.Properties.IsHorizontalMouseWheel ? 1 : -1) * Math.Sign(delta) * Math.Max(1, _barsShown / 8) * bar);
        e.Handled = true;
      }
    }

    private void Lanes_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
      var element = (UIElement)sender;
      _dragX = e.GetCurrentPoint(RulerCanvas).Position.X;
      _dragged = false;
      _dragFrom = _shownFrom;
      element.CapturePointer(e.Pointer);
    }

    private void Lanes_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
      if (_dragX is not double start || _shownSpan <= 0) return;
      double x = e.GetCurrentPoint(RulerCanvas).Position.X;
      if (Math.Abs(x - start) < 3 && !_dragged) return;
      _dragged = true;
      _followView = false;
      FollowViewButton.IsChecked = false;
      _viewFrom = Math.Max(0, _dragFrom - (x - start) / Math.Max(100, RulerCanvas.ActualWidth) * _shownSpan);
    }

    /// <summary>A click (no drag) on the bars or the lanes jumps there; a drag scrolls.</summary>
    private void Lanes_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
      if (_dragX != null && !_dragged && _playing && _shownSection != null && _shownSpan > 0)
      {
        double x = e.GetCurrentPoint(RulerCanvas).Position.X;
        double width = Math.Max(100, RulerCanvas.ActualWidth - 6);
        _mixer.Jump(_shownFrom + Math.Clamp(x, 0, width) / width * _shownSpan);
      }
      _dragX = null;
      ((UIElement)sender).ReleasePointerCaptures();
    }

    /// <summary>The row heads (name, mute, solo): made again only when other stems play.</summary>
    private void UpdateLaneHeads(List<MusicStem> stems)
    {
      if (!stems.SequenceEqual(_laneStems))
      {
        _laneStems.Clear();
        _laneStems.AddRange(stems);
        LaneHeaders.Children.Clear();
        _laneButtons.Clear();
        foreach (var stem in stems)
        {
          var row = new Grid { Height = LaneHeight, Padding = new Thickness(8, 0, 4, 0), ColumnSpacing = 3 };
          row.ColumnDefinitions.Add(new ColumnDefinition());
          row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
          row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
          var name = new TextBlock { Text = stem.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
          ToolTipService.SetToolTip(name, StemPath(stem));
          row.Children.Add(name);
          var strip = _stripOf.TryGetValue(stem, out var s) ? s : null;
          ToggleButton Small(string text, string tip, int column)
          {
            var b = new ToggleButton { Content = text, FontSize = 10, Padding = new Thickness(5, 0, 5, 0), MinWidth = 0, MinHeight = 0, Height = 20, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(b, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, stem.Name + " " + tip.ToLowerInvariant());
            Grid.SetColumn(b, column);
            row.Children.Add(b);
            return b;
          }
          var mute = Small("M", "Mute", 1);
          var solo = Small("S", "Solo", 2);
          if (strip != null)
          {
            mute.Click += (o, e) => { strip.SetMuted(mute.IsChecked == true); UpdateMix(); };
            solo.Click += (o, e) => { strip.Solo = solo.IsChecked == true; UpdateMix(); };
          }
          else
          {
            mute.IsEnabled = solo.IsEnabled = false;
          }
          _laneButtons[stem] = (mute, solo);
          LaneHeaders.Children.Add(row);
        }
      }
      foreach (var (stem, (mute, solo)) in _laneButtons)
      {
        if (!_stripOf.TryGetValue(stem, out var strip)) continue;
        if (mute.IsChecked != strip.Muted) mute.IsChecked = strip.Muted;
        if (solo.IsChecked != strip.Solo) solo.IsChecked = strip.Solo;
      }
    }

    /// <summary>
    /// The lanes: a row per stem that plays (and, faint, those of the section that comes next), each clip a block on
    /// the bars of the section, a line where the music is. Following, the bars are shown a page at a time.
    /// </summary>
    private void DrawLanes(MusicMoment? moment)
    {
      RulerCanvas.Children.Clear();
      LaneCanvas.Children.Clear();
      var section = moment?.Section;
      LaneHint.Visibility = section == null ? Visibility.Visible : Visibility.Collapsed;
      double width = Math.Max(100, RulerCanvas.ActualWidth - 6);
      if (section == null)
      {
        LaneCanvas.Height = 10;
        UpdateLaneHeads(new List<MusicStem>());
        _shownSection = null;
        return;
      }
      if (section != _shownSection && _shownSection != null && !_followView) _viewFrom = 0;
      _shownSection = section;
      // the zoom: from everything (0) to one bar (100), evenly on a log scale
      double fit = FitBars(moment!);
      _barsShown = Math.Max(1, Math.Round(fit * Math.Pow(1 / fit, _zoom / 100), 1));
      double bar = section.SecondsPerBar, span = _barsShown * bar;
      double from = _followView ? Math.Floor(moment!.Seconds / span) * span : _viewFrom;
      _shownFrom = from;
      _shownSpan = span;
      ZoomText.Text = _barsShown.ToString("0.#", CultureInfo.InvariantCulture) + (_barsShown == 1 ? " bar" : " bars");
      double X(double t) => Math.Clamp((t - from) / span, 0, 1) * width;
      var secondary = ThemeBrush("TextFillColorSecondaryBrush");
      var grid = ThemeBrush("DividerStrokeColorDefaultBrush");

      // bar numbers: every bar, or every 2nd, 4th ... when there are many
      int firstBar = (int)Math.Floor(from / bar), lastBar = (int)Math.Ceiling((from + span) / bar);
      int every = Math.Max(1, (int)Math.Pow(2, Math.Ceiling(Math.Log2(Math.Max(1, _barsShown / 16)))));
      for (int b = firstBar; b <= lastBar; b++)
      {
        double x = X(b * bar);
        if (b * bar < from - 1e-6 || b * bar > from + span + 1e-6) continue;
        bool labelled = b % every == 0;
        if (labelled && b * bar < from + span - 1e-6)
        {
          var label = new TextBlock { Text = (b + 1).ToString(CultureInfo.InvariantCulture), FontSize = 11, Foreground = secondary };
          Canvas.SetLeft(label, x + 3);
          Canvas.SetTop(label, 6);
          RulerCanvas.Children.Add(label);
        }
        var tick = new Rectangle { Width = 1, Height = labelled ? 28 : 10, Fill = grid };
        Canvas.SetLeft(tick, x);
        Canvas.SetTop(tick, labelled ? 0 : 18);
        RulerCanvas.Children.Add(tick);
      }

      double switchAt = moment!.Next != null ? moment.Seconds + moment.NextIn : double.MaxValue;
      var rows = new List<(MusicStem stem, List<(double start, double end, bool loops, double loopLen, bool ghost, MusicClip clip)> blocks)>();
      void AddBlock(MusicStem? stem, double start, double end, bool loops, double loopLen, bool ghost, MusicClip clip)
      {
        if (stem == null) return;
        var row = rows.FirstOrDefault(r => r.stem == stem);
        if (row.stem == null) { row = (stem, new List<(double, double, bool, double, bool, MusicClip)>()); rows.Add(row); }
        if (end > from && start < from + span) row.blocks.Add((start, end, loops, loopLen, ghost, clip));
      }
      foreach (var v in moment.Voices.Where(v => !v.Fading))
      {
        double end = v.Loops ? double.MaxValue : v.Started + v.Length;
        AddBlock(v.Clip.Stem, v.Started, Math.Min(end, switchAt), v.Loops, v.Length, false, v.Clip);
      }
      if (moment.Next != null && switchAt < from + span)
        foreach (var clip in moment.Next.Layers.Where(c => c.HasTrack))
          AddBlock(clip.Stem, switchAt, double.MaxValue, true, 0, true, clip);
      rows = rows.OrderBy(r => _score?.Stems.IndexOf(r.stem) ?? 0).ToList();
      UpdateLaneHeads(rows.Select(r => r.stem).ToList());

      for (int i = 0; i < rows.Count; i++)
      {
        var (stem, blocks) = rows[i];
        double y = i * LaneHeight;
        var colour = _stripOf.TryGetValue(stem, out var strip) ? strip.Colour : ChannelStrip.Palette[0];
        bool silent = strip != null && IsSilenced(strip, _strips.Any(s => s.Solo));
        foreach (var (start, end, loops, loopLen, ghost, clip) in blocks)
        {
          double x1 = X(start), x2 = X(Math.Min(end, from + span));
          if (x2 - x1 < 2) continue;
          var block = new Border
          {
            Width = x2 - x1 - 1, Height = LaneHeight - 6, CornerRadius = new CornerRadius(3), Opacity = silent ? 0.3 : 1,
            Background = new SolidColorBrush(ColorHelper.FromArgb((byte)(ghost ? 50 : 210), colour.R, colour.G, colour.B)),
            BorderBrush = new SolidColorBrush(colour), BorderThickness = new Thickness(ghost ? 1 : 0),
          };
          if (x2 - x1 > 40)
            block.Child = new TextBlock
            {
              Text = ghost ? "next" : loops ? "⟳ loop" : "once",
              FontSize = 11, Foreground = new SolidColorBrush(ghost ? colour : Colors.White), Margin = new Thickness(5, 2, 2, 0),
              TextTrimming = TextTrimming.CharacterEllipsis,
            };
          ToolTipService.SetToolTip(block, stem.Name + ": " + MusicData.ShortBank(clip.Bank) + " / 0x" + clip.StreamId.ToString("X8", CultureInfo.InvariantCulture) +
                                           (loops ? ", loops" : ", plays once") + (clip.Next != null ? ", then another clip after " + clip.NextBeats.ToString("0.##", CultureInfo.InvariantCulture) + " beats" : ""));
          Canvas.SetLeft(block, x1);
          Canvas.SetTop(block, y + 3);
          LaneCanvas.Children.Add(block);
          // where a looping clip starts again
          if (loops && !ghost && loopLen > 0.5 && span / loopLen < 200)
            for (double t = start + loopLen; t < Math.Min(end, from + span); t += loopLen)
            {
              if (t <= from) continue;
              var mark = new Rectangle { Width = 1, Height = LaneHeight - 6, Fill = new SolidColorBrush(ColorHelper.FromArgb(160, 255, 255, 255)) };
              Canvas.SetLeft(mark, X(t));
              Canvas.SetTop(mark, y + 3);
              LaneCanvas.Children.Add(mark);
            }
        }
      }
      LaneCanvas.Height = Math.Max(10, rows.Count * LaneHeight);
      if (moment.Seconds >= from && moment.Seconds <= from + span)
      {
        var head = new Rectangle { Width = 2, Height = Math.Max(LaneCanvas.Height, 10), Fill = ThemeBrush("AccentFillColorDefaultBrush") };
        Canvas.SetLeft(head, X(moment.Seconds) - 1);
        LaneCanvas.Children.Add(head);
        var headTop = new Rectangle { Width = 2, Height = 28, Fill = ThemeBrush("AccentFillColorDefaultBrush") };
        Canvas.SetLeft(headTop, X(moment.Seconds) - 1);
        RulerCanvas.Children.Add(headTop);
      }
    }

    /// <summary>Whether a strip is not heard: it or a group above it is muted, or other strips are soloed.</summary>
    private static bool IsSilenced(ChannelStrip strip, bool anySolo)
    {
      for (var s = strip; s != null; s = s.Parent) if (s.Muted) return true;
      return anySolo && !IsSoloed(strip) && !strip.Children.Any(HasSoloUnder);
    }

    private static bool HasSoloUnder(ChannelStrip strip) => strip.Solo || strip.Children.Any(HasSoloUnder);

    private static bool IsSoloed(ChannelStrip strip)
    {
      for (var s = strip; s != null; s = s.Parent) if (s.Solo) return true;
      return false;
    }

    internal static string StemPath(MusicStem stem)
    {
      var parts = new List<string>();
      for (var s = stem; s != null && s.Parent != null; s = s.Parent) parts.Insert(0, s.Name);
      return parts.Count > 0 ? string.Join(" / ", parts) : stem.Name;
    }

    public void Dispose()
    {
      if (_disposed) return;
      _disposed = true;
      _timer.Stop();
      _player.Dispose();
    }
  }

  /// <summary>Names of GTA VI's interactive music files.</summary>
  internal static class MusicNames
  {
    /// <summary>The archives of the score banks (audio.rpf\sfx\Core.Score.rpf, Core.Score.Stems.rpf).</summary>
    public static bool IsScoreArchive(string name) =>
      name.Equals("Core.Score.rpf", StringComparison.OrdinalIgnoreCase) || name.Equals("Core.Score.Stems.rpf", StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>The pads of one mission.</summary>
  public sealed class MusicPadGroup : List<MusicPad>
  {
    public MusicPadGroup(string header, IEnumerable<MusicPad> pads) : base(pads) => Header = header;
    public string Header { get; }
    public override string ToString() => Header;
  }

  /// <summary>
  /// A pad: a section and the events that start it. Its colour is read from the event's name (calm, alert, action,
  /// end) - a reading aid, not data of the game.
  /// </summary>
  /// <summary>A step of the mission flow: a story music event the scripts trigger, with its choices.</summary>
  public sealed class MusicFlowStep : INotifyPropertyChanged
  {
    internal MusicFlowStep(MusicStoryEvent ev, int cut)
    {
      Event = ev;
      string Short(MusicSection s) => s.Title.Length > cut + 2 && !s.Title.StartsWith("FA_", StringComparison.Ordinal) ? s.Title.Substring(cut)
                                     : s.Title.StartsWith("FA_", StringComparison.Ordinal) && s.Title.Length > cut + 5 ? s.Title.Substring(3 + cut) : s.Title;
      Title = string.Join("  /  ", ev.Sections.Take(3).Select(s => Short(s).Replace('_', ' '))) + (ev.Sections.Count > 3 ? "  ..." : "");
      var lines = MusicStory.Describe(ev);
      Detail = ev.Chooses ? string.Join("\n", lines) : "";
      Tip = "A step the mission's scripts trigger (" + ev.Key.ToString("X8", CultureInfo.InvariantCulture) + ")\n" + string.Join("\n", lines) +
            (ev.Chooses ? "\n\nA choice is made from what played before, as in the game; a condition on the mission's state (not in the music files) takes the first way." : "");
      Fill = new SolidColorBrush(MusicPad.ColourOf(ev.Sections[0].Title));
      Stage = ev.Stages.Count == 0 ? "" : "Mission stage: " + string.Join(", ", ev.Stages.Select(h => RageLib.GtaVI.Scripting.ScriptTypesVI.LookupHashString(h) ?? "0x" + h.ToString("X8", CultureInfo.InvariantCulture)));
      if (Stage.Length > 0) Tip = Stage + " (the game starts it when the mission enters this stage)\n" + Tip;
    }

    /// <summary>The mission stages that start it ("Mission stage: outrocs"), or empty.</summary>
    public string Stage { get; }
    public Visibility StageVisibility => Stage.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public MusicStoryEvent Event { get; }
    public string Title { get; }
    public string Detail { get; }
    public string Tip { get; private set; }
    public Brush Fill { get; }
    public Visibility ChoiceVisibility => Event.Chooses ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DetailVisibility => Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string Result { get; private set; } = "";
    public Visibility ResultVisibility => Result.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public double MarkOpacity { get; private set; } = 0.55;

    /// <summary>Shows what the last run chose (empty: none) and marks the step that ran last.</summary>
    internal void SetResult(string result, bool last)
    {
      Result = result;
      MarkOpacity = last ? 1 : 0.55;
      PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Result)));
      PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ResultVisibility)));
      PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarkOpacity)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
  }

  public sealed class MusicPad : INotifyPropertyChanged
  {
    private static readonly (string kind, Windows.UI.Color colour, string[] words)[] Kinds =
    {
      ("end", ColorHelper.FromArgb(255, 0x5F, 0x5E, 0x5A), new[] { "DEAD", "KILLED", "END", "OFF", "SILENCE", "FADE", "STOP", "BLANK", "OUTRO", "PASSED", "FAIL", "LOSING", "EXIT" }),
      ("action", ColorHelper.FromArgb(255, 0xA3, 0x2D, 0x2D), new[] { "ACTION", "INTENSE", "HIGH", "SHOOTOUT", "COMBAT", "CHASE", "FIGHT", "SIEGE", "KILL", "ESCAPE", "WANTED_3", "WANTED_4", "WANTED_5", "SPREE", "ATTACK", "AMBUSH" }),
      ("alert", ColorHelper.FromArgb(255, 0xB5, 0x6A, 0x10), new[] { "ALERT", "HEAT", "MED", "WANTED", "DISCOVER", "SPOTTED", "TENSION", "RISER", "BUILD", "SUSPICI" }),
      ("calm", ColorHelper.FromArgb(255, 0x18, 0x5F, 0xA5), new[] { "SNEAK", "STEALTH", "LOW", "CALM", "AMB", "INTRO", "SEARCH", "WAIT", "DRIVE", "START", "ARRIVE" }),
    };
    private static readonly Windows.UI.Color Other = ColorHelper.FromArgb(255, 0x53, 0x4A, 0xB7);

    /// <summary>The colours and what they stand for, for the legend.</summary>
    internal static IEnumerable<(string kind, Windows.UI.Color colour)> Legend =>
      new[] { ("calm", Kinds[3].colour), ("alert", Kinds[2].colour), ("action", Kinds[1].colour), ("end", Kinds[0].colour), ("other", Other) };

    /// <summary>The colour a name reads as (the pads' colours).</summary>
    internal static Windows.UI.Color ColourOf(string name)
    {
      string upper = name.ToUpperInvariant();
      var kind = Kinds.FirstOrDefault(k => k.words.Any(w => upper.Contains(w, StringComparison.Ordinal)));
      return kind.kind != null ? kind.colour : Other;
    }
    private static readonly Brush NoRing = new SolidColorBrush(Colors.Transparent);
    private static readonly Brush PlayingRing = new SolidColorBrush(Colors.White);
    private static readonly Brush QueuedRing = new SolidColorBrush(ColorHelper.FromArgb(200, 255, 255, 255));

    private bool _playing, _queued, _blink;

    internal MusicPad(MusicSection section, string group, List<MusicSection> parts, MusicSection? loopsBackTo)
    {
      Section = section;
      Group = group;
      Parts = parts;
      LoopsBackTo = loopsBackTo;
      EventName = section.Events.FirstOrDefault(e => !e.StartsWith("FA_", StringComparison.Ordinal)) ?? section.Events.FirstOrDefault() ?? "";
      string upper = (EventName.Length > 0 ? EventName : section.Title).ToUpperInvariant();
      var kind = Kinds.FirstOrDefault(k => k.words.Any(w => upper.Contains(w, StringComparison.Ordinal)));
      Fill = new SolidColorBrush(kind.kind != null ? kind.colour : Other);
      Kind = kind.kind ?? "other";
      int stems = section.Layers.Count(c => c.HasTrack);
      _baseDetail = Detail = stems + (stems == 1 ? " stem" : " stems") + (section.Follow != null ? " · goes on" : " · loops");
      Tip = (section.Events.Count > 0 ? string.Join(", ", section.Events) : section.Title) + "\n" +
            section.Tempo.ToString("0.#", CultureInfo.InvariantCulture) + " BPM, " + stems + " stems" +
            (section.Follow != null ? ", then " + section.Follow.Title : "") + "\nColour read from the name: " + Kind;
      Label = section.Title;
    }

    public MusicSection Section { get; }
    public string Group { get; }
    internal string EventName { get; }
    public string Kind { get; }
    public string Label { get; private set; }
    private readonly string _baseDetail;
    public string Detail { get; private set; }
    /// <summary>The parts the music goes through by itself after this one (FA_ ...).</summary>
    public List<MusicSection> Parts { get; }
    /// <summary>The part the last one goes back to, if the parts repeat.</summary>
    public MusicSection? LoopsBackTo { get; }
    public Visibility PartsVisibility => Parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string PartsLabel => (Parts.Count + 1).ToString(CultureInfo.InvariantCulture) + " parts";
    public string PartsName => "Parts of " + Label;
    public string Tip { get; }
    public Brush Fill { get; }
    public Brush Ring => _playing ? PlayingRing : _queued ? QueuedRing : NoRing;
    public Thickness RingThickness => new Thickness(_playing ? 3 : _queued ? 2 : 0);
    public double Opacity => _queued && _blink ? 0.55 : 1.0;

    /// <summary>The label without the mission's prefix (the first <paramref name="cut"/> characters, after "FA_").</summary>
    internal void SetLabel(int cut)
    {
      string name = EventName.Length > 0 ? EventName : Section.Title;
      bool follow = name.StartsWith("FA_", StringComparison.Ordinal);
      if (follow) name = name.Substring(3);
      if (cut > 0 && cut < name.Length) name = name.Substring(cut);
      Label = (follow ? "→ " : "") + name.Replace('_', ' ');
    }

    internal void SetState(bool playing, bool queued, bool blink, MusicSection? at = null)
    {
      // while one of its parts plays: which one
      int part = at == null || at == Section ? 0 : Parts.IndexOf(at) + 1;
      string detail = playing && part > 0 ? "part " + (part + 1).ToString(CultureInfo.InvariantCulture) + " of " + (Parts.Count + 1).ToString(CultureInfo.InvariantCulture) : _baseDetail;
      if (detail != Detail)
      {
        Detail = detail;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail)));
      }
      bool changed = playing != _playing || queued != _queued || queued && blink != _blink;
      _playing = playing;
      _queued = queued;
      _blink = blink;
      if (!changed) return;
      PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Ring)));
      PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RingThickness)));
      PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Opacity)));
    }

    public override string ToString() => Label;
    public event PropertyChangedEventHandler? PropertyChanged;
  }

  /// <summary>
  /// A channel strip: a stem or a bus of stems, with a meter (left, right), a fader, pan, front / back (5.1, 7.1),
  /// mute, solo, and a button that plays one of its clips once on top. A bus strip opens to the strips under it.
  /// </summary>
  internal sealed class ChannelStrip
  {
    internal static readonly Windows.UI.Color[] Palette =
    {
      ColorHelper.FromArgb(255, 0x1D, 0x9E, 0x75), ColorHelper.FromArgb(255, 0x37, 0x8A, 0xDD), ColorHelper.FromArgb(255, 0xD8, 0x5A, 0x30),
      ColorHelper.FromArgb(255, 0x7F, 0x77, 0xDD), ColorHelper.FromArgb(255, 0xD4, 0x53, 0x7E), ColorHelper.FromArgb(255, 0xBA, 0x75, 0x17),
      ColorHelper.FromArgb(255, 0x63, 0x99, 0x22), ColorHelper.FromArgb(255, 0x88, 0x87, 0x80),
    };
    internal static readonly Windows.UI.Color MeterGreen = ColorHelper.FromArgb(255, 0x1D, 0x9E, 0x75);
    private const double MeterHeightPx = 96;

    private readonly MusicPlayerView _view;
    private readonly Rectangle _meterL, _meterR, _holdL, _holdR;
    private readonly Slider _fader, _pan, _depth;
    private readonly TextBlock _dbText, _panText, _depthText;
    private readonly ToggleButton _mute, _solo;
    private readonly StackPanel _depthPanel;
    private readonly Rectangle _active;
    private readonly Button? _expand;
    private float _shownL, _shownR, _holdLevelL, _holdLevelR;
    private double _holdAge;
    private int _hit;
    private bool _updating;

    public ChannelStrip(MusicStem stem, bool isBus, ChannelStrip? parent, List<MusicClip> clips, Windows.UI.Color colour, MusicPlayerView view)
    {
      Stem = stem;
      IsBus = isBus;
      Parent = parent;
      Clips = clips;
      Colour = colour;
      _view = view;

      var panel = new StackPanel { Spacing = 4 };
      Root = new Border
      {
        Width = 84, Padding = new Thickness(5, 4, 5, 6), CornerRadius = new CornerRadius(6), Child = panel,
        Background = (Brush)Application.Current.Resources[parent == null ? "CardBackgroundFillColorDefaultBrush" : "CardBackgroundFillColorSecondaryBrush"],
        BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], BorderThickness = new Thickness(1),
      };
      SetName(Root, stem.Name);

      _active = new Rectangle { Height = 4, Fill = new SolidColorBrush(colour), RadiusX = 2, RadiusY = 2, Opacity = 0.25 };
      panel.Children.Add(_active);
      var head = new Grid();
      head.ColumnDefinitions.Add(new ColumnDefinition());
      head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      var name = new TextBlock
      {
        Text = stem.Name, FontSize = 11, FontWeight = isBus ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
      };
      ToolTipService.SetToolTip(name, MusicPlayerView.StemPath(stem) +
                                      (stem.VolumeDb != 0 ? "  (" + stem.VolumeDb.ToString("+0.#;-0.#", CultureInfo.InvariantCulture) + " dB in the score)" : "") +
                                      (isBus ? "\nA bus: it sets everything under it." : "") + "\n" + clips.Count + " clips");
      head.Children.Add(name);
      if (isBus)
      {
        _expand = new Button
        {
          Padding = new Thickness(2), MinWidth = 0, MinHeight = 0, Content = new FontIcon { Glyph = "", FontSize = 10 },
          Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(_expand, "Show the strips under it");
        SetName(_expand, stem.Name + " open");
        _expand.Click += (s, e) => { Expanded = !Expanded; _view.ShowStrips(); };
        Grid.SetColumn(_expand, 1);
        head.Children.Add(_expand);
      }
      panel.Children.Add(head);

      // meter + fader
      var middle = new Grid { Height = MeterHeightPx, ColumnSpacing = 4 };
      middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      middle.ColumnDefinitions.Add(new ColumnDefinition());
      var meter = new Grid { ColumnSpacing = 2 };
      meter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
      meter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
      (_meterL, _holdL) = MeterColumn(meter, 0);
      (_meterR, _holdR) = MeterColumn(meter, 1);
      ToolTipService.SetToolTip(meter, "Level (left, right)");
      middle.Children.Add(meter);
      // the fader runs on a position 0..1 (see FaderDb): +6 dB at the top, silence at the bottom
      _fader = new Slider
      {
        Orientation = Orientation.Vertical, Minimum = 0, Maximum = 1, StepFrequency = 0.001, SmallChange = 0.01, LargeChange = 0.05,
        Value = FaderZero, IsThumbToolTipEnabled = false, Height = MeterHeightPx, HorizontalAlignment = HorizontalAlignment.Center,
      };
      SetName(_fader, stem.Name + " level");
      _fader.ValueChanged += (s, e) => { if (_updating) return; Db = FaderDb(e.NewValue); ShowValues(); _view.UpdateMix(); };
      _fader.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((s, e) => _fader.Value = FaderZero), true);
      Grid.SetColumn(_fader, 1);
      middle.Children.Add(_fader);
      panel.Children.Add(middle);
      _dbText = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
      panel.Children.Add(_dbText);

      // pan, front / back
      _panText = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
      _pan = new Slider { Minimum = -100, Maximum = 100, StepFrequency = 1, Value = 0 };
      SetName(_pan, stem.Name + " pan");
      ToolTipService.SetToolTip(_pan, "Pan: left / right (double-click: centre)");
      _pan.ValueChanged += (s, e) => { if (_updating) return; Pan = e.NewValue / 100; ShowValues(); _view.UpdateMix(); };
      _pan.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((s, e) => _pan.Value = 0), true);
      panel.Children.Add(_pan);
      panel.Children.Add(_panText);
      _depthPanel = new StackPanel();
      _depthText = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
      _depth = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 1, Value = 0 };
      SetName(_depth, stem.Name + " front back");
      ToolTipService.SetToolTip(_depth, "Front / back (5.1, 7.1; double-click: front)");
      _depth.ValueChanged += (s, e) => { if (_updating) return; Depth = e.NewValue / 100; ShowValues(); _view.UpdateMix(); };
      _depth.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((s, e) => _depth.Value = 0), true);
      _depthPanel.Children.Add(_depth);
      _depthPanel.Children.Add(_depthText);
      panel.Children.Add(_depthPanel);

      // mute, solo, hit
      var buttons = new Grid { ColumnSpacing = 3 };
      for (int i = 0; i < 3; i++) buttons.ColumnDefinitions.Add(new ColumnDefinition());
      _mute = new ToggleButton { Content = "M", Padding = new Thickness(0, 2, 0, 2), MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
      ToolTipService.SetToolTip(_mute, "Mute");
      SetName(_mute, stem.Name + " mute");
      _mute.Click += (s, e) => { Muted = _mute.IsChecked == true; _view.UpdateMix(); };
      _solo = new ToggleButton { Content = "S", Padding = new Thickness(0, 2, 0, 2), MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
      ToolTipService.SetToolTip(_solo, "Solo: only soloed strips play");
      SetName(_solo, stem.Name + " solo");
      _solo.Click += (s, e) => { _soloOn = _solo.IsChecked == true; _view.UpdateMix(); };
      buttons.Children.Add(_mute);
      Grid.SetColumn(_solo, 1);
      buttons.Children.Add(_solo);
      if (clips.Count > 0)
      {
        var hit = new Button { Padding = new Thickness(0, 2, 0, 2), MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch, Content = new FontIcon { Glyph = "\uE945", FontSize = 11 } };
        ToolTipService.SetToolTip(hit, "Fire one of its " + clips.Count + " clips once on top of the music, on the next beat (each click the next one)");
        SetName(hit, stem.Name + " play a clip");
        hit.Click += (s, e) => _view.Hit(this);
        Grid.SetColumn(hit, 2);
        buttons.Children.Add(hit);
      }
      panel.Children.Add(buttons);
      ShowValues();
    }

    private static void SetName(DependencyObject element, string name) =>
      Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    private static (Rectangle bar, Rectangle hold) MeterColumn(Grid meter, int column)
    {
      var back = new Grid { Background = new SolidColorBrush(ColorHelper.FromArgb(48, 128, 128, 128)), CornerRadius = new CornerRadius(2) };
      var bar = new Rectangle { VerticalAlignment = VerticalAlignment.Bottom, Height = 0, Fill = new SolidColorBrush(MeterGreen) };
      var hold = new Rectangle { VerticalAlignment = VerticalAlignment.Bottom, Height = 2, Fill = new SolidColorBrush(Colors.White), Opacity = 0 };
      back.Children.Add(bar);
      back.Children.Add(hold);
      Grid.SetColumn(back, column);
      meter.Children.Add(back);
      return (bar, hold);
    }

    public Border Root { get; }
    public MusicStem Stem { get; }
    public bool IsBus { get; }
    public ChannelStrip? Parent { get; }
    public List<ChannelStrip> Children { get; } = new List<ChannelStrip>();
    public List<MusicClip> Clips { get; }
    public Windows.UI.Color Colour { get; private set; }
    public double Db { get; private set; }

    // The fader's curve, as on a mixing desk: the gain grows exponentially with the position, from silence at the
    // bottom to +6 dB at the top. 0 dB sits at about 80 %, -15 dB at about 37 %, -40 dB at about 4 %, so most of the
    // travel is where the level is still heard.
    private const double FaderCurve = 3.4;
    private const double FaderTopDb = 6;
    private static readonly double FaderZero = FaderPosition(0);

    /// <summary>The level in dB at a fader position (0..1); negative infinity at the bottom.</summary>
    internal static double FaderDb(double position)
    {
      if (position <= 0) return double.NegativeInfinity;
      double share = (Math.Exp(FaderCurve * Math.Min(position, 1)) - 1) / (Math.Exp(FaderCurve) - 1);
      double db = FaderTopDb + 20 * Math.Log10(share);
      return Math.Abs(db) < 0.2 ? 0 : db;     // a small notch at 0 dB
    }

    /// <summary>The fader position (0..1) of a level in dB.</summary>
    internal static double FaderPosition(double db)
    {
      if (double.IsNegativeInfinity(db)) return 0;
      double share = Math.Pow(10, (Math.Min(db, FaderTopDb) - FaderTopDb) / 20);
      return Math.Log(1 + share * (Math.Exp(FaderCurve) - 1)) / FaderCurve;
    }

    /// <summary>The colour of this strip and the strips under it; a strip shown first has the plain card background.</summary>
    internal void SetColour(Windows.UI.Color colour, bool topLevel)
    {
      Colour = colour;
      ((SolidColorBrush)_active.Fill).Color = colour;
      Root.Background = (Brush)Application.Current.Resources[topLevel ? "CardBackgroundFillColorDefaultBrush" : "CardBackgroundFillColorSecondaryBrush"];
      foreach (var child in Children) child.SetColour(colour, false);
    }
    public double Pan { get; private set; }
    public double Depth { get; private set; }
    public bool Muted { get; private set; }

    /// <summary>Mutes or unmutes (from the lanes): the strip's button follows.</summary>
    internal void SetMuted(bool muted)
    {
      Muted = muted;
      _mute.IsChecked = muted;
    }

    private bool _soloOn;
    public bool Solo
    {
      get => _soloOn;
      set { _soloOn = value; _solo.IsChecked = value; }
    }

    private bool _expanded;
    public bool Expanded
    {
      get => _expanded;
      set
      {
        _expanded = value;
        if (_expand != null) ((FontIcon)_expand.Content).Glyph = value ? "" : "";
      }
    }

    internal MusicClip NextHit() => Clips[_hit++ % Clips.Count];

    internal void SetSurround(bool surround) => _depthPanel.Visibility = surround ? Visibility.Visible : Visibility.Collapsed;

    internal void Reset()
    {
      _updating = true;
      Db = Pan = Depth = 0;
      _fader.Value = FaderZero;
      _pan.Value = _depth.Value = 0;
      Muted = false;
      _mute.IsChecked = false;
      Solo = false;
      _updating = false;
      ShowValues();
    }

    private void ShowValues()
    {
      _dbText.Text = double.IsNegativeInfinity(Db) ? "-∞ dB"
        : (Db >= 0 ? "+" : "") + Db.ToString(Db > -10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " dB";
      int p = (int)Math.Round(Pan * 100);
      _panText.Text = p == 0 ? "C" : p < 0 ? "L " + (-p) : "R " + p;
      int d = (int)Math.Round(Depth * 100);
      _depthText.Text = d == 0 ? "Front" : d == 100 ? "Back" : "Back " + d;
    }

    /// <summary>Meters fall by 24 dB a second.</summary>
    internal static float Fall(float shown, float level, double dt)
    {
      if (level >= shown) return level;
      double db = 20 * Math.Log10(Math.Max(shown, 1e-5)) - 24 * dt;
      return (float)Math.Max(level, Math.Pow(10, db / 20));
    }

    /// <summary>The share of the meter for a level: -48 dB to 0 dB.</summary>
    internal static double MeterHeight(float level) => Math.Clamp((20 * Math.Log10(Math.Max(level, 1e-5)) + 48) / 48, 0, 1);

    internal static Windows.UI.Color MeterColour(float level) =>
      level >= 0.89f ? ColorHelper.FromArgb(255, 0xE2, 0x4B, 0x4A) : level >= 0.5f ? ColorHelper.FromArgb(255, 0xEF, 0x9F, 0x27) : MeterGreen;

    /// <summary>Shows a level (peak, left and right); the highest of the last second stays as a line.</summary>
    internal void ShowLevel((float left, float right) level, double dt, bool active, bool silent = false)
    {
      _shownL = Fall(_shownL, level.left, dt);
      _shownR = Fall(_shownR, level.right, dt);
      _holdAge += dt;
      if (_holdAge > 1.0) { _holdLevelL = _holdLevelR = 0; _holdAge = 0; }
      _holdLevelL = Math.Max(_holdLevelL, level.left);
      _holdLevelR = Math.Max(_holdLevelR, level.right);
      Set(_meterL, _holdL, _shownL, _holdLevelL, silent);
      Set(_meterR, _holdR, _shownR, _holdLevelR, silent);
      _active.Opacity = active ? 1 : 0.25;
    }

    private static readonly Windows.UI.Color MeterGrey = ColorHelper.FromArgb(255, 0x9A, 0x99, 0x93);

    /// <summary>A meter; grey while its strip is not heard (muted, or others soloed).</summary>
    private static void Set(Rectangle bar, Rectangle hold, float shown, float held, bool silent)
    {
      bar.Height = MeterHeightPx * MeterHeight(shown);
      ((SolidColorBrush)bar.Fill).Color = silent ? MeterGrey : MeterColour(shown);
      double h = MeterHeightPx * MeterHeight(held);
      hold.Opacity = held > 0.001 ? 0.9 : 0;
      hold.Margin = new Thickness(0, 0, 0, Math.Max(0, h - 2));
    }
  }
}

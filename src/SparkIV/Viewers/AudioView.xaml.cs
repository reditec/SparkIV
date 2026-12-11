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
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using RageLib.Audio;
using RageLib.GtaVI.Audio;
using SparkIV.WinUI.Model;
using VirtualKey = Windows.System.VirtualKey;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>
  /// An audio bank of any game SparkIV reads (GTA IV's .ivaud, GTA VI's .awc): its tracks, playback and
  /// export. In GTA IV waves named NAME_LEFT / NAME_RIGHT (/ _CENTRE / _LS / _RS) also play as one stereo,
  /// LCR or 5.0 track.
  /// </summary>
  public sealed partial class AudioView : UserControl, IDisposable
  {
    // Remembered while SparkIV runs, like in the old audio viewer.
    private static bool s_looped;
    private static bool s_downmix = true;
    private static double s_volume = 100;

    private readonly ViewerContext _context;
    private readonly IAudioBank _bank;
    private readonly DispatcherQueueTimer _timer;
    private readonly List<AudioTrackGroup> _groups = new List<AudioTrackGroup>();

    private bool _started;
    private bool _isPlaying;
    private bool _seeking;
    private bool _updatingSlider;
    private string? _busyNote;  // "Decoding ..." while a track is being prepared
    private int _loadVersion;
    private string _sortKey = "";
    private bool _ascending = true;

    internal AudioView(ViewerContext context, IAudioBank bank)
    {
      InitializeComponent();
      _context = context;
      _bank = bank;

      LoopButton.IsChecked = s_looped;
      DownmixButton.IsChecked = s_downmix;
      VolumeSlider.Value = s_volume;
      _bank.Looped = s_looped;
      _bank.Downmix = s_downmix;
      _bank.Volume = (float)(s_volume / 100);

      ExportAllButton.IsEnabled = bank.SupportsMultichannelExport;
      ExportAllButton.Visibility = bank.SupportsMultichannelExport || bank is IvaudBank ? Visibility.Visible : Visibility.Collapsed;
      ExportRawButton.Visibility = bank.SupportsRawExport ? Visibility.Visible : Visibility.Collapsed;
      ExportAllTracksButton.Visibility = bank is AwcBank ? Visibility.Visible : Visibility.Collapsed;

      // The slider seeks when the mouse lets go of it, not when it is pressed or on every step of a drag.
      // The slider moves its value on the press itself, before a handler on the slider hears of it, so the
      // press is caught on the root of its template, which sees it first.
      PositionSlider.Loaded += (s, e) =>
      {
        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(PositionSlider) > 0 &&
            Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(PositionSlider, 0) is UIElement templateRoot)
        {
          templateRoot.AddHandler(PointerPressedEvent, new PointerEventHandler((sender, args) => _seeking = true), true);
        }
      };
      PositionSlider.AddHandler(PointerPressedEvent, new PointerEventHandler((s, e) => _seeking = true), true);
      PositionSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler((s, e) => EndSeek()), true);
      PositionSlider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((s, e) => EndSeek()), true);

      _timer = DispatcherQueue.CreateTimer();
      _timer.Interval = TimeSpan.FromMilliseconds(100);
      _timer.Tick += (s, e) =>
      {
        if (_bank.HasEnded)
        {
          _bank.Stop();
        }
        UpdatePlayback();
      };

      BuildTracks();
      Loaded += AudioView_Loaded;
    }

    // Opening a bank plays its first track right away.
    private void AudioView_Loaded(object sender, RoutedEventArgs e)
    {
      if (_started)
      {
        return;
      }
      _started = true;
      _timer.Start();

      var rows = _groups.SelectMany(g => g).ToList();
      var first = rows.FirstOrDefault(r => r.Track.NotPlayable == null) ?? rows.FirstOrDefault();
      if (first != null)
      {
        TrackList.SelectedItem = first;
        // opened for its music: no track plays first
        if (first.Track.NotPlayable == null && !_openOnMusic)
        {
          _ = PlayTrackAsync(first.Track);
        }
      }
      UpdatePlayback();
      TrackList.Focus(FocusState.Programmatic);
      _ = FindMusicAsync();
    }

    #region Interactive music

    // Remembered while SparkIV runs: the music view was the one used last.
    private static bool s_musicTab;

    /// <summary>The next bank opened shows its music first ("Play as interactive music" in the main window).</summary>
    internal static bool OpenOnMusicOnce { get; set; }
    private readonly bool _openOnMusic = TakeOpenOnMusic();

    private static bool TakeOpenOnMusic()
    {
      bool once = OpenOnMusicOnce;
      OpenOnMusicOnce = false;
      return once;
    }
    private const double MusicColumnWidth = 300;

    private MusicPlayerView? _musicView;
    private Services.MusicBank? _musicBank;
    private bool _disposed;

    /// <summary>
    /// For a GTA VI bank of stereo Opus sounds (as the score banks are): whether it belongs to the interactive music;
    /// then the tracks show what they do there and the music can be played as in the game. Runs in the background
    /// (the first time it reads the game's music metadata, a few seconds).
    /// </summary>
    private async Task FindMusicAsync()
    {
      if (_bank is not AwcBank awc || _context.File.SourceGame == "RDR2") return;
      if (!awc.Awc.Streams.Any(s => s.Codec == AwcCodec.Opus && s.Channels == 2 && !s.IsStreamed)) return;
      var (music, _) = await Services.GameMusic.ForGameAsync();
      if (_disposed || music == null) return;
      var bank = await Task.Run(() => music.Identify(_context.File.Name, awc.Awc));
      if (_disposed || bank == null) return;
      _musicBank = bank;
      music.Audio.UseLoadedBank(bank.Container, awc.Data, awc.Awc);

      MusicHeaderColumn.Width = new GridLength(MusicColumnWidth);
      int used = 0;
      foreach (var row in _groups.SelectMany(g => g))
      {
        if (row.Track is AwcTrack t && bank.Tracks.TryGetValue(t.Stream.Id, out var use))
        {
          row.SetMusic(use, MusicText(use), MusicTip(use), MusicColumnWidth);
          used++;
        }
        else
        {
          row.SetMusic(null, "", null, MusicColumnWidth);
        }
      }

      _musicView = new MusicPlayerView(_context, music.Music, bank.Score, bank.Bank);
      _musicView.SetStory(music.Story);
      _musicView.Started += (s, e) => StopTrackForMusic();
      MusicHost.Content = _musicView;
      ViewSelector.Visibility = Visibility.Visible;
      // its items are made when it is first shown: select one after that (else the first selection comes late)
      ViewSelector.UpdateLayout();
      int events = bank.Tracks.Values.SelectMany(u => u.Sections).Distinct().Sum(s => s.Events.Count(e => !e.StartsWith("FA_", StringComparison.Ordinal)));
      MusicInfo.Title = "Interactive music";
      MusicInfo.Message = "This bank belongs to the score " + bank.Score.Name + ": " + used.ToString("N0") + " of its " +
                          awc.Awc.Streams.Count(s => s.Id != 0).ToString("N0") + " tracks are clips of its stems, started by " +
                          events.ToString("N0") + " events. Right-click a track to hear it with the other stems.";
      if (s_musicTab || _openOnMusic)
      {
        StopTrackForMusic();
        ShowView(true);
      }
      else
      {
        ShowView(false);
        MusicInfo.IsOpen = true;
      }
    }

    /// <summary>"KICKS_ALERT · KA_COMPOUND2_ALERT +2" (its stem, the first event that starts it and how many more).</summary>
    private static string MusicText(Services.MusicTrackUse use)
    {
      string stems = string.Join(" / ", use.Stems.Select(s => s.Name));
      var events = use.Sections.OrderBy(s => s.IsFollowUp).SelectMany(s => s.Events).ToList();
      if (events.Count > 0)
        return stems + "  ·  " + events[0] + (events.Count > 1 ? "  +" + (events.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
      if (use.Later.Count > 0) return stems + "  ·  later in " + use.Later[0].Title;
      return stems;
    }

    private static string MusicTip(Services.MusicTrackUse use)
    {
      var lines = new List<string> { "Stem: " + string.Join(", ", use.Stems.Select(StemPath)) };
      if (use.Sections.Count > 0)
        lines.Add("Starts with: " + string.Join(", ", use.Sections.SelectMany(s => s.Events.Count > 0 ? s.Events : new List<string> { s.Title }).Take(12)) +
                  (use.Sections.Sum(s => Math.Max(1, s.Events.Count)) > 12 ? " ..." : ""));
      if (use.Later.Count > 0)
        lines.Add("Comes later in: " + string.Join(", ", use.Later.Select(s => s.Title).Take(6)) + (use.Later.Count > 6 ? " ..." : ""));
      if (use.Clip.Next != null)
        lines.Add("Goes on with another clip on its stem after " + use.Clip.NextBeats.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " beats");
      lines.Add("Right-click: play it with the other stems, as in the game");
      return string.Join("\n", lines);
    }

    private static string StemPath(MusicStem stem)
    {
      var parts = new List<string>();
      for (var s = stem; s != null && s.Parent != null; s = s.Parent) parts.Insert(0, s.Name);
      return parts.Count > 0 ? string.Join(" / ", parts) : stem.Name;
    }

    /// <summary>The item the view set itself: the selector's reports are ignored until it arrives.</summary>
    private SelectorBarItem? _pendingItem;

    private void ViewSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
      // (it also reports its first item while the bank is still being looked up: that is no choice)
      // nothing to choose yet, or the window is closing (the selector then reports changes of its own)
      if (_musicView == null || _disposed || !IsLoaded || sender.SelectedItem == null) return;
      if (_pendingItem != null)
      {
        if (sender.SelectedItem == _pendingItem) _pendingItem = null;
        return;
      }
      ShowView(sender.SelectedItem == MusicItem);
    }

    private (AppBarButton button, Visibility shown)[]? _exportVisibility;

    /// <summary>Shows the tracks or the music (and keeps the selector in step).</summary>
    private void ShowView(bool music)
    {
      music &= _musicView != null;
      if (_musicView != null) s_musicTab = music;
      MusicHost.Visibility = music ? Visibility.Visible : Visibility.Collapsed;
      TracksPanel.Visibility = TransportPanel.Visibility = music ? Visibility.Collapsed : Visibility.Visible;
      // the exports of the tool bar are about the selected track: not shown with the music
      _exportVisibility ??= new[] { ExportWaveButton, ExportAllTracksButton, ExportAllButton, ExportRawButton }
        .Select(b => (b, b.Visibility)).ToArray();
      foreach (var (button, shown) in _exportVisibility) button.Visibility = music ? Visibility.Collapsed : shown;
      if (music) MusicInfo.IsOpen = false;
      var item = music ? MusicItem : TracksItem;
      if (ViewSelector.SelectedItem != item)
      {
        _pendingItem = item;
        ViewSelector.SelectedItem = item;
        // its reports of this change come now or right after; later ones are the user's
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _pendingItem = null);
      }
    }

    /// <summary>The music plays: the track (and one still being decoded) stops.</summary>
    private void StopTrackForMusic()
    {
      _loadVersion++;
      _busyNote = null;
      _bank.Stop();
      UpdatePlayback();
    }

    private void OpenMusic_Click(object sender, RoutedEventArgs e) => ShowView(true);

    private void TrackList_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
      var row = (e.OriginalSource as FrameworkElement)?.DataContext as AudioTrackRow;
      if (row?.Music == null || _musicView == null) return;
      e.Handled = true;
      TrackList.SelectedItem = row;
      var flyout = new MenuFlyout();
      var all = new MenuFlyoutItem { Text = "Play in the music, with the other stems", Icon = new FontIcon { Glyph = "" } };
      all.Click += (s, a) => PlayInMusic(row, alone: false);
      var alone = new MenuFlyoutItem { Text = "Play in the music, only its stem (" + string.Join(", ", row.Music.Stems.Select(st => st.Name)) + ")" };
      alone.Click += (s, a) => PlayInMusic(row, alone: true);
      flyout.Items.Add(all);
      flyout.Items.Add(alone);
      if (e.TryGetPosition(TrackList, out var point))
        flyout.ShowAt(TrackList, new FlyoutShowOptions { Position = point });
      else
        flyout.ShowAt(e.OriginalSource as FrameworkElement ?? TrackList);
    }

    private void PlayInSong_Click(object sender, RoutedEventArgs e)
    {
      if ((sender as FrameworkElement)?.Tag is AudioTrackRow row) PlayInMusic(row, alone: false);
    }

    private void PlayInMusic(AudioTrackRow row, bool alone)
    {
      if (row.Music == null || _musicView == null) return;
      ShowView(true);
      _musicView.PlayInContext(row.Music.Clip, alone);
    }

    #endregion

    #region Track list

    private void BuildTracks()
    {
      _groups.Clear();
      _groups.AddRange(_bank.BuildGroups());
      // The legend for the yellow names, if the bank has some.
      NameLegend.Text = Services.NameMarks.Legend;
      NameLegend.Visibility = _groups.Any(g => g.Any(r => r.IsNameMarked)) ? Visibility.Visible : Visibility.Collapsed;
      // A bank opens sorted by name.
      _sortKey = "Name";
      _ascending = true;
      ApplySort();
    }

    private void ShowGroups()
    {
      TrackSource.Source = _groups;
      TrackList.ItemsSource = TrackSource.View;
    }

    private void SortColumn_Click(object sender, RoutedEventArgs e)
    {
      string key = (string)((Button)sender).Tag;
      _ascending = key != _sortKey || !_ascending;
      _sortKey = key;
      ApplySort();
    }

    /// <summary>Sorts the tracks by <see cref="_sortKey"/>. By name, named tracks come alphabetically (ignoring
    /// case) before the ones known only by their hash (0x...).</summary>
    private void ApplySort()
    {
      Func<AudioTrackRow, IComparable> by = _sortKey switch
      {
        "Channels" => r => r.Channels,
        "Length" => r => r.Track.Length,
        "Rate" => r => r.Track.SamplesPerSecond,
        // tracks the music does not use come last
        "Music" => r => (r.MusicText.Length == 0 ? "1" : "0") + r.MusicText,
        _ => r => (r.Name.StartsWith("0x", StringComparison.Ordinal) ? "1" : "0") + r.Name.ToUpperInvariant(),
      };

      var selected = TrackList.SelectedItem;

      // Multichannel groups keep their members in speaker order and are sorted by their track;
      // the mono tracks are sorted among themselves.
      var multichannel = _groups.Where(g => g.IsMultichannel);
      // Names compare ordinally, so GROWL_02 stays before GROWL_10 and underscores are not skipped.
      var order = Comparer<IComparable>.Create((a, b) =>
        a is string sa && b is string sb ? string.CompareOrdinal(sa, sb) : a.CompareTo(b));
      multichannel = _ascending ? multichannel.OrderBy(g => by(g[0]), order) : multichannel.OrderByDescending(g => by(g[0]), order);
      var sorted = multichannel.ToList();
      foreach (var group in _groups.Where(g => !g.IsMultichannel))
      {
        var rows = _ascending ? group.OrderBy(by, order).ToList() : group.OrderByDescending(by, order).ToList();
        group.Clear();
        group.AddRange(rows);
        sorted.Add(group);
      }
      _groups.Clear();
      _groups.AddRange(sorted);

      ShowGroups();
      TrackList.SelectedItem = selected;
    }

    private IAudioTrack? SelectedTrack => (TrackList.SelectedItem as AudioTrackRow)?.Track;

    // A single click only selects. Playback continues; when nothing is playing, Play starts the selected track.
    private async void TrackList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      var track = SelectedTrack;
      if (track != null && track != _bank.Track && !_bank.IsPlaying && !_bank.IsPaused && track.NotPlayable == null &&
          _bank is IvaudBank)
      {
        // Ready to play right away (GTA IV's waves decode as they play; others are decoded on Play).
        await LoadAsync(track);
      }
      UpdatePlayback();
    }

    // Double-click / Enter: play that track from the start.
    private void TrackList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
      if (SelectedTrack is IAudioTrack track)
      {
        _ = PlayTrackAsync(track);
      }
    }

    private void TrackList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
      if (e.Key == VirtualKey.Enter && SelectedTrack is IAudioTrack track)
      {
        e.Handled = true;
        _ = PlayTrackAsync(track);
      }
    }

    #endregion

    #region Playback

    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
      // Space plays and pauses, except on a button, which Space presses.
      if (e.Key == VirtualKey.Space && !(FocusManager.GetFocusedElement(XamlRoot) is ButtonBase))
      {
        e.Handled = true;
        TogglePlay();
      }
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private async void TogglePlay()
    {
      if (_bank.IsPlaying)
      {
        _bank.Pause();
        UpdatePlayback();
        return;
      }

      // Stopped: start the selected track (paused playback just resumes).
      if (!_bank.IsPaused && SelectedTrack is IAudioTrack selected && selected != _bank.Track)
      {
        if (!await LoadAsync(selected))
        {
          return;
        }
      }
      StartPlayback();
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
      _bank.Stop();
      UpdatePlayback();
    }

    private async Task PlayTrackAsync(IAudioTrack track)
    {
      if (await LoadAsync(track))
      {
        StartPlayback();
      }
    }

    /// <summary>Makes the track the one played; false if it can't be (shown in the transport).</summary>
    private async Task<bool> LoadAsync(IAudioTrack track)
    {
      if (track.NotPlayable != null)
      {
        _busyNote = null;
        NowPlaying.Text = track.NotPlayable;
        return false;
      }
      int version = ++_loadVersion;
      _bank.Stop();
      _busyNote = "Decoding " + track.Name + " …";
      UpdatePlayback();
      try
      {
        await _bank.LoadAsync(track);
        return version == _loadVersion;  // Another track was chosen meanwhile.
      }
      catch (Exception ex)
      {
        if (version == _loadVersion)
        {
          ShowPlayError(ex);
        }
        return false;
      }
      finally
      {
        if (version == _loadVersion)
        {
          _busyNote = null;
          UpdatePlayback();
        }
      }
    }

    private void StartPlayback()
    {
      // one player at a time: the bank's track stops the music
      _musicView?.StopMusic();
      try
      {
        _bank.Play();
      }
      catch (Exception ex)
      {
        ShowPlayError(ex);
      }
      UpdatePlayback();
    }

    private void PositionSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
      if (_updatingSlider)
      {
        return;
      }
      PositionText.Text = FormatTime(TimeSpan.FromMilliseconds(e.NewValue));
      // Keyboard changes seek right away, mouse clicks and drags when the button is released.
      if (IsLeftMouseButtonDown())
      {
        _seeking = true;
      }
      if (!_seeking)
      {
        Seek();
      }
    }

    private static bool IsLeftMouseButtonDown() => (GetKeyState(0x01) & 0x8000) != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    private void EndSeek()
    {
      if (_seeking)
      {
        _seeking = false;
        Seek();
      }
    }

    private void Seek()
    {
      if (_bank.Track == null)
      {
        return;
      }
      try
      {
        _bank.Seek(TimeSpan.FromMilliseconds(PositionSlider.Value));
      }
      catch (Exception ex)
      {
        ShowPlayError(ex);
      }
      UpdatePlayback();
    }

    private void Loop_Click(object sender, RoutedEventArgs e)
    {
      s_looped = LoopButton.IsChecked == true;
      _bank.Looped = s_looped;
    }

    private void Downmix_Click(object sender, RoutedEventArgs e)
    {
      s_downmix = DownmixButton.IsChecked == true;
      try
      {
        _bank.Downmix = s_downmix;
      }
      catch (Exception ex)
      {
        ShowPlayError(ex);
      }
      UpdatePlayback();
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
      s_volume = e.NewValue;
      _bank.Volume = (float)(e.NewValue / 100);
      ToolTipService.SetToolTip(VolumeSlider, "Volume: " + (int)e.NewValue + " %");
    }

    private void UpdatePlayback()
    {
      var track = _bank.Track;
      TimeSpan length = _bank.Length;
      TimeSpan position = _bank.Position;

      _updatingSlider = true;
      double max = Math.Max(1, length.TotalMilliseconds);
      if (PositionSlider.Maximum != max)
      {
        PositionSlider.Maximum = max;
        LengthText.Text = FormatTime(length);
      }
      if (!_seeking)
      {
        PositionSlider.Value = Math.Min(max, Math.Max(0, position.TotalMilliseconds));
        PositionText.Text = FormatTime(position);
      }
      _updatingSlider = false;

      bool playing = _bank.IsPlaying;
      if (playing != _isPlaying)
      {
        _isPlaying = playing;
        PlayIcon.Glyph = playing ? "" : "";
        ToolTipService.SetToolTip(PlayButton, playing ? "Pause (Space)" : "Play (Space)");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PlayButton, playing ? "Pause" : "Play");
      }

      DownmixButton.IsEnabled = track != null && track.ChannelCount > 2 && (_bank is IvaudBank || track is AwcSurroundTrack);
      if (_busyNote != null)
      {
        NowPlaying.Text = _busyNote;
      }
      else if (track != null)
      {
        NowPlaying.Text = track.Name + "   ·   " + track.LayoutName + ", " + track.SamplesPerSecond + " Hz"
                          + (playing ? "" : _bank.IsPaused ? "   ·   paused" : "");
      }
      else
      {
        NowPlaying.Text = SelectedTrack?.NotPlayable ?? "";
      }
    }

    private void ShowPlayError(Exception ex)
    {
      _context.ShowMessage("Could not play the audio", ex.Message, true);
    }

    private static string FormatTime(TimeSpan time)
    {
      return time.TotalHours >= 1
               ? string.Format("{0}:{1:00}:{2:00}", (int)time.TotalHours, time.Minutes, time.Seconds)
               : string.Format("{0}:{1:00}", (int)time.TotalMinutes, time.Seconds);
    }

    #endregion

    #region Export

    private async void ExportWave_Click(object sender, RoutedEventArgs e)
    {
      if (SelectedTrack is not IAudioTrack track)
      {
        _context.ShowMessage("Nothing selected", "Select the track to export.", true);
        return;
      }
      if (track.NotPlayable != null)
      {
        _context.ShowMessage("Can't convert " + track.Name, track.NotPlayable, true);
        return;
      }

      string? path = await ViewerPages.PickSaveFileAsync(_context.Window, SafeFileName(track.Name) + ".wav", ".wav");
      if (path == null)
      {
        return;
      }

      await ExportAsync(path, stream => _bank.ExportWave(track, stream));
    }

    private async void ExportAll_Click(object sender, RoutedEventArgs e)
    {
      string? path = await ViewerPages.PickSaveFileAsync(_context.Window, Path.GetFileNameWithoutExtension(_context.File.Name) + ".wav", ".wav");
      if (path != null)
      {
        await ExportAsync(path, stream => _bank.ExportAll(stream));
      }
    }

    private async void ExportAllTracks_Click(object sender, RoutedEventArgs e)
    {
      if (_bank is not AwcBank awc)
      {
        return;
      }
      var picker = new Windows.Storage.Pickers.FolderPicker();
      picker.FileTypeFilter.Add("*");
      WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(_context.Window));
      var picked = await picker.PickSingleFolderAsync();
      if (picked == null)
      {
        return;
      }
      string folder = Path.Combine(picked.Path, Services.AwcWaveExport.SafeFileName(Path.GetFileNameWithoutExtension(_context.File.Name)));
      var result = new Services.AwcWaveExport.Result();
      try
      {
        await Task.Run(() => awc.ExportAllTracks(folder, result));
        string text = folder + "   ·   " + (result.Tracks == 1 ? "1 track" : result.Tracks + " tracks")
                      + (result.Skipped > 0 ? ", " + result.Skipped + " that can't be converted yet left out" : "")
                      + (result.Failed > 0 ? ", " + result.Failed + " failed: " + string.Join("; ", result.Errors) : "");
        _context.ShowMessage(result.Failed > 0 ? "Exported with errors" : "Exported", text, result.Failed > 0);
      }
      catch (Exception ex)
      {
        _context.ShowMessage("Could not export the tracks", ex.Message, true);
      }
    }

    private async void ExportRaw_Click(object sender, RoutedEventArgs e)
    {
      if (SelectedTrack is not IAudioTrack track)
      {
        _context.ShowMessage("Nothing selected", "Select the track to export.", true);
        return;
      }
      string? path = await ViewerPages.PickSaveFileAsync(_context.Window, SafeFileName(track.Name) + ".bin", ".bin");
      if (path == null)
      {
        return;
      }
      try
      {
        await System.IO.File.WriteAllBytesAsync(path, _bank.ExportRaw(track));
        _context.ShowMessage("Exported", path + "   ·   the audio data as it is stored", false);
      }
      catch (Exception ex)
      {
        _context.ShowMessage("Could not export the track", ex.Message, true);
      }
    }

    private async Task ExportAsync(string path, Action<Stream> write)
    {
      // Playback and export may read the same sound bank stream.
      if (_bank is IvaudBank)
      {
        _bank.Stop();
        UpdatePlayback();
      }
      try
      {
        await Task.Run(() =>
        {
          using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
          write(stream);
        });
        _context.ShowMessage("Exported", path, false);
      }
      catch (Exception ex)
      {
        _context.ShowMessage("Could not export the audio", ex.Message, true);
      }
    }

    private async void ExportOriginal_Click(object sender, RoutedEventArgs e)
    {
      string name = _context.File.Name;
      await ViewerPages.ExportOriginalAsync(_context, _bank is IvaudBank
        ? ". To put an edited version back, use Import in the main window; the file name must stay \"" + name + "\"."
        : null);
    }

    private static string SafeFileName(string name)
    {
      foreach (char c in Path.GetInvalidFileNameChars())
      {
        name = name.Replace(c, '_');
      }
      return name;
    }

    #endregion

    public void Dispose()
    {
      _disposed = true;
      _musicView?.Dispose();
      _loadVersion++;
      _timer.Stop();
      _bank.Dispose();
    }
  }

  /// <summary>Audio banks: GTA IV's .ivaud, GTA VI's .awc.</summary>
  internal sealed class AudioViewer : IViewer, IViewerExports
  {
    public IReadOnlyList<ViewerExport> Exports(object loaded)
    {
      if (loaded is AwcBank)
      {
        var awcForms = new List<ViewerExport>(AwcExports());
        // a score bank: its interactive music (the game's music metadata is read once, a few seconds)
        if (MusicOf((AwcBank)loaded) is (Services.GameMusic gm, Services.MusicBank mb))
        {
          awcForms.Add(new ViewerExport("music", "the interactive music: each section an event starts, as the game plays it (.wav)", "",
                                        (l, folder) => Services.MusicExport.RenderBank(gm, mb, folder)));
          awcForms.Add(ViewerExport.Text("music-text", "the interactive music of this bank as text", ".txt",
                                         l => Services.MusicExport.Text(gm.Music, mb.Score, mb.Bank, gm.Story)));
        }
        return awcForms;
      }
      return IvaudExports(loaded);
    }

    /// <summary>The score and mission of a GTA VI bank of stereo Opus sounds, or null.</summary>
    private static (Services.GameMusic, Services.MusicBank)? MusicOf(AwcBank bank)
    {
      if (bank.SourceGame == "RDR2" || !bank.Awc.Streams.Any(s => s.Codec == AwcCodec.Opus && s.Channels == 2 && !s.IsStreamed)) return null;
      var (music, _) = Services.GameMusic.ForGameAsync().GetAwaiter().GetResult();
      var found = music?.Identify(bank.FileName, bank.Awc);
      return music != null && found != null ? (music, found) : null;
    }

    private static IReadOnlyList<ViewerExport> AwcExports()
    {
      {
        // "Export all tracks"
        return new[] { new ViewerExport("wav", "every track as a WAV file", "", (l, folder) =>
        {
          var result = new Services.AwcWaveExport.Result();
          ((AwcBank)l).ExportAllTracks(folder, result);
          if (result.Failed > 0 || result.Skipped > 0)
          {
            throw new ViewerExportIncompleteException(result.Tracks,
              (result.Skipped > 0 ? result.Skipped + " tracks that can't be converted yet were left out. " : "") +
              (result.Failed > 0 ? result.Failed + " failed: " + string.Join("; ", result.Errors) : ""));
          }
          return result.Tracks;
        }),
        // "Export raw" of each track: the audio data as it is stored (each channel of a music stream on its own).
        new ViewerExport("raw", "every track's audio data as it is stored (.bin)", "", (l, folder) =>
        {
          var b = (AwcBank)l;
          var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
          int count = 0, without = 0;
          foreach (var track in b.BuildGroups().SelectMany(g => g).Select(r => r.Track).OfType<AwcTrack>())
          {
            byte[] data;
            try
            {
              data = b.ExportRaw(track);
            }
            catch (InvalidDataException)
            {
              without++;
              continue;
            }
            System.IO.File.WriteAllBytes(ViewerExport.UniquePath(folder, ViewerExport.SafeFileName(track.Name), ".bin", used), data);
            count++;
          }
          if (without > 0)
          {
            throw new ViewerExportIncompleteException(count, without + " tracks carry no stored audio data of their own.");
          }
          return count;
        }) };
      }
    }

    private static IReadOnlyList<ViewerExport> IvaudExports(object loaded)
    {
      var bank = (IvaudBank)loaded;
      var list = new List<ViewerExport>
      {
        // "Export as WAV" of each track: the multichannel tracks and the mono tracks (not the mono waves a
        // multichannel track is stored as: they are in it).
        new ViewerExport("wav", "every track as a WAV file", "", (l, folder) =>
        {
          var b = (IvaudBank)l;
          var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
          int count = 0;
          foreach (var row in b.BuildGroups().SelectMany(g => g).Where(r => r.RowKind != AudioRowKind.Member))
          {
            string path = ViewerExport.UniquePath(folder, ViewerExport.SafeFileName(row.Track.Name), ".wav", used);
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
              b.ExportWave(row.Track, stream);
            }
            count++;
          }
          return count;
        }),
      };
      if (bank.SupportsMultichannelExport)
      {
        // "Export all": the whole bank as one WAV with a channel per wave.
        list.Add(new ViewerExport("wav-bank", "the whole bank as one multichannel WAV file", ".wav", (l, path) =>
        {
          using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
          ((IvaudBank)l).ExportAll(stream);
          return 1;
        }));
      }
      return list;
    }

    public object Load(RageLib.FileSystem.Common.File file, byte[] data)
    {
      // GTA VI audio wave containers start with "ADAT".
      if (Services.AwcWaveExport.IsAwc(data))
      {
        return new AwcBank(ParseNamed(file, data), data) { FileName = file.Name, SourceGame = file.SourceGame };
      }
      var audio = new AudioFile();
      audio.Open(new MemoryStream(data));
      return new IvaudBank(audio);
    }

    /// <summary>An audio wave container with the track names SparkIV knows (shown by the viewer, used by exports).</summary>
    internal static AwcFile ParseNamed(RageLib.FileSystem.Common.File file, byte[] data)
    {
      var awc = AwcFile.Parse(data);
      bool rdr2 = file.SourceGame == "RDR2";
      // RDR2: the track names of the strings database SparkIV ships (the "AudioTracks" list; a stream id is the
      // 29-bit joaat of its name). Confirmed names are sure, the others likely.
      if (rdr2 && Services.Rdr2Support.Current?.Names is RageLib.Rdr2.Pc.Rdr2Names rdr2Names)
      {
        foreach (var stream in awc.Streams)
        {
          if (stream.Id == 0 || !string.IsNullOrEmpty(stream.KnownName)) continue;
          string? name = rdr2Names.Lookup(RageLib.Rdr2.Pc.Rdr2Names.Kind.AudioTracks, stream.Id, null, out bool confirmed);
          if (string.IsNullOrEmpty(name)) continue;
          stream.KnownName = name.ToUpperInvariant();
          stream.NameConfidence = confirmed ? RageLib.Common.NameConfidence.Sure : RageLib.Common.NameConfidence.Likely;
        }
      }
      // RDR2: names SparkIV research found that the database lacks (data/names/rdr2/audio.tsv).
      if (rdr2)
      {
        try { RageLib.GtaVI.Audio.AwcNames.ApplyRdr2(awc); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
      }
      // Then the sound names shipped with SparkIV for the streams still unnamed (many sounds are in both games),
      // and for GTA VI the names of speech streams recovered from the game's conversation metadata (read once,
      // then cached).
      string? exe = RageLib.FileSystem.GtaVIFileSystem.LoadedExecutable;
      try
      {
        RageLib.GtaVI.Audio.AwcNames.Apply(awc, !rdr2 && exe != null ? Path.GetDirectoryName(exe)! : null, file.Name);
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
      {
        // Without names the streams show their hashes, as before.
      }
      return awc;
    }

    public FrameworkElement CreateView(ViewerContext context, object loaded) => new AudioView(context, (IAudioBank)loaded);
  }
}

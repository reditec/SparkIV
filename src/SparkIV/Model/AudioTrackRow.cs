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
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using SparkIV.WinUI.Viewers;

namespace SparkIV.WinUI.Model
{  /// <summary>What a row in the track list stands for.</summary>
  internal enum AudioRowKind
  {
    Mono,
    Multichannel,
    Member,
  }

  /// <summary>One row in the track list.</summary>
  public sealed class AudioTrackRow : System.ComponentModel.INotifyPropertyChanged
  {
    internal AudioTrackRow(IAudioTrack track, string channels, AudioRowKind kind)
    {
      Track = track;
      Channels = channels;
      RowKind = kind;
    }

    private string _musicText = "";
    private string? _musicTip;
    private GridLength _musicWidth = new GridLength(0);

    /// <summary>For a track of GTA VI's interactive music: what it does there (set when the music is known).</summary>
    internal Services.MusicTrackUse? Music { get; private set; }

    /// <summary>"KICKS_ALERT · KA_COMPOUND2_ALERT +2": its stem and the events that start it.</summary>
    public string MusicText => _musicText;
    public string? MusicTip => _musicTip;
    /// <summary>The width of the music column (0 while the bank is not known as music).</summary>
    public GridLength MusicWidth => _musicWidth;
    public Visibility MusicButtonVisibility => Music != null ? Visibility.Visible : Visibility.Collapsed;

    internal void SetMusic(Services.MusicTrackUse? use, string text, string? tip, double width)
    {
      Music = use;
      _musicText = text;
      _musicTip = tip;
      _musicWidth = new GridLength(width);
      PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(MusicText)));
      PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(MusicTip)));
      PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(MusicWidth)));
      PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(MusicButtonVisibility)));
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public IAudioTrack Track { get; }
    internal AudioRowKind RowKind { get; }

    public string Name => Track.Name;

    // A recovered name that is not confirmed is shown in yellow when Settings → Names asks for it.
    public bool IsNameMarked => Services.NameMarks.IsMarked(Track.NameConfidence);
    public Visibility PlainNameVisibility => Services.NameMarks.PlainVisibility(Track.NameConfidence);
    public Visibility MarkedNameVisibility => Services.NameMarks.MarkedVisibility(Track.NameConfidence);
    public Windows.UI.Text.FontStyle MarkedNameStyle => Services.NameMarks.Style(Track.NameConfidence);
    public string MarkedNameHint => Services.NameMarks.Hint(Track.NameConfidence);

    public string Channels { get; }
    public string DurationText => Track.Length > TimeSpan.Zero ? FormatLength(Track.Length) : "\u2013";
    public string RateText => Track.SamplesPerSecond > 0 ? Track.SamplesPerSecond.ToString("N0") + " Hz" : "\u2013";
    public string PlayHint => Track.NotPlayable ?? "Double-click to play";

    public string Glyph => Track.NotPlayable != null ? "\uE7BA" : RowKind == AudioRowKind.Multichannel ? "\uE7F5" : "\uE8D6";
    public Windows.UI.Text.FontWeight NameWeight => RowKind == AudioRowKind.Multichannel ? FontWeights.SemiBold : FontWeights.Normal;

    // The mono waves a multichannel track is stored as are indented and dimmed.
    public Thickness NamePadding => new Thickness(RowKind == AudioRowKind.Member ? 32 : 8, 0, 8, 0);
    public double RowOpacity => RowKind == AudioRowKind.Member || Track.NotPlayable != null ? 0.7 : 1.0;

    private static string FormatLength(TimeSpan time) =>
      time.TotalHours >= 1
        ? string.Format("{0}:{1:00}:{2:00}", (int)time.TotalHours, time.Minutes, time.Seconds)
        : string.Format("{0}:{1:00}.{2}", (int)time.TotalMinutes, time.Seconds, time.Milliseconds / 100);
  }

  /// <summary>A group in the track list: a multichannel track with its mono waves, or the other mono tracks.</summary>
  public sealed class AudioTrackGroup : List<AudioTrackRow>
  {
    public AudioTrackGroup(string header, bool isMultichannel)
    {
      Title = header;
      IsMultichannel = isMultichannel;
    }

    public string Title { get; }
    public bool IsMultichannel { get; }
    public string Header => IsMultichannel ? Title : Title + " (" + Count + ")";
  }
}

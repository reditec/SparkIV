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
using System.Linq;

namespace SparkIV.WinUI.Cli
{
  /// <summary>The arguments after the command: paths, and options ("--out x", "-o x", "--out=x", flags).</summary>
  internal sealed class Arguments
  {
    /// <summary>Options with a value; the short name after the long one.</summary>
    private static readonly (string name, string? shortName)[] ValueOptions =
    {
      ("out", "o"), ("as", null), ("game", null), ("exe", null),
    };

    private static readonly (string name, string? shortName)[] FlagOptions =
    {
      ("recursive", "r"), ("long", "l"), ("archives", null), ("raw", null), ("yes", null), ("quiet", "q"), ("help", "h"),
    };

    private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly HashSet<string> _flags = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> _used = new HashSet<string>(StringComparer.Ordinal) { "quiet", "help", "exe", "game" };

    public List<string> Positional { get; } = new List<string>();

    public static Arguments Parse(IEnumerable<string> args)
    {
      var result = new Arguments();
      var list = args.ToList();
      bool onlyPaths = false;
      for (int i = 0; i < list.Count; i++)
      {
        string a = list[i];
        if (onlyPaths || a.Length < 2 || a[0] != '-' || a == "-")
        {
          result.Positional.Add(a);
          continue;
        }
        if (a == "--")
        {
          // Everything after it is a path, also when it starts with "-".
          onlyPaths = true;
          continue;
        }
        string key = a.StartsWith("--", StringComparison.Ordinal) ? a.Substring(2) : a.Substring(1);
        string? inline = null;
        int eq = key.IndexOf('=');
        if (eq > 0)
        {
          inline = key.Substring(eq + 1);
          key = key.Substring(0, eq);
        }
        bool isShort = !a.StartsWith("--", StringComparison.Ordinal);

        var value = ValueOptions.FirstOrDefault(o => isShort ? o.shortName == key : o.name == key);
        if (value.name != null)
        {
          string? v = inline ?? (i + 1 < list.Count ? list[++i] : null);
          if (v == null)
          {
            throw new CliException(a + " needs a value.");
          }
          result._values[value.name] = v;
          continue;
        }
        var flag = FlagOptions.FirstOrDefault(o => isShort ? o.shortName == key : o.name == key);
        if (flag.name != null && inline == null)
        {
          result._flags.Add(flag.name);
          continue;
        }
        throw new CliException("Unknown option: " + a);
      }
      return result;
    }

    /// <summary>The value of an option, or null if it wasn't given.</summary>
    public string? Value(string name, string? shortName = null)
    {
      _used.Add(name);
      return _values.TryGetValue(name, out var v) ? v : null;
    }

    public bool Flag(string name, string? shortName = null)
    {
      _used.Add(name);
      return _flags.Contains(name);
    }

    /// <summary>An option the command does not have is an error: the user meant something it doesn't do.</summary>
    public void CheckAllUsed()
    {
      var unused = _values.Keys.Concat(_flags).Where(k => !_used.Contains(k)).ToList();
      if (unused.Count > 0)
      {
        CommandLine.Warn("this command has no " + string.Join(", ", unused.Select(u => "--" + u)) + "; ignored.");
      }
    }
  }
}

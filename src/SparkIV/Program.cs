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
using Velopack;

namespace SparkIV.WinUI
{
  public static class Program
  {
    /// <summary>
    /// The installer and the updater start SparkIV with their own arguments (install, update, uninstall);
    /// Velopack handles those first and exits. Started with a command ("SparkIV export ..."), SparkIV runs it on the
    /// command line and exits with its code (Cli.CommandLine). Otherwise the app starts as XAML would start it;
    /// restarted by Velopack after an update, it shows what's new (MainWindow).
    /// </summary>
    [STAThread]
    static int Main(string[] args)
    {
      VelopackApp.Build().OnRestarted(version => Services.Updates.JustUpdated = true).Run();
      if (Cli.CommandLine.IsCommand(args))
      {
        return Cli.CommandLine.Run(args);
      }
      Cli.CliConsole.ReleaseForWindow();
      XamlGeneratedProgram.XamlGeneratedMain();
      return 0;
    }
  }
}

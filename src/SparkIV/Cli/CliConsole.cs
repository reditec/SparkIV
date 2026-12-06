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
using System.Runtime.InteropServices;
using System.Text;

namespace SparkIV.WinUI.Cli
{
  /// <summary>
  /// SparkIV.exe is one program for the window and the command line. It is built as a console program, so a terminal
  /// waits for it and gets its output and exit code; its manifest asks Windows not to make a console for it when it
  /// is started from Explorer or the Start menu (consoleAllocationPolicy "detached", Windows 11 24H2 and later).
  /// Older Windows still make one: the window lets it go again at once.
  /// </summary>
  internal static class CliConsole
  {
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeConsole();

    /// <summary>Started as the window: no console stays with it (one Windows made just for it closes).</summary>
    public static void ReleaseForWindow()
    {
      if (GetConsoleWindow() != IntPtr.Zero)
      {
        FreeConsole();
      }
    }

    /// <summary>Names of every language print as they are (the console's own code page would turn them into "?").</summary>
    public static void UseUnicode()
    {
      try
      {
        Console.OutputEncoding = new UTF8Encoding(false);
      }
      catch (Exception ex) when (ex is System.IO.IOException or PlatformNotSupportedException or ArgumentException)
      {
        // No console (output redirected, or started without one): the streams write UTF-8 anyway.
      }
    }
  }
}

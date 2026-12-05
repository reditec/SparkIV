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
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace SparkIV.WinUI.Services
{
  /// <summary>
  /// Answers a window's close command (title bar, Alt+F4, the taskbar) at once and closes the window right after.
  /// The taskbar's "Close all windows" sends the command to one window after the other and waits for each; a window
  /// that takes a few dozen milliseconds to take itself down (a viewer disposing its view) makes it give up with an
  /// error sound, and the other windows stay open.
  /// </summary>
  internal static class QuickClose
  {
    private const uint WmClose = 0x0010;
    private const uint WmSysCommand = 0x0112;
    private const int ScClose = 0xF060;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    // The procedures must live as long as their windows: the native side only holds a pointer.
    private static readonly Dictionary<IntPtr, SubclassProc> Procs = new Dictionary<IntPtr, SubclassProc>();
    private static readonly UIntPtr Id = (UIntPtr)0x5149;

    public static void Attach(Window window)
    {
      IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
      SubclassProc proc = (h, msg, wParam, lParam, id, data) =>
      {
        if (msg == WmSysCommand && ((int)wParam.ToInt64() & 0xFFF0) == ScClose)
        {
          // What DefWindowProc would do (send WM_CLOSE), but after this command has been answered.
          PostMessage(h, WmClose, IntPtr.Zero, IntPtr.Zero);
          return IntPtr.Zero;
        }
        return DefSubclassProc(h, msg, wParam, lParam);
      };
      Procs[hwnd] = proc;
      SetWindowSubclass(hwnd, proc, Id, UIntPtr.Zero);
      window.Closed += (sender, args) =>
      {
        if (Procs.Remove(hwnd, out SubclassProc? attached))
        {
          RemoveWindowSubclass(hwnd, attached, Id);
        }
      };
    }
  }
}

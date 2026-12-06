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

using RageLib.Common;

namespace SparkIV.WinUI.Services
{
  /// <summary>The keys the archives of a game need before they can be opened.</summary>
  internal static class GameKeys
  {
    /// <summary>
    /// GTA IV and the episodes: reads the archives' key from the game's exe and gives it to the readers. Returns what
    /// is wrong for the user, or null.
    /// </summary>
    public static string? LoadGtaIV(GameInstall install)
    {
      KeyUtil keyUtil = install.KeyUtil;
      byte[]? key = keyUtil.FindKey(install.Folder);
      if (key == null)
      {
        return "Your " + keyUtil.ExecutableName + " seems to be modified or is a newer version than SparkIV supports.";
      }
      KeyStore.SetKeyLoader(() => key);
      return null;
    }
  }
}

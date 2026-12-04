/**********************************************************************\

 RageLib - SparkIV
 GTA VI wave bank names: the name table ("table B") of the audio metadata chunks that have one
 (config/sounds_common, speech2_common, speechsfx_common in audio.rpf\core.metadata.rpf).

 Layout: u32 count, then count u32 offsets into the strings that follow, then the zero-terminated strings
 "<pack>\<bank>" (Core.Score\MUSIC_MOMENTS_VARIOUS_OS_CLB_PARTY). Everything after the count is encrypted with
 XXTEA (decrypted as count/4... u32 words, standard rounds 6 + 52/n, delta 0x9E3779B9); the game decrypts it when it
 loads the chunk, with a 128-bit key that a small provider function returns for key id 0xAC9E7E35 (the chunk types
 use different providers). The keys are read from the user's own executable, Xbox (PE) or PlayStation 5
 (eboot.bin): every RIP-relative lea next to the key id's compare is a candidate, and the one whose result is a
 valid name table is taken. No key is stored here.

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
using System.Text;

namespace RageLib.GtaVI.Audio
{
  /// <summary>The game's wave bank names ("pack\bank"), read from the encrypted name table of an audio metadata chunk.</summary>
  public static class WaveBankNames
  {
    /// <summary>The key ids whose providers are searched (the chunk loader asks for the first).</summary>
    private static readonly uint[] KeyIds = { 0xAC9E7E35, 0x5B3F458A };

    private static readonly object CacheLock = new object();
    private static string _cachedPath;
    private static IReadOnlyList<uint[]> _cachedKeys;

    /// <summary>The candidate keys in <paramref name="exePath"/> (cached per path); empty if none are found.</summary>
    public static IReadOnlyList<uint[]> KeysFrom(string exePath)
    {
      if (string.IsNullOrEmpty(exePath) || !System.IO.File.Exists(exePath)) return Array.Empty<uint[]>();
      lock (CacheLock)
      {
        if (_cachedKeys != null && string.Equals(_cachedPath, exePath, StringComparison.OrdinalIgnoreCase))
          return _cachedKeys;
        _cachedKeys = FindKeys(System.IO.File.ReadAllBytes(exePath));
        _cachedPath = exePath;
        return _cachedKeys;
      }
    }

    /// <summary>
    /// Every 16 bytes a RIP-relative <c>lea r64, [rip+disp32]</c> within 48 bytes of an immediate key id points to,
    /// in the executable's code (PE sections that execute, or the PS5 eboot.bin's code segment).
    /// </summary>
    public static IReadOnlyList<uint[]> FindKeys(byte[] exe)
    {
      var keys = new List<uint[]>();
      var seen = new HashSet<string>();
      Func<long, ulong?> va;
      Func<ulong, long> raw;
      var code = new List<(long from, long to)>();
      var self = RageLib.GtaVI.Pc.Ps5Eboot.Open(exe);
      if (self != null)
      {
        var seg = self.CodeSegment;
        if (seg.Size == 0) return keys;
        code.Add((seg.File, seg.File + seg.Size));
        va = f => self.VirtualAddress(f);
        raw = v => self.FileOffset(v);
      }
      else
      {
        var sections = PeSections(exe);
        if (sections == null) return keys;
        foreach (var s in sections)
          if ((s.flags & 0x20000000) != 0) code.Add((s.raw, s.raw + s.rawSize));
        va = f =>
        {
          foreach (var s in sections)
            if (f >= s.raw && f < s.raw + s.rawSize) return s.va + (ulong)(f - s.raw) as ulong?;
          return null;
        };
        raw = v =>
        {
          foreach (var s in sections)
            if (v >= s.va && v < s.va + (ulong)s.rawSize) return s.raw + (long)(v - s.va);
          return -1;
        };
      }
      foreach (uint id in KeyIds)
      {
        Span<byte> pattern = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(pattern, id);
        foreach (var (from, to) in code)
        {
          var span = exe.AsSpan((int)from, (int)(to - from));
          int at = 0;
          while (true)
          {
            int i = span.Slice(at).IndexOf(pattern);
            if (i < 0) break;
            long hit = from + at + i;
            at += i + 1;
            for (long j = Math.Max(from, hit - 48); j < Math.Min(to - 7, hit + 48); j++)
            {
              // lea r64, [rip+disp32]: REX.W (48/4C), 8D, ModRM mod=00 rm=101
              if ((exe[j] & 0xFB) != 0x48 || exe[j + 1] != 0x8D || (exe[j + 2] & 0xC7) != 0x05) continue;
              ulong? next = va(j + 7);
              if (next == null) continue;
              ulong target = (ulong)((long)next.Value + BinaryPrimitives.ReadInt32LittleEndian(exe.AsSpan((int)j + 3)));
              long r = raw(target);
              if (r < 0 || r + 16 > exe.Length) continue;
              var key = new uint[4];
              for (int k = 0; k < 4; k++) key[k] = BinaryPrimitives.ReadUInt32LittleEndian(exe.AsSpan((int)r + 4 * k));
              if (key[0] == 0 && key[1] == 0 && key[2] == 0 && key[3] == 0) continue;
              if (seen.Add($"{key[0]:x8}{key[1]:x8}{key[2]:x8}{key[3]:x8}")) keys.Add(key);
            }
          }
        }
      }
      return keys;
    }

    private static List<(ulong va, long raw, long rawSize, uint flags)> PeSections(byte[] d)
    {
      if (d.Length < 0x40) return null;
      int pe = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(0x3C));
      if (pe <= 0 || pe + 24 > d.Length || BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pe)) != 0x00004550) return null;
      int coff = pe + 4;
      int count = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(coff + 2));
      int optSize = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(coff + 16));
      int opt = coff + 20;
      if (BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(opt)) != 0x20B) return null;
      ulong imageBase = BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(opt + 24));
      int so = opt + optSize;
      var list = new List<(ulong, long, long, uint)>();
      for (int i = 0; i < count; i++)
      {
        int o = so + i * 40;
        if (o + 40 > d.Length) break;
        uint vaddr = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 12));
        uint rawSize = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 16));
        uint rawAt = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 20));
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o + 36));
        if (rawAt + (long)rawSize > d.Length) rawSize = (uint)Math.Max(0, d.Length - rawAt);
        list.Add((imageBase + vaddr, rawAt, rawSize, flags));
      }
      return list;
    }

    /// <summary>
    /// The names of a name table (table B of a .rel, starting with its count), decrypted with the first of
    /// <paramref name="keys"/> that gives a valid table; null if none does (or the table is empty).
    /// </summary>
    public static string[] Decode(ReadOnlySpan<byte> table, IReadOnlyList<uint[]> keys)
    {
      if (table.Length < 8 || keys == null) return null;
      int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(table);
      int words = (table.Length - 4) / 4;
      if (count <= 0 || words < 2 || (long)count * 4 > table.Length - 4) return null;
      var v = new uint[words];
      var plain = new byte[table.Length - 4];
      foreach (var key in keys)
      {
        for (int i = 0; i < words; i++) v[i] = BinaryPrimitives.ReadUInt32LittleEndian(table.Slice(4 + 4 * i));
        XxteaDecrypt(v, key);
        for (int i = 0; i < words; i++) BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(4 * i), v[i]);
        table.Slice(4 + 4 * words).CopyTo(plain.AsSpan(4 * words));
        var names = Parse(plain, count);
        if (names != null) return names;
      }
      return null;
    }

    /// <summary>The names of a decrypted table body (offsets then strings), or null if it is not a valid table.</summary>
    private static string[] Parse(byte[] body, int count)
    {
      int strings = count * 4;
      if (strings > body.Length) return null;
      var names = new string[count];
      uint last = 0;
      for (int i = 0; i < count; i++)
      {
        uint off = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4 * i));
        if ((i == 0 && off != 0) || (i > 0 && off <= last) || strings + (long)off >= body.Length) return null;
        last = off;
        int start = strings + (int)off;
        int end = Array.IndexOf(body, (byte)0, start);
        if (end < 0) return null;
        for (int k = start; k < end; k++)
          if (body[k] < 0x20 || body[k] > 0x7E) return null;
        names[i] = Encoding.ASCII.GetString(body, start, end - start);
      }
      return names;
    }

    /// <summary>XXTEA decryption in place (Wheeler/Needham "corrected block TEA", standard parameters).</summary>
    private static void XxteaDecrypt(uint[] v, uint[] k)
    {
      const uint Delta = 0x9E3779B9;
      int n = v.Length;
      int rounds = 6 + 52 / n;
      uint sum = unchecked((uint)rounds * Delta);
      uint y = v[0], z;
      unchecked
      {
        while (rounds-- > 0)
        {
          uint e = (sum >> 2) & 3;
          for (int p = n - 1; p >= 0; p--)
          {
            z = v[p > 0 ? p - 1 : n - 1];
            uint mx = (((z >> 5) ^ (y << 2)) + ((y >> 3) ^ (z << 4))) ^ ((sum ^ y) + (k[(p & 3) ^ (int)e] ^ z));
            y = v[p] -= mx;
          }
          sum -= Delta;
        }
      }
    }
  }
}

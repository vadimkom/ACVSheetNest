namespace DeepNestLib.NestProject
{
  using System;
  using System.Collections.Generic;
  using System.IO;
  using System.IO.Compression;
  using System.Text;

  /// <summary>
  /// A zip of stored (not compressed) entries, written and read without native zlib, which is unreliable on
  /// the shop PC (as for the PDF font). Names are UTF-8 (flag bit 11), so Cyrillic drawing names survive in
  /// Explorer and 7-Zip. Reading also takes deflated entries, for an archive repacked by another tool.
  /// </summary>
  public static class StoredZip
  {
    private const uint LocalSig = 0x04034b50;
    private const uint CentralSig = 0x02014b50;
    private const uint EndSig = 0x06054b50;
    private const ushort Utf8Flag = 0x0800;
    private static readonly uint[] CrcTable = MakeCrcTable();

    public static void Write(string path, IReadOnlyList<(string Name, byte[] Data)> entries)
    {
      using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
      Write(file, entries);
    }

    public static void Write(Stream output, IReadOnlyList<(string Name, byte[] Data)> entries)
    {
      if (entries.Count >= ushort.MaxValue)
      {
        throw new InvalidOperationException("Too many files for a zip without zip64.");
      }

      var w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
      var (time, date) = DosTime(DateTime.Now);
      var central = new List<(byte[] Name, uint Crc, uint Size, uint Offset)>();
      foreach (var (name, data) in entries)
      {
        long offset = output.Position;
        if (offset > uint.MaxValue || data.LongLength > uint.MaxValue)
        {
          throw new InvalidOperationException("The archive is over 4 GB.");
        }

        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        uint crc = Crc32(data);
        w.Write(LocalSig);
        w.Write((ushort)20);
        w.Write(Utf8Flag);
        w.Write((ushort)0); // stored
        w.Write(time);
        w.Write(date);
        w.Write(crc);
        w.Write((uint)data.Length);
        w.Write((uint)data.Length);
        w.Write((ushort)nameBytes.Length);
        w.Write((ushort)0);
        w.Write(nameBytes);
        w.Write(data);
        central.Add((nameBytes, crc, (uint)data.Length, (uint)offset));
      }

      long start = output.Position;
      foreach (var (nameBytes, crc, size, offset) in central)
      {
        w.Write(CentralSig);
        w.Write((ushort)20);
        w.Write((ushort)20);
        w.Write(Utf8Flag);
        w.Write((ushort)0);
        w.Write(time);
        w.Write(date);
        w.Write(crc);
        w.Write(size);
        w.Write(size);
        w.Write((ushort)nameBytes.Length);
        w.Write((ushort)0); // extra
        w.Write((ushort)0); // comment
        w.Write((ushort)0); // disk
        w.Write((ushort)0); // internal attributes
        w.Write(0u); // external attributes
        w.Write(offset);
        w.Write(nameBytes);
      }

      long end = output.Position;
      w.Write(EndSig);
      w.Write((ushort)0);
      w.Write((ushort)0);
      w.Write((ushort)central.Count);
      w.Write((ushort)central.Count);
      w.Write((uint)(end - start));
      w.Write((uint)start);
      w.Write((ushort)0);
      w.Flush();
    }

    public static List<(string Name, byte[] Data)> Read(string path)
    {
      using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
      return Read(file);
    }

    public static List<(string Name, byte[] Data)> Read(Stream input)
    {
      var r = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
      long endAt = FindEnd(input);
      input.Position = endAt + 10;
      int count = r.ReadUInt16();
      r.ReadUInt32(); // size of the central directory
      long central = r.ReadUInt32();
      var result = new List<(string, byte[])>(count);
      input.Position = central;
      for (int i = 0; i < count; i++)
      {
        if (r.ReadUInt32() != CentralSig)
        {
          throw new InvalidDataException("Not a SheetNest archive: the zip directory is damaged.");
        }

        r.ReadUInt16();
        r.ReadUInt16();
        ushort flags = r.ReadUInt16();
        ushort method = r.ReadUInt16();
        r.ReadUInt32(); // time and date
        uint crc = r.ReadUInt32();
        uint packed = r.ReadUInt32();
        uint size = r.ReadUInt32();
        int nameLength = r.ReadUInt16();
        int extra = r.ReadUInt16();
        int comment = r.ReadUInt16();
        r.ReadBytes(8); // disk, attributes
        long local = r.ReadUInt32();
        byte[] nameBytes = r.ReadBytes(nameLength);
        input.Position += extra + comment;
        long next = input.Position;
        string name = (flags & Utf8Flag) != 0 ? Encoding.UTF8.GetString(nameBytes) : Latin(nameBytes);

        input.Position = local;
        if (r.ReadUInt32() != LocalSig)
        {
          throw new InvalidDataException("Not a SheetNest archive: a file header is damaged.");
        }

        input.Position = local + 26;
        int localName = r.ReadUInt16();
        int localExtra = r.ReadUInt16();
        input.Position = local + 30 + localName + localExtra;
        byte[] raw = r.ReadBytes((int)packed);
        byte[] data;
        if (method == 0)
        {
          data = raw;
        }
        else if (method == 8)
        {
          using var deflate = new DeflateStream(new MemoryStream(raw), CompressionMode.Decompress);
          using var plain = new MemoryStream((int)size);
          deflate.CopyTo(plain);
          data = plain.ToArray();
        }
        else
        {
          throw new InvalidDataException($"{name}: compression method {method} is not supported.");
        }

        if (data.Length != size || Crc32(data) != crc)
        {
          throw new InvalidDataException($"{name}: the archive is damaged (checksum).");
        }

        if (!name.EndsWith("/", StringComparison.Ordinal))
        {
          result.Add((name, data));
        }

        input.Position = next;
      }

      return result;
    }

    public static uint Crc32(byte[] data)
    {
      uint crc = 0xFFFFFFFF;
      foreach (byte b in data)
      {
        crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
      }

      return ~crc;
    }

    /// <summary>Names without the UTF-8 flag: ASCII as is, anything else as Latin-1 (no code-page provider needed).</summary>
    private static string Latin(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    private static long FindEnd(Stream input)
    {
      long min = Math.Max(0, input.Length - 22 - ushort.MaxValue);
      var buffer = new byte[4];
      for (long at = input.Length - 22; at >= min; at--)
      {
        input.Position = at;
        if (input.Read(buffer, 0, 4) == 4 && BitConverter.ToUInt32(buffer, 0) == EndSig)
        {
          return at;
        }
      }

      throw new InvalidDataException("Not a SheetNest archive (no zip directory).");
    }

    private static (ushort Time, ushort Date) DosTime(DateTime t)
    {
      if (t.Year < 1980)
      {
        t = new DateTime(1980, 1, 1);
      }

      return ((ushort)((t.Hour << 11) | (t.Minute << 5) | (t.Second / 2)), (ushort)(((t.Year - 1980) << 9) | (t.Month << 5) | t.Day));
    }

    private static uint[] MakeCrcTable()
    {
      var table = new uint[256];
      for (uint n = 0; n < 256; n++)
      {
        uint c = n;
        for (int k = 0; k < 8; k++)
        {
          c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }

        table[n] = c;
      }

      return table;
    }
  }
}

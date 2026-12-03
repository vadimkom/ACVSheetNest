namespace DeepNestSharp.RasterNest
{
  using System;
  using System.Collections.Generic;
  using System.IO;
  using System.Linq;

  /// <summary>
  /// The order of the Nest menu's engines (2026-11-30, the user: "best first"): <c>engines\order.txt</c>
  /// beside the app, one engine name per line (a file name without .exe, or Sparrow, or RNest; case does not
  /// matter; blank lines and lines starting with # are skipped). Listed engines come first in that order;
  /// the rest follow below a separator in their usual order. A plain text file, so the order can be changed
  /// on a PC without a new build. No file, or one naming nothing installed, keeps the usual order.
  /// </summary>
  internal static class EngineOrder
  {
    internal const string FileName = "order.txt";

    /// <summary>The names in <paramref name="dir"/>\order.txt; empty when it is missing or unreadable.</summary>
    internal static IReadOnlyList<string> Read(string dir)
    {
      try
      {
        string path = Path.Combine(dir, FileName);
        return File.Exists(path) ? Parse(File.ReadAllLines(path)) : Array.Empty<string>();
      }
      catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
      {
        return Array.Empty<string>();
      }
    }

    internal static IReadOnlyList<string> Parse(IEnumerable<string> lines)
      => lines
        .Select(l => l.Trim())
        .Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>The engines named in <paramref name="order"/>, in its order, and the others as they came.</summary>
    internal static (List<T> Listed, List<T> Others) Split<T>(IReadOnlyList<T> engines, Func<T, string> nameOf, IReadOnlyList<string> order)
    {
      var listed = new List<T>();
      foreach (string name in order)
      {
        foreach (T engine in engines)
        {
          if (string.Equals(nameOf(engine), name, StringComparison.OrdinalIgnoreCase) && !listed.Contains(engine))
          {
            listed.Add(engine);
          }
        }
      }

      return (listed, engines.Where(e => !listed.Contains(e)).ToList());
    }

    internal const string VersionsFileName = "versions.txt";

    /// <summary>
    /// The engines' versions from <paramref name="dir"/>\versions.txt (2026-12-03, the user: "show the
    /// engines' versions, -rust can go"): one engine per line, its name (as in order.txt) and its version,
    /// e.g. <c>opus55-rust v5</c>; # comments. Empty when the file is missing or unreadable.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> ReadVersions(string dir)
    {
      try
      {
        string path = Path.Combine(dir, VersionsFileName);
        return File.Exists(path) ? ParseVersions(File.ReadAllLines(path)) : new Dictionary<string, string>();
      }
      catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
      {
        return new Dictionary<string, string>();
      }
    }

    internal static IReadOnlyDictionary<string, string> ParseVersions(IEnumerable<string> lines)
    {
      var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      foreach (string line in lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal)))
      {
        int space = line.IndexOfAny(new[] { ' ', '\t' });
        if (space > 0 && !versions.ContainsKey(line[..space]))
        {
          versions[line[..space]] = line[(space + 1)..].Trim();
        }
      }

      return versions;
    }

    /// <summary>
    /// An engine's name as the operator reads it: a "-rust" ending dropped (it told the Rust build from the
    /// Go one while both shipped), <paramref name="geometryName"/> for "geometry", and the version after it.
    /// </summary>
    internal static string Shown(string name, IReadOnlyDictionary<string, string> versions, string geometryName)
    {
      string shown = string.Equals(name, "geometry", StringComparison.OrdinalIgnoreCase) ? geometryName
        : name.EndsWith("-rust", StringComparison.OrdinalIgnoreCase) && name.Length > 5 ? name[..^5]
        : name;
      return versions.TryGetValue(name, out string? v) && !string.IsNullOrEmpty(v) ? shown + " " + v : shown;
    }
  }
}

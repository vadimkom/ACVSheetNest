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
  }
}

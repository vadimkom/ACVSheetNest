namespace DeepNestSharp.RasterNest
{
  using System;
  using System.Collections.Generic;
  using System.IO;
  using System.Linq;
  using System.Text.Json;
  using System.Threading;
  using DeepNestLib;
  using DeepNestLib.NestProject;
  using DeepNestLib.Placement;

  /// <summary>
  /// Engine protocol v2 (draft, engine-kit/ENGINE_PROTOCOL_V2.md, 2026-12-08): the engine is handed the sheet
  /// itself and chooses what goes on it, with kits, fillers, holes and the sheet's own outline. Nothing nests
  /// through v2 yet. For now the job a v2 engine would get for each sheet is only written out beside the v1
  /// run, so engines can be built and measured on real jobs. The v1 path (Sparrow's format, BuildJaguaJson and
  /// everything around it) stays exactly as it is (the user: "v1 не ломаем, оставь на память").
  /// </summary>
  internal static partial class SparrowNestService
  {
    private static readonly AsyncLocal<string?> DumpJobsV2Override = new AsyncLocal<string?>();
    private static int diagDumpV2Seq;

    /// <summary>
    /// Where v2 jobs are written: <c>SHEETNEST_DUMP_JOBS_V2</c>, or a folder set for the work started from
    /// here on (tests; an <see cref="AsyncLocal{T}"/>, so other nests running at the same time are not caught).
    /// Null or empty writes nothing.
    /// </summary>
    internal static string? DumpJobsV2Dir
    {
      get => DumpJobsV2Override.Value ?? Environment.GetEnvironmentVariable("SHEETNEST_DUMP_JOBS_V2");
      set => DumpJobsV2Override.Value = value;
    }

    /// <summary>A written v2 job: its file, and the part (Source) behind each item id.</summary>
    private sealed record JobV2Dump(string Path, IReadOnlyList<int> Sources);

    /// <summary>Writes the v2 job for the parts still owed and one stock size, when asked to (see
    /// <see cref="DumpJobsV2Dir"/>). Never throws: it is diagnostics beside the real nest.</summary>
    private static JobV2Dump? DumpJobV2(List<Loaded> loaded, Dictionary<int, int> pool, StockSize size, double margin)
    {
      string? dir = DumpJobsV2Dir;
      if (string.IsNullOrWhiteSpace(dir))
      {
        return null;
      }

      try
      {
        string? json = BuildJobV2(loaded, pool, size.W, size.H, size.Shape, margin);
        if (json == null)
        {
          return null;
        }

        Directory.CreateDirectory(dir);
        int n = Interlocked.Increment(ref diagDumpV2Seq);
        string path = Path.Combine(dir, $"job_v2_{n}.json");
        File.WriteAllText(path, json);
        return new JobV2Dump(path, Owed(loaded, pool).Select(l => l.Source).ToList());
      }
      catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
      {
        return null; // a folder that cannot be written must not stop the nest
      }
    }

    /// <summary>
    /// Writes what the v1 path made of each sheet whose job was written, as a v2 answer beside it
    /// (<c>job_v2_N.v1.json</c>): the yardstick a v2 engine is measured against, and a check of the job itself,
    /// since tools/check2.mjs must find the host's own sheet clean. This is the sheet as <see cref="RunNestBody"/>
    /// leaves it (engine, host passes, holes filled), before rows are compared with it. A sheet cloned from the
    /// one before has no job of its own and is not written.
    /// </summary>
    private static void WriteSheetsAsV2Answers(Dictionary<int, JobV2Dump> jobs, List<List<IPartPlacement>> sheets, Dictionary<int, Loaded> loadedById)
    {
      foreach (var (sheetIndex, job) in jobs)
      {
        try
        {
          var placements = new List<Dictionary<string, object>>();
          var notes = new List<string>();
          foreach (var pp in sheets[sheetIndex])
          {
            int item = IndexOf(job.Sources, pp.Source);
            if (item < 0)
            {
              notes.Add($"part {pp.Source} is not in the job");
              continue;
            }

            // The placed outline is the nominal one turned about the origin and shifted: find the shift from
            // the first vertex and make sure every other vertex agrees.
            var nominal = loadedById[pp.Source].Nfp.Points;
            var placed = pp.PlacedPart.Points;
            double r = pp.Rotation * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            (double X, double Y) Turn(SvgPoint p) => ((p.X * c) - (p.Y * s), (p.X * s) + (p.Y * c));
            var t0 = Turn(nominal[0]);
            double x = placed[0].X - t0.X, y = placed[0].Y - t0.Y;
            double worst = placed.Length != nominal.Length
              ? double.PositiveInfinity
              : nominal.Select((p, i) => { var t = Turn(p); return Math.Max(Math.Abs(t.X + x - placed[i].X), Math.Abs(t.Y + y - placed[i].Y)); }).Max();
            if (worst > 1e-6)
            {
              notes.Add($"#{placements.Count}: the placed outline is not the job's turned by {pp.Rotation} ({worst:G3} off)");
            }

            placements.Add(new Dictionary<string, object> { ["item"] = item, ["rotation"] = pp.Rotation, ["mirror"] = false, ["x"] = x, ["y"] = y });
          }

          var answer = new Dictionary<string, object?>
          {
            ["protocol"] = 2,
            ["status"] = "ok",
            ["message"] = notes.Count == 0 ? null : string.Join("; ", notes),
            ["placements"] = placements,
            ["stats"] = new Dictionary<string, object> { ["source"] = "SheetNest v1 path" },
          };
          File.WriteAllText(Path.ChangeExtension(job.Path, ".v1.json"), JsonSerializer.Serialize(answer));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
          // diagnostics must not stop the nest
        }
      }

      static int IndexOf(IReadOnlyList<int> list, int value)
      {
        for (int i = 0; i < list.Count; i++)
        {
          if (list[i] == value)
          {
            return i;
          }
        }

        return -1;
      }
    }

    private static List<Loaded> Owed(List<Loaded> loaded, Dictionary<int, int> pool) =>
      loaded.Where(l => pool.TryGetValue(l.Source, out int q) && q > 0).ToList();

    /// <summary>
    /// The v2 job (ENGINE_PROTOCOL_V2.md, section 4) for the parts in <paramref name="pool"/> on one sheet of
    /// <paramref name="w"/> × <paramref name="h"/>. Null when the job holds a part that may share a cut:
    /// common cutting is not part of v2.0, such sheets stay on v1.
    /// </summary>
    /// <remarks>
    /// <para>The parts are as v1 has them by now: a mirrored population is already flipped (mirror: false),
    /// and a job cut from the right is already mirrored for the engine (CutDirection.cs), so the anchor is
    /// always bottom_left here. Fillers come with the count the stock could hold; v2 says max: null.</para>
    /// </remarks>
    private static string? BuildJobV2(List<Loaded> loaded, Dictionary<int, int> pool, int w, int h, INfp? sheetShape, double margin)
    {
      var owed = Owed(loaded, pool);
      if (owed.Count == 0 || owed.Any(l => l.Cc != CommonCuttingMode.None))
      {
        return null;
      }

      // The spacing most parts keep is the job's; a part keeping another says so itself.
      double spacing = owed.GroupBy(l => l.EffSpacing).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;

      var items = owed.Select((l, idx) =>
      {
        var item = new Dictionary<string, object?>
        {
          ["id"] = idx,
          ["shape"] = new Dictionary<string, object>
          {
            ["outer"] = Ring(l.Nfp),
            ["holes"] = (l.Nfp.Children ?? new List<INfp>()).Select(Ring).Where(r => r.Count >= 3).ToList(),
          },
          ["min"] = 0,
          ["max"] = l.Fill ? null : pool[l.Source],
          ["priority"] = Math.Clamp(l.Priority, 1, 10),
          ["orientations"] = l.Continuous ? "free" : (object)l.Angles.Select(a => (double)a).ToArray(),
          ["mirror"] = false,
          ["spacing"] = Math.Abs(l.EffSpacing - spacing) < 1e-9 ? null : l.EffSpacing,
        };
        return item;
      }).ToList();

      var kitIds = owed.Select((l, idx) => (l, idx)).Where(t => t.l.Fill && t.l.Kit).Select(t => t.idx).ToList();
      var kits = kitIds.Count > 1
        ? new[] { new Dictionary<string, object> { ["members"] = kitIds.ToDictionary(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture), _ => 1) } }
        : Array.Empty<Dictionary<string, object>>();

      var sheet = new Dictionary<string, object?>
      {
        ["width"] = (double)w,
        ["height"] = (double)h,
        ["outline"] = sheetShape == null ? null : Ring(sheetShape),
        ["keep_out"] = sheetShape == null ? new List<List<double[]>>() : (sheetShape.Children ?? new List<INfp>()).Select(Ring).Where(r => r.Count >= 3).ToList(),
        ["margin"] = margin,
        ["anchor"] = "bottom_left",
      };

      var job = new Dictionary<string, object?>
      {
        ["protocol"] = 2,
        ["tolerance"] = 1e-5,
        ["sheet"] = sheet,
        ["spacing"] = spacing,
        ["items"] = items,
        ["kits"] = kits,
      };
      return JsonSerializer.Serialize(job);
    }

    /// <summary>The outline's points without a repeated closing vertex.</summary>
    private static List<double[]> Ring(INfp poly)
    {
      var pts = poly.Points;
      int n = pts.Length;
      if (n > 1 && Math.Abs(pts[0].X - pts[n - 1].X) < 1e-9 && Math.Abs(pts[0].Y - pts[n - 1].Y) < 1e-9)
      {
        n--;
      }

      var ring = new List<double[]>(n);
      for (int i = 0; i < n; i++)
      {
        ring.Add(new[] { pts[i].X, pts[i].Y });
      }

      return ring;
    }
  }
}

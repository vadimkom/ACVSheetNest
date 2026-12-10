namespace DeepNestSharp.RasterNest
{
  using System;
  using System.Collections.Concurrent;
  using System.Collections.Generic;
  using System.Diagnostics;
  using System.Globalization;
  using System.IO;
  using System.Linq;
  using System.Text.Json;
  using System.Threading;
  using System.Threading.Tasks;
  using DeepNestLib;
  using DeepNestLib.NestProject;
  using DeepNestLib.Placement;

  /// <summary>
  /// Nesting through engine protocol v2 (engine-kit/ENGINE_PROTOCOL_V2.md; the user, 2026-12-08: "встраивай
  /// sol в SheetNest"). An engine that says so in <c>--capabilities</c> is handed the sheet itself: the parts
  /// still owed with their counts, fillers, priorities, kits, holes and the sheet's own outline, and it chooses
  /// what goes on. The v1 passes that only work around a strip (SelectBatch, the last-chance and one-kit
  /// retries, PriorityFirst, FillUp, free room, TopUpWithFillers) are not run on such a sheet. The answer is
  /// still judged by the rule the sheet is cut by (DeferUnfit), as every v1 sheet is. A sheet v2 cannot
  /// describe (a part that may share a cut) and every engine without v2 stay on v1, which is unchanged.
  /// </summary>
  internal static partial class SparrowNestService
  {
    private static readonly ConcurrentDictionary<(string Path, DateTime Written), bool> V2ByEngine = new();

    /// <summary>Set <c>SHEETNEST_V2=0</c> to run every engine through v1, as before 2026-12-08.</summary>
    internal static bool V2Enabled => Environment.GetEnvironmentVariable("SHEETNEST_V2") != "0";

    /// <summary>Sheets nested through v2 on the last nest, and tries that gave no usable answer (diagnostics).</summary>
    internal static int DiagV2Sheets;

    internal static int DiagV2Failed;

    /// <summary>Parts a v2 sheet lost to the check it is cut by (DeferUnfit, off the shaped metal). Zero when
    /// the engine and the host agree on the rules: the test of that.</summary>
    internal static int DiagV2Deferred;

    /// <summary>The engine speaks protocol 2: <c>--capabilities</c> prints JSON whose <c>protocols</c> holds 2.
    /// Asked once per file (path and time written), so a rebuilt engine is asked again.</summary>
    internal static bool SpeaksV2(string exe)
    {
      if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe) || !V2Enabled)
      {
        return false;
      }

      var key = (Path.GetFullPath(exe), File.GetLastWriteTimeUtc(exe));
      return V2ByEngine.GetOrAdd(key, k => AskCapabilities(k.Path));
    }

    private static bool AskCapabilities(string exe)
    {
      try
      {
        var psi = new ProcessStartInfo
        {
          FileName = exe,
          RedirectStandardOutput = true,
          RedirectStandardError = true,
          UseShellExecute = false,
          CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--capabilities");
        using var proc = Process.Start(psi);
        var stdout = proc.StandardOutput.ReadToEndAsync();
        _ = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(10_000))
        {
          TryKill(proc);
          return false;
        }

        // Sparrow and the v1 engines take an unknown flag as an error or as a job: either way no JSON.
        string text = stdout.Result.Trim();
        int open = text.IndexOf('{');
        if (open < 0)
        {
          return false;
        }

        using var doc = JsonDocument.Parse(text.Substring(open));
        return doc.RootElement.TryGetProperty("protocols", out var protocols)
          && protocols.ValueKind == JsonValueKind.Array
          && protocols.EnumerateArray().Any(p => p.ValueKind == JsonValueKind.Number && p.GetInt32() == 2);
      }
      catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is JsonException
        || ex is System.ComponentModel.Win32Exception || ex is FormatException)
      {
        return false;
      }
    }

    /// <summary>The protocol's <c>--effort</c> for the operator's setting: Draft 1, Nest 3, Best 6 (section 3).
    /// Fast is 3 as well, with fewer seeds: at 1, sol laid one of eight seeds right on the counted side with
    /// 150 fillers (2026-12-08), and Draft is Sparrow's in the app anyway.</summary>
    internal static int V2Effort(NestEffort effort) => effort switch
    {
      NestEffort.Draft => 1,
      NestEffort.Best => 6,
      _ => 3,
    };

    /// <summary>Seeds raced per sheet. Fixed per effort, never by the machine, so two computers agree.</summary>
    internal static int V2Tries(NestEffort effort) => effort switch
    {
      NestEffort.Draft => 2,
      NestEffort.Fast => 4,
      NestEffort.Best => 12,
      _ => 8,
    };

    /// <summary>The engine is told to stop by itself well inside the leash (section 3: a brake, not a budget).</summary>
    private const int V2TimeLimitMs = 90_000;

    /// <summary>The score of section 5, lowest priority number first: min met, area per tier, filler area, used length.</summary>
    internal sealed record V2Score(bool MinOk, double[] Tiers, double FillArea, double UsedLength)
    {
      /// <summary>&gt; 0 when this is better than <paramref name="other"/>, by the rule of check2.mjs.</summary>
      public int CompareTo(V2Score other)
      {
        if (this.MinOk != other.MinOk)
        {
          return this.MinOk ? 1 : -1;
        }

        for (int t = 0; t < this.Tiers.Length; t++)
        {
          double d = this.Tiers[t] - other.Tiers[t];
          if (Math.Abs(d) > 0.5)
          {
            return Math.Sign(d);
          }
        }

        double f = this.FillArea - other.FillArea;
        if (Math.Abs(f) > 0.5)
        {
          return Math.Sign(f);
        }

        double u = other.UsedLength - this.UsedLength;
        return Math.Abs(u) > 1e-3 ? Math.Sign(u) : 0;
      }
    }

    /// <summary>A part's own metal: its outline less its holes.</summary>
    private static double NetArea(Loaded l)
      => Math.Abs(l.Nfp.Area) - (l.Nfp.Children ?? new List<INfp>()).Sum(c => Math.Abs(c.Area));

    private static V2Score ScoreV2(IReadOnlyList<IPartPlacement> placements, Dictionary<int, Loaded> loadedById)
    {
      var tiers = new double[10];
      double fill = 0, used = 0;
      foreach (var pp in placements)
      {
        var l = loadedById[pp.Source];
        double a = NetArea(l);
        if (l.Fill)
        {
          fill += a;
        }
        else
        {
          tiers[Math.Clamp(l.Priority, 1, 10) - 1] += a;
        }

        used = Math.Max(used, pp.PlacedPart.Points.Max(p => p.X));
      }

      return new V2Score(true, tiers, fill, used);
    }

    /// <summary>A sheet the v2 engine made, as the v1 path's own sheets are kept.</summary>
    private sealed record V2Sheet(List<IPartPlacement> Placements, Dictionary<int, int> PlacedBySrc, int Seed, V2Score Score);

    /// <summary>
    /// One sheet of <paramref name="size"/> through v2: <see cref="V2Tries"/> seeds raced, the best answer by
    /// section 5 kept. Null when the sheet cannot be put in v2 (common cut) or no try answered usably; the
    /// caller then nests it on v1. Every placement is checked to be an item the job offered at an orientation
    /// it allowed, within its max; anything else is left off, never trusted.
    /// </summary>
    private static V2Sheet? NestSheetV2(
      string exe,
      List<Loaded> loaded,
      Dictionary<int, int> pool,
      Dictionary<int, Loaded> loadedById,
      StockSize size,
      double margin,
      NestEffort effort,
      int seedOffset,
      CancellationToken cancel,
      out string? error,
      bool lookahead = false)
    {
      error = null;
      string? job = BuildJobV2(loaded, pool, size.W, size.H, size.Shape, margin);
      if (job == null)
      {
        return null;
      }

      var owed = Owed(loaded, pool);
      string workDir = Path.Combine(Path.GetTempPath(), "sheetnest-v2", Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(workDir);
      try
      {
        string jobPath = Path.Combine(workDir, "job.json");
        File.WriteAllText(jobPath, job);

        int tries = V2Tries(effort);
        var answers = new V2Sheet?[tries];
        string? firstError = null;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(tries, Concurrency(effort))), CancellationToken = cancel };
        try
        {
          Parallel.For(0, tries, options, j =>
          {
            int seed = seedOffset + j + 1;
            string outPath = Path.Combine(workDir, $"result{seed.ToString(CultureInfo.InvariantCulture)}.json");
            string? json = RunV2Once(exe, workDir, jobPath, outPath, seed, V2Effort(effort), cancel, out string? tryError);
            if (json == null)
            {
              Interlocked.CompareExchange(ref firstError, tryError, null);
              Interlocked.Increment(ref DiagV2Failed);
              return;
            }

            var sheet = ReadAnswerV2(json, owed, pool, loadedById, out string? readError);
            if (sheet == null)
            {
              Interlocked.CompareExchange(ref firstError, readError, null);
              Interlocked.Increment(ref DiagV2Failed);
              return;
            }

            answers[j] = new V2Sheet(sheet.Value.Placements, sheet.Value.PlacedBySrc, seed, ScoreV2(sheet.Value.Placements, loadedById));
          });
        }
        catch (OperationCanceledException)
        {
          error = "Cancelled.";
          return null;
        }

        V2Sheet? best = null;
        foreach (var a in answers)
        {
          if (a != null && (best == null || a.Score.CompareTo(best.Score) > 0))
          {
            best = a; // ties go to the lower seed: the answer depends on the job, not on which try ran first
          }
        }

        if (best != null && lookahead && !owed.Any(l => l.Fill))
        {
          best = LookAheadV2(exe, workDir, loaded, pool, loadedById, size, margin, effort, answers, best, cancel);
        }

        error = best == null ? firstError ?? "The v2 engine gave no answer." : null;
        return best;
      }
      finally
      {
        try
        {
          Directory.Delete(workDir, true);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
          // a file still held by a killed engine: the temp folder keeps it
        }
      }
    }

    /// <summary>Tries of the sheet before the last whose rest is laid to see which leaves the longest offcut.</summary>
    private const int LookAheadCandidates = 4;

    /// <summary>Sheets whose try was changed by looking at the last sheet; for the tests.</summary>
    internal static int DiagV2LookAhead;

    /// <summary>
    /// The sheet before the last (2026-12-10, the user's jobFull: Sparrow, 1250 × 2368 left, beat every v2
    /// engine): section 5 takes the try with the most metal on this sheet, and the v2 engines packed the first
    /// sheet denser than Sparrow (opus 2.63 m², Sparrow 2.58) but left a 342 × 460 or a 708 × 539 part for the
    /// second, Sparrow only thin strips (130 mm). When what a try leaves fits on one more sheet, the job ends
    /// there, and the operator ranks the job by the offcut of that last sheet. So the best tries with different
    /// leftovers (up to <see cref="LookAheadCandidates"/>, the same min met) each have their rest laid once, by
    /// the same engine, effort and seed, on a sheet of the same size; the try whose rest all goes on and is
    /// shortest wins (ties to the better score). When no rest fits on one sheet, or every try takes all, the
    /// best by section 5 stays. The next sheet is then nested as any other, so it can only come out as short
    /// or shorter than seen here.
    /// </summary>
    private static V2Sheet LookAheadV2(
      string exe,
      string workDir,
      List<Loaded> loaded,
      Dictionary<int, int> pool,
      Dictionary<int, Loaded> loadedById,
      StockSize size,
      double margin,
      NestEffort effort,
      V2Sheet?[] answers,
      V2Sheet best,
      CancellationToken cancel)
    {
      Dictionary<int, int> Rest(V2Sheet a) => pool
        .Select(kv => (kv.Key, Left: kv.Value - (a.PlacedBySrc.TryGetValue(kv.Key, out int n) ? n : 0)))
        .Where(kv => kv.Left > 0)
        .ToDictionary(kv => kv.Key, kv => kv.Left);

      if (Rest(best).Count == 0)
      {
        return best; // this sheet is the last one
      }

      var sheetArea = size.Shape != null ? ShapeArea(size.Shape) : (double)size.W * size.H;
      var ranked = answers
        .Where(a => a != null && a.Score.MinOk == best.Score.MinOk)
        .Select(a => a!)
        .OrderByDescending(a => a, Comparer<V2Sheet>.Create((x, y) => x.Score.CompareTo(y.Score)))
        .ThenBy(a => a.Seed)
        .ToList();
      var candidates = new List<(V2Sheet Try, Dictionary<int, int> Left)>();
      var seen = new HashSet<string>(StringComparer.Ordinal);
      foreach (var a in ranked)
      {
        var rest = Rest(a);
        string key = string.Join(",", rest.OrderBy(kv => kv.Key).Select(kv => kv.Key.ToString(CultureInfo.InvariantCulture) + ":" + kv.Value.ToString(CultureInfo.InvariantCulture)));
        double restArea = rest.Sum(kv => kv.Value * NetArea(loadedById[kv.Key]));
        if (restArea > sheetArea || !seen.Add(key))
        {
          continue; // cannot all go on one sheet, or the same rest as a better try
        }

        candidates.Add((a, rest));
        if (candidates.Count == LookAheadCandidates)
        {
          break;
        }
      }

      if (candidates.Count == 0 || (candidates.Count == 1 && ReferenceEquals(candidates[0].Try, best)))
      {
        return best; // nothing to weigh against
      }

      var lengths = new double?[candidates.Count];
      var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(candidates.Count, Concurrency(effort))), CancellationToken = cancel };
      try
      {
        Parallel.For(0, candidates.Count, options, i =>
        {
          var (a, rest) = candidates[i];
          string? job = BuildJobV2(loaded, rest, size.W, size.H, size.Shape, margin);
          if (job == null)
          {
            return;
          }

          string tag = "ahead" + i.ToString(CultureInfo.InvariantCulture);
          string jobPath = Path.Combine(workDir, tag + "-job.json");
          string outPath = Path.Combine(workDir, tag + "-result.json");
          File.WriteAllText(jobPath, job);
          string? json = RunV2Once(exe, workDir, jobPath, outPath, a.Seed, V2Effort(effort), cancel, out _);
          if (json == null || ReadAnswerV2(json, Owed(loaded, rest), rest, loadedById, out _) is not { } next)
          {
            return;
          }

          if (next.PlacedBySrc.Values.Sum() == rest.Values.Sum())
          {
            lengths[i] = ScoreV2(next.Placements, loadedById).UsedLength;
          }
        });
      }
      catch (OperationCanceledException)
      {
        return best;
      }

      int pick = -1;
      for (int i = 0; i < candidates.Count; i++)
      {
        if (lengths[i] is double len && (pick < 0 || len < lengths[pick]!.Value - 1.0))
        {
          pick = i; // shorter by more than a millimetre; otherwise the better score, listed first, stays
        }
      }

      if (pick < 0)
      {
        return best;
      }

      if (!ReferenceEquals(candidates[pick].Try, best))
      {
        Interlocked.Increment(ref DiagV2LookAhead);
      }

      return candidates[pick].Try;
    }

    /// <summary>Reads a v2 answer into placements of the job's parts. Null when it is not a v2 answer at all.</summary>
    private static (List<IPartPlacement> Placements, Dictionary<int, int> PlacedBySrc)? ReadAnswerV2(
      string json,
      List<Loaded> owed,
      Dictionary<int, int> pool,
      Dictionary<int, Loaded> loadedById,
      out string? error)
    {
      error = null;
      try
      {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String && status.GetString() == "error")
        {
          error = "The v2 engine said: " + (root.TryGetProperty("message", out var m) ? m.ToString() : "error");
          return null;
        }

        if (!root.TryGetProperty("placements", out var list) || list.ValueKind != JsonValueKind.Array)
        {
          error = "The v2 engine's answer has no placements.";
          return null;
        }

        var placements = new List<IPartPlacement>();
        var by = new Dictionary<int, int>();
        foreach (var p in list.EnumerateArray())
        {
          int item = p.GetProperty("item").GetInt32();
          if (item < 0 || item >= owed.Count)
          {
            continue;
          }

          var l = owed[item];
          bool mirror = p.TryGetProperty("mirror", out var mi) && mi.ValueKind == JsonValueKind.True;
          double rot = p.TryGetProperty("rotation", out var r) ? r.GetDouble() : 0;
          double x = p.GetProperty("x").GetDouble();
          double y = p.GetProperty("y").GetDouble();
          int had = by.TryGetValue(l.Source, out int n) ? n : 0;
          // The job asked for none of this: mirror is never offered (a mirrored population is its own part),
          // and a counted part comes no more times than it is owed. A filler is offered as many as fit, but the
          // pool holds what the stock can take of it, and no sheet takes more than that.
          if (mirror || !AllowedV2(l, rot) || had >= pool[l.Source] || !double.IsFinite(x) || !double.IsFinite(y))
          {
            continue;
          }

          var turned = Math.Abs(rot % 360) < 1e-9 ? l.Nfp : l.Nfp.Rotate(rot);
          placements.Add(new PartPlacement(turned) { X = x, Y = y, Rotation = rot, Source = l.Source, IsMirrored = l.Mirrored });
          by[l.Source] = had + 1;
        }

        return (placements, by);
      }
      catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException || ex is FormatException)
      {
        error = "The v2 engine's answer could not be read: " + ex.Message;
        return null;
      }
    }

    /// <summary>The sheets so far and this v2 sheet as a candidate result, for the live preview. Never throws.</summary>
    private static INestResult? PreviewV2(
      List<List<IPartPlacement>> sheetLayouts,
      List<(int W, int H)> sheetSizes,
      List<INfp> sheetShapes,
      List<IPartPlacement> placements,
      int w,
      int h,
      INfp? shape,
      Dictionary<int, int> pool,
      Dictionary<int, Loaded> loadedById,
      Dictionary<int, int> placedBySrc)
    {
      try
      {
        var collection = new SheetPlacementCollection();
        for (int prev = 0; prev < sheetLayouts.Count; prev++)
        {
          collection.Add(new SheetPlacement(
            PlacementTypeEnum.BoundingBox,
            MakeSheet(prev + 1, sheetSizes[prev].W, sheetSizes[prev].H, sheetShapes[prev]),
            sheetLayouts[prev],
            0,
            SvgNest.Config.ClipperScale,
            requiresMergedLines: false));
        }

        // A copy: the sheet goes on to DeferUnfit, which moves placements while the UI draws the preview.
        collection.Add(new SheetPlacement(
          PlacementTypeEnum.BoundingBox,
          MakeSheet(sheetLayouts.Count + 1, w, h, shape),
          ClonePlacements(placements, null).Placements,
          0,
          SvgNest.Config.ClipperScale,
          requiresMergedLines: false));

        var unplaced = new List<INfp>();
        foreach (var kv in pool)
        {
          int left = kv.Value - (placedBySrc.TryGetValue(kv.Key, out int n) ? n : 0);
          for (int q = 0; q < left && !loadedById[kv.Key].Fill; q++)
          {
            unplaced.Add(loadedById[kv.Key].Nfp);
          }
        }

        int placedTotal = collection.Sum(sp => sp.PartPlacements.Count);
        return new NestResult(placedTotal + unplaced.Count, collection, unplaced, PlacementTypeEnum.BoundingBox, 0, 0);
      }
      catch (Exception)
      {
        return null; // a preview must never stop the nest
      }
    }

    /// <summary>The rotation is one the job offered the part (free, or one of its angles).</summary>
    private static bool AllowedV2(Loaded l, double rot)
    {
      if (l.Continuous)
      {
        return true;
      }

      double r = ((rot % 360) + 360) % 360;
      return l.Angles.Any(a => Math.Abs(((((a - r) % 360) + 540) % 360) - 180) < 1e-6);
    }

    /// <summary>One try: <c>--protocol 2 -i job -o result --seed S --effort E --time-limit-ms T --threads 1</c>.</summary>
    private static string? RunV2Once(string exe, string workDir, string jobPath, string outPath, int seed, int effort, CancellationToken cancel, out string? error)
    {
      error = null;
      var psi = new ProcessStartInfo
      {
        FileName = exe,
        WorkingDirectory = workDir,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true,
      };
      foreach (string a in new[]
      {
        "--protocol", "2", "-i", jobPath, "-o", outPath,
        "--seed", seed.ToString(CultureInfo.InvariantCulture),
        "--effort", effort.ToString(CultureInfo.InvariantCulture),
        "--time-limit-ms", V2TimeLimitMs.ToString(CultureInfo.InvariantCulture),
        "--threads", "1",
      })
      {
        psi.ArgumentList.Add(a);
      }

      var output = new Queue<string>();
      void OnLine(string? line)
      {
        if (line == null)
        {
          return;
        }

        lock (output)
        {
          output.Enqueue(line);
          if (output.Count > EngineFailures.OutputLines)
          {
            output.Dequeue();
          }
        }
      }

      var run = Stopwatch.StartNew();
      EngineFailure Failed(EngineFailureKind kind, int exitCode, string reason)
      {
        string[] lines;
        lock (output)
        {
          lines = output.ToArray();
        }

        return EngineFailures.Save(exe, jobPath, psi.ArgumentList, kind, exitCode, run.Elapsed.TotalSeconds, reason, lines);
      }

      Process proc;
      try
      {
        proc = Process.Start(psi);
      }
      catch (Exception ex)
      {
        error = "Could not start the nesting engine: " + ex.Message;
        Failed(EngineFailureKind.NotStarted, -1, error);
        return null;
      }

      using (proc)
      {
        try
        {
          proc.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
        }

        proc.OutputDataReceived += (s, e) => OnLine(e.Data);
        proc.ErrorDataReceived += (s, e) => OnLine(e.Data);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        int waitMs = ThirdPartyEngineLeashSeconds * 1000;
        using (cancel.Register(() => TryKill(proc)))
        {
          bool exited = false;
          while (!exited && !cancel.IsCancellationRequested && run.ElapsedMilliseconds < waitMs)
          {
            exited = proc.WaitForExit(500);
          }

          if (cancel.IsCancellationRequested)
          {
            error = "Cancelled.";
            return null;
          }

          if (!exited)
          {
            TryKill(proc);
            error = $"The nesting engine did not answer in {waitMs / 1000} s; stopped.";
            Failed(EngineFailureKind.TimedOut, -1, error);
            return null;
          }
        }

        proc.WaitForExit();
        if (!File.Exists(outPath))
        {
          error = $"The nesting engine produced no solution (exit {proc.ExitCode}).";
          Failed(EngineFailureKind.NoAnswer, proc.ExitCode, error);
          return null;
        }

        return File.ReadAllText(outPath);
      }
    }
  }
}

namespace DeepNestSharp.RasterNest
{
  using System;
  using System.Collections.Generic;
  using System.Linq;
  using System.Runtime.CompilerServices;
  using System.Threading;
  using DeepNestLib;
  using DeepNestLib.NestProject;
  using DeepNestLib.Placement;

  /// <summary>
  /// Repeated sheets (2026-12-04, the user: an order of 41 electrical cabinets, six parts each, was cut as 13
  /// identical sheets of three cabinets less one part, and a 14th with the rest: "easier to cut"). The engine
  /// packs every sheet as densely as it can with whatever is waiting, so such a plan only ever came by luck.
  /// <para>An order whose counts share a divisor N is N products of the same parts. One sheet is packed with
  /// k products for the most k that all go on (and k + 1, whose leftovers make the sheet "k + 1 less a part");
  /// that sheet is repeated as many times as the order holds it, and the rest is nested as usual. The plan
  /// with the fewest sheets wins, then the most repeats. It is offered beside the ordinary nest, never
  /// instead of it: repeats may cost a sheet, and which one to cut is the operator's call (the user: "show
  /// both, it depends").</para>
  /// </summary>
  internal static partial class SparrowNestService
  {
    /// <summary>What a repeated-sheets nest is made of: the sheet repeated, how many times, how many products on it.</summary>
    public sealed class RepeatPlan
    {
      public int Repeats { get; init; }

      public int ProductsPerSheet { get; init; }

      /// <summary>The repeated sheet holds that many products less some parts, which go with the rest.</summary>
      public bool LessSomeParts { get; init; }
    }

    private static readonly ConditionalWeakTable<INestResult, RepeatPlan> RepeatPlans = new ConditionalWeakTable<INestResult, RepeatPlan>();

    /// <summary>The plan of a nest made by <see cref="RepeatedSheets"/>; null for any other.</summary>
    internal static RepeatPlan RepeatsOf(INestResult result)
      => result != null && RepeatPlans.TryGetValue(result, out var plan) ? plan : null;

    /// <summary>
    /// How many products the order is: the greatest common divisor of the counts, when every part is counted
    /// (no fillers) and none is cut in common. 0 or 1 means the order is not several of one product.
    /// </summary>
    internal static int Products(IReadOnlyList<RasterPartInfo> parts)
    {
      if (parts == null || parts.Count == 0 || parts.Any(p => p == null || p.Fill || p.Quantity <= 0 || p.Cc != CommonCuttingMode.None))
      {
        return 0;
      }

      int g = 0;
      foreach (var p in parts)
      {
        g = Gcd(g, p.Quantity);
      }

      return g;

      static int Gcd(int a, int b)
      {
        while (b != 0)
        {
          (a, b) = (b, a % b);
        }

        return a;
      }
    }

    /// <summary>
    /// The order laid as one sheet repeated plus a nested remainder (see the class remarks); null when the job
    /// is not several of one product on one rectangular sheet size, when a single product does not go on a
    /// sheet, when the whole order goes on one sheet, or when no sheet repeats at least twice.
    /// </summary>
    internal static INestResult RepeatedSheets(
      IReadOnlyList<RasterPartInfo> parts,
      IReadOnlyList<(int Win, int Hin, int Qty, bool Unlimited, int Priority)> stock,
      IReadOnlyList<INfp> stockShapes,
      int rotations,
      double spacing,
      double margin,
      int perSheetBudgetSec,
      string sparrowExePath,
      out string error,
      CancellationToken cancel = default,
      NestEffort effort = NestEffortDefaults.Default,
      double commonLineGap = CommonLineDefaults.DefaultGapInches,
      double geometryTolerance = CommonLineDefaults.DefaultGeometryToleranceInches,
      int commonLineMaxClusterParts = CommonLineDefaults.AutoMaxClusterParts,
      int seedOffset = 0,
      bool fromRight = false)
    {
      error = null;
      int products = Products(parts);
      if (products < 2 || stock == null)
      {
        return null;
      }

      // One rectangular size: the plan is about one sheet repeated, and the remainder goes on the same size.
      var rows = stock.Where(s => s.Win > 0 && s.Hin > 0 && (s.Unlimited || s.Qty > 0)).ToList();
      if (rows.Count == 0
        || rows.Select(s => (s.Win, s.Hin)).Distinct().Count() != 1
        || (stockShapes != null && stockShapes.Any(DeepNestLib.IO.SheetShape.IsShaped)))
      {
        return null;
      }

      int w = rows[0].Win;
      int h = rows[0].Hin;
      bool unlimited = rows.Any(s => s.Unlimited);
      int sheetsInStock = unlimited ? int.MaxValue : rows.Sum(s => s.Qty);
      int priority = rows.Min(s => s.Priority);
      int[] perProduct = parts.Select(p => p.Quantity / products).ToArray();
      int perProductTotal = perProduct.Sum();

      // sheets = 0: as many as the stock has (the rest); else exactly that many (the sheet to repeat).
      INestResult Run(IReadOnlyList<RasterPartInfo> ps, int sheets, out string err, int seedMore = 0)
        => Nest(
          ps,
          new[] { sheets > 0 ? (w, h, sheets, false, priority) : (w, h, unlimited ? 1 : sheetsInStock, unlimited, priority) },
          rotations,
          spacing,
          margin,
          perSheetBudgetSec,
          sparrowExePath,
          out err,
          cancel,
          null,
          effort,
          commonLineGap,
          geometryTolerance,
          commonLineMaxClusterParts,
          null,
          seedOffset + seedMore,
          null,
          true,
          fromRight);

      var tried = new Dictionary<int, (INestResult Result, int[] Placed)>();
      (INestResult Result, int[] Placed) OneSheetOf(int k, out string err)
      {
        err = null;
        if (!tried.TryGetValue(k, out var t))
        {
          var r = Run(Times(parts, perProduct, k), 1, out err);
          t = (r, r == null ? null : PlacedBySource(r, parts.Count));
          tried[k] = t;
        }

        return t;
      }

      bool Whole(int[] placed, int k) => placed != null && placed.Select((n, i) => n == perProduct[i] * k).All(x => x);

      // One product must go on a sheet, or there is nothing to repeat.
      var one = OneSheetOf(1, out error);
      if (one.Result == null || cancel.IsCancellationRequested || !Whole(one.Placed, 1) || one.Result.UsedSheets.Count != 1)
      {
        return null;
      }

      // The most products that all go on one sheet: no more than the sheet's area holds, searched by halving.
      double productArea = one.Result.UsedSheets[0].PartPlacements.Sum(pp => Math.Abs(pp.Part.NetArea));
      double room = Math.Max(0, w - (2 * margin)) * Math.Max(0, h - (2 * margin));
      int lo = 1;
      int hi = productArea > 0 ? Math.Clamp((int)Math.Floor(room / productArea), 1, products) : 1;
      while (lo < hi && !cancel.IsCancellationRequested)
      {
        int mid = (lo + hi + 1) / 2;
        var t = OneSheetOf(mid, out _);
        if (Whole(t.Placed, mid))
        {
          lo = mid;
        }
        else
        {
          hi = mid - 1;
        }
      }

      if (cancel.IsCancellationRequested || lo >= products)
      {
        return null; // the whole order goes on one sheet: the ordinary nest is that sheet
      }

      // The sheets to repeat: lo whole products; lo + 1 products less one part, the smallest kind that lets
      // the rest go on (what is left off goes with the rest, 13 times over: a back left off each of 13 sheets
      // is 13 backs, three sheets more, where a holder is a strip); and lo + 1 products as the engine laid them.
      var candidates = new List<(int K, INestResult Result, int[] Placed)>();
      candidates.Add((lo, tried[lo].Result, tried[lo].Placed));
      var bySize = Enumerable.Range(0, parts.Count)
        .OrderBy(i => one.Result.UsedSheets[0].PartPlacements.Where(pp => pp.Source == i).Select(pp => Math.Abs(pp.Part.NetArea)).DefaultIfEmpty(0).Max())
        .ToList();
      foreach (int less in bySize)
      {
        if (cancel.IsCancellationRequested)
        {
          return null;
        }

        var offered = Times(parts, perProduct, lo + 1);
        offered[less] = WithQuantity(parts[less], offered[less].Quantity - 1);
        // lo + 1 >= 2 products, so every kind is still offered at least once and keeps its place in the list.
        // The sheet is cut over and over, so a small part gets a few seeds before a larger one is left off
        // (the cabinet: a bottom left off at seed 0 did not go, a door did, and 13 doors took three sheets).
        bool found = false;
        for (int seed = 0; seed < LessOnePartSeeds && !found && !cancel.IsCancellationRequested; seed++)
        {
          var r = Run(offered, 1, out _, seed * 50);
          var placed = r == null ? null : PlacedBySource(r, parts.Count);
          if (placed != null && placed.Select((n, i) => n == offered[i].Quantity).All(x => x))
          {
            candidates.Add((lo + 1, r, placed));
            found = true;
          }
        }

        if (found)
        {
          break;
        }
      }

      candidates.Add((lo + 1, OneSheetOf(lo + 1, out _).Result, tried[lo + 1].Placed));

      INestResult best = null;
      (int Unplaced, int Sheets, int Repeats) bestScore = (int.MaxValue, int.MaxValue, 0);
      foreach (var (k, result, placedOn) in candidates)
      {
        var t = (Result: result, Placed: placedOn);
        if (cancel.IsCancellationRequested)
        {
          return null;
        }

        if (t.Result == null || t.Result.UsedSheets.Count != 1 || t.Placed == null || t.Placed.Sum() == 0)
        {
          continue;
        }

        int repeats = sheetsInStock;
        for (int i = 0; i < parts.Count; i++)
        {
          if (t.Placed[i] > 0)
          {
            repeats = Math.Min(repeats, parts[i].Quantity / t.Placed[i]);
          }
        }

        if (repeats < 2)
        {
          continue;
        }

        var plan = Plan(t.Result.UsedSheets[0], t.Placed, repeats, k);
        if (plan == null)
        {
          continue;
        }

        var score = (plan.UnplacedParts.Count, plan.UsedSheets.Count, repeats);
        if (score.Item1 < bestScore.Unplaced
          || (score.Item1 == bestScore.Unplaced && score.Item2 < bestScore.Sheets)
          || (score.Item1 == bestScore.Unplaced && score.Item2 == bestScore.Sheets && score.Item3 > bestScore.Repeats))
        {
          best = plan;
          bestScore = score;
        }
      }

      return cancel.IsCancellationRequested ? null : best;

      // The pattern sheet repeated, then what is left of the order nested as usual on the sheets left.
      INestResult Plan(ISheetPlacement pattern, int[] placed, int repeats, int k)
      {
        var restIndex = new List<int>();
        var rest = new List<RasterPartInfo>();
        for (int i = 0; i < parts.Count; i++)
        {
          int left = parts[i].Quantity - (repeats * placed[i]);
          if (left > 0)
          {
            restIndex.Add(i);
            rest.Add(WithQuantity(parts[i], left));
          }
        }

        INestResult restResult = null;
        int sheetsLeft = unlimited ? int.MaxValue : sheetsInStock - repeats;
        if (rest.Count > 0 && sheetsLeft > 0)
        {
          restResult = Run(rest, unlimited ? 0 : sheetsLeft, out _);
          if (restResult == null || cancel.IsCancellationRequested)
          {
            return null;
          }
        }

        var collection = new SheetPlacementCollection();
        int id = 0;
        void Add(IReadOnlyList<IPartPlacement> layout, ISheetPlacement like)
        {
          foreach (var pp in layout)
          {
            if (pp is PartPlacement p)
            {
              p.Id = id++;
            }
          }

          var sheet = MakeSheet(collection.Count + 1, (int)Math.Round(like.Sheet.WidthCalculated), (int)Math.Round(like.Sheet.HeightCalculated), null);
          collection.Add(new SheetPlacement(
            placementType: PlacementTypeEnum.BoundingBox,
            sheet: sheet,
            partPlacements: layout.ToList(),
            mergedLength: 0,
            clipperScale: SvgNest.Config.ClipperScale,
            requiresMergedLines: false,
            commonEdges: new List<CommonEdge>(),
            commonLineGap: commonLineGap,
            geometryTolerance: geometryTolerance));
        }

        for (int r = 0; r < repeats; r++)
        {
          Add(ClonePlacements(pattern.PartPlacements.ToList(), null).Placements, pattern);
        }

        var unplaced = new List<INfp>();
        if (restResult != null)
        {
          foreach (var sheet in restResult.UsedSheets)
          {
            // The rest was nested as a list of its own: its parts are named back by their place in the order.
            var layout = ClonePlacements(sheet.PartPlacements.ToList(), null).Placements;
            foreach (var pp in layout.OfType<PartPlacement>())
            {
              pp.Source = pp.Source >= 0 && pp.Source < restIndex.Count ? restIndex[pp.Source] : pp.Source;
            }

            Add(layout, sheet);
          }

          unplaced.AddRange(restResult.UnplacedParts);
        }
        else if (rest.Count > 0)
        {
          // No sheet left for the rest: it is owed, as in any nest that ran out of stock.
          var outlines = pattern.PartPlacements.GroupBy(pp => pp.Source).ToDictionary(g => g.Key, g => g.First().Part);
          for (int j = 0; j < rest.Count; j++)
          {
            if (outlines.TryGetValue(restIndex[j], out var outline))
            {
              unplaced.AddRange(Enumerable.Repeat(outline, rest[j].Quantity));
            }
          }
        }

        int placedTotal = collection.Sum(s => s.PartPlacements.Count);
        var result = new NestResult(placedTotal + unplaced.Count, collection, unplaced, PlacementTypeEnum.BoundingBox, 0, 0);
        RepeatPlans.AddOrUpdate(result, new RepeatPlan { Repeats = repeats, ProductsPerSheet = k, LessSomeParts = !Whole(placed, k) });
        return result;
      }
    }

    /// <summary>Seeds tried for a sheet of k + 1 products less one part, per part left off.</summary>
    private const int LessOnePartSeeds = 3;

    /// <summary>The order's parts, k products of them.</summary>
    private static List<RasterPartInfo> Times(IReadOnlyList<RasterPartInfo> parts, int[] perProduct, int k)
      => parts.Select((p, i) => WithQuantity(p, perProduct[i] * k)).ToList();

    /// <summary>How many of each part a one-sheet nest placed, by the part's place in the list it was given;
    /// null when the nest does not account for every part it was given (a drawing that did not load).</summary>
    private static int[] PlacedBySource(INestResult result, int count)
    {
      var placed = new int[count];
      foreach (var pp in result.UsedSheets.SelectMany(s => s.PartPlacements))
      {
        if (pp.Source < 0 || pp.Source >= count)
        {
          return null;
        }

        placed[pp.Source]++;
      }

      return placed;
    }
  }
}

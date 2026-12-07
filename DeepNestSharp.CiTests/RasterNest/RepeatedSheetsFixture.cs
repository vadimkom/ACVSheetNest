namespace DeepNestSharp.CiTests.RasterNest
{
  using System;
  using System.Collections.Generic;
  using System.IO;
  using System.Linq;
  using DeepNestSharp.RasterNest;
  using FluentAssertions;
  using Xunit;
  using Xunit.Abstractions;

  /// <summary>
  /// The electrical cabinet (test-data/eltablo, 2026-12-04): back, door, top, bottom and two holders, 41
  /// cabinets on 1250 × 2500. The shop cut it as 13 identical sheets of three cabinets less a part and a 14th
  /// with the rest (the user: "easier to cut"); the ordinary nest packs every sheet with whatever is waiting.
  /// <see cref="SparrowNestService.RepeatedSheets"/> lays that plan. Needs the engine (SPARROW_EXE).
  /// </summary>
  public class RepeatedSheetsFixture
  {
    private readonly ITestOutputHelper output;

    public RepeatedSheetsFixture(ITestOutputHelper output)
    {
      this.output = output;
    }

    [Fact]
    public void AnOrderIsAsManyProductsAsItsCountsShareADivisor()
    {
      SparrowNestService.Products(Cabinet(41)).Should().Be(41);
      SparrowNestService.Products(new List<RasterPartInfo> { new RasterPartInfo { Path = "a", Quantity = 6 }, new RasterPartInfo { Path = "b", Quantity = 4 } }).Should().Be(2);
      SparrowNestService.Products(new List<RasterPartInfo> { new RasterPartInfo { Path = "a", Quantity = 6 }, new RasterPartInfo { Path = "b", Quantity = 5 } }).Should().Be(1);
      SparrowNestService.Products(new List<RasterPartInfo> { new RasterPartInfo { Path = "a", Quantity = 6 }, new RasterPartInfo { Path = "b", Quantity = 4, Fill = true } })
        .Should().Be(0, "a filler has no count");
    }

    /// <remarks>
    /// The shop's sheet (13-m5.chf, the fifth hand edit): 1243.7 × 2477.3 mm of parts on 1250 × 2500, 5 mm apart,
    /// about 3 mm from the long edges. Until the strip got its edge shell back for jobs without common cutting
    /// (see needsEdgeShell), a margin of M kept M + 2.5 mm off the edges in the search, a bottom left off never
    /// went on, and a door was left off instead: 16 sheets (Sparrow and opus at Fast). Now the plan is the shop's:
    /// 13 sheets of three cabinets less a bottom and a 14th with the rest.
    /// </remarks>
    [SparrowTheory]
    [InlineData(0)]
    public void FortyOneCabinetsComeOutAsOneSheetRepeatedAndTheRest(int seed)
    {
      var parts = Cabinet(41);
      var watch = System.Diagnostics.Stopwatch.StartNew();
      var result = SparrowNestService.RepeatedSheets(
        parts,
        new[] { (1250, 2500, 1, true, 5) },
        null,
        rotations: 4,
        spacing: 5,
        margin: 3,
        perSheetBudgetSec: 5,
        SparrowExe.Resolve(),
        out string error,
        effort: NestEffort.Fast,
        seedOffset: seed);

      error.Should().BeNull();
      result.Should().NotBeNull();
      var plan = SparrowNestService.RepeatsOf(result);
      this.output.WriteLine($"{result.UsedSheets.Count} sheets: {plan.Repeats} × {plan.ProductsPerSheet} cabinets{(plan.LessSomeParts ? " less some parts" : string.Empty)}, {watch.Elapsed.TotalSeconds:0.0} s");

      foreach (var s in result.UsedSheets.Skip(plan.Repeats - 1))
      {
        this.output.WriteLine(string.Join(", ", parts.Select((p, i) => $"{Path.GetFileName(p.Path).Split('^')[0].Replace("Flat-Pattern - ", string.Empty)} {s.PartPlacements.Count(pp => pp.Source == i)}")));
      }

      result.UnplacedParts.Should().BeEmpty();
      result.UsedSheets.Sum(s => s.PartPlacements.Count).Should().Be(parts.Sum(p => p.Quantity));
      for (int i = 0; i < parts.Count; i++)
      {
        result.UsedSheets.Sum(s => s.PartPlacements.Count(pp => pp.Source == i)).Should().Be(parts[i].Quantity, Path.GetFileName(parts[i].Path));
      }

      plan.Repeats.Should().BeGreaterOrEqualTo(13);
      result.UsedSheets.Count.Should().BeLessOrEqualTo(14, "as the shop cut it");
      string Layout(DeepNestLib.Placement.ISheetPlacement s) => string.Join(";", s.PartPlacements.Select(p => FormattableString.Invariant($"{p.Source},{p.X},{p.Y},{p.Rotation}")));
      string first = Layout(result.UsedSheets[0]);
      result.UsedSheets.Take(plan.Repeats).Select(Layout).Should().OnlyContain(l => l == first, "the repeated sheets are one layout");
      foreach (var sheet in result.UsedSheets)
      {
        PlacementAcceptance.CountUnfit(sheet.PartPlacements.ToList(), sheet.Sheet.WidthCalculated, sheet.Sheet.HeightCalculated, 3, (x, y) => 5 * 0.999)
          .Should().Be(0, "every part on the metal, none closer than the spacing");
      }
    }

    private static List<RasterPartInfo> Cabinet(int cabinets)
      => new[] { ("back", 1), ("door", 1), ("top", 1), ("bottom", 1), ("holder", 2) }
        .Select(p => new RasterPartInfo { Path = Drawing($"Flat-Pattern - {p.Item1}^ELtablo-Plamen.DXF"), Quantity = p.Item2 * cabinets })
        .ToList();

    private static string Drawing(string name)
    {
      for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
      {
        string candidate = Path.Combine(d.FullName, "test-data", "eltablo", name);
        if (File.Exists(candidate))
        {
          return candidate;
        }
      }

      throw new FileNotFoundException("test-data/eltablo/" + name);
    }
  }
}

namespace DeepNestSharp.CiTests.RasterNest
{
  using System;
  using System.Collections.Generic;
  using System.IO;
  using System.Linq;
  using DeepNestSharp.RasterNest;
  using FluentAssertions;
  using Xunit;

  /// <summary>
  /// The shop's elbow sides (test-data/kolena, 2026-11-12): a quarter ring R306 / R94, filling a 320 × 2000
  /// strip at 5 mm, turned in 10° steps. Rows of one orientation seat 6; the operator put 7 on by hand,
  /// each part tucked into the hollow of the next ("я руками вместил 7 штук"). A single filler was laid in
  /// rows only and never reached the engine, so every engine came out with the same 6 (1.1.82 on the shop
  /// PC). Needs the engine (SPARROW_EXE).
  /// </summary>
  public class KolenaFillFixture
  {
    [SparrowTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SevenElbowSidesFillTheStrip(bool draft)
    {
      var parts = new List<RasterPartInfo> { new RasterPartInfo { Path = Drawing(), Quantity = 1, Fill = true, Rotations = 36 } };

      var result = SparrowNestService.Nest(
        parts,
        new[] { (320, 2000, 1, false, 5) },
        rotations: 36,
        spacing: 5,
        margin: 5,
        perSheetBudgetSec: 5,
        SparrowExe.Resolve(),
        out string error,
        effort: draft ? NestEffort.Draft : NestEffort.Fast);

      error.Should().BeNull();
      result.UsedSheets.Should().HaveCount(1);
      var sheet = result.UsedSheets[0];
      sheet.PartPlacements.Count.Should().BeGreaterOrEqualTo(7);
      PlacementAcceptance.CountUnfit(sheet.PartPlacements.ToList(), sheet.Sheet.WidthCalculated, sheet.Sheet.HeightCalculated, 5, (a, b) => 5 * 0.999)
        .Should().Be(0, "every part on the metal, none closer than the spacing");
    }

    /// <summary>
    /// The operator's 1_fill (2026-11-23): one counted side R100/200 and the 150 side filling a 500 × 530 sheet
    /// at 5 mm, 1 mm margin. By count, 3 of the 150 go on with the 200 (1_3); filled, only 1 did: the engine
    /// left the counted part in the middle and the filler was laid in rows around it, never searched.
    /// </summary>
    [SparrowTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFillerAroundACountedSideGoesOnAsByCount(bool draft)
    {
      var parts = new List<RasterPartInfo>
      {
        new RasterPartInfo { Path = Drawing("side-E90-200-R100.dxf"), Quantity = 1, Rotations = 36 },
        new RasterPartInfo { Path = Drawing("side-E90-150-R100.dxf"), Quantity = 1, Fill = true, Rotations = 36 },
      };

      var result = SparrowNestService.Nest(
        parts,
        new[] { (500, 530, 1, false, 5) },
        rotations: 36,
        spacing: 5,
        margin: 1,
        perSheetBudgetSec: 5,
        SparrowExe.Resolve(),
        out string error,
        effort: draft ? NestEffort.Draft : NestEffort.Fast);

      error.Should().BeNull();
      result.UsedSheets.Should().HaveCount(1);
      var sheet = result.UsedSheets[0];
      sheet.PartPlacements.Count(p => p.Source == 0).Should().Be(1, "the counted side goes on");
      sheet.PartPlacements.Count(p => p.Source == 1).Should().BeGreaterOrEqualTo(3);
      PlacementAcceptance.CountUnfit(sheet.PartPlacements.ToList(), sheet.Sheet.WidthCalculated, sheet.Sheet.HeightCalculated, 1, (a, b) => 5 * 0.999)
        .Should().Be(0, "every part on the metal, none closer than the spacing");
    }

    [SparrowTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ByCountThreeGoOnWithTheCountedSide(bool draft)
    {
      var parts = new List<RasterPartInfo>
      {
        new RasterPartInfo { Path = Drawing("side-E90-200-R100.dxf"), Quantity = 1, Rotations = 36 },
        new RasterPartInfo { Path = Drawing("side-E90-150-R100.dxf"), Quantity = 3, Rotations = 36 },
      };

      var result = SparrowNestService.Nest(
        parts, new[] { (500, 530, 1, false, 5) }, rotations: 36, spacing: 5, margin: 1, perSheetBudgetSec: 5,
        SparrowExe.Resolve(), out string error, effort: draft ? NestEffort.Draft : NestEffort.Fast);

      error.Should().BeNull();
      result.UsedSheets.Should().HaveCount(1);
      result.UsedSheets[0].PartPlacements.Count.Should().Be(4);
    }

    /// <summary>
    /// Bad2 (2026-12-07): the three sides R100 (100, 150, 200) all filling a 440 × 500 sheet as one kit, 5 mm
    /// apart, 1 mm margin. One kit goes on; offered two of each, the engine packs the members that pack best,
    /// and a try without one of them kept no kit at all: the sheet came out empty and the variant read 0 / 0.
    /// neon v2.1 did that at seed offsets 100, 150 and 200, which a press of the button reaches on its 3rd,
    /// 4th and 5th time.
    /// </summary>
    [SparrowTheory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(150)]
    [InlineData(200)]
    public void AKitOfThreeSidesGoesOnWhole(int seedOffset)
    {
      var parts = new[] { "side-E90-100-R100.dxf", "side-E90-150-R100.dxf", "side-E90-200-R100.dxf" }
        .Select(name => new RasterPartInfo { Path = Drawing(name), Quantity = 1, Fill = true, Rotations = 36, Spacing = 5 })
        .ToList();

      var result = SparrowNestService.Nest(
        parts, new[] { (440, 500, 1, false, 5) }, rotations: 36, spacing: 5, margin: 1, perSheetBudgetSec: 5,
        SparrowExe.Resolve(), out string error, effort: NestEffort.Fast, seedOffset: seedOffset);

      error.Should().BeNull();
      result.UsedSheets.Should().HaveCount(1);
      result.UsedSheets[0].PartPlacements.Select(p => p.Source).OrderBy(s => s)
        .Should().Equal(new[] { 0, 1, 2 }, "one whole kit, not an empty sheet");
    }

    private static string Drawing(string name = "side-E90-200-R100.dxf")
    {
      for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
      {
        string candidate = Path.Combine(d.FullName, "test-data", "kolena", name);
        if (File.Exists(candidate))
        {
          return candidate;
        }
      }

      throw new FileNotFoundException("test-data/kolena/" + name);
    }
  }
}

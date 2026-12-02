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
  /// The operator's uprights job (test-data/uprights-kit, 2026-12-02): one counted part (2mmZN, mirrored)
  /// and two uprights filling a 1250 × 2500 sheet as a kit, 5 mm apart, 1 mm margin. The kit top-up offered
  /// 34 of each, the counted part was pushed off, and the offer fell by 30 % to 23 of each, which all went
  /// on: neon-rust 47 parts with the top 600 mm empty, dsv4-rust 53, Sparrow 59. The kit count is now
  /// searched: 65 with Sparrow, neon-rust and opus55-rust. Needs the engine (SPARROW_EXE).
  /// </summary>
  public class KitTopUpFixture
  {
    [SparrowTheory]
    [InlineData(0)]
    public void TwoUprightsFillTheSheetAroundTheCountedPart(int seed)
    {
      var parts = new List<RasterPartInfo>
      {
        new RasterPartInfo { Path = Drawing("2mmZN.dxf"), Quantity = 1, Priority = 3, Spacing = 5, Mirrored = true },
        new RasterPartInfo { Path = Drawing("stoika-5.dxf"), Quantity = 21, Priority = 5, Spacing = 5, Fill = true },
        new RasterPartInfo { Path = Drawing("stoika-37.dxf"), Quantity = 21, Priority = 5, Spacing = 5, Fill = true },
      };

      var result = SparrowNestService.Nest(
        parts,
        new[] { (1250, 2500, 1, false, 5) },
        rotations: 4,
        spacing: 5,
        margin: 1,
        perSheetBudgetSec: 5,
        SparrowExe.Resolve(),
        out string error,
        effort: NestEffort.Fast,
        seedOffset: seed);

      error.Should().BeNull();
      var sheet = result.UsedSheets.Should().ContainSingle().Subject;
      sheet.PartPlacements.Count(p => p.Source == 0).Should().Be(1, "the counted part goes on");
      int a = sheet.PartPlacements.Count(p => p.Source == 1);
      int b = sheet.PartPlacements.Count(p => p.Source == 2);
      a.Should().Be(b, "the two uprights are a kit");
      a.Should().BeGreaterOrEqualTo(30, "about 32 kits go on; 23 left the top of the sheet empty");
      PlacementAcceptance.CountUnfit(sheet.PartPlacements.ToList(), sheet.Sheet.WidthCalculated, sheet.Sheet.HeightCalculated, 1, (x, y) => 5 * 0.999)
        .Should().Be(0, "every part on the metal, none closer than the spacing");
    }

    private static string Drawing(string name)
    {
      for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
      {
        string candidate = Path.Combine(d.FullName, "test-data", "uprights-kit", name);
        if (File.Exists(candidate))
        {
          return candidate;
        }
      }

      throw new FileNotFoundException("test-data/uprights-kit/" + name);
    }
  }
}

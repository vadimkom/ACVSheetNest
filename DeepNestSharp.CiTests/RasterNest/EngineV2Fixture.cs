namespace DeepNestSharp.CiTests.RasterNest
{
  using System;
  using System.Collections.Generic;
  using System.IO;
  using System.Linq;
  using DeepNestLib.IO;
  using DeepNestSharp.RasterNest;
  using FluentAssertions;
  using Xunit;

  /// <summary>Skipped unless V2_ENGINE_EXE names an engine that exists.</summary>
  public sealed class V2EngineFactAttribute : FactAttribute
  {
    public V2EngineFactAttribute()
    {
      string? path = Environment.GetEnvironmentVariable("V2_ENGINE_EXE");
      if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
      {
        this.Skip = "V2_ENGINE_EXE is not set";
      }
    }
  }

  /// <summary>
  /// Nesting through an engine that speaks protocol v2 (EngineV2.cs, 2026-12-08). Needs one: V2_ENGINE_EXE,
  /// for instance codex-sol62-v2.exe from sheetnest-engine. Without it the tests are skipped.
  /// </summary>
  public class EngineV2Fixture
  {
    private static string? Engine => Environment.GetEnvironmentVariable("V2_ENGINE_EXE") is string p && File.Exists(p) ? p : null;

    [V2EngineFact]
    public void TheEngineSaysItSpeaksV2()
    {
      SparrowNestService.SpeaksV2(Engine!).Should().BeTrue();
    }

    [V2EngineFact]
    public void ThreeFillingSidesComeAsAWholeKit()
    {
      var parts = new[] { "side-E90-100-R100.dxf", "side-E90-150-R100.dxf", "side-E90-200-R100.dxf" }
        .Select(name => new RasterPartInfo { Path = Kolena(name), Quantity = 1, Fill = true, Rotations = 36, Spacing = 5 })
        .ToList();

      var result = Nest(parts, (440, 500), asKit: true);

      // Bad2 (2026-12-07): v1 kept a try without one member and the sheet came out empty.
      var first = result.UsedSheets[0].PartPlacements;
      first.GroupBy(p => p.Source).Should().HaveCount(3, "a kit goes on whole");
      first.GroupBy(p => p.Source).Select(g => g.Count()).Distinct().Should().ContainSingle("every member as many times");
      SparrowNestService.DiagV2Sheets.Should().BeGreaterThan(0);
    }

    [V2EngineFact]
    public void CountedSidesAllGoOnOneSheet()
    {
      var parts = new List<RasterPartInfo>
      {
        new RasterPartInfo { Path = Kolena("side-E90-200-R100.dxf"), Quantity = 1, Rotations = 36, Priority = 2 },
        new RasterPartInfo { Path = Kolena("side-E90-150-R100.dxf"), Quantity = 3, Rotations = 36 },
      };

      var result = Nest(parts, (500, 530), asKit: false);

      result.UsedSheets.Should().ContainSingle();
      result.UsedSheets[0].PartPlacements.Should().HaveCount(4);
      result.UnplacedParts.Should().BeEmpty();
    }

    /// <summary>On a sheet that holds one ring and nothing beside it, the filler can only go in its hole (part_in_part), and the check the sheet is cut by
    /// takes none of them off: host and engine read the gap, the margin and a hole the same way.</summary>
    [V2EngineFact]
    public void PartsInTheHolesStayOn()
    {
      string dir = Path.Combine(Path.GetTempPath(), "sheetnest-v2-holes-" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(dir);
      try
      {
        var parts = new List<RasterPartInfo>
        {
          new RasterPartInfo { Path = PartShapes.Write(dir, "ring", PartShapes.Washer, new double[] { 60, 40 }, millimetres: true), Quantity = 1 },
          new RasterPartInfo { Path = PartShapes.Write(dir, "tab", PartShapes.Rectangle, new double[] { 12, 12 }, millimetres: true), Quantity = 1, Fill = true },
        };

        SparrowNestService.DiagV2Sheets = 0;
        SparrowNestService.DiagV2Deferred = 0;
        var result = SparrowNestService.Nest(
          parts, new[] { (70, 70, 1, false, 5) }, rotations: 4, spacing: 5, margin: 5, perSheetBudgetSec: 5,
          Engine!, out string error, effort: NestEffort.Normal);

        error.Should().BeNull();
        SparrowNestService.DiagV2Sheets.Should().Be(1);
        SparrowNestService.DiagV2Deferred.Should().Be(0, "the engine's answer is clean by the host's own rule");
        var sheet = result.UsedSheets[0].PartPlacements;
        sheet.Count(p => Path.GetFileNameWithoutExtension(p.Part.Name) == "ring").Should().Be(1);
        static (double X, double Y) Centre(DeepNestLib.Placement.IPartPlacement p)
          => (p.PlacedPart.Points.Average(q => q.X), p.PlacedPart.Points.Average(q => q.Y));
        var rings = sheet.Where(p => Path.GetFileNameWithoutExtension(p.Part.Name) == "ring").Select(Centre).ToList();
        sheet.Where(p => Path.GetFileNameWithoutExtension(p.Part.Name) == "tab").Select(Centre)
          .Should().Contain(t => rings.Any(r => Math.Abs(t.X - r.X) < 15 && Math.Abs(t.Y - r.Y) < 15), "a tab sits in a ring's hole");
      }
      finally
      {
        Directory.Delete(dir, true);
      }
    }

    [SparrowTheory]
    [InlineData(0)]
    public void AnEngineWithoutV2IsNotAsked(int unused)
    {
      _ = unused;
      SparrowNestService.SpeaksV2(SparrowExe.Resolve()).Should().BeFalse("Sparrow speaks only its own job.json");
    }

    private static DeepNestLib.Placement.INestResult Nest(List<RasterPartInfo> parts, (int W, int H) sheet, bool asKit)
    {
      SparrowNestService.DiagV2Sheets = 0;
      var result = SparrowNestService.Nest(
        parts, new[] { (sheet.W, sheet.H, 1, false, 5) }, rotations: 36, spacing: 5, margin: 1, perSheetBudgetSec: 5,
        Engine!, out string error, effort: NestEffort.Normal, fillAsKit: asKit);
      error.Should().BeNull();
      result.Should().NotBeNull();
      return result;
    }

    private static string Kolena(string name)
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

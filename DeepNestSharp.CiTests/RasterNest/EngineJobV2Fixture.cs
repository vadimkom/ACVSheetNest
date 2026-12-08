namespace DeepNestSharp.CiTests.RasterNest
{
  using System;
  using System.Collections.Generic;
  using System.IO;
  using System.Linq;
  using System.Text.Json;
  using DeepNestSharp.RasterNest;
  using FluentAssertions;
  using Xunit;

  /// <summary>
  /// The v2 job written beside the v1 run (engine-kit/ENGINE_PROTOCOL_V2.md, 2026-12-08). Nothing nests through
  /// v2 yet; these check that the job says what the v1 path only works around: the kit, the fillers, the sheet.
  /// Needs the engine (SPARROW_EXE), because the job is written from inside a real nest.
  /// </summary>
  public class EngineJobV2Fixture
  {
    [SparrowTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThreeFillingSidesComeAsOneKit(bool asKit)
    {
      var jobs = NestAndCollect(
        new[] { "side-E90-100-R100.dxf", "side-E90-150-R100.dxf", "side-E90-200-R100.dxf" }
          .Select(name => new RasterPartInfo { Path = Kolena(name), Quantity = 1, Fill = true, Rotations = 36, Spacing = 5 })
          .ToList(),
        (440, 500),
        asKit);

      jobs.Should().NotBeEmpty();
      var job = jobs[0].RootElement;
      job.GetProperty("protocol").GetInt32().Should().Be(2);
      var sheet = job.GetProperty("sheet");
      sheet.GetProperty("width").GetDouble().Should().Be(500, "the long side goes along X");
      sheet.GetProperty("height").GetDouble().Should().Be(440);
      sheet.GetProperty("margin").GetDouble().Should().Be(1);
      sheet.GetProperty("outline").ValueKind.Should().Be(JsonValueKind.Null);
      job.GetProperty("spacing").GetDouble().Should().Be(5);

      var items = job.GetProperty("items").EnumerateArray().ToList();
      items.Should().HaveCount(3);
      items.Select(i => i.GetProperty("id").GetInt32()).Should().Equal(0, 1, 2);
      items.Should().OnlyContain(i => i.GetProperty("max").ValueKind == JsonValueKind.Null, "a filler has no count");
      items.Should().OnlyContain(i => i.GetProperty("min").GetInt32() == 0);
      items.Should().OnlyContain(i => i.GetProperty("spacing").ValueKind == JsonValueKind.Null);
      items.Should().OnlyContain(i => i.GetProperty("orientations").GetString() == "free", "Rotations = 36 is the Free setting");
      items.Should().OnlyContain(i => i.GetProperty("shape").GetProperty("outer").GetArrayLength() >= 3);

      var kits = job.GetProperty("kits").EnumerateArray().ToList();
      if (asKit)
      {
        kits.Should().ContainSingle();
        kits[0].GetProperty("members").EnumerateObject().Select(m => (m.Name, m.Value.GetInt32()))
          .Should().BeEquivalentTo(new[] { ("0", 1), ("1", 1), ("2", 1) });
      }
      else
      {
        kits.Should().BeEmpty("at \"максимум\" every filler fills on its own");
      }
    }

    [SparrowTheory]
    [InlineData(3)]
    public void ACountedPartCarriesWhatIsStillOwed(int quantity)
    {
      var jobs = NestAndCollect(
        new List<RasterPartInfo>
        {
          new RasterPartInfo { Path = Kolena("side-E90-200-R100.dxf"), Quantity = 1, Rotations = 36, Priority = 2 },
          new RasterPartInfo { Path = Kolena("side-E90-150-R100.dxf"), Quantity = quantity, Rotations = 36 },
        },
        (500, 530),
        asKit: true);

      var items = jobs[0].RootElement.GetProperty("items").EnumerateArray().ToList();
      items.Select(i => i.GetProperty("max").GetInt32()).Should().Equal(1, quantity);
      items.Select(i => i.GetProperty("priority").GetInt32()).Should().Equal(2, 5);
      jobs[0].RootElement.GetProperty("kits").GetArrayLength().Should().Be(0);
    }

    private static List<JsonDocument> NestAndCollect(List<RasterPartInfo> parts, (int W, int H) sheet, bool asKit)
    {
      string dir = Path.Combine(Path.GetTempPath(), "sheetnest-v2-" + Guid.NewGuid().ToString("N"));
      try
      {
        SparrowNestService.DumpJobsV2Dir = dir;
        SparrowNestService.Nest(
          parts, new[] { (sheet.W, sheet.H, 1, false, 5) }, rotations: 36, spacing: 5, margin: 1, perSheetBudgetSec: 5,
          SparrowExe.Resolve(), out string error, effort: NestEffort.Draft, fillAsKit: asKit);
        error.Should().BeNull();

        var jobs = Directory.Exists(dir)
          ? Directory.GetFiles(dir, "job_v2_*.json").Where(f => !f.EndsWith(".v1.json", StringComparison.Ordinal))
            .OrderBy(f => int.Parse(Path.GetFileNameWithoutExtension(f).Substring("job_v2_".Length)))
            .ToList()
          : new List<string>();

        // The sheet the v1 path made of the job is written beside it as a v2 answer, every part on it an item.
        jobs.Should().NotBeEmpty();
        var answer = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(jobs[0], ".v1.json"))).RootElement;
        answer.GetProperty("protocol").GetInt32().Should().Be(2);
        answer.GetProperty("message").ValueKind.Should().Be(JsonValueKind.Null, "every placed outline is the job's, turned and shifted");
        answer.GetProperty("placements").GetArrayLength().Should().BeGreaterThan(0);

        return jobs.Select(f => JsonDocument.Parse(File.ReadAllText(f))).ToList();
      }
      finally
      {
        SparrowNestService.DumpJobsV2Dir = null;
        if (Directory.Exists(dir))
        {
          Directory.Delete(dir, true);
        }
      }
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

namespace DeepNestSharp.CiTests
{
  using System;
  using System.IO;
  using System.IO.Compression;
  using System.Linq;
  using System.Text.Json.Nodes;
  using DeepNestLib;
  using DeepNestLib.NestProject;
  using FluentAssertions;
  using Xunit;

  /// <summary>
  /// A .dnestz is one file with the project, its drawings and the variants rows (2026-12-09, the user: "мне не
  /// нравится сохранение с чертежами в отдельную папку"). Carried to another PC, it opens with every drawing
  /// and every run pointed at the unpacked copies.
  /// </summary>
  public class ProjectArchiveFixture : IDisposable
  {
    private readonly string root = Path.Combine(Path.GetTempPath(), "SheetNestArchive", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
      try
      {
        Directory.Delete(this.root, true);
      }
      catch (IOException)
      {
      }
    }

    [Fact]
    public void AnArchiveOpensElsewhereWithItsDrawingsAndRuns()
    {
      string office = Path.Combine(this.root, "office");
      Directory.CreateDirectory(Path.Combine(office, "a"));
      Directory.CreateDirectory(Path.Combine(office, "b"));
      string sideA = Path.Combine(office, "a", "боковина.dxf");
      string sideB = Path.Combine(office, "b", "боковина.dxf");
      string offcut = Path.Combine(office, "offcut.dxf");
      File.WriteAllText(sideA, "A");
      File.WriteAllText(sideB, "B");
      File.WriteAllText(offcut, "O");

      var project = ProjectInfo.FromJson(new SvgNestConfig(), new JsonObject
      {
        ["DetailLoadInfos"] = new JsonArray(
          new JsonObject { ["Path"] = sideA, ["Quantity"] = 2 },
          new JsonObject { ["Path"] = sideB, ["Quantity"] = 1 },
          new JsonObject { ["Path"] = @"D:\gone\lost.dxf", ["Quantity"] = 1 }),
        ["SheetLoadInfos"] = new JsonArray(new JsonObject { ["Width"] = 800, ["Height"] = 600, ["Quantity"] = 1, ["ShapePath"] = offcut }),
        ["LastNestResultJson"] = Nest(sideA),
      }.ToJsonString());

      var runs = new[]
      {
        new ArchivedRun { Number = 1, Engine = "v2-opus55-rust", EngineKey = "opus", FirstSeed = 1, Seconds = 4.2, TimeText = "0:04", Selected = true },
        new ArchivedRun { Number = 2, Engine = "Sparrow", EngineKey = "sparrow", FirstSeed = 51, Seconds = 9.5, TimeText = "0:09", OffcutWidth = 300, OffcutHeight = 200, ResultJson = Nest(sideB) },
      };

      string archive = Path.Combine(office, "заказ.dnestz");
      var (copied, missing) = ProjectArchive.Write(archive, project, runs, "SheetNest test");
      copied.Should().Be(3, "two drawings of the same name kept apart, and the offcut");
      missing.Should().Equal(@"D:\gone\lost.dxf");
      File.Exists(archive + ".tmp").Should().BeFalse();

      // Any zip tool reads it: stored entries, UTF-8 names.
      using (var zip = ZipFile.OpenRead(archive))
      {
        zip.Entries.Select(e => e.FullName).Should().Contain(new[] { "manifest.json", "project.dnest", "runs/2.json", "drawings/боковина.dxf", "drawings/боковина (2).dxf", "drawings/offcut.dxf" });
        zip.Entries.Should().NotContain(e => e.FullName == "runs/1.json", "the selected run's nest is the project's own");
      }

      // Another PC: the office folder is gone, the archive moved.
      string flash = Path.Combine(this.root, "flash");
      Directory.CreateDirectory(flash);
      string moved = Path.Combine(flash, "заказ.dnestz");
      File.Move(archive, moved);
      Directory.Delete(office, true);

      string cache = Path.Combine(this.root, "cache");
      var (projectPath, opened) = ProjectArchive.Extract(moved, cache);
      projectPath.Should().StartWith(cache);
      var loaded = new ProjectInfo(new SvgNestConfig());
      loaded.Load(new SvgNestConfig(), projectPath);

      string unpacked = Path.Combine(Path.GetDirectoryName(projectPath), "drawings");
      loaded.DetailLoadInfos[0].Path.Should().Be(Path.Combine(unpacked, "боковина.dxf"));
      File.ReadAllText(loaded.DetailLoadInfos[0].Path).Should().Be("A");
      File.ReadAllText(loaded.DetailLoadInfos[1].Path).Should().Be("B", "the second file of the same name stays itself");
      loaded.DetailLoadInfos[2].Path.Should().Be(@"D:\gone\lost.dxf");
      loaded.SheetLoadInfos.Single().ShapePath.Should().Be(Path.Combine(unpacked, "offcut.dxf"));
      PartName(loaded.LastNestResultJson).Should().Be(loaded.DetailLoadInfos[0].Path, "the nest on screen reads its drawing back for the DXF");

      opened.Should().HaveCount(2);
      opened[0].Selected.Should().BeTrue();
      opened[0].Engine.Should().Be("v2-opus55-rust");
      opened[0].ResultJson.Should().BeNull();
      opened[1].FirstSeed.Should().Be(51);
      opened[1].Seconds.Should().Be(9.5);
      opened[1].OffcutWidth.Should().Be(300);
      PartName(opened[1].ResultJson).Should().Be(loaded.DetailLoadInfos[1].Path, "every run points at the unpacked drawings too");

      // Saved again from where it was opened, and opened again: the same.
      // (Write points the project it is given at its packing folder: the app hands it a copy.)
      string secondSide = loaded.DetailLoadInfos[1].Path;
      ProjectArchive.Write(moved, loaded, opened);
      var (again, runsAgain) = ProjectArchive.Extract(moved, cache);
      again.Should().Be(projectPath);
      runsAgain.Should().HaveCount(2);
      PartName(runsAgain[1].ResultJson).Should().Be(secondSide);
      File.ReadAllText(secondSide).Should().Be("B");
    }

    [Fact]
    public void StoredZipReadsWhatItWrites()
    {
      Directory.CreateDirectory(this.root);
      string file = Path.Combine(this.root, "t.zip");
      var data = Enumerable.Range(0, 70000).Select(i => (byte)(i * 7)).ToArray();
      StoredZip.Write(file, new[] { ("a.txt", new byte[] { 1, 2, 3 }), ("папка/б.bin", data), ("empty", Array.Empty<byte>()) });

      var back = StoredZip.Read(file);
      back.Select(e => e.Name).Should().Equal("a.txt", "папка/б.bin", "empty");
      back[1].Data.Should().Equal(data);
      back[2].Data.Should().BeEmpty();

      // A deflated zip made by another tool reads too.
      string other = Path.Combine(this.root, "other.zip");
      using (var zip = ZipFile.Open(other, ZipArchiveMode.Create))
      {
        using var s = zip.CreateEntry("x.txt", CompressionLevel.Optimal).Open();
        s.Write(data, 0, data.Length);
      }

      StoredZip.Read(other).Single().Data.Should().Equal(data);
    }

    private static string Nest(string partPath)
      => new JsonObject { ["UsedSheets"] = new JsonArray(new JsonObject { ["Part"] = new JsonObject { ["Name"] = partPath } }) }.ToJsonString();

    private static string PartName(string nest)
      => JsonNode.Parse(nest)["UsedSheets"][0]["Part"]["Name"].GetValue<string>();
  }
}

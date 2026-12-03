namespace DeepNestSharp.CiTests.RasterNest
{
  using System.IO;
  using System.Linq;
  using DeepNestSharp.RasterNest;
  using FluentAssertions;
  using Xunit;

  public class EngineOrderFixture
  {
    [Fact]
    public void ListedEnginesComeFirstInTheFilesOrderAndTheRestKeepTheirs()
    {
      var order = EngineOrder.Parse(new[] { "# comment", "", "  OPUS55-rust ", "neon-rust", "Sparrow", "missing", "neon-rust", "dsv4-rust" });
      order.Should().Equal("OPUS55-rust", "neon-rust", "Sparrow", "missing", "dsv4-rust");

      string?[] engines = { null, "rnest", @"C:\app\engines\dsh.exe", @"C:\app\engines\dsv4-rust.exe", @"C:\app\engines\neon-rust.exe", @"C:\app\engines\opus55-rust.exe" };
      string Name(string? e) => e == null ? "Sparrow" : e == "rnest" ? "RNest" : Path.GetFileNameWithoutExtension(e);
      var (listed, rest) = EngineOrder.Split(engines, Name, order);

      listed.Select(Name).Should().Equal("opus55-rust", "neon-rust", "Sparrow", "dsv4-rust");
      rest.Select(Name).Should().Equal("RNest", "dsh");
    }

    [Fact]
    public void NoFileKeepsTheUsualOrder()
    {
      string dir = Path.Combine(Path.GetTempPath(), "sheetnest-engine-order-" + System.Guid.NewGuid().ToString("N"));
      EngineOrder.Read(dir).Should().BeEmpty();

      string?[] engines = { null, "rnest" };
      var (listed, rest) = EngineOrder.Split(engines, e => e ?? "Sparrow", EngineOrder.Read(dir));
      listed.Should().BeEmpty();
      rest.Should().Equal(engines);
    }

    [Fact]
    public void AnEngineIsShownWithoutRustAndWithItsVersion()
    {
      var versions = EngineOrder.ParseVersions(new[] { "# comment", "", " opus55-rust  v5 ", "geometry v1", "neon-rust", "opus55-rust v9" });
      versions.Should().HaveCount(2);

      EngineOrder.Shown("opus55-rust", versions, "Геометрия").Should().Be("opus55 v5");
      EngineOrder.Shown("OPUS55-RUST", versions, "Геометрия").Should().Be("OPUS55 v5");
      EngineOrder.Shown("geometry", versions, "Геометрия").Should().Be("Геометрия v1");
      EngineOrder.Shown("neon-rust", versions, "Геометрия").Should().Be("neon", "a line with no version gives none");
      EngineOrder.Shown("Sparrow", versions, "Геометрия").Should().Be("Sparrow");
      EngineOrder.Shown("-rust", versions, "Геометрия").Should().Be("-rust");
    }

    [Fact]
    public void TheShippedVersionsNameOnlyEnginesThatShip()
    {
      string dir = Path.Combine(System.AppContext.BaseDirectory, "..", "..", "..", "..", "SparrowEngine", "engines");
      var versions = EngineOrder.ReadVersions(dir);
      versions.Should().NotBeEmpty();
      foreach (string name in versions.Keys)
      {
        bool known = name == "Sparrow" || name == "RNest" || File.Exists(Path.Combine(dir, name + ".exe"));
        known.Should().BeTrue($"{name} is listed in versions.txt");
      }

      foreach (string exe in Directory.GetFiles(dir, "*.exe"))
      {
        versions.Should().ContainKey(Path.GetFileNameWithoutExtension(exe), "every shipped engine shows its version");
      }
    }

    [Fact]
    public void TheShippedOrderNamesOnlyEnginesThatShip()
    {
      string dir = Path.Combine(System.AppContext.BaseDirectory, "..", "..", "..", "..", "SparrowEngine", "engines");
      var order = EngineOrder.Read(dir);
      order.Should().NotBeEmpty();
      foreach (string name in order)
      {
        bool known = name == "Sparrow" || name == "RNest" || File.Exists(Path.Combine(dir, name + ".exe"));
        known.Should().BeTrue($"{name} is listed in order.txt");
      }
    }
  }
}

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
    public void AnEngineIsShownByItsLineInNamesTxt()
    {
      var names = EngineOrder.ParseNames(new[] { "# comment", "", " v2-neon-rust  Neon 2.4 ", "geometry Geo", "neon-rust", "v2-neon-rust Neon 9" });
      names.Should().HaveCount(2);

      EngineOrder.Shown("v2-neon-rust", names, "Геометрия").Should().Be("Neon 2.4");
      EngineOrder.Shown("V2-NEON-RUST", names, "Геометрия").Should().Be("Neon 2.4", "file names are matched without case");
      EngineOrder.Shown("geometry", names, "Геометрия").Should().Be("Геометрия", "geometry's name is translated, not read from the file");
      EngineOrder.Shown("neon-rust", names, "Геометрия").Should().Be("neon", "a line with no name gives the file name without -rust");
      EngineOrder.Shown("Sparrow", names, "Геометрия").Should().Be("Sparrow");
      EngineOrder.Shown("-rust", names, "Геометрия").Should().Be("-rust");
    }

    [Fact]
    public void TheShippedNamesNameEveryEngineThatShipsAndNothingElse()
    {
      string dir = Path.Combine(System.AppContext.BaseDirectory, "..", "..", "..", "..", "SparrowEngine", "engines");
      var names = EngineOrder.ReadNames(dir);
      names.Should().NotBeEmpty();
      foreach (string name in names.Keys)
      {
        bool known = name == "Sparrow" || name == "RNest" || File.Exists(Path.Combine(dir, name + ".exe"));
        known.Should().BeTrue($"{name} is listed in names.txt");
      }

      foreach (string exe in Directory.GetFiles(dir, "*.exe").Where(e => Path.GetFileNameWithoutExtension(e) != "geometry"))
      {
        names.Should().ContainKey(Path.GetFileNameWithoutExtension(exe), "every shipped engine has a name to show");
      }

      names.Values.Should().OnlyHaveUniqueItems("two engines with one name could not be told apart in the menu");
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

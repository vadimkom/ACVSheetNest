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

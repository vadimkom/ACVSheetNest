namespace DeepNestSharp.CiTests
{
  using System.Text.Json;
  using FluentAssertions;
  using Xunit;

  /// <summary>The v2 opus is the default engine instead of Sparrow (1.1.131, 2026-12-14).</summary>
  public class DefaultEngineSessionFixture
  {
    [Fact]
    public void ANewSessionStartsOnTheDefaultEngine()
    {
      var session = new SessionState();
      session.NestEngine.Should().Be(2);
      session.NestEngineName.Should().Be(SessionState.DefaultEngineName);

      var reopened = JsonSerializer.Deserialize<SessionState>(JsonSerializer.Serialize(session));
      reopened.NestEngine.Should().Be(2, "a first-run file saved before any pick must not fall back to Sparrow");
      reopened.NestEngineName.Should().Be(SessionState.DefaultEngineName);
    }

    [Theory]
    [InlineData(0, 4, true)] // Sparrow stored by an older build: the old default, moved once
    [InlineData(0, 0, true)]
    [InlineData(0, 5, false)] // Sparrow picked after the move: kept
    [InlineData(1, 4, false)] // RNest picked: kept
    [InlineData(2, 4, false)] // an engine from the folder picked: kept
    public void OnlyTheOldSparrowDefaultGivesWay(int engine, int version, bool expected)
    {
      SessionState.NeedsDefaultEngine(engine, version).Should().Be(expected);
    }

    [Fact]
    public void TheDefaultEngineShipsInTheEnginesFolder()
    {
      string dir = System.AppContext.BaseDirectory;
      while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "DeepNestSharp.sln")))
      {
        dir = System.IO.Path.GetDirectoryName(dir);
      }

      dir.Should().NotBeNull();
      System.IO.File.Exists(System.IO.Path.Combine(dir, "SparrowEngine", "engines", SessionState.DefaultEngineName + ".exe"))
        .Should().BeTrue("the default engine must be the file the installer ships");
    }
  }
}

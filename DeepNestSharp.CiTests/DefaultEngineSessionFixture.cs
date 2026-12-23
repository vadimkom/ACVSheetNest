namespace DeepNestSharp.CiTests
{
  using System.Text.Json;
  using FluentAssertions;
  using Xunit;

  /// <summary>The default engine instead of Sparrow (1.1.131), sonnet56 instead of opus (1.1.141).</summary>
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
    [InlineData(0, null, 4, true)] // Sparrow stored by a build before 1.1.131: the old default, moved once
    [InlineData(0, null, 0, true)]
    [InlineData(0, null, 5, false)] // Sparrow picked after the move: kept
    [InlineData(1, null, 4, false)] // RNest picked: kept
    [InlineData(2, SessionState.OpusDefaultName, 5, true)] // opus, the default up to 1.1.140, moved once
    [InlineData(2, "V2-OPUS55-RUST", 4, true)]
    [InlineData(2, SessionState.OpusDefaultName, 6, false)] // opus picked after the move: kept
    [InlineData(2, "v2-codex-sol62", 5, false)] // another engine from the folder picked: kept
    [InlineData(1, SessionState.OpusDefaultName, 5, false)] // RNest picked, an old name left behind: kept
    public void OnlyAnOldDefaultGivesWay(int engine, string name, int version, bool expected)
    {
      SessionState.NeedsDefaultEngine(engine, name, version).Should().Be(expected);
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

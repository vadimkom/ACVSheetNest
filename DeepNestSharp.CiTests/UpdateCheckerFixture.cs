namespace DeepNestSharp.CiTests
{
  using System;
  using DeepNestSharp.Domain;
  using FluentAssertions;
  using Xunit;

  public class UpdateCheckerFixture : TempFolderFixture
  {
    [Fact]
    public void TryParseLatest_ReadsTagAndUrl()
    {
      var json = "{\"tag_name\":\"v1.1.4\",\"html_url\":\"https://github.com/ManuelMRosa/SheetNest/releases/tag/v1.1.4\",\"name\":\"SheetNest 1.1.4\"}";

      var result = UpdateChecker.TryParseLatest(json);

      result.Should().NotBeNull();
      result.Value.Latest.Should().Be(new Version(1, 1, 4));
      result.Value.Url.Should().Be("https://github.com/ManuelMRosa/SheetNest/releases/tag/v1.1.4");
    }

    [Fact]
    public void TryParseLatest_FallsBackToReleasesPageWhenNoUrl()
    {
      var result = UpdateChecker.TryParseLatest("{\"tag_name\":\"1.2.0\"}");

      result.Should().NotBeNull();
      result.Value.Latest.Should().Be(new Version(1, 2, 0));
      result.Value.Url.Should().Be(UpdateChecker.ReleasesPageUrl);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("{\"tag_name\":\"beta\"}")]
    public void TryParseLatest_ReturnsNullOnGarbage(string json)
    {
      UpdateChecker.TryParseLatest(json).Should().BeNull();
    }

    [Fact]
    public void TryParseLatest_TakesTheInstallerFromOurReleasesOnly()
    {
      var json = "{\"tag_name\":\"v1.1.58\",\"assets\":["
        + "{\"browser_download_url\":\"https://example.com/SheetNest-1.1.58-win-x64.msi\"},"
        + "{\"browser_download_url\":\"https://github.com/vadimkom/ACVSheetNest/releases/download/v1.1.58/notes.txt\"},"
        + "{\"browser_download_url\":\"https://github.com/vadimkom/ACVSheetNest/releases/download/v1.1.58/SheetNest-1.1.58-win-x64.msi\"}]}";

      var result = UpdateChecker.TryParseLatest(json);

      result.Value.MsiUrl.Should().Be("https://github.com/vadimkom/ACVSheetNest/releases/download/v1.1.58/SheetNest-1.1.58-win-x64.msi");
    }

    [Fact]
    public void TryParseLatest_NoInstallerIsNoInstaller()
    {
      UpdateChecker.TryParseLatest("{\"tag_name\":\"v1.1.58\",\"assets\":[]}").Value.MsiUrl.Should().BeNull();
    }

    [Fact]
    public async System.Threading.Tasks.Task DownloadAsync_RefusesAnythingButOurReleases()
    {
      System.Func<System.Threading.Tasks.Task> act = () => UpdateChecker.DownloadAsync("https://example.com/SheetNest.msi", null, default);
      await act.Should().ThrowAsync<System.InvalidOperationException>();
    }

    [Fact]
    public void TheInstallScriptWaitsInstallsAndStartsAgain()
    {
      string folder = this.NewTempFolder("sheetnest_update");
      string msi = System.IO.Path.Combine(folder, "SheetNest-1.1.58-win-x64.msi");

      string script = UpdateChecker.WriteInstallScript(msi, 4242);
      string text = System.IO.File.ReadAllText(script);

      text.Should().Contain("PID eq 4242", "it waits for this copy to close");
      text.Should().Contain($"msiexec /i \"{msi}\" /passive /norestart");
      text.Should().Contain("SheetNest.exe", "and starts the program again");
      text.IndexOf("PID eq", System.StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("msiexec", System.StringComparison.Ordinal));
    }

    [Fact]
    public void TryParseLatest_TakesThePackAndItsFileListFromOurReleasesOnly()
    {
      const string D = "https://github.com/vadimkom/ACVSheetNest/releases/download/v1.1.116/";
      string json = "{\"tag_name\":\"v1.1.116\",\"assets\":["
        + "{\"browser_download_url\":\"https://example.com/SheetNest-1.1.116-update.zip\"},"
        + $"{{\"browser_download_url\":\"{D}SheetNest-1.1.116-win-x64.msi\"}},"
        + $"{{\"browser_download_url\":\"{D}SheetNest-1.1.116-update.zip\"}},"
        + $"{{\"browser_download_url\":\"{D}SheetNest-1.1.116-files.json\"}}]}}";

      var result = UpdateChecker.TryParseLatest(json).Value;

      result.MsiUrl.Should().Be(D + "SheetNest-1.1.116-win-x64.msi");
      result.PackUrl.Should().Be(D + "SheetNest-1.1.116-update.zip");
      result.FilesUrl.Should().Be(D + "SheetNest-1.1.116-files.json");
      UpdateChecker.TryParseLatest($"{{\"tag_name\":\"v1.1.115\",\"assets\":[{{\"browser_download_url\":\"{D}SheetNest-1.1.115-win-x64.msi\"}}]}}").Value.PackUrl
        .Should().BeNull("a release before 1.1.116 has no pack");
    }

    /// <summary>A pack replaces only what is not the runtime; a runtime file that differs, or is missing, means
    /// the full installer. An engine the release no longer ships is taken away.</summary>
    [Fact]
    public void ThePackIsTakenOnlyWhenTheRuntimeHereIsTheReleases()
    {
      string install = this.NewTempFolder("sheetnest_installed");
      Write(install, "coreclr.dll", "runtime 10.0.12");
      Write(install, "SheetNest.exe", "old");
      Write(install, "engines/old-engine.exe", "gone in the release");
      Write(install, "engines/kept.exe", "old engine");
      string files = FileList(("coreclr.dll", "runtime 10.0.12", false), ("SheetNest.exe", "new", true), ("engines/kept.exe", "new engine", true));

      UpdateChecker.PackRemovals(files, install).Should().BeEquivalentTo(new[] { "engines/old-engine.exe" });

      UpdateChecker.PackRemovals(FileList(("coreclr.dll", "runtime 10.0.13", false), ("SheetNest.exe", "new", true)), install)
        .Should().BeNull("another runtime needs the installer");
      UpdateChecker.PackRemovals(FileList(("hostfxr.dll", "x", false), ("SheetNest.exe", "new", true)), install)
        .Should().BeNull("a runtime file missing here needs the installer");
      UpdateChecker.PackRemovals(FileList(("../evil.dll", "x", true), ("SheetNest.exe", "new", true)), install)
        .Should().BeNull("nothing outside the program's folder");
      UpdateChecker.PackRemovals("not json", install).Should().BeNull();
    }

    /// <summary>The whole way, short of the download: unpack, check, and the script copying it over a closed
    /// program, taking an engine away and starting it again.</summary>
    [Fact]
    public void ThePackScriptCopiesTheUpdateOverTheClosedProgram()
    {
      string install = this.NewTempFolder("sheetnest_installed");
      string source = this.NewTempFolder("sheetnest_pack");
      string hostname = System.IO.Path.Combine(Environment.SystemDirectory, "hostname.exe");
      Write(install, "coreclr.dll", "runtime");
      Write(install, "SheetNest.dll", "old");
      Write(install, "engines/old-engine.exe", "gone");
      Write(source, "SheetNest.dll", "new");
      Write(source, "ru/SheetNest.resources.dll", "новое");
      System.IO.File.Copy(hostname, System.IO.Path.Combine(source, "SheetNest.exe")); // harmless to start
      string files = FileList(("coreclr.dll", "runtime", false), ("SheetNest.dll", "new", true), ("ru/SheetNest.resources.dll", "новое", true))
        .Replace("]}", $",{{\"path\":\"SheetNest.exe\",\"sha256\":\"{Hash(System.IO.File.ReadAllBytes(hostname))}\",\"size\":{new System.IO.FileInfo(hostname).Length},\"pack\":true}}]}}");
      string zip = System.IO.Path.Combine(this.NewTempFolder("sheetnest_zip"), "SheetNest-9.9.9-update.zip");
      System.IO.Compression.ZipFile.CreateFromDirectory(source, zip);

      var removals = UpdateChecker.PackRemovals(files, install);
      removals.Should().NotBeNull();
      string staging = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(zip), "SheetNest-9.9.9-update");
      UpdateChecker.Unpack(zip, staging, files);
      using var gone = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false });
      gone.WaitForExit();
      string script = UpdateChecker.WritePackScript(staging, install + "\\", removals, gone.Id);
      using (var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c \"" + script + "\"") { CreateNoWindow = true, UseShellExecute = false }))
      {
        run.WaitForExit(60000).Should().BeTrue();
      }

      System.IO.File.ReadAllText(System.IO.Path.Combine(install, "SheetNest.dll")).Should().Be("new");
      System.IO.File.ReadAllText(System.IO.Path.Combine(install, "ru", "SheetNest.resources.dll")).Should().Be("новое");
      System.IO.File.ReadAllText(System.IO.Path.Combine(install, "coreclr.dll")).Should().Be("runtime");
      System.IO.File.Exists(System.IO.Path.Combine(install, "engines", "old-engine.exe")).Should().BeFalse();

      // A pack that does not match its list is refused before anything is copied.
      System.IO.File.WriteAllText(System.IO.Path.Combine(source, "SheetNest.dll"), "tampered");
      System.IO.File.Delete(zip);
      System.IO.Compression.ZipFile.CreateFromDirectory(source, zip);
      ((Action)(() => UpdateChecker.Unpack(zip, staging, files))).Should().Throw<System.IO.InvalidDataException>();
    }

    private static void Write(string root, string rel, string text)
    {
      string path = System.IO.Path.Combine(root, rel);
      System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
      System.IO.File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    private static string FileList(params (string Path, string Text, bool Pack)[] files)
    {
      var entries = System.Linq.Enumerable.Select(files, f =>
      {
        byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(f.Text);
        return $"{{\"path\":\"{f.Path}\",\"sha256\":\"{Hash(bytes)}\",\"size\":{bytes.Length},\"pack\":{(f.Pack ? "true" : "false")}}}";
      });
      return "{\"version\":\"9.9.9\",\"files\":[" + string.Join(",", entries) + "]}";
    }

    [Fact]
    public void IsNewer_ComparesThreeFields()
    {
      UpdateChecker.IsNewer(new Version(1, 2, 0), new Version(1, 1, 4)).Should().BeTrue();
      UpdateChecker.IsNewer(new Version(1, 1, 4), new Version(1, 1, 4)).Should().BeFalse();
      UpdateChecker.IsNewer(new Version(1, 1, 3), new Version(1, 1, 4)).Should().BeFalse();
      UpdateChecker.IsNewer(new Version(1, 1, 4, 9), new Version(1, 1, 4)).Should().BeFalse("the 4th field is ignored");
    }
  }
}

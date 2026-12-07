namespace DeepNestSharp.Domain
{
  using System;
  using System.Collections.Generic;
  using System.IO;
  using System.Linq;
  using System.Net.Http;
  using System.Threading;
  using System.Reflection;
  using System.Text.Json;
  using System.Threading.Tasks;

  /// <summary>
  /// Checks GitHub for a newer SheetNest release, and on the operator's word downloads its installer and
  /// installs it. Nothing about the user is sent: anonymous GETs to the public releases. Every failure of
  /// the check (offline shop PC, rate limit, bad JSON) returns null so callers can stay silent.
  /// </summary>
  public static class UpdateChecker
  {
    public const string ReleasesPageUrl = "https://github.com/vadimkom/ACVSheetNest/releases";

    private const string LatestReleaseApi = "https://api.github.com/repos/vadimkom/ACVSheetNest/releases/latest";

    /// <summary>Installers are taken from our own releases only, whatever the answer from the API says.</summary>
    public const string DownloadPrefix = "https://github.com/vadimkom/ACVSheetNest/releases/download/";

    /// <summary>Gets the running app version (the exe's, not this library's), normalized to 3 fields.</summary>
    public static Version CurrentVersion
    {
      get
      {
        var v = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);
        return new Version(v.Major, v.Minor < 0 ? 0 : v.Minor, v.Build < 0 ? 0 : v.Build);
      }
    }

    /// <summary>Latest published release (version, its page, its installer or null, its update pack and file
    /// list or null), or null on any failure.</summary>
    public static async Task<(Version Latest, string Url, string MsiUrl, string PackUrl, string FilesUrl)?> CheckAsync()
    {
      try
      {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.Add("User-Agent", "SheetNest");
        http.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
        var json = await http.GetStringAsync(LatestReleaseApi).ConfigureAwait(false);
        return TryParseLatest(json);
      }
      catch
      {
        return null; // offline / rate-limited / anything — the caller stays silent
      }
    }

    /// <summary>Parses the GitHub "latest release" JSON into (version, page url, installer url); null if
    /// unusable. The installer is the release's .msi from our own releases; null when there is none. The pack
    /// (<c>-update.zip</c>) and its file list (<c>-files.json</c>) likewise, from 1.1.116 on.</summary>
    public static (Version Latest, string Url, string MsiUrl, string PackUrl, string FilesUrl)? TryParseLatest(string json)
    {
      try
      {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("tag_name", out var tagProp))
        {
          return null;
        }

        var tag = (tagProp.GetString() ?? string.Empty).Trim().TrimStart('v', 'V');
        if (!Version.TryParse(tag, out var latest))
        {
          return null;
        }

        string url = ReleasesPageUrl;
        if (doc.RootElement.TryGetProperty("html_url", out var urlProp) && !string.IsNullOrWhiteSpace(urlProp.GetString()))
        {
          url = urlProp.GetString();
        }

        string msi = null, pack = null, files = null;
        if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
          foreach (var asset in assets.EnumerateArray())
          {
            string link = asset.TryGetProperty("browser_download_url", out var l) ? l.GetString() : null;
            if (string.IsNullOrEmpty(link) || !link.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase))
            {
              continue;
            }

            if (link.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            {
              msi ??= link;
            }
            else if (link.EndsWith("-update.zip", StringComparison.OrdinalIgnoreCase))
            {
              pack ??= link;
            }
            else if (link.EndsWith("-files.json", StringComparison.OrdinalIgnoreCase))
            {
              files ??= link;
            }
          }
        }

        return (latest, url, msi, pack, files);
      }
      catch
      {
        return null;
      }
    }

    /// <summary>True when the published release is newer than the running app (3-field compare).</summary>
    public static bool IsNewer(Version latest, Version current)
    {
      static Version Norm(Version v) => new Version(v.Major, v.Minor < 0 ? 0 : v.Minor, v.Build < 0 ? 0 : v.Build);
      return Norm(latest) > Norm(current);
    }

    /// <summary>
    /// Downloads a release's installer into %TEMP%\SheetNest-update and returns where it is. Only a link into
    /// our own releases is fetched (<see cref="DownloadPrefix"/>).
    /// </summary>
    public static async Task<string> DownloadAsync(string msiUrl, IProgress<double> progress, CancellationToken cancel)
    {
      if (string.IsNullOrEmpty(msiUrl) || !msiUrl.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase))
      {
        throw new InvalidOperationException("Not a SheetNest release download: " + msiUrl);
      }

      string folder = Path.Combine(Path.GetTempPath(), "SheetNest-update");
      Directory.CreateDirectory(folder);
      string path = Path.Combine(folder, Path.GetFileName(new Uri(msiUrl).LocalPath));
      string partial = path + ".part";

      using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
      http.DefaultRequestHeaders.Add("User-Agent", "SheetNest");
      using var response = await http.GetAsync(msiUrl, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
      response.EnsureSuccessStatusCode();
      long total = response.Content.Headers.ContentLength ?? -1;
      using (var source = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
      using (var target = File.Create(partial))
      {
        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
        {
          await target.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
          done += read;
          if (total > 0)
          {
            progress?.Report((double)done / total);
          }
        }
      }

      File.Move(partial, path, overwrite: true);
      return path;
    }

    /// <summary>
    /// Writes the script that installs a downloaded update once this copy has closed, and starts SheetNest
    /// again from where the installer put it. The installer only shows its progress (/passive): it replaces
    /// the previous version in place, no questions. Returns the script; run it hidden, then close.
    /// </summary>
    public static string WriteInstallScript(string msiPath, int processId)
    {
      string script = Path.Combine(Path.GetDirectoryName(msiPath) ?? Path.GetTempPath(), "install-update.cmd");
      var lines = new[]
      {
        "@echo off",
        "chcp 65001 >nul",
        "rem Waits for SheetNest to close, installs the update, starts SheetNest again.",
        ":wait",
        $@"tasklist /fi ""PID eq {processId}"" | %SystemRoot%\System32\find.exe ""{processId}"" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)",
        $"start \"\" /wait msiexec /i \"{msiPath}\" /passive /norestart",
        "set DIR=",
        @"for /f ""tokens=2,*"" %%a in ('reg query ""HKCU\Software\SheetNest"" /v InstallFolder 2^>nul ^| %SystemRoot%\System32\find.exe ""InstallFolder""') do set DIR=%%b",
        "if defined DIR start \"\" \"%DIR%SheetNest.exe\"",
      };
      File.WriteAllLines(script, lines, new System.Text.UTF8Encoding(false)); // UTF-8 after chcp: a Cyrillic user folder survives
      return script;
    }

    /// <summary>
    /// Whether the release's pack can update the program in <paramref name="installDir"/>: every file the list
    /// does not pack (the .NET runtime) must be there as the list has it, by size and SHA-256. Returns the
    /// files to take away (an engine no longer shipped: the menu offers every exe in <c>engines\</c>), or null
    /// when the full installer is needed (another runtime, a file missing, a list that does not parse).
    /// </summary>
    public static IReadOnlyList<string> PackRemovals(string filesJson, string installDir)
    {
      try
      {
        using var doc = JsonDocument.Parse(filesJson);
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int packed = 0;
        foreach (var f in doc.RootElement.GetProperty("files").EnumerateArray())
        {
          string rel = f.GetProperty("path").GetString();
          if (string.IsNullOrEmpty(rel) || rel.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(rel))
          {
            return null;
          }

          listed.Add(rel.Replace('\\', '/'));
          if (f.GetProperty("pack").GetBoolean())
          {
            packed++;
            continue;
          }

          var local = new FileInfo(Path.Combine(installDir, rel));
          if (!local.Exists || local.Length != f.GetProperty("size").GetInt64() || !string.Equals(Sha256(local.FullName), f.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
          {
            return null;
          }
        }

        if (packed == 0 || !listed.Contains("SheetNest.exe"))
        {
          return null;
        }

        string engines = Path.Combine(installDir, "engines");
        return Directory.Exists(engines)
          ? Directory.GetFiles(engines, "*.exe")
            .Select(p => "engines/" + Path.GetFileName(p))
            .Where(rel => !listed.Contains(rel))
            .ToList()
          : new List<string>();
      }
      catch
      {
        return null;
      }
    }

    /// <summary>
    /// Downloads the release's file list and, when <see cref="PackRemovals"/> says the pack will do, the pack,
    /// unpacked into %TEMP%\SheetNest-update\&lt;name&gt; and every file checked against the list. Null when the
    /// full installer is needed; throws when the download or the check fails.
    /// </summary>
    public static async Task<(string Staging, IReadOnlyList<string> Removals)?> DownloadPackAsync(
      string packUrl, string filesUrl, string installDir, IProgress<double> progress, CancellationToken cancel)
    {
      if (string.IsNullOrEmpty(filesUrl) || !filesUrl.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase))
      {
        return null;
      }

      string filesJson;
      using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1) })
      {
        http.DefaultRequestHeaders.Add("User-Agent", "SheetNest");
        filesJson = await http.GetStringAsync(filesUrl, cancel).ConfigureAwait(false);
      }

      var removals = await Task.Run(() => PackRemovals(filesJson, installDir), cancel).ConfigureAwait(false);
      if (removals == null)
      {
        return null;
      }

      string zip = await DownloadAsync(packUrl, progress, cancel).ConfigureAwait(false);
      string staging = Path.Combine(Path.GetDirectoryName(zip) ?? Path.GetTempPath(), Path.GetFileNameWithoutExtension(zip));
      await Task.Run(() => Unpack(zip, staging, filesJson), cancel).ConfigureAwait(false);
      return (staging, removals);
    }

    /// <summary>Unpacks the pack into <paramref name="staging"/> and checks it holds every packed file of the
    /// list as listed; throws otherwise.</summary>
    public static void Unpack(string zip, string staging, string filesJson)
    {
      if (Directory.Exists(staging))
      {
        Directory.Delete(staging, true);
      }

      System.IO.Compression.ZipFile.ExtractToDirectory(zip, staging);
      using var doc = JsonDocument.Parse(filesJson);
      foreach (var f in doc.RootElement.GetProperty("files").EnumerateArray().Where(f => f.GetProperty("pack").GetBoolean()))
      {
        string path = Path.Combine(staging, f.GetProperty("path").GetString());
        if (!File.Exists(path) || !string.Equals(Sha256(path), f.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
        {
          throw new InvalidDataException("The update pack does not match its file list: " + f.GetProperty("path").GetString());
        }
      }
    }

    /// <summary>
    /// Writes the script that copies an unpacked pack over the program once this copy has closed, takes away
    /// what the release no longer ships, and starts SheetNest again. robocopy retries a file still held.
    /// </summary>
    public static string WritePackScript(string staging, string installDir, IReadOnlyList<string> removals, int processId)
    {
      // A trailing backslash before a closing quote escapes the quote for robocopy.
      string from = staging.TrimEnd('\\', '/');
      string to = installDir.TrimEnd('\\', '/');
      string script = Path.Combine(Path.GetDirectoryName(from) ?? Path.GetTempPath(), "install-update.cmd");
      var lines = new List<string>
      {
        "@echo off",
        "chcp 65001 >nul",
        "rem Waits for SheetNest to close, copies the update over it, starts SheetNest again.",
        ":wait",
        $@"tasklist /fi ""PID eq {processId}"" | %SystemRoot%\System32\find.exe ""{processId}"" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)",
        $@"%SystemRoot%\System32\robocopy.exe ""{from}"" ""{to}"" /E /IS /IT /R:20 /W:1 /NP /NFL /NDL /NJH /NJS >nul",
      };
      lines.AddRange(removals.Select(rel => $"del /f /q \"{Path.Combine(to, rel.Replace('/', '\\'))}\" >nul 2>&1"));
      lines.Add($"start \"\" \"{Path.Combine(to, "SheetNest.exe")}\"");
      File.WriteAllLines(script, lines, new System.Text.UTF8Encoding(false));
      return script;
    }

    private static string Sha256(string path)
    {
      using var stream = File.OpenRead(path);
      return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    /// <summary>Runs the install script with no window of its own.</summary>
    public static void RunInstallScript(string script)
    {
      System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c \"" + script + "\"")
      {
        UseShellExecute = false,
        CreateNoWindow = true,
      });
    }

    /// <summary>Opens the release page in the default browser (net6 needs UseShellExecute for URLs).</summary>
    public static void OpenDownloadPage(string url)
    {
      try
      {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
      }
      catch
      {
        // no browser / blocked — nothing sensible to do
      }
    }
  }
}

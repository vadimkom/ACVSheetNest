namespace DeepNestLib.NestProject
{
  using System;
  using System.Collections.Generic;
  using System.IO;
  using System.Linq;
  using System.Security.Cryptography;
  using System.Text;
  using System.Text.Json;
  using System.Text.Json.Nodes;
  using System.Text.Json.Serialization;

  /// <summary>One row of the variants list as a .dnestz keeps it.</summary>
  public sealed class ArchivedRun
  {
    public int Number { get; set; }

    /// <summary>The engine as the row knew it (Sparrow, RNest or an engine's file name); empty for a saved nest.</summary>
    public string Engine { get; set; }

    public string EngineKey { get; set; }

    public bool IsDraft { get; set; }

    public bool IsRows { get; set; }

    /// <summary>A nest opened with its project, with no time of its own.</summary>
    public bool IsSaved { get; set; }

    public bool IsBest { get; set; }

    /// <summary>The row on screen: its nest is the project's own (<see cref="ProjectInfo.LastNestResultJson"/>).</summary>
    public bool Selected { get; set; }

    public int? FirstSeed { get; set; }

    /// <summary>Seconds the run took; null for none (a saved nest).</summary>
    public double? Seconds { get; set; }

    public string TimeText { get; set; }

    public double? OffcutWidth { get; set; }

    public double? OffcutHeight { get; set; }

    public int RunMode { get; set; }

    public string RunEngine { get; set; }

    public double? FillMinShare { get; set; }

    /// <summary>The entry holding the run's nest; null when it is the project's own.</summary>
    public string File { get; set; }

    /// <summary>The run's nest (NestResult JSON); for the selected row, the project's own.</summary>
    [JsonIgnore]
    public string ResultJson { get; set; }
  }

  /// <summary>
  /// A .dnestz: one file holding the project, a copy of every drawing it reads and every run of the variants
  /// list (2026-12-09, the user: "мне не нравится сохранение с чертежами в отдельную папку", in place of the
  /// "<name> чертежи" folder of 1.1.70). A stored zip (<see cref="StoredZip"/>): project.dnest is a plain
  /// project, drawings/ the copies, runs/N.json the nests of the other rows, manifest.json the rows.
  /// Opened, it is unpacked to a folder of its own under the app's data and the project is read from there.
  /// </summary>
  public static class ProjectArchive
  {
    public const string Extension = ".dnestz";
    public const string ProjectEntry = "project.dnest";
    public const string ManifestEntry = "manifest.json";
    private const string DrawingsFolder = "drawings";
    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
      WriteIndented = true,
      DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Where opened archives are unpacked: %LOCALAPPDATA%\SheetNest\archives.</summary>
    public static string DefaultCacheRoot => Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SheetNest", "archives");

    public static bool IsArchive(string path)
      => !string.IsNullOrEmpty(path) && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Writes <paramref name="project"/> (a copy: its paths are pointed at the packed drawings) with its
    /// drawings and <paramref name="runs"/> to <paramref name="target"/>, through a temporary file so a failed
    /// write leaves the old archive. Returns how many drawings went in and the paths that could not be read.
    /// </summary>
    public static (int Copied, IReadOnlyList<string> Missing) Write(string target, ProjectInfo project, IReadOnlyList<ArchivedRun> runs, string app = null)
    {
      if (project == null)
      {
        throw new ArgumentNullException(nameof(project));
      }

      runs ??= Array.Empty<ArchivedRun>();
      string staging = Path.Combine(Path.GetTempPath(), "SheetNest-pack-" + Guid.NewGuid().ToString("N"));
      try
      {
        string drawings = Path.Combine(staging, DrawingsFolder);
        var nests = runs.Select(r => r.Selected ? null : r.ResultJson).ToList();
        var (copied, missing) = ProjectPaths.Pack(project, drawings, nests);

        var entries = new List<(string Name, byte[] Data)>();
        var rows = new List<ArchivedRun>();
        for (int i = 0; i < runs.Count; i++)
        {
          var row = Copy(runs[i]);
          row.File = null;
          if (!row.Selected && !string.IsNullOrWhiteSpace(nests[i]))
          {
            row.File = $"runs/{i + 1}.json";
            entries.Add((row.File, Encoding.UTF8.GetBytes(nests[i])));
          }
          else if (!row.Selected)
          {
            continue; // a row with no nest cannot be shown again
          }

          rows.Add(row);
        }

        var manifest = new Manifest { Format = 1, App = app, DrawingsRoot = drawings, Runs = rows };
        entries.Insert(0, (ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions)));
        entries.Insert(1, (ProjectEntry, Encoding.UTF8.GetBytes(project.ToJson())));
        if (Directory.Exists(drawings))
        {
          foreach (string file in Directory.EnumerateFiles(drawings).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
          {
            entries.Add((DrawingsFolder + "/" + Path.GetFileName(file), File.ReadAllBytes(file)));
          }
        }

        string full = Path.GetFullPath(target);
        string temp = full + ".tmp";
        StoredZip.Write(temp, entries);
        File.Move(temp, full, true);
        return (copied, missing);
      }
      finally
      {
        try
        {
          if (Directory.Exists(staging))
          {
            Directory.Delete(staging, true);
          }
        }
        catch (Exception)
        {
          // %TEMP% is cleaned by Windows in the end.
        }
      }
    }

    /// <summary>
    /// Unpacks <paramref name="archive"/> to its own folder under <paramref name="cacheRoot"/> (the same
    /// archive path always the same folder), points the project and every run at the unpacked drawings, and
    /// returns the unpacked project file and the rows with their nests.
    /// </summary>
    public static (string ProjectPath, IReadOnlyList<ArchivedRun> Runs) Extract(string archive, string cacheRoot = null)
    {
      string full = Path.GetFullPath(archive);
      cacheRoot ??= DefaultCacheRoot;
      string folder = Path.Combine(cacheRoot, FolderName(full));
      Prune(cacheRoot, folder);
      Directory.CreateDirectory(folder);
      Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow); // opened now: not pruned for 30 days
      string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

      var entries = StoredZip.Read(full);
      var byName = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
      foreach (var (name, data) in entries)
      {
        byName[name] = data;
      }

      if (!byName.TryGetValue(ProjectEntry, out byte[] projectBytes))
      {
        throw new InvalidDataException($"{Path.GetFileName(full)}: no {ProjectEntry} inside.");
      }

      Manifest manifest = null;
      if (byName.TryGetValue(ManifestEntry, out byte[] manifestBytes))
      {
        try
        {
          manifest = JsonSerializer.Deserialize<Manifest>(manifestBytes, JsonOptions);
        }
        catch (JsonException)
        {
          // No rows then; the project and its drawings still open.
        }
      }

      var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      foreach (var (name, data) in entries)
      {
        if (!name.StartsWith(DrawingsFolder + "/", StringComparison.OrdinalIgnoreCase))
        {
          continue;
        }

        string target = Path.GetFullPath(Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar)));
        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || name.Contains(".."))
        {
          continue; // never write outside the folder
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target));
        File.WriteAllBytes(target, data);
        if (!string.IsNullOrEmpty(manifest?.DrawingsRoot))
        {
          moved[Path.Combine(manifest.DrawingsRoot, name.Substring(DrawingsFolder.Length + 1).Replace('/', Path.DirectorySeparatorChar))] = target;
        }
      }

      string projectPath = Path.Combine(folder, ProjectEntry);
      File.WriteAllText(projectPath, Repoint(Encoding.UTF8.GetString(projectBytes), moved));

      var runs = new List<ArchivedRun>();
      foreach (var row in manifest?.Runs ?? new List<ArchivedRun>())
      {
        if (row.File != null)
        {
          if (!byName.TryGetValue(row.File, out byte[] nest))
          {
            continue;
          }

          row.ResultJson = ProjectPaths.RewriteNest(Encoding.UTF8.GetString(nest), moved);
        }

        runs.Add(row);
      }

      return (projectPath, runs);
    }

    /// <summary>The project's paths and its own nest pointed at the unpacked drawings.</summary>
    private static string Repoint(string projectJson, IReadOnlyDictionary<string, string> moved)
    {
      if (moved.Count == 0)
      {
        return projectJson;
      }

      try
      {
        var root = JsonNode.Parse(projectJson) as JsonObject;
        if (root == null)
        {
          return projectJson;
        }

        string nest = root[nameof(ProjectInfo.LastNestResultJson)] is JsonValue v && v.TryGetValue(out string s) ? s : null;
        root = JsonNode.Parse(ProjectPaths.RewriteNest(root.ToJsonString(), moved)) as JsonObject;
        if (!string.IsNullOrWhiteSpace(nest))
        {
          root[nameof(ProjectInfo.LastNestResultJson)] = ProjectPaths.RewriteNest(nest, moved);
        }

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
      }
      catch (JsonException)
      {
        return projectJson;
      }
    }

    /// <summary>"name-1a2b3c4d": the archive's name and a hash of its full path.</summary>
    private static string FolderName(string fullPath)
    {
      string name = Path.GetFileNameWithoutExtension(fullPath);
      foreach (char c in Path.GetInvalidFileNameChars())
      {
        name = name.Replace(c, '_');
      }

      if (name.Length > 40)
      {
        name = name.Substring(0, 40);
      }

      byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToUpperInvariant()));
      return name + "-" + Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
    }

    /// <summary>Folders of archives not opened for 30 days go; one in use stays if it cannot be deleted.</summary>
    private static void Prune(string cacheRoot, string keep)
    {
      try
      {
        if (!Directory.Exists(cacheRoot))
        {
          return;
        }

        foreach (var dir in new DirectoryInfo(cacheRoot).EnumerateDirectories())
        {
          if (!string.Equals(dir.FullName.TrimEnd('\\'), Path.GetFullPath(keep).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
              && dir.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30))
          {
            try
            {
              dir.Delete(true);
            }
            catch (Exception)
            {
              // in use or read-only: next time
            }
          }
        }
      }
      catch (Exception)
      {
        // the cache is never worth an error
      }
    }

    private static ArchivedRun Copy(ArchivedRun r) => new ArchivedRun
    {
      Number = r.Number,
      Engine = r.Engine,
      EngineKey = r.EngineKey,
      IsDraft = r.IsDraft,
      IsRows = r.IsRows,
      IsSaved = r.IsSaved,
      IsBest = r.IsBest,
      Selected = r.Selected,
      FirstSeed = r.FirstSeed,
      Seconds = r.Seconds,
      TimeText = r.TimeText,
      OffcutWidth = r.OffcutWidth,
      OffcutHeight = r.OffcutHeight,
      RunMode = r.RunMode,
      RunEngine = r.RunEngine,
      FillMinShare = r.FillMinShare,
      File = r.File,
    };

    private sealed class Manifest
    {
      public int Format { get; set; }

      public string App { get; set; }

      /// <summary>Where the drawings were when the project's paths were written; replaced on opening.</summary>
      public string DrawingsRoot { get; set; }

      public List<ArchivedRun> Runs { get; set; }
    }
  }
}

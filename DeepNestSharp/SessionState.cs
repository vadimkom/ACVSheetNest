namespace DeepNestSharp
{
  using System;
  using System.Collections.Generic;
  using System.IO;
  using System.Text.Json;

  /// <summary>
  /// Small per-user session file (%LOCALAPPDATA%\SheetNest\session.json): the sheet stock and the
  /// sheet edge margin survive closing and reopening the app.
  /// </summary>
  public class SessionState
  {
    /// <summary>
    /// Which build's settings this file holds. Absent, and so zero, on anything written before the
    /// stamp existed. It is what lets a one-off correction to a stored preference happen exactly once
    /// instead of every time the app starts.
    /// </summary>
    public const int CurrentSettingsVersion = 6;

    /// <summary>Files older than this get a stored Fast effort forgotten once (see NestEffortDefaults.NeedsEffortReset).</summary>
    public const int EffortResetVersion = 1;

    /// <summary>Files older than this get the old 6.35 mm default part spacing replaced by 4 mm once (1.1.55).</summary>
    public const int SpacingFourMillimetresVersion = 2;

    /// <summary>Files older than this get a stored 0°+90° (1002, the default of 1.1.68-1.1.71) put back to 90° steps once.</summary>
    public const int FourSidesAgainVersion = 4;

    /// <summary>Files older than this get a stored Sparrow (engine 0, also what "never chosen" reads as) turned
    /// into <see cref="DefaultEngineName"/> once (1.1.131, 2026-12-14, the user: "make opus the default instead
    /// of Sparrow"). Sparrow picked from the menu after that is kept.</summary>
    public const int OpusDefaultVersion = 5;

    /// <summary>Files older than this get a stored <see cref="OpusDefaultName"/>, the default of 1.1.131-1.1.140,
    /// turned into <see cref="DefaultEngineName"/> once (1.1.141, 2026-12-23). Opus picked from the menu after
    /// that is kept.</summary>
    public const int SonnetDefaultVersion = 6;

    /// <summary>The default engine of 1.1.131-1.1.140.</summary>
    public const string OpusDefaultName = "v2-opus55-rust";

    /// <summary>The engine the Nest button runs until the operator picks another, from the "engines" folder (file
    /// name without .exe). The file keeps the name of the engine it replaced; from 1.1.141 it is sonnet56-best-2
    /// ("Sonnet56 Best 2" in names.txt), ahead of Opus Best on 10 seeds of the engine kit (ENGINE_HISTORY,
    /// 2026-12-23).</summary>
    public const string DefaultEngineName = "v2-sonnet55-rust";

    /// <summary>Whether the stored engine is an old default that gives way to <see cref="DefaultEngineName"/>.</summary>
    internal static bool NeedsDefaultEngine(int nestEngine, string? nestEngineName, int storedSettingsVersion)
      => (nestEngine == 0 && storedSettingsVersion < OpusDefaultVersion)
        || (nestEngine == 2 && storedSettingsVersion < SonnetDefaultVersion
          && string.Equals(nestEngineName, OpusDefaultName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The job's rotation code, which every part follows until it is given its own: the stored choice,
    /// else the four sides. 1.1.68-1.1.71 made 0° + 90° the default, which the user then called a mistake
    /// (2026-11-17); Advanced Settings writes its value back on every OK, so a 1002 in a file older than
    /// <see cref="FourSidesAgainVersion"/> is that default and gives way to 90° steps once.</summary>
    internal static int JobRotations(int stored, int storedSettingsVersion)
      => stored > 0 && !(stored == RasterNest.RotationCodes.RotZeroAnd90 && storedSettingsVersion < FourSidesAgainVersion)
        ? stored
        : RasterNest.RotationCodes.DefaultRotations;

    /// <summary>The version this file was last written by; see <see cref="CurrentSettingsVersion"/>.</summary>
    public int SettingsVersion { get; set; }

    /// <summary>Sheet edge margin at close; -1 = never saved (keep the app default).</summary>
    public double SheetEdgeMargin { get; set; } = -1;

    public List<SessionSheet> Sheets { get; set; } = new List<SessionSheet>();

    /// <summary>Most-recently-used project files, newest first (File > Recent Projects).</summary>
    public List<string> RecentProjects { get; set; } = new List<string>();

    /// <summary>Autosave the open project (auto-save workspace); null = default (enabled).</summary>
    public bool? AutosaveEnabled { get; set; }

    /// <summary>Minutes between autosaves; -1 = default (5).</summary>
    public int AutosaveMinutes { get; set; } = -1;

    /// <summary>Global default rotation code for unedited parts (1/2/1002/4/8/36); -1 = default (4 = 90° steps).</summary>
    public int DefaultRotations { get; set; } = -1;

    /// <summary>Drawing units are millimeters (true) vs inches (false); null = default (millimeters in Europe).</summary>
    public bool? UnitsMm { get; set; }

    /// <summary>UI language: "ru" (Russian), "bg" (Bulgarian), "en" (English); null = default ("ru").</summary>
    public string? Language { get; set; }

    /// <summary>Effective units: millimeters by default unless explicitly configured otherwise.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool EffectiveUnitsMm => this.UnitsMm ?? true;

    /// <summary>
    /// Physical gap requested between common-line parts, always stored in inches regardless of the
    /// drawing units selected in the UI. Null or an invalid value means the shipped default.
    /// </summary>
    public double? CommonLineGapInches { get; set; }

    /// <summary>
    /// Maximum parts allowed in one common-line cluster. Zero means Auto; manual limits are 2..500.
    /// Invalid values from hand-edited or future session files resolve safely to Auto.
    /// </summary>
    public int CommonLineMaxClusterParts { get; set; } =
      DeepNestLib.Placement.CommonLineDefaults.DefaultMaxClusterParts;

    /// <summary>The valid common-line gap represented by this session.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double EffectiveCommonLineGapInches
    {
      get
      {
        double? value = this.CommonLineGapInches;
        return value.HasValue && IsValidCommonLineGap(value.Value)
          ? value.Value
          : DeepNestLib.Placement.CommonLineDefaults.DefaultGapInches;
      }
    }

    /// <summary>The normalized common-line cluster policy represented by this session.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int EffectiveCommonLineMaxClusterParts
      => DeepNestLib.Placement.CommonLineDefaults.NormalizeMaxClusterParts(
        this.CommonLineMaxClusterParts);

    /// <summary>User-saved sheet size presets ("My sheets" in the Add Sheet menu); Quantity unused.</summary>
    public List<SessionSheet> SheetPresets { get; set; } = new List<SessionSheet>();

    /// <summary>How hard the nester searches each sheet: 0 fast, 1 normal, 2 best; -1 = never chosen,
    /// so the product default applies. Kept per user and not in the project, because it is a preference
    /// about this operator's own time. Written when the operator picks it, NOT when the app closes: an
    /// earlier build did that and turned "never chosen" into a choice nobody made.</summary>
    public int NestEffort { get; set; } = -1;

    /// <summary>The most nesting searches run at once; 0 = automatic (fitted to this machine's cores). Per
    /// machine, not per project: it trades speed against how hard THIS computer works, never the nest.</summary>
    public int NestConcurrency { get; set; } = 0;

    /// <summary>The nesting engine: 0 = sparrow, 1 = RNest (rnest-sparrow.exe), picked with the mode in the Nest
    /// button's arrow menu (since 1.1.73; it was in Advanced Settings). 2 = <see cref="NestEngineName"/>. Per
    /// machine. A new file starts on <see cref="DefaultEngineName"/> (1.1.131).</summary>
    public int NestEngine { get; set; } = 2;

    /// <summary>With <see cref="NestEngine"/> = 2: the file name of an engine from the "engines" folder beside the
    /// app (engine-kit agents' work, 2026-11-18). An older build reads 2 as Sparrow.</summary>
    public string? NestEngineName { get; set; } = DefaultEngineName;

    /// <summary>The mode the Nest button runs, last chosen from its arrow menu: 0 = Nest (the layout to cut),
    /// 1 = Draft (the quick quote). Per machine, like the other nesting choices.</summary>
    public int NestMode { get; set; }

    /// <summary>How many times one press of the Nest button runs the engine, each on new seeds, every run a row
    /// of the variants list and the best shown (2026-12-03, the user: "run Sparrow 4 times and pick the best").
    /// 0 from an older file = 1. Per machine.</summary>
    public int NestRepeats { get; set; }

    /// <summary>Parts laid from the right edge of the sheet, the offcut left at the left (2026-11-10, the
    /// user: "our laser cuts from right to left"). Per machine, like the laser it suits.</summary>
    public bool NestFromRight { get; set; }

    /// <summary>Side of the large part view in the colour picker, dragged by its corner (0 = default 340).</summary>
    public double PartPreviewSize { get; set; }

    /// <summary>Cut the last sheet's leftover off as a rectangular offcut; null = default (off).</summary>
    public bool? PreferRectangularOffcut { get; set; }

    /// <summary>Offcut direction: 0 = end of sheet, 1 = side, 2 = both (L-shaped), 3 = auto (best remnant); -1 = default (end).</summary>
    public int OffcutDirection { get; set; } = -1;

    /// <summary>Gap between the packed parts and the offcut cut line; -1 = default (the part spacing).</summary>
    public double OffcutSpacing { get; set; } = -1;

    /// <summary>Narrowest offcut strip worth cutting (drawing units); -1/0 = automatic (5% of the sheet side).
    /// Superseded by the per-axis pair below, which it seeds when they have never been set.</summary>
    public double OffcutMinWidth { get; set; } = -1;

    /// <summary>Smallest remnant worth cutting off, across and up (drawing units); -1/0 = automatic.</summary>
    public double OffcutMinX { get; set; } = -1;

    public double OffcutMinY { get; set; } = -1;

    /// <summary>Largest remnant still worth cutting off; past it the sheet is kept whole. -1/0 = no limit.</summary>
    public double OffcutMaxX { get; set; } = -1;

    public double OffcutMaxY { get; set; } = -1;

    /// <summary>How far the offcut cut runs past the sheet edge at each end; -1/0 = flush with the edge.</summary>
    public double OffcutEdgeOverlap { get; set; } = -1;

    /// <summary>The material the last job was set to, for the next new one (a <see cref="DeepNestLib.NestProject.SheetMaterials"/> key).</summary>
    public string? LastMaterial { get; set; }

    /// <summary>The thickness, in millimetres, the last job was set to; 0 when never set.</summary>
    public double LastThickness { get; set; }

    /// <summary>Where the parts library is; null for the default (Documents\SheetNest\Library). A shared or
    /// network folder makes one library for every PC that points at it.</summary>
    public string? LibraryFolder { get; set; }

    /// <summary>The library folder in use.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveLibraryFolder => string.IsNullOrWhiteSpace(this.LibraryFolder) ? DeepNestLib.IO.PartLibrary.DefaultFolder : this.LibraryFolder;

    /// <summary>
    /// Records the values owned by the running application when it closes. Called on an already-loaded
    /// session so preferences written by their own dialogs (including offcuts) survive.
    /// </summary>
    internal void CaptureApplicationClose(
      double sheetEdgeMargin,
      bool unitsMm,
      IEnumerable<SessionSheet> sheetPresets,
      bool autosaveEnabled,
      int autosaveMinutes,
      int defaultRotations,
      double commonLineGapInches,
      int commonLineMaxClusterParts = DeepNestLib.Placement.CommonLineDefaults.DefaultMaxClusterParts)
    {
      this.SheetEdgeMargin = sheetEdgeMargin;
      this.Sheets = new List<SessionSheet>();
      this.UnitsMm = unitsMm;
      this.SheetPresets = new List<SessionSheet>(sheetPresets ?? Array.Empty<SessionSheet>());
      this.AutosaveEnabled = autosaveEnabled;
      this.AutosaveMinutes = autosaveMinutes;
      this.DefaultRotations = defaultRotations;
      this.Language = DeepNestSharp.Ui.Localization.CurrentLanguage;

      // NestEffort is deliberately NOT written here. Both places that change it save it the moment it
      // is chosen, so all this did was overwrite the "never chosen" marker with whatever the running
      // app happened to hold, which on an untouched install was just the default written back.
      this.CommonLineGapInches = IsValidCommonLineGap(commonLineGapInches)
        ? commonLineGapInches
        : DeepNestLib.Placement.CommonLineDefaults.DefaultGapInches;
      this.CommonLineMaxClusterParts = DeepNestLib.Placement.CommonLineDefaults.NormalizeMaxClusterParts(
        commonLineMaxClusterParts);
    }

    private static bool IsValidCommonLineGap(double value)
      => value > DeepNestLib.Placement.CommonLineDefaults.DefaultGeometryToleranceInches
        && !double.IsNaN(value)
        && !double.IsInfinity(value);

    private static string FilePath => Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SheetNest", "session.json");

    public static SessionState? Load()
    {
      try
      {
        if (File.Exists(FilePath))
        {
          return JsonSerializer.Deserialize<SessionState>(File.ReadAllText(FilePath));
        }
      }
      catch
      {
        // A corrupt session file must never block startup — fall through to defaults.
      }

      return null;
    }

    /// <summary>
    /// Records a project in the MRU list (newest first, case-insensitive dedupe, capped at 8).
    /// Load-modify-save so it never clobbers the other session fields; best effort.
    /// </summary>
    public static void PushRecentProject(string path)
    {
      // The kept last project and the autosaves are the app’s own files, never a recent project.
      if (string.IsNullOrWhiteSpace(path) || LastProject.IsOwnFile(path))
      {
        return;
      }

      try
      {
        var session = Load() ?? new SessionState();
        session.RecentProjects.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        session.RecentProjects.Insert(0, path);
        if (session.RecentProjects.Count > 8)
        {
          session.RecentProjects.RemoveRange(8, session.RecentProjects.Count - 8);
        }

        session.Save();
      }
      catch
      {
        // MRU is a convenience — never let it break opening/saving
      }
    }

    public void Save()
    {
      try
      {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        // Any write brings the file up to date, so a one-off correction never fires twice.
        this.SettingsVersion = CurrentSettingsVersion;
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
      }
      catch
      {
        // Best effort — losing the session beats crashing on close.
      }
    }
  }

  public class SessionSheet
  {
    public int Width { get; set; }

    public int Height { get; set; }

    public int Quantity { get; set; }
  }
}

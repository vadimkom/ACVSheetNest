namespace DeepNestSharp.Ui.Views
{
  using System;
  using System.Collections.Generic;
  using System.Linq;
  using System.Threading.Tasks;
  using System.Windows;
  using System.Windows.Controls;
  using System.Windows.Input;
  using DeepNestLib.NestProject;
  using DeepNestLib.Placement;
  using DeepNestSharp.Domain;
  using DeepNestSharp.Domain.Models;
  using DeepNestSharp.Domain.ViewModels;
  using DeepNestSharp.RasterNest;
  using Localization = DeepNestSharp.Ui.Localization;

  public partial class MainWindow : Window
  {
    public enum WorkflowMode
    {
      Parts = 0,
      Sheets = 1,
      Nesting = 2,
      Layout = 3
    }

    public class NestRunHistoryItem
    {
      public int RunNumber { get; set; }

      /// <summary>The number, with a star on the best finished nest in the list.</summary>
      public string RunLabel => this.IsBest ? $"★ {this.RunNumber}" : this.RunNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);

      public bool IsBest { get; set; }

      private string timeText;

      public INestResult Result { get; set; }
      public string UtilizationText { get; set; }
      public string PlacedText { get; set; }
      public string SheetsText { get; set; }

      /// <summary>The run's time, or "saved" (in the language of the moment) for a nest opened with its project.</summary>
      public string TimeText
      {
        get => this.IsSaved ? Localization.Get("Run_Saved") : this.timeText;
        set => this.timeText = value;
      }

      /// <summary>A nest opened with its project: no time of its own.</summary>
      public bool IsSaved { get; set; }

      /// <summary>Seconds the run took; infinite for a saved nest, so it never wins on time.</summary>
      public double Seconds { get; set; } = double.PositiveInfinity;

      /// <summary>Largest clean rectangle left on any of its sheets (<see cref="RasterNest.LargestOffcut"/>); null on shaped sheets.</summary>
      public (double W, double H)? Offcut { get; set; }

      // Sort keys of the columns (the list sorts on a click on a header).
      public int Placed => this.Result?.TotalPlacedCount ?? 0;
      public int Sheets => this.Result?.UsedSheets.Count ?? 0;
      public double OffcutArea => this.Offcut is { } o ? o.W * o.H : 0;

      public string OffcutText
      {
        get
        {
          if (this.Offcut is not { } o || o.W <= 0 || o.H <= 0)
          {
            return "—";
          }

          string f = Math.Max(o.W, o.H) >= 500 ? "0" : "0.#";
          return o.W.ToString(f, System.Globalization.CultureInfo.InvariantCulture) + " × " + o.H.ToString(f, System.Globalization.CultureInfo.InvariantCulture);
        }
      }

      private string engineText = string.Empty;

      /// <summary>A Draft run: its engine reads "Draft" (Sparrow's alone; the user, 1.1.90: no mark, call the engine Draft).</summary>
      public bool IsDraft { get; set; }

      /// <summary>Rows kept without running the engine (<see cref="SparrowNestService.IsRowsOnly"/>): its engine reads "Rows".</summary>
      public bool IsRows { get; set; }

      /// <summary>The engine that laid it (Sparrow, RNest, or an engine's file name), "Draft" for a Draft, "Rows" for rows alone; empty for a saved nest.</summary>
      public string EngineText
      {
        get
        {
          string engine = this.IsRows ? Localization.Get("Run_Rows") : this.IsDraft ? Localization.Get("Run_Draft") : EngineShown(this.engineText);
          return this.Repeats is { } plan
            ? Localization.Format(plan.LessSomeParts ? "Run_RepeatsLess" : "Run_Repeats", engine, plan.Repeats, plan.ProductsPerSheet)
            : engine;
        }

        set => this.engineText = value ?? string.Empty;
      }

      /// <summary>The engine as set (no "Draft", "Rows" or repeats added), for a .dnestz.</summary>
      public string EngineRaw
      {
        get => this.engineText;
      }

      /// <summary>One sheet repeated and the rest (<see cref="SparrowNestService.RepeatedSheets"/>); null for a nest.</summary>
      internal SparrowNestService.RepeatPlan Repeats { get; set; }

      /// <summary>The engine and whether a Draft (<see cref="EngineStats.Key"/>): one row per key; empty for a saved nest.</summary>
      public string EngineKey { get; set; } = string.Empty;

      /// <summary>
      /// The first seed of the run's race (its seed offset + 1): every sheet tries seeds from it up, so the
      /// engine, the effort and this number lay the job again (2026-12-07, the user: the seeds in the list, to
      /// reproduce a bad run). Null for a saved nest and for rows laid without an engine.
      /// </summary>
      public int? FirstSeed { get; set; }

      public string SeedText => this.FirstSeed?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—";

      /// <summary>Sort key of the seed column.</summary>
      public int SeedSort => this.FirstSeed ?? -1;

      /// <summary>What the run was started with, for "Repeat with this seed": the mode (0 Nest, 1 Draft),
      /// the engine key (null Sparrow, <see cref="RNestKey"/>, or an engine's path), and the fill share when
      /// it filled an offcut.</summary>
      public int RunMode { get; set; }

      public string? RunEngine { get; set; }

      public double? FillMinShare { get; set; }
    }

    public class ReportSheetRow
    {
      public int SheetNumber { get; set; }
      public string SizeText { get; set; }
      public int RepeatCount { get; set; }
      public int PlacedCount { get; set; }
      public string UtilizationText { get; set; }
    }

    public class ReportPartRow
    {
      public int PositionNumber { get; set; }
      public System.Windows.Media.Brush ColorBrush { get; set; }
      public string Name { get; set; }
      public string SizeText { get; set; }
      public int QtyTotal { get; set; }
      public string AreaText { get; set; }
    }

    private WorkflowMode currentMode = WorkflowMode.Parts;
    private bool settingMode; // SetCurrentMode is checking the step buttons itself
    private readonly System.Collections.ObjectModel.ObservableCollection<NestRunHistoryItem> nestRuns = new();
    // Seeds per engine on this job (2026-12-03, the user: "Sparrow got worse" in 1.1.110: it had been pressed
    // 4th instead of 2nd, and one counter for all presses gave it other seeds). Each engine's first run takes
    // the same seeds whatever was run before it; pressing it again takes new ones.
    private readonly Dictionary<string, int> runSeedOffsets = new Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase);
    private int runSeedOffset;

    // "Run 2 of 4  ·  " before the nest status while a series runs; empty for a single run.
    private string nestRunLabel = string.Empty;
    private bool loadingRepeats;

    // Sheets the LAST nest deducted from the stock, by size — Clear Result gives them back.
    private Dictionary<(int W, int H), int>? lastNestConsumed;

    // Set once the window is closed, so an async op that finishes afterwards
    // doesn't touch a dead window (would throw "set Owner on a closed Window").
    private bool isClosed;
    private string updateUrl;
    private System.Windows.Threading.DispatcherTimer autosaveTimer;
    private System.Threading.CancellationTokenSource nestCts;
    private System.Diagnostics.Stopwatch nestStopwatch;   // elapsed time while a nest runs (drives the live clock)
    private System.Windows.Threading.DispatcherTimer nestTimer; // ticks the elapsed clock ~2×/s during a nest
    private bool unitsMm = true; // drawing units are millimeters (SessionState.UnitsMm); millimeters by default in Europe
    private List<(int W, int H)> userSheetPresets = new List<(int W, int H)>(); // "My sheets" (SessionState.SheetPresets)
    private bool autosaveEnabled = true;
    private int autosaveMinutes = 5;
    // Per-user defaults for the NEXT job. The process-wide config is temporarily overwritten whenever
    // a document becomes active, so it cannot also be the source of truth for session preferences.
    private double sessionCommonLineGapInches = CommonLineDefaults.DefaultGapInches;
    private int sessionCommonLineMaxClusterParts = CommonLineDefaults.DefaultMaxClusterParts;

    private bool nestFromRight; // parts laid from the right edge (SessionState.NestFromRight)
    private int nestMode; // what the Nest button runs: 0 = Nest, 1 = Draft (SessionState.NestMode)
    private DeepNestSharp.RasterNest.NestEffort nestEffort =DeepNestSharp.RasterNest.NestEffortDefaults.Default; // how hard the nester searches (SessionState)
    private bool lastRunWasDraft; // the variant being added came from the Draft button, and is labelled so
    private string lastRunEngine = string.Empty; // the engine that laid it, for the Engine column
    // What the last run was started with, kept on its row for "Repeat with this seed".
    private int lastRunMode;
    private string? lastRunEngineKey;
    private double? lastRunFillShare;
    // Set by "Repeat with this seed" for the next run only: its seed offset instead of the engine's next one.
    private int? seedOffsetOverride;
    private bool preferRectOffcut; // cut the last sheet's leftover off as a rectangular offcut (SessionState)
    private int offcutDirection; // 0 = end, 1 = side, 2 = both (SessionState.OffcutDirection)
    private double offcutSpacing = -1; // gap parts→offcut cut line; -1 = default to part spacing (SessionState)
    private double offcutMinWidth = -1; // narrowest strip worth cutting; <=0 = automatic 5% rule (SessionState)
    private double offcutMinX = -1; // the remnant size window, the remnant cutoff (SessionState)
    private double offcutMinY = -1;
    private double offcutMaxX = -1;
    private double offcutMaxY = -1;
    private double offcutEdgeOverlap = -1; // how far the cut runs past the sheet edge; <=0 = flush

    public MainWindow(IMainViewModel viewModel)
    {
      InitializeComponent();
      this.DataContext = viewModel;
      this.runsListView.ItemsSource = this.nestRuns;
      viewModel.AboutDialogService = new AboutDialogService(() => new AboutDialog());
      this.Loaded += MainWindow_Loaded;
      this.Closing += MainWindow_Closing;
      this.Closed += (s, e) =>
      {
        this.isClosed = true;
        this.NoteRunsJob();

        // An update downloaded and agreed to installs once this copy is gone (see ShowUpdateWindow).
        if (this.pendingUpdateScript != null)
        {
          try
          {
            UpdateChecker.RunInstallScript(this.pendingUpdateScript);
          }
          catch (Exception ex)
          {
            CrashReporter.Save(ex, "update-install");
          }
        }
      };
      viewModel.ActiveDocumentChanged += MainWindow_ActiveDocumentChanged;

      // Autosave (auto-save workspace): snapshot the dirty project periodically; a crash then
      // offers recovery on the next start (clean saves/closes clear the snapshot). Enable/interval
      // live in Settings > Application Settings and the session restores them on load.
      this.autosaveTimer = new System.Windows.Threading.DispatcherTimer { Interval = System.TimeSpan.FromMinutes(5) };
      this.autosaveTimer.Tick += this.OnAutosaveTick;
      this.autosaveTimer.Start();
    }

    public IMainViewModel ViewModel => (IMainViewModel)DataContext;

    // US stock sheet sizes most used in sheet-metal fabrication (mill/service-center standards).
    // The sheet STANDS: width = the short side, height = the long one, as the shop asked (2026-10-23); the
    // nester packs along whichever side is longer, and measured on the flat patterns a standing sheet nests
    // the same number of sheets as a lying one. Grouped by the SHORT side (36 / 48 / 60 / 72), then by
    // length — the menu draws a separator between groups.
    private static readonly SheetPreset[] SheetPresets =
    {
      new SheetPreset("36 × 96 in   (3 × 8 ft)", 36, 96),
      new SheetPreset("36 × 120 in   (3 × 10 ft)", 36, 120),
      new SheetPreset("48 × 96 in   (4 × 8 ft)", 48, 96),
      new SheetPreset("48 × 120 in   (4 × 10 ft)", 48, 120),
      new SheetPreset("48 × 144 in   (4 × 12 ft)", 48, 144),
      new SheetPreset("60 × 96 in   (5 × 8 ft)", 60, 96),
      new SheetPreset("60 × 120 in   (5 × 10 ft)", 60, 120),
      new SheetPreset("60 × 144 in   (5 × 12 ft)", 60, 144),
      new SheetPreset("72 × 120 in   (6 × 10 ft)", 72, 120),
      new SheetPreset("72 × 144 in   (6 × 12 ft)", 72, 144),
    };

    // The metric sizes the shop actually stocks (mm), standing like the ones above. Anything else is typed in
    // under Custom size, and can be remembered there as one of "My sheets".
    private static readonly SheetPreset[] SheetPresetsMm =
    {
      new SheetPreset("1000 × 2000 mm", 1000, 2000),
      new SheetPreset("1250 × 2500 mm", 1250, 2500),
      new SheetPreset("500 × 1250 mm", 500, 1250),
    };

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
      // Offcuts and remnants given a high priority are cut first, so they are listed first: the stock table
      // and the layouts of a nest both put them at the top.
      this.dxfViewer.SheetPriority = this.StockPriorityOf;
      ViewModel.ArchiveRuns = this.ArchiveRunRows; // a .dnestz keeps the variants list
      this.dxfViewer.VirtualSheetsFor = this.VirtualSheetsOf;
      this.nestDxfViewer.VirtualSheetsFor = this.VirtualSheetsOf;
      this.nestDxfViewer.SheetPriority = this.StockPriorityOf;

      // The strip of layouts under the layout drawing, where cut sheets are ticked off.
      this.layoutStripItems.ItemsSource = this.layoutCutItems;
      this.dxfViewer.LayoutsChanged += (_, __) => this.RefreshLayoutStrip();
      this.dxfViewer.LayoutsChanged += (_, __) => this.RefreshShortageButton();
      this.dxfViewer.SheetIndexChanged += this.OnLayoutShown;
      this.dxfViewer.PartRenameRequested += this.OnPartRenameRequested;
      this.nestDxfViewer.PartRenameRequested += this.OnPartRenameRequested;
      this.nestDxfViewer.ShowSheetNav = false; // the thumbnails below the Nesting step move between layouts
      this.RefreshLayoutStrip();

      this.nestLayoutItems.ItemsSource = this.nestLayouts;
      this.nestDxfViewer.LayoutsChanged += (_, __) => this.RefreshNestLayoutStrip();

      // A part moved to another sheet by hand can leave a sheet empty: it goes back on the rack. The other
      // view of the same nest is rebuilt so both show the sheets as they now are.
      this.dxfViewer.SheetRemoved += this.OnNestSheetRemoved;
      this.nestDxfViewer.SheetRemoved += this.OnNestSheetRemoved;
      this.dxfViewer.PartMovedBetweenSheets += (_, __) =>
      {
        if (ReferenceEquals(this.nestDxfViewer.Result, this.dxfViewer.Result)) this.nestDxfViewer.ReloadLayouts();
      };
      this.nestDxfViewer.PartMovedBetweenSheets += (_, __) =>
      {
        if (ReferenceEquals(this.nestDxfViewer.Result, this.dxfViewer.Result)) this.dxfViewer.ReloadLayouts();
      };
      this.SortSheetsByPriority();
      System.ComponentModel.DependencyPropertyDescriptor
        .FromProperty(ItemsControl.ItemsSourceProperty, typeof(ListView))
        .AddValueChanged(this.sheetsListView, (_, __) => this.SortSheetsByPriority());

      // Sensible defaults: always use all cores; drop the removed "Squeeze" arrangement.
      var cfg = ViewModel.SvgNestConfigViewModel.SvgNestConfig;
      cfg.UseParallel = true;
      if (cfg.PlacementType == PlacementTypeEnum.Squeeze)
      {
        cfg.PlacementType = PlacementTypeEnum.BoundingBox;
      }

      // CRITICAL for inch parts: the engine's curve/simplify tolerances are in the drawing's units.
      // The 0.72 default assumes the old SVG ~72-units/inch scale; on 1-unit/inch DXFs it's ~72× too
      // big, so the Douglas-Peucker pass (4×tol = 2.88") erases tabs/detail and the nest then ignores
      // real spacing/edge gaps. 0.01" keeps the geometry true so spacing and sheet margin are honoured.
      cfg.CurveTolerance = 0.01;

      // Fire-and-forget update check: lights up the status-bar link if a newer release exists.
      // Silent on every failure (offline shop PCs) and sends nothing — a single anonymous GET.
      _ = this.CheckForUpdatesOnStartupAsync();

      // Part spacing default is 10 (legacy SVG-scale units) — that's TEN INCHES between parts on inch DXFs,
      // which blows up the raster spacing-halo so large it dissolves interlockable concavities (triangles
      // Restore the previous session's sheet edge margin. Sheets are NOT restored: the app starts
      // with an empty Sheets tab because each launch is usually a different job — sheet stock
      // belongs to (and travels with) each saved .dnest project.
      var session = SessionState.Load();
      int storedSettingsVersion = session?.SettingsVersion ?? 0; // before any Save below stamps it
      this.unitsMm = session?.UnitsMm ?? true;
      Localization.CurrentLanguage = Localization.NormalizeLanguage(session?.Language);
      Localization.LanguageChanged -= this.ApplyLocalization;
      Localization.LanguageChanged += this.ApplyLocalization;

      // stop rotating) and leaves huge gaps in every nest. Replace only the EXACT legacy default with a
      // sane 0.25"; any other persisted value is a deliberate user setting and must not be clobbered.
      // A persisted 0 is ALSO normalized to 0.25" (the shop rule: spacing ≥ 2× material thickness, so
      // 0.25 covers up to 1/8" plate): a global default of "every part touches" is never what a laser
      // job wants — true common-line cutting is a deliberate per-part choice in Edit Part.
      // In millimetres the default is 4 (2026-10-23, the shop's choice for 0.5-2 mm sheet); it was 6.35, a quarter
      // inch, which on the shop's elbow sides cost a part per round offcut. A 6.35 stored by an older build was
      // that default, not a choice, and becomes 4 once; set again afterwards it stays.
      if (cfg.Spacing == 10.0 || cfg.Spacing <= 0.0)
      {
        cfg.Spacing = this.unitsMm ? 4.0 : 0.25;
      }
      else if (this.unitsMm && cfg.Spacing == 0.25)
      {
        cfg.Spacing = 4.0;
      }
      else if (this.unitsMm && cfg.Spacing == 6.35 && (session?.SettingsVersion ?? 0) < SessionState.SpacingFourMillimetresVersion)
      {
        cfg.Spacing = 4.0;
      }

      (this.sessionCommonLineGapInches, this.sessionCommonLineMaxClusterParts) =
        CommonLinePreferencesFrom(session);
      cfg.CommonLineGapInches = this.sessionCommonLineGapInches;
      cfg.CommonLineMaxClusterParts = this.sessionCommonLineMaxClusterParts;
      if (session != null)
      {
        if (session.SheetEdgeMargin >= 0)
        {
          cfg.SheetSpacing = session.SheetEdgeMargin;
        }
        else if (this.unitsMm && cfg.SheetSpacing == 0.25)
        {
          cfg.SheetSpacing = 6.35;
        }

        if (session.UnitsMm.HasValue)
        {
          this.unitsMm = session.UnitsMm.Value;
        }

        if (session.SheetPresets != null)
        {
          this.userSheetPresets = session.SheetPresets
            .Where(sp => sp.Width > 0 && sp.Height > 0)
            .Select(sp => (sp.Width, sp.Height))
            .ToList();
        }

        this.ApplyUnits();

        // Autosave settings (Settings > Advanced Settings).
        this.ApplyAutosaveSettings(
          session.AutosaveEnabled ?? true,
          session.AutosaveMinutes >= 1 && session.AutosaveMinutes <= 60 ? session.AutosaveMinutes : 5);

        // A Fast stored by a build that overwrote the "never chosen" marker on close says nothing about
        // what the operator wanted, so it is forgotten once and the current default applies. Saving here
        // is what makes it once: the write stamps the settings version, and a Fast picked deliberately
        // after this point is kept.
        if (DeepNestSharp.RasterNest.NestEffortDefaults.NeedsEffortReset(session.NestEffort, session.SettingsVersion))
        {
          session.NestEffort = DeepNestSharp.RasterNest.NestEffortDefaults.Unset;
          session.Save();
        }

        this.nestEffort = DeepNestSharp.RasterNest.NestEffortDefaults.FromPersisted(session.NestEffort);
        SparrowNestService.ConcurrencyLimit = System.Math.Clamp(session.NestConcurrency, 0, SparrowNestService.MaxConcurrencyLimit);
        if (SessionState.NeedsDefaultEngine(session.NestEngine, session.NestEngineName, storedSettingsVersion) && DefaultEngine() != null)
        {
          session.NestEngine = 2;
          session.NestEngineName = SessionState.DefaultEngineName;
          session.Save();
        }

        SparrowNestService.UseRNestEngine = session.NestEngine == 1 && RNestInstalled;
        otherEngine = session.NestEngine == 2
          ? OtherEngines().FirstOrDefault(p => string.Equals(EngineFailures.EngineName(p), session.NestEngineName, System.StringComparison.OrdinalIgnoreCase))
          : null;
        this.nestFromRight = session.NestFromRight;
        this.nestMode = session.NestMode == 1 ? 1 : 0;
        if (this.nestMode == 1)
        {
          // Draft is Sparrow's alone (2026-11-18); a Draft remembered with another engine runs on Sparrow.
          SparrowNestService.UseRNestEngine = false;
          otherEngine = null;
        }

        this.RefreshNestModeButton();
        this.loadingRepeats = true;
        this.nestRepeatsUpDown.Value = System.Math.Clamp(session.NestRepeats, 1, (int)this.nestRepeatsUpDown.Maximum);
        this.loadingRepeats = false;

        // Global default rotations, which every part follows until it is given its own. The default is 0° and
        // 90° (2026-11-16, the user: "all parts by default 0 and 90 degrees"). A 4 stored by an older build was
        // the old default written back on every OK of Advanced Settings, not a choice, and becomes 0°+90° once.
        cfg.Rotations = SessionState.JobRotations(session.DefaultRotations, storedSettingsVersion);
        if (session.DefaultRotations > 0 && session.DefaultRotations != cfg.Rotations)
        {
          // Written back at once: any later save stamps the current version, and a 1002 left in the file
          // would then read as a choice.
          session.DefaultRotations = cfg.Rotations;
          session.Save();
        }

        if (session.PreferRectangularOffcut.HasValue)
        {
          this.preferRectOffcut = session.PreferRectangularOffcut.Value;
        }

        if (session.OffcutDirection >= 0 && session.OffcutDirection <= 3)
        {
          this.offcutDirection = session.OffcutDirection;
        }

        if (session.OffcutSpacing >= 0)
        {
          this.offcutSpacing = session.OffcutSpacing;
        }

        if (session.OffcutMinWidth >= 0)
        {
          this.offcutMinWidth = session.OffcutMinWidth;
        }

        // The single minimum came first and applied to both axes. Seed the pair from it so a session that
        // already had one does not silently lose it the first time the new dialog is opened.
        this.offcutMinX = session.OffcutMinX >= 0 ? session.OffcutMinX : this.offcutMinWidth;
        this.offcutMinY = session.OffcutMinY >= 0 ? session.OffcutMinY : this.offcutMinWidth;
        this.offcutMaxX = session.OffcutMaxX;
        this.offcutMaxY = session.OffcutMaxY;
        this.offcutEdgeOverlap = session.OffcutEdgeOverlap;
      }
      else
      {
        cfg.Rotations = SessionState.JobRotations(-1, SessionState.CurrentSettingsVersion); // first run: the default
        otherEngine = DefaultEngine(); // first run: the default engine
        this.RefreshNestModeButton();
      }

      // Create the initial document only AFTER restoring the session. ProjectInfo snapshots the
      // geometry-affecting common-line gap at construction time; creating it earlier made a session
      // value such as 0.015" drive the first nest while Save/Autosave still wrote the old 0.010".
      if (ViewModel.ActiveDocument == null && ViewModel.CreateNestProjectCommand.CanExecute(null))
      {
        ViewModel.CreateNestProjectCommand.Execute(null);
      }

      // The config normalization above — and the initial WPF binding pass, which runs AFTER Loaded
      // (Xceed up-downs push their first values) — ping the project's IsDirty. A fresh EMPTY project
      // has no user work, and the title asterisk must mean "YOUR changes are unsaved", so reset the
      // flag once the binding churn settles. The content guard keeps real work (recovered projects,
      // a part added in the first second) dirty.
      this.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new System.Action(() =>
      {
        if (!this.isClosed
            && ViewModel.ActiveDocument is NestProjectViewModel fresh
            && string.IsNullOrEmpty(fresh.FilePath)
            && fresh.ProjectInfo.DetailLoadInfos.Count == 0
            && fresh.ProjectInfo.SheetLoadInfos.Count == 0)
        {
          fresh.IsDirty = false;
        }
      }));

      // Initialize workflow mode to Models/Parts and update counts
      this.SetCurrentMode(WorkflowMode.Parts);
      this.ApplyUnits();
      this.ApplyLocalization();
      this.UpdateSummaryBadges();

      // Crash recovery LAST (after the config/session churn, so the recovered doc's deliberate
      // dirty flag survives): an autosave snapshot only exists after an unclean exit.
      this.OfferAutosaveRecovery();
    }

    /// <summary>Offers to restore the autosaved project left behind by a crashed session.</summary>
    private void OfferAutosaveRecovery()
    {
      string snapshot = null;
      try
      {
        if (!Autosave.TryGetPending(out snapshot, out string originalPath, out string savedAt))
        {
          return;
        }

        string name = string.IsNullOrWhiteSpace(originalPath) ? Localization.Get("Msg_RecoverUnsaved") : System.IO.Path.GetFileName(originalPath);
        string when = string.IsNullOrWhiteSpace(savedAt) ? string.Empty : Localization.Format("Msg_RecoverWhen", savedAt);
        var answer = ViewModel.MessageService.DisplayOkCancel(
          Localization.Format("Msg_Recover", name, when),
          Localization.Get("Title_Recovery"),
          DeepNestLib.MessageBoxIcon.Information);
        if (answer == DeepNestLib.MessageBoxResult.OK && System.IO.File.Exists(snapshot))
        {
          ViewModel.OnLoadNestProject(snapshot);
          if (ViewModel.ActiveDocument is NestProjectViewModel recovered)
          {
            // Point the document back at the REAL file (empty = never saved -> Save As) and keep it
            // dirty: recovered work is unsaved work until the user saves it.
            recovered.FilePath = originalPath ?? string.Empty;
            recovered.IsDirty = true;
          }
        }

        Autosave.Remove(snapshot);
      }
      catch (Exception ex)
      {
        // Recovery is best-effort and must never block startup — but a failure is worth a local log.
        CrashReporter.Save(ex, "autosave-recovery");
        Autosave.Remove(snapshot); // a snapshot that cannot be recovered must not re-prompt forever
      }
    }

    /// <summary>Startup check: light up the status-bar link if a newer release exists; silent otherwise.</summary>
    private async Task CheckForUpdatesOnStartupAsync()
    {
      try
      {
        var result = await UpdateChecker.CheckAsync();
        if (this.isClosed || result == null || !UpdateChecker.IsNewer(result.Value.Latest, UpdateChecker.CurrentVersion))
        {
          return;
        }

        this.ShowUpdateNotice(result.Value.Latest, result.Value.Url, result.Value.MsiUrl, result.Value.PackUrl, result.Value.FilesUrl);
      }
      catch
      {
        // never disturb startup
      }
    }

    private void ShowUpdateNotice(Version latest, string url, string msiUrl, string packUrl, string filesUrl)
    {
      this.updateUrl = url;
      this.updateMsiUrl = msiUrl;
      this.updatePackUrl = packUrl;
      this.updateFilesUrl = filesUrl;
      this.updateVersion = latest;
      this.updateNotice.Text = Localization.Format("Upd_Notice", latest.ToString(3));
      this.updateNotice.Visibility = Visibility.Visible;
    }

    private string updateMsiUrl;
    private string updatePackUrl;
    private string updateFilesUrl;
    private Version updateVersion;

    /// <summary>The install script of an update the operator agreed to; it runs when this copy closes.</summary>
    private string pendingUpdateScript;

    /// <summary>
    /// A newer version: download its installer here, with a progress bar, then close, install and start
    /// again, all on one press. The release page is a button away for what is new. The download can be
    /// stopped; a failed one says why and leaves everything as it was.
    /// </summary>
    private void ShowUpdateWindow(Version latest, string pageUrl, string msiUrl, string packUrl = null, string filesUrl = null)
    {
      var current = UpdateChecker.CurrentVersion;
      var text = new TextBlock
      {
        Text = Localization.Format("Upd_Available", latest.ToString(3), current.ToString(3)),
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 440,
        Margin = new Thickness(0, 0, 0, 10),
      };
      var bar = new ProgressBar { Height = 16, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
      var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 440, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed };
      var install = new Button { Content = Localization.Get("Upd_Install"), IsDefault = true, MinWidth = 150, Margin = new Thickness(0, 0, 8, 0), IsEnabled = msiUrl != null || (packUrl != null && filesUrl != null) };
      var news = new Button { Content = Localization.Get("Upd_WhatsNew"), MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
      var later = new Button { Content = Localization.Get("Upd_Later"), IsCancel = true, MinWidth = 90 };
      var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
      buttons.Children.Add(install);
      buttons.Children.Add(news);
      buttons.Children.Add(later);
      var panel = new StackPanel { Margin = new Thickness(16) };
      panel.Children.Add(text);
      panel.Children.Add(bar);
      panel.Children.Add(status);
      panel.Children.Add(buttons);
      var window = new Window
      {
        Title = Localization.Get("Title_Updates"),
        Content = panel,
        Owner = this,
        SizeToContent = SizeToContent.WidthAndHeight,
        ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        ShowInTaskbar = false,
      };

      System.Threading.CancellationTokenSource downloading = null;
      string script = null;
      news.Click += (_, __) => UpdateChecker.OpenDownloadPage(pageUrl);
      later.Click += (_, __) => downloading?.Cancel();
      window.Closing += (_, __) => downloading?.Cancel();
      install.Click += async (_, __) =>
      {
        install.IsEnabled = false;
        bar.Visibility = Visibility.Visible;
        status.Visibility = Visibility.Visible;
        status.Text = Localization.Format("Upd_Downloading", 0);
        downloading = new System.Threading.CancellationTokenSource();
        var progress = new Progress<double>(f =>
        {
          bar.Value = f;
          status.Text = Localization.Format("Upd_Downloading", (int)Math.Round(f * 100));
        });
        try
        {
          // Only what changed (1.1.116, the user): the pack when the runtime here is the release's and this is
          // the installed copy; otherwise, or when the pack fails, the installer as before.
          string installDir = InstalledFolder();
          if (packUrl != null && filesUrl != null && installDir != null)
          {
            try
            {
              var pack = await UpdateChecker.DownloadPackAsync(packUrl, filesUrl, installDir, progress, downloading.Token);
              if (pack != null)
              {
                script = UpdateChecker.WritePackScript(pack.Value.Staging, installDir, pack.Value.Removals, Environment.ProcessId);
              }
            }
            catch (Exception ex) when (ex is not OperationCanceledException && msiUrl != null)
            {
              CrashReporter.Save(ex, "update-pack");
            }
          }

          if (script == null)
          {
            string msi = await UpdateChecker.DownloadAsync(msiUrl, progress, downloading.Token);
            script = UpdateChecker.WriteInstallScript(msi, Environment.ProcessId);
          }
          window.DialogResult = true;
        }
        catch (OperationCanceledException)
        {
          // "Later" while downloading: nothing kept, nothing installed
        }
        catch (Exception ex)
        {
          bar.Visibility = Visibility.Collapsed;
          status.Text = Localization.Format("Upd_Failed", ex.GetBaseException().Message);
          install.IsEnabled = true;
        }
      };

      if (window.ShowDialog() != true || script == null)
      {
        return;
      }

      // Closing goes through the usual "save changes?" question; if the operator keeps the program open,
      // the update waits and installs whenever it does close.
      this.pendingUpdateScript = script;
      MessageBox.Show(this, Localization.Get("Upd_WillRestart"), Localization.Get("Title_Updates"), MessageBoxButton.OK, MessageBoxImage.Information);
      this.Close();
    }

    /// <summary>This program's folder when it is the copy the installer put there (HKCU\Software\SheetNest,
    /// InstallFolder); null for a build run from elsewhere, which an update pack must never overwrite.</summary>
    private static string InstalledFolder()
    {
      try
      {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\SheetNest");
        string installed = key?.GetValue("InstallFolder") as string;
        if (string.IsNullOrWhiteSpace(installed))
        {
          return null;
        }

        string here = System.IO.Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
        return string.Equals(System.IO.Path.GetFullPath(installed).TrimEnd('\\'), here, StringComparison.OrdinalIgnoreCase) ? here : null;
      }
      catch
      {
        return null;
      }
    }
    /// <summary>Help menu: check GitHub on demand and report the outcome.</summary>
    private void OnSendFeedback(object sender, RoutedEventArgs e)
    {
      try
      {
        // Feedback lands in the project's GitHub issues — the same single inbox the crash
        // reporter uses; version and OS are pre-filled so users don't have to know them.
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
          FileName = CrashReporter.BuildFeedbackUrl(),
          UseShellExecute = true,
        });
      }
      catch
      {
        ViewModel.MessageService.DisplayMessageBox(
          Localization.Get("Msg_NoBrowserFeedback"),
          Localization.Get("Title_Feedback"),
          DeepNestLib.MessageBoxIcon.Information);
      }
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
      try
      {
        Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        var result = await UpdateChecker.CheckAsync();
        Mouse.OverrideCursor = null;
        if (this.isClosed)
        {
          return;
        }

        var current = UpdateChecker.CurrentVersion;
        if (result == null)
        {
          ViewModel.MessageService.DisplayMessageBox(
            Localization.Get("Msg_UpdateFailed"),
            Localization.Get("Title_Updates"),
            DeepNestLib.MessageBoxIcon.Information);
          return;
        }

        if (!UpdateChecker.IsNewer(result.Value.Latest, current))
        {
          ViewModel.MessageService.DisplayMessageBox(
            Localization.Format("Msg_UpToDate", current.ToString(3)),
            Localization.Get("Title_Updates"),
            DeepNestLib.MessageBoxIcon.Information);
          return;
        }

        this.ShowUpdateNotice(result.Value.Latest, result.Value.Url, result.Value.MsiUrl, result.Value.PackUrl, result.Value.FilesUrl);
        this.ShowUpdateWindow(result.Value.Latest, result.Value.Url, result.Value.MsiUrl, result.Value.PackUrl, result.Value.FilesUrl);
      }
      catch (Exception ex)
      {
        Mouse.OverrideCursor = null;
        ViewModel.MessageService.DisplayMessageBox(ex.Message, Localization.Get("Title_Updates"), DeepNestLib.MessageBoxIcon.Stop);
      }
    }

    private void OnUpdateNoticeClick(object sender, MouseButtonEventArgs e)
    {
      if (this.updateVersion != null)
      {
        this.ShowUpdateWindow(this.updateVersion, this.updateUrl, this.updateMsiUrl, this.updatePackUrl, this.updateFilesUrl);
      }
      else if (!string.IsNullOrEmpty(this.updateUrl))
      {
        UpdateChecker.OpenDownloadPage(this.updateUrl);
      }
    }

    private void Document_PropertyChangedForMru(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
      if (e.PropertyName == nameof(NestProjectViewModel.FilePath)
          && sender is NestProjectViewModel doc
          && !string.IsNullOrWhiteSpace(doc.FilePath))
      {
        SessionState.PushRecentProject(doc.FilePath);
      }

      // A save (IsDirty -> false) means there is nothing left to recover.
      if (e.PropertyName == nameof(NestProjectViewModel.IsDirty)
          && sender is NestProjectViewModel saved
          && !saved.IsDirty)
      {
        Autosave.Clear();
      }
    }

    /// <summary>Every 5 minutes: snapshot the dirty project (with its on-screen nest result) for recovery.</summary>
    private void OnAutosaveTick(object sender, System.EventArgs e)
    {
      try
      {
        if (ViewModel?.ActiveDocument is NestProjectViewModel doc && doc.IsDirty)
        {
          // Same embed Save performs, so a recovery brings the on-screen nest result back too.
          doc.ProjectInfo.LastNestResultJson =
            (ViewModel.NestMonitorViewModel.SelectedItem as NestResult)?.ToJson(false) ?? string.Empty;
          Autosave.Write(doc.TextContent, doc.FilePath);
          this.KeepLastProject(doc);
        }
      }
      catch
      {
        // autosave must never disturb the user
      }
    }

    /// <summary>Rebuilds File > Recent Projects from the session on every open (prunes dead paths).</summary>
    private void OnRecentProjectsOpened(object sender, RoutedEventArgs e)
    {
      this.recentProjectsMenu.Items.Clear();
      var recents = (SessionState.Load()?.RecentProjects ?? new List<string>())
        .Where(System.IO.File.Exists)
        .ToList();
      if (recents.Count == 0)
      {
        this.recentProjectsMenu.Items.Add(new MenuItem { Header = "(empty)", IsEnabled = false });
        return;
      }

      foreach (var path in recents)
      {
        var item = new MenuItem
        {
          Header = System.IO.Path.GetFileName(path),
          ToolTip = path,
        };
        string captured = path;
        item.Click += (_, __) => ViewModel.LoadNestProjectInteractive(captured);
        this.recentProjectsMenu.Items.Add(item);
      }
    }

    /// <summary>Applies the autosave settings to the running timer and remembers them for the session save.</summary>
    private void ApplyAutosaveSettings(bool enabled, int minutes)
    {
      this.autosaveEnabled = enabled;
      this.autosaveMinutes = minutes;
      if (this.autosaveTimer != null)
      {
        this.autosaveTimer.Interval = System.TimeSpan.FromMinutes(minutes);
        this.autosaveTimer.IsEnabled = enabled;
      }
    }

    private void OnAdvancedSettings(object sender, RoutedEventArgs e)
    {
      var cfg = ViewModel.SvgNestConfigViewModel.SvgNestConfig;
      var session = SessionState.Load() ?? new SessionState();
      double previousCommonLineGapInches = cfg.CommonLineGapInches;
      int previousCommonLineMaxClusterParts = cfg.CommonLineMaxClusterParts;
      var dialog = new AdvancedSettingsWindow(
        cfg,
        this.autosaveEnabled,
        this.autosaveMinutes,
        this.unitsMm,
        commonLineGapInches: cfg.CommonLineGapInches,
        effort: this.nestEffort,
        commonLineMaxClusterParts: cfg.CommonLineMaxClusterParts,
        concurrencyLimit: SparrowNestService.ConcurrencyLimit,
        nestFromRight: this.nestFromRight)
      {
        Owner = this,
        LibraryFolder = session.EffectiveLibraryFolder,
      };
      if (dialog.ShowDialog() != true)
      {
        return;
      }

      this.ApplyAutosaveSettings(dialog.AutosaveEnabled, dialog.AutosaveMinutes);
      cfg.CommonLineGapInches = dialog.CommonLineGapInches;
      cfg.CommonLineMaxClusterParts = dialog.CommonLineMaxClusterParts;
      // Confirming Advanced Settings is an explicit operator choice: apply it to this document and also
      // remember it for future new jobs. Merely activating/opening a document never writes these fields.
      this.sessionCommonLineGapInches = cfg.CommonLineGapInches;
      this.sessionCommonLineMaxClusterParts = cfg.CommonLineMaxClusterParts;
      if ((System.Math.Abs(previousCommonLineGapInches - cfg.CommonLineGapInches) > 1e-12
            || previousCommonLineMaxClusterParts != cfg.CommonLineMaxClusterParts)
          && ViewModel.ActiveDocument is NestProjectViewModel project)
      {
        // Unlike machine/search preferences, this value changes placed geometry and therefore belongs
        // in the .dnest. Mark the job so Save/Autosave actually writes the new value.
        project.ProjectInfo.CommonLineGapInches = cfg.CommonLineGapInches;
        project.ProjectInfo.CommonLineMaxClusterParts = cfg.CommonLineMaxClusterParts;
        project.IsDirty = true;
      }

      this.unitsMm = dialog.UnitsMm;
      this.ApplyUnits();

      // The settings-backed config values persisted in their setters; the rest goes to the session
      // immediately (load-modify-save keeps the MRU and the other session fields intact).
      session.AutosaveEnabled = this.autosaveEnabled;
      session.AutosaveMinutes = this.autosaveMinutes;
      session.DefaultRotations = cfg.Rotations;
      session.SheetEdgeMargin = System.Math.Max(0, cfg.SheetSpacing);
      session.UnitsMm = this.unitsMm;
      session.CommonLineGapInches = cfg.CommonLineGapInches;
      session.CommonLineMaxClusterParts = cfg.CommonLineMaxClusterParts;
      this.nestEffort = dialog.Effort;
      session.NestEffort = (int)this.nestEffort;
      SparrowNestService.ConcurrencyLimit = dialog.ConcurrencyLimit;
      session.NestConcurrency = dialog.ConcurrencyLimit;
      this.nestFromRight = dialog.NestFromRight;
      session.NestFromRight = this.nestFromRight;
      string library = dialog.LibraryFolder;
      session.LibraryFolder = string.IsNullOrWhiteSpace(library) || string.Equals(library, DeepNestLib.IO.PartLibrary.DefaultFolder, StringComparison.OrdinalIgnoreCase) ? null : library;
      session.Save();
    }

    private void OnOffcutSettings(object sender, RoutedEventArgs e)
    {
      var (limits, spacing, edgeOverlap) = this.EffectiveOffcutLimits();
      var dialog = new OffcutSettingsWindow(this.preferRectOffcut, this.offcutDirection, spacing, limits, edgeOverlap, this.unitsMm) { Owner = this };
      if (dialog.ShowDialog() != true)
      {
        return;
      }

      this.preferRectOffcut = dialog.OffcutEnabled;
      this.offcutDirection = dialog.Direction;
      this.offcutSpacing = dialog.Spacing;
      this.offcutMinX = dialog.Limits.MinX;
      this.offcutMinY = dialog.Limits.MinY;
      this.offcutMaxX = dialog.Limits.MaxX;
      this.offcutMaxY = dialog.Limits.MaxY;
      this.offcutEdgeOverlap = dialog.EdgeOverlap;

      var session = SessionState.Load() ?? new SessionState();
      session.PreferRectangularOffcut = this.preferRectOffcut;
      session.OffcutDirection = this.offcutDirection;
      session.OffcutSpacing = this.offcutSpacing;
      session.OffcutMinX = this.offcutMinX;
      session.OffcutMinY = this.offcutMinY;
      session.OffcutMaxX = this.offcutMaxX;
      session.OffcutMaxY = this.offcutMaxY;
      session.OffcutEdgeOverlap = this.offcutEdgeOverlap;
      session.Save();

      // Reflect the new settings on the on-screen result immediately (overlay only — the packing
      // itself only changes on the next NEST).
      if (this.dxfViewer != null)
      {
        this.dxfViewer.OffcutOptions = this.CurrentOffcutOptions();
        this.dxfViewer.RefreshRender();
      }
    }

    private bool showingMaterial; // the combos are being filled from the project, not changed by the operator

    /// <summary>The material names (translated) and the usual gauges, then the job's own choice on top.</summary>
    private void FillMaterialChoices()
    {
      if (this.materialCombo == null)
      {
        return;
      }

      this.showingMaterial = true;
      this.materialCombo.Items.Clear();
      this.materialCombo.Items.Add(new ComboBoxItem { Content = Localization.Get("Mat_None"), Tag = string.Empty });
      foreach (var m in DeepNestLib.NestProject.SheetMaterials.All)
      {
        this.materialCombo.Items.Add(new ComboBoxItem { Content = Localization.Get("Mat_" + m.Key), Tag = m.Key });
      }

      this.thicknessCombo.Items.Clear();
      foreach (double t in DeepNestLib.NestProject.SheetMaterials.StandardThicknesses)
      {
        this.thicknessCombo.Items.Add(t.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture));
      }

      this.thicknessUnitsLabel.Text = Localization.Get("Unit_Mm");
      this.showingMaterial = false;
      this.ShowProjectMaterial();
    }

    private void ShowProjectMaterial()
    {
      this.ShowPictureCount(); // the job's other own setting shown in the window
      if (this.materialCombo == null || ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return;
      }

      this.showingMaterial = true;
      string key = doc.ProjectInfo.Material ?? string.Empty;
      this.materialCombo.SelectedItem = this.materialCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals((string)i.Tag, key, StringComparison.OrdinalIgnoreCase))
        ?? (this.materialCombo.Items.Count > 0 ? this.materialCombo.Items[0] : null);
      this.thicknessCombo.Text = doc.ProjectInfo.Thickness > 0
        ? doc.ProjectInfo.Thickness.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture)
        : string.Empty;
      this.showingMaterial = false;
    }

    private void OnMaterialChanged(object sender, SelectionChangedEventArgs e)
    {
      if (this.showingMaterial || ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return;
      }

      string key = (this.materialCombo.SelectedItem as ComboBoxItem)?.Tag as string;
      key = string.IsNullOrEmpty(key) ? null : key;
      if (doc.ProjectInfo.Material != key)
      {
        doc.ProjectInfo.Material = key;
        doc.IsDirty = true;
        this.RememberMaterial(doc);
      }
    }

    private void OnThicknessChosen(object sender, SelectionChangedEventArgs e)
    {
      if (!this.showingMaterial && this.thicknessCombo.SelectedItem is string text)
      {
        this.ApplyThickness(text);
      }
    }

    private void OnThicknessTyped(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) => this.ApplyThickness(this.thicknessCombo.Text);

    private void OnThicknessKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
      if (e.Key == System.Windows.Input.Key.Enter)
      {
        this.ApplyThickness(this.thicknessCombo.Text);
      }
    }

    /// <summary>A gauge from the list or typed, with a point or a comma; anything that is not a sensible
    /// thickness puts the job's own value back.</summary>
    private void ApplyThickness(string text)
    {
      if (this.showingMaterial || ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return;
      }

      text = (text ?? string.Empty).Trim().Replace(',', '.');
      double thickness = 0;
      if (text.Length > 0
          && !(double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out thickness)
               && thickness > 0 && thickness <= 100))
      {
        this.ShowProjectMaterial();
        return;
      }

      if (Math.Abs(doc.ProjectInfo.Thickness - thickness) > 1e-9)
      {
        doc.ProjectInfo.Thickness = thickness;
        doc.IsDirty = true;
        this.RememberMaterial(doc);
      }
    }

    /// <summary>The next new job starts from this one's material and gauge.</summary>
    private void RememberMaterial(NestProjectViewModel doc)
    {
      var session = SessionState.Load() ?? new SessionState();
      session.LastMaterial = doc.ProjectInfo.Material;
      session.LastThickness = doc.ProjectInfo.Thickness;
      session.Save();
    }

    /// <summary>Virtual nests already made, one per result, so the window opens at once and the report can say what to buy.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<INestResult, INestResult> virtualNests = new();

    /// <summary>The standard sheet the parts left over are laid on: 1250 × 2500 mm (48 × 96 in), standing.</summary>
    private (int W, int H) VirtualSheetSize => this.unitsMm ? (1250, 2500) : (48, 96);

    /// <summary>
    /// What a result left uncut, as the engine takes it: every counted population less the copies the result
    /// placed (matched by drawing and hand, in row order). Rows that fill the sheets are never owed.
    /// </summary>
    private List<RasterPartInfo> LeftOver(IProjectInfo project, INestResult result)
      => LeftOverJob.Owed(this.Populations(project), result);

    /// <summary>
    /// The parts a result left uncut, laid on as many virtual standard sheets as they take (a quick Draft nest):
    /// what the stock ran short of. Null when nothing is owed. Kept per result.
    /// </summary>
    private async Task<INestResult> VirtualNestFor(INestResult result)
    {
      if (result == null || (result.UnplacedParts?.Count ?? 0) == 0)
      {
        return null;
      }

      if (this.virtualNests.TryGetValue(result, out var known))
      {
        return known;
      }

      var project = (ViewModel.ActiveDocument as NestProjectViewModel)?.ProjectInfo;
      string exe = ResolveSparrowExe();
      if (project == null || exe == null)
      {
        return null;
      }

      var left = this.LeftOver(project, result);
      if (left.Count == 0)
      {
        return null;
      }

      var cfg = ViewModel.SvgNestConfigViewModel.SvgNestConfig;
      double unitScale = this.unitsMm ? CommonLineDefaults.InchesToMillimeters : 1.0;
      var (w, h) = this.VirtualSheetSize;
      var nest = await Task.Run(() => SparrowNestService.Nest(
        left,
        new[] { (w, h, 1, true, 5) },
        cfg.Rotations,
        cfg.Spacing,
        cfg.SheetSpacing,
        5,
        exe,
        out _,
        effort: NestEffort.Draft,
        geometryTolerance: CommonLineDefaults.DefaultGeometryToleranceInches * unitScale,
        commonLineGap: cfg.CommonLineGapInches * unitScale,
        commonLineMaxClusterParts: cfg.CommonLineMaxClusterParts,
        fromRight: this.nestFromRight));
      if (nest == null || nest.UsedSheets.Count == 0)
      {
        return null;
      }

      this.virtualNests.AddOrUpdate(result, nest);
      return nest;
    }

    /// <summary>What the report says to buy for the layout on screen, once its virtual nest is known.</summary>
    private Reports.ReportShortage CurrentShortage()
    {
      var result = this.dxfViewer?.Result;
      if (result == null || !this.virtualNests.TryGetValue(result, out var nest))
      {
        return null;
      }

      var (w, h) = this.VirtualSheetSize;
      return new Reports.ReportShortage(nest.UsedSheets.Count, w, h);
    }

    /// <summary>The "not enough material" button shows while the layout on screen left parts uncut.</summary>
    private void RefreshShortageButton()
    {
      if (this.btnVirtualSheets != null)
      {
        this.btnVirtualSheets.Visibility = (this.dxfViewer?.Result?.UnplacedParts?.Count ?? 0) > 0 ? Visibility.Visible : Visibility.Collapsed;
      }
    }

    /// <summary>Results whose virtual sheets are being made, so a layout rebuilt meanwhile does not start another.</summary>
    private readonly HashSet<INestResult> virtualPending = new HashSet<INestResult>(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// What the viewers append to the strip of layouts: the virtual sheets of the result on screen. Made in the
    /// background the first time a result that left parts over is shown; the viewers are rebuilt when they are.
    /// </summary>
    private INestResult VirtualSheetsOf(INestResult result)
    {
      if (result == null || (result.UnplacedParts?.Count ?? 0) == 0)
      {
        return null;
      }

      if (this.virtualNests.TryGetValue(result, out var known))
      {
        return known;
      }

      if (this.virtualPending.Add(result))
      {
        this.Dispatcher.BeginInvoke(new Action(async () =>
        {
          try
          {
            if (await this.VirtualNestFor(result) != null)
            {
              this.ShowVirtualSheets(result);
            }
          }
          catch (Exception)
          {
            // A shortfall that cannot be laid out is only not shown; the nest itself stands.
          }
          finally
          {
            this.virtualPending.Remove(result);
          }
        }));
      }

      return null;
    }

    /// <summary>Rebuilds the viewers still showing <paramref name="result"/>, now that its virtual sheets exist.</summary>
    private void ShowVirtualSheets(INestResult result)
    {
      foreach (var viewer in new[] { this.dxfViewer, this.nestDxfViewer })
      {
        if (viewer != null && ReferenceEquals(viewer.Result, result))
        {
          viewer.ReloadLayouts();
        }
      }

      this.RefreshShortageButton();
    }

    private async void OnSaveLeftOver(object sender, RoutedEventArgs e)
    {
      var result = this.dxfViewer?.Result;
      var project = (ViewModel.ActiveDocument as NestProjectViewModel)?.ProjectInfo;
      if (result == null || project == null)
      {
        return;
      }

      INestResult nest;
      var cursor = this.Cursor;
      this.Cursor = System.Windows.Input.Cursors.Wait;
      try
      {
        nest = await this.VirtualNestFor(result);
      }
      finally
      {
        this.Cursor = cursor;
      }

      if (nest == null)
      {
        ViewModel.MessageService.DisplayMessageBox(Localization.Get("Msg_NoVirtualSheets"), Localization.Get("Title_VirtualSheets"), DeepNestLib.MessageBoxIcon.Information);
        return;
      }

      this.ShowVirtualSheets(result);
      this.SaveForLater(project, result, nest);
    }


    /// <summary>
    /// Writes the parts a result left uncut as a job of their own: the same project with each row's quantity
    /// cut down to what is still owed (spares included, mirrored copies apart), the rows owed nothing and the
    /// rows that fill the sheets left out, and the virtual sheets as its stock. No nest is kept with it.
    /// </summary>
    private void SaveForLater(IProjectInfo project, INestResult result, INestResult nest)
    {
      string current = ViewModel.ActiveDocument?.FilePath;
      string folder = string.IsNullOrEmpty(current) ? null : System.IO.Path.GetDirectoryName(current);
      string name = (string.IsNullOrEmpty(current) ? "job" : System.IO.Path.GetFileNameWithoutExtension(current)) + Localization.Get("Virtual_FileSuffix") + ".dnest";
      var dialog = new Microsoft.Win32.SaveFileDialog
      {
        Filter = DeepNestLib.NestProject.ProjectInfo.FileDialogFilter,
        FileName = name,
        InitialDirectory = DeepNestSharp.Ui.Services.FileIoService.UsableFolder(folder),
      };
      if (!DeepNestSharp.Ui.Services.FileIoService.Show(dialog))
      {
        return;
      }

      try
      {
        var (w, h) = this.VirtualSheetSize;
        string json = LeftOverJob.ProjectJson(project.ToJson(), this.LeftOver(project, result), nest.UsedSheets.Count, w, h);
        System.IO.File.WriteAllText(dialog.FileName, json);
        ViewModel.MessageService.DisplayMessageBox(Localization.Format("Msg_SavedForLater", dialog.FileName), Localization.Get("Title_VirtualSheets"), DeepNestLib.MessageBoxIcon.Information);
      }
      catch (Exception ex)
      {
        ViewModel.MessageService.DisplayMessageBox(ex.GetBaseException().Message, Localization.Get("Title_VirtualSheets"), DeepNestLib.MessageBoxIcon.Warning);
      }
    }

    /// <summary>The job's material for the report: its name, gauge and density, or null when none is chosen.</summary>
    private Reports.ReportMaterial CurrentReportMaterial()
    {
      if (ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return null;
      }

      var material = DeepNestLib.NestProject.SheetMaterials.Find(doc.ProjectInfo.Material);
      return material == null ? null : new Reports.ReportMaterial(Localization.Get("Mat_" + material.Key), doc.ProjectInfo.Thickness, material.Density);
    }

    /// <summary>The priority of the stock a nested sheet came from (1 highest, 5 normal), by its size.</summary>
    private int StockPriorityOf(ISheetPlacement sheet)
    {
      if (sheet?.Sheet == null || ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return 5;
      }

      int w = (int)Math.Round(sheet.Sheet.WidthCalculated);
      int h = (int)Math.Round(sheet.Sheet.HeightCalculated);
      var rows = doc.ProjectInfo.SheetLoadInfos
        .Where(s => (s.Width == w && s.Height == h) || (s.Width == h && s.Height == w))
        .ToList();
      return rows.Count == 0 ? 5 : rows.Min(s => s.Priority);
    }

    /// <summary>Lists the stock by priority, keeping the order sheets were added in among equals, and
    /// moves a row as soon as its priority is changed.</summary>
    private void SortSheetsByPriority()
    {
      if (System.Windows.Data.CollectionViewSource.GetDefaultView(this.sheetsListView.ItemsSource) is not System.Windows.Data.ListCollectionView view)
      {
        return;
      }

      view.CustomSort = new PriorityComparer(this.sheetsListView.ItemsSource as System.Collections.IList);
      view.IsLiveSorting = true;
      if (!view.LiveSortingProperties.Contains(nameof(ISheetLoadInfo.Priority)))
      {
        view.LiveSortingProperties.Add(nameof(ISheetLoadInfo.Priority));
      }
    }

    private sealed class PriorityComparer : System.Collections.IComparer
    {
      private readonly System.Collections.IList source;

      public PriorityComparer(System.Collections.IList source) => this.source = source;

      public int Compare(object a, object b)
      {
        int pa = (a as ISheetLoadInfo)?.Priority ?? 5;
        int pb = (b as ISheetLoadInfo)?.Priority ?? 5;
        return pa != pb ? pa.CompareTo(pb) : (this.source?.IndexOf(a) ?? 0).CompareTo(this.source?.IndexOf(b) ?? 0);
      }
    }

    /// <summary>Discards the displayed nest result and returns the sheets it consumed to the stock.</summary>
    private void ClearNestResult()
    {
      bool hadResult = ViewModel.NestMonitorViewModel.SelectedItem != null || !ViewModel.NestMonitorViewModel.TopNestResults.IsEmpty;
      ViewModel.NestMonitorViewModel.Reset();

      // The project no longer carries this result (a save from here on writes it without one, and
      // the session's close-time stock logic must treat any FRESH nest after this as unsaved).
      if (ViewModel.ActiveDocument is NestProjectViewModel clearedDoc)
      {
        clearedDoc.ProjectInfo.LastNestResultJson = string.Empty;
      }

      this.UpdateNestedInfo(null);

      // A nest no longer takes its sheets off the quantities, so dropping it gives nothing back: the record of
      // what it used goes, and the "used" badges read 0 again.
      lastNestConsumed = null;
      this.sheetsListView?.Items.Refresh();
    }

    /// <summary>
    /// A project became active (opened or created): restore the nest result saved inside it, or
    /// clear the previous project's result — the on-screen nest always belongs to the active project.
    /// </summary>
    private void MainWindow_ActiveDocumentChanged(object sender, System.EventArgs e)
    {
      if (!(ViewModel.ActiveDocument is NestProjectViewModel doc))
      {
        return;
      }

      // The job being replaced is kept as the last project, whatever was answered about saving it.
      if (this.historyDoc != null && !ReferenceEquals(this.historyDoc, doc))
      {
        this.KeepLastProject(this.historyDoc);
      }

      this.StartHistory(doc);
      this.NoteRunsJob();
      this.nestRuns.Clear();
      this.runSeedOffsets.Clear();
      this.UpdateSummaryBadges();

      if (IsFreshUnsavedProject(doc))
      {
        ApplyCommonLinePreferencesToNewProject(
          doc.ProjectInfo,
          this.sessionCommonLineGapInches,
          this.sessionCommonLineMaxClusterParts);

        // A new job starts in the material and gauge the last one was set to; the shop cuts runs of the same.
        var last = SessionState.Load();
        if (string.IsNullOrEmpty(doc.ProjectInfo.Material) && last != null)
        {
          doc.ProjectInfo.Material = last.LastMaterial;
          doc.ProjectInfo.Thickness = last.LastThickness;
        }

        // A new job starts where a job starts: with its parts, whichever step the last one ended on.
        if (this.IsLoaded)
        {
          this.SetCurrentMode(WorkflowMode.Parts);
        }
      }

      this.ShowProjectMaterial();

      // ProjectInfo keeps this geometry-affecting value per document while the runtime config is shared.
      // Reapply the active tab's snapshot before nesting/export/UI consumers can observe another tab's gap.
      ViewModel.SvgNestConfigViewModel.SvgNestConfig.CommonLineGapInches =
        doc.ProjectInfo.CommonLineGapInches;
      ViewModel.SvgNestConfigViewModel.SvgNestConfig.CommonLineMaxClusterParts =
        doc.ProjectInfo.CommonLineMaxClusterParts;
      this.ApplyUnits();

      // Recent Projects: record opened files now, and saved-for-the-first-time files when their
      // FilePath appears (Save As raises PropertyChanged). Subscription is made idempotent.
      if (!string.IsNullOrWhiteSpace(doc.FilePath))
      {
        SessionState.PushRecentProject(doc.FilePath);
      }

      doc.PropertyChanged -= this.Document_PropertyChangedForMru;
      doc.PropertyChanged += this.Document_PropertyChangedForMru;

      var monitor = ViewModel.NestMonitorViewModel;
      string json = doc.ProjectInfo.LastNestResultJson;
      if (string.IsNullOrWhiteSpace(json))
      {
        doc.ProjectInfo.SheetsKeptWhole = true; // no result, nothing was taken off

        monitor.Reset();
        lastNestConsumed = null;
        if (this.nestDxfViewer != null) this.nestDxfViewer.Result = null;
        this.UpdateNestedInfo(null);
        this.RestoreArchivedRuns(doc, null);
        return;
      }

      try
      {
        var result = NestResult.FromJson(json);
        if (result == null || result.UsedSheets.Count == 0)
        {
          monitor.Reset();
          lastNestConsumed = null;
          if (this.nestDxfViewer != null) this.nestDxfViewer.Result = null;
          this.UpdateNestedInfo(null);
          return;
        }

        // Same clearance setup the nest itself hands the viewer, so manual editing of the restored
        // result enforces the same rules.
        if (this.dxfViewer != null)
        {
          this.dxfViewer.DefaultPartSpacing = System.Math.Max(0, ViewModel.SvgNestConfigViewModel.SvgNestConfig.Spacing);
          this.dxfViewer.SheetEdgeMargin = System.Math.Max(0, ViewModel.SvgNestConfigViewModel.SvgNestConfig.SheetSpacing);
          this.dxfViewer.PartSpacings = doc.ProjectInfo.DetailLoadInfos
            .Where(o => !string.IsNullOrWhiteSpace(o.Path))
            .GroupBy(o => o.Path, System.StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
              g => g.Key,
              g => g.Min(o => o.Spacing >= 0 ? o.Spacing : System.Math.Max(0, ViewModel.SvgNestConfigViewModel.SvgNestConfig.Spacing)),
              System.StringComparer.OrdinalIgnoreCase);
        }

        this.ApplyPartColours(doc.ProjectInfo.DetailLoadInfos);

        monitor.TopNestResults.SetSingleResult(result);
        monitor.SelectedItem = result;

        if (this.nestDxfViewer != null)
        {
          this.nestDxfViewer.DefaultPartSpacing = this.dxfViewer?.DefaultPartSpacing ?? 0;
          this.nestDxfViewer.SheetEdgeMargin = this.dxfViewer?.SheetEdgeMargin ?? 0;
          this.nestDxfViewer.PartSpacings = this.dxfViewer?.PartSpacings;
          this.nestDxfViewer.Result = result;
        }

        var runItem = new NestRunHistoryItem
        {
          RunNumber = 1,
          Result = result,
          UtilizationText = FormattableString.Invariant($"{result.MaterialUtilization * 100:0.#}%"),
          PlacedText = FormattableString.Invariant($"{result.TotalPlacedCount} / {result.TotalPartsCount}"),
          SheetsText = FormattableString.Invariant($"{result.UsedSheets.Count}"),
          IsSaved = true,
          Offcut = RasterNest.LargestOffcut.Of(result, this.dxfViewer?.DefaultPartSpacing ?? 0),
        };
        this.nestRuns.Add(runItem);
        this.runsListView.SelectedItem = runItem;
        this.RestoreArchivedRuns(doc, runItem);

        // The project file stores the stock AS DEDUCTED by this nest, so Clear Result must be able
        // to give those sheets back — rebuild the consumed-by-size record from the result itself.
        var restoredConsumed = new Dictionary<(int W, int H), int>();
        foreach (var sp in result.UsedSheets)
        {
          var key = ((int)System.Math.Round(sp.Sheet.WidthCalculated), (int)System.Math.Round(sp.Sheet.HeightCalculated));
          restoredConsumed[key] = restoredConsumed.TryGetValue(key, out int n) ? n + 1 : 1;
        }

        // Saved by 1.1.50 or older, the quantities have this nest's sheets taken off: put them back once, so
        // the Sheets step shows the stock as entered, as it does now everywhere.
        if (!doc.ProjectInfo.SheetsKeptWhole)
        {
          ReturnStock(doc.ProjectInfo.SheetLoadInfos, restoredConsumed);
          doc.ProjectInfo.SheetsKeptWhole = true;
          this.sheetsListView?.Items.Refresh();
        }

        lastNestConsumed = restoredConsumed;
        this.UpdateNestedInfo(result);
      }
      catch (System.Exception)
      {
        // A corrupt/incompatible embedded result must never block opening the project itself.
        monitor.Reset();
        lastNestConsumed = null;
        if (this.nestDxfViewer != null) this.nestDxfViewer.Result = null;
        this.UpdateNestedInfo(null);
      }
      finally
      {
        this.UpdateSummaryBadges();
      }
    }

    /// <summary>
    /// Feeds the per-row "Available X/Y" badges in the Parts and Sheets panels: sets each row's
    /// NestedCount (sheets consumed / parts placed by the on-screen result; 0 = no result) and the
    /// wrappers render availability from it. The badges are ALWAYS visible — with no result every
    /// row simply reads N/N.
    /// </summary>
    private void UpdateNestedInfo(INestResult result)
    {
      if (!(ViewModel.ActiveDocument is NestProjectViewModel doc))
      {
        return;
      }

      var sheetRows = doc.ProjectInfo.SheetLoadInfos.OfType<ObservableSheetLoadInfo>().ToList();
      var partRows = doc.ProjectInfo.DetailLoadInfos.OfType<ObservableDetailLoadInfo>().ToList();

      if (result == null)
      {
        sheetRows.ForEach(s => s.NestedCount = 0);
        partRows.ForEach(p => p.NestedCount = 0);
        return;
      }

      // Sheets: sheets of this size the nest consumed (recorded at deduction time); the wrapper
      // renders availability as Quantity / (Quantity + NestedCount).
      foreach (var s in sheetRows)
      {
        int used = 0;
        if (lastNestConsumed != null)
        {
          lastNestConsumed.TryGetValue((s.Width, s.Height), out used);
        }

        s.NestedCount = used;
      }

      // Parts: placements carry the name the parser stored (full path for DXF, file name for SVG).
      // Hand each name's count out to matching rows in listed order, capped at each row's own
      // demand — the same matching the mixed-stock consumption uses, so a DXF listed twice (e.g.
      // once common-line, once spaced) splits sensibly instead of double-counting.
      static string SafeFileName(string path)
      {
        try
        {
          return System.IO.Path.GetFileName(path);
        }
        catch (System.ArgumentException)
        {
          return path;
        }
      }

      var assigned = new Dictionary<ObservableDetailLoadInfo, int>();
      partRows.ForEach(p => assigned[p] = 0);
      var placedByName = result.UsedSheets
        .SelectMany(sp => sp.PartPlacements)
        .GroupBy(p => p.Part.Name ?? string.Empty, System.StringComparer.OrdinalIgnoreCase);
      foreach (var group in placedByName)
      {
        int left = group.Count();
        foreach (int pass in new[] { 0, 1 })
        {
          foreach (var row in partRows)
          {
            if (left == 0)
            {
              break;
            }

            bool exact = string.Equals(row.Path, group.Key, System.StringComparison.OrdinalIgnoreCase);
            bool match = pass == 0 ? exact : !exact && string.Equals(SafeFileName(row.Path), group.Key, System.StringComparison.OrdinalIgnoreCase);
            if (!match)
            {
              continue;
            }

            int take = System.Math.Min(System.Math.Max(0, row.Quantity + row.Extra + row.MirrorQuantity - assigned[row]), left);
            assigned[row] += take;
            left -= take;
          }

          if (left == 0)
          {
            break;
          }
        }
      }

      partRows.ForEach(p => p.NestedCount = assigned[p]);
    }

    private void MainWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
      // Closing with a nest result on screen: offer to save the project first. Yes runs the same
      // Save as the File menu (Save As dialog when the project has no file yet — declining THAT
      // dialog aborts the close so no work is silently lost); No closes without saving; Cancel stays.
      if (ViewModel.NestMonitorViewModel.SelectedItem != null && ViewModel.ActiveDocument != null)
      {
        var answer = MessageBox.Show(
          this,
          Localization.Get("Msg_SaveBeforeClosing"),
          "SheetNest",
          MessageBoxButton.YesNoCancel,
          MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel)
        {
          e.Cancel = true;
          return;
        }

        if (answer == MessageBoxResult.Yes)
        {
          // Always via the Save As dialog (pre-filled with the project's own name/folder for saved
          // projects — plain Enter overwrites, typing renames). Cancelling the dialog aborts the
          // close so no work is silently lost.
          if (!ViewModel.Save(ViewModel.ActiveDocument, true))
          {
            e.Cancel = true;
            return;
          }
        }
      }

      // A close that reaches this point is CLEAN (saved, discarded by choice, or nothing dirty) —
      // the autosave snapshot must not trigger a bogus recovery prompt on the next start.
      this.KeepLastProject(ViewModel.ActiveDocument as NestProjectViewModel);
      Autosave.Clear();

      // Sheet stock is deliberately NOT part of the session anymore — the app starts empty and each
      // saved .dnest project carries its own stock. Update the existing session instead of replacing it:
      // replacing it used to erase every preference not named here, including NestEffort.
      var session = SessionState.Load() ?? new SessionState();
      session.CaptureApplicationClose(
        System.Math.Max(0, ViewModel.SvgNestConfigViewModel.SvgNestConfig.SheetSpacing),
        this.unitsMm,
        this.userSheetPresets.Select(p => new SessionSheet { Width = p.W, Height = p.H }),
        this.autosaveEnabled,
        this.autosaveMinutes,
        ViewModel.SvgNestConfigViewModel.SvgNestConfig.Rotations,
        this.sessionCommonLineGapInches,
        this.sessionCommonLineMaxClusterParts);
      session.Save();
    }

    internal static (double GapInches, int MaxClusterParts) CommonLinePreferencesFrom(SessionState? session)
      => session == null
        ? (CommonLineDefaults.DefaultGapInches, CommonLineDefaults.DefaultMaxClusterParts)
        : (session.EffectiveCommonLineGapInches, session.EffectiveCommonLineMaxClusterParts);

    internal static void ApplyCommonLinePreferencesToNewProject(
      IProjectInfo project,
      double gapInches,
      int maxClusterParts)
    {
      if (project == null)
      {
        return;
      }

      // ProjectInfo owns normalization, keeping this handoff identical to deserialization and the dialog.
      project.CommonLineGapInches = gapInches;
      project.CommonLineMaxClusterParts = maxClusterParts;
    }

    private static bool IsFreshUnsavedProject(NestProjectViewModel document)
      => document != null
        && string.IsNullOrWhiteSpace(document.FilePath)
        && document.ProjectInfo.DetailLoadInfos.Count == 0
        && document.ProjectInfo.SheetLoadInfos.Count == 0
        && string.IsNullOrWhiteSpace(document.ProjectInfo.LastNestResultJson);

    /// <summary>Reflects the drawing units (in/mm) in every unit-labelled UI element.</summary>
    private void ApplyUnits()
    {
      string u = this.unitsMm ? Localization.Get("Unit_Mm") : Localization.Get("Unit_In");
      if (this.marginUnitsLabel != null)
      {
        this.marginUnitsLabel.Text = u;
      }

      if (this.sheetEdgeMarginBox != null)
      {
        this.sheetEdgeMarginBox.Increment = this.unitsMm ? 0.5 : 0.05;
        this.sheetEdgeMarginBox.FormatString = this.unitsMm ? "0.##" : "0.###";
      }

      if (this.colHeaderDimensions != null)
      {
        this.colHeaderDimensions.Header = $"{Localization.Get("Col_Dimensions")}, {u}";
      }

      if (this.colHeaderSheetDimensions != null)
      {
        this.colHeaderSheetDimensions.Header = $"{Localization.Get("Col_SheetSize")}, {u}";
      }

      if (this.dxfViewer != null)
      {
        this.dxfViewer.UnitsMm = this.unitsMm;
        this.dxfViewer.CommonLineGap = ViewModel.SvgNestConfigViewModel.SvgNestConfig.CommonLineGapInches
          * (this.unitsMm ? CommonLineDefaults.InchesToMillimeters : 1.0);
      }

      if (this.nestDxfViewer != null)
      {
        this.nestDxfViewer.UnitsMm = this.unitsMm;
        this.nestDxfViewer.CommonLineGap = ViewModel.SvgNestConfigViewModel.SvgNestConfig.CommonLineGapInches
          * (this.unitsMm ? CommonLineDefaults.InchesToMillimeters : 1.0);
      }

      if (this.reportPreviewGrid?.Visibility == Visibility.Visible)
      {
        this.UpdateReportPreview();
      }
    }

    /// <summary>Applies current localization (ru/bg/en) to all UI texts in the window.</summary>
    private void ApplyLocalization()
    {
      this.FillMaterialChoices();
      this.RefreshNestModeButton();
      if (ViewModel?.ActiveDocument is NestProjectViewModel openJob)
      {
        foreach (var part in openJob.ProjectInfo.DetailLoadInfos.OfType<ObservableDetailLoadInfo>())
        {
          part.RefreshTexts();
        }
      }

      // Menu items
      if (this.menuFile != null) this.menuFile.Header = Localization.Get("Menu_File");
      if (this.menuNewProject != null) this.menuNewProject.Header = Localization.Get("Menu_NewProject");
      if (this.menuOpenProject != null) this.menuOpenProject.Header = Localization.Get("Menu_OpenProject");
      if (this.recentProjectsMenu != null) this.recentProjectsMenu.Header = Localization.Get("Menu_RecentProjects");
      if (this.recentEmptyItem != null) this.recentEmptyItem.Header = Localization.Get("Menu_RecentEmpty");
      if (this.menuSave != null) this.menuSave.Header = Localization.Get("Menu_Save");
      if (this.menuSaveAs != null) this.menuSaveAs.Header = Localization.Get("Menu_SaveAs");
      if (this.menuSaveWithDrawings != null) this.menuSaveWithDrawings.Header = Localization.Get("Menu_SaveWithDrawings");
      if (this.menuRevert != null) this.menuRevert.Header = Localization.Get("Menu_Revert");
      if (this.menuUndo != null) this.menuUndo.Header = Localization.Get("Menu_Undo");
      if (this.menuOpenLast != null) this.menuOpenLast.Header = Localization.Get("Menu_OpenLast");
      if (this.menuExit != null) this.menuExit.Header = Localization.Get("Menu_Exit");
      if (this.menuSettings != null) this.menuSettings.Header = Localization.Get("Menu_Settings");
      if (this.menuOffcut != null) this.menuOffcut.Header = Localization.Get("Menu_Offcut");
      if (this.menuAdvancedSettings != null) this.menuAdvancedSettings.Header = Localization.Get("Menu_AdvancedSettings");
      if (this.menuLanguage != null) this.menuLanguage.Header = Localization.Get("Menu_Language");
      if (this.menuHelp != null) this.menuHelp.Header = Localization.Get("Menu_Help");
      if (this.menuCheckUpdates != null) this.menuCheckUpdates.Header = Localization.Get("Menu_CheckUpdates");
      if (this.menuSendFeedback != null) this.menuSendFeedback.Header = Localization.Get("Menu_SendFeedback");
      if (this.menuAbout != null) this.menuAbout.Header = Localization.Get("Menu_About");

      // Language checkmarks
      if (this.langRuItem != null) this.langRuItem.IsChecked = Localization.CurrentLanguage == Localization.LangRussian;
      if (this.langBgItem != null) this.langBgItem.IsChecked = Localization.CurrentLanguage == Localization.LangBulgarian;
      if (this.langEnItem != null) this.langEnItem.IsChecked = Localization.CurrentLanguage == Localization.LangEnglish;
      if (this.langDeItem != null) this.langDeItem.IsChecked = Localization.CurrentLanguage == Localization.LangGerman;
      if (this.langFrItem != null) this.langFrItem.IsChecked = Localization.CurrentLanguage == Localization.LangFrench;
      if (this.langEsItem != null) this.langEsItem.IsChecked = Localization.CurrentLanguage == Localization.LangSpanish;
      if (this.langPtItem != null) this.langPtItem.IsChecked = Localization.CurrentLanguage == Localization.LangPortuguese;

      // Toolbar Buttons
      if (this.btnNew != null) this.btnNew.Content = Localization.Get("Btn_New");
      if (this.btnOpen != null) this.btnOpen.Content = Localization.Get("Btn_Open");
      if (this.btnSave != null) this.btnSave.Content = Localization.Get("Btn_Save");

      // Workflow Mode Tabs
      if (this.navPartsBtn != null) this.navPartsBtn.Content = Localization.Get("Tab_Parts");
      if (this.navSheetsBtn != null) this.navSheetsBtn.Content = Localization.Get("Tab_Sheets");
      if (this.navNestingBtn != null) this.navNestingBtn.Content = Localization.Get("Tab_Nesting");
      if (this.navLayoutBtn != null) this.navLayoutBtn.Content = Localization.Get("Tab_Layout");

      // Screen 1: Parts
      if (this.btnAddPart != null) this.btnAddPart.Content = Localization.Get("Btn_AddDxf");
      if (this.partsHintText != null) this.partsHintText.Text = Localization.Get("Hint_DragDrop");
      if (this.partsEmptyTitle != null) this.partsEmptyTitle.Text = Localization.Get("Parts_EmptyTitle");
      if (this.partsEmptySub != null) this.partsEmptySub.Text = Localization.Get("Hint_DragDrop");
      if (this.btnAddPartEmpty != null) this.btnAddPartEmpty.Content = Localization.Get("Btn_AddDxf");
      if (this.colHeaderPartPreview != null) this.colHeaderPartPreview.Header = Localization.Get("Col_Preview");
      if (this.colHeaderSheetPreview != null) this.colHeaderSheetPreview.Header = Localization.Get("Col_Preview");
      if (this.colHeaderPartName != null) this.colHeaderPartName.Header = Localization.Get("Col_PartName");
      if (this.colHeaderPartQty != null) this.colHeaderPartQty.Header = Localization.Get("Col_Quantity");
      if (this.colHeaderPriority != null) this.colHeaderPriority.Header = Localization.Get("Col_Priority");
      if (this.colHeaderPartActions != null) this.colHeaderPartActions.Header = Localization.Get("Col_Actions");
      if (this.lblMultiplier != null) this.lblMultiplier.Text = Localization.Get("Lbl_Multiplier");
      if (this.btnApplyMultiplier != null)
      {
        this.btnApplyMultiplier.Content = Localization.Get("Btn_Multiply");
        this.btnApplyMultiplier.ToolTip = Localization.Get("Tip_Multiply");
      }
      if (this.partsMultiplierUpDown != null) this.partsMultiplierUpDown.ToolTip = Localization.Get("Tip_Multiplier");
      if (this.btnClearRuns != null)
      {
        this.btnClearRuns.Content = Localization.Get("Btn_ClearRuns");
        this.btnClearRuns.ToolTip = Localization.Get("Tip_ClearRuns");
      }

      // Screen 2: Sheets
      if (this.btnAddSheet != null) this.btnAddSheet.Content = Localization.Get("Btn_AddSheet");
      if (this.btnDeleteSheet != null) this.btnDeleteSheet.Content = Localization.Get("Btn_DeleteSheet");
      if (this.lblSheetEdgeMargin != null) this.lblSheetEdgeMargin.Text = Localization.Get("Lbl_SheetEdgeMargin");
      if (this.sheetsEmptyTitle != null) this.sheetsEmptyTitle.Text = Localization.Get("Sheets_EmptyTitle");
      if (this.btnAddSheetEmpty != null) this.btnAddSheetEmpty.Content = Localization.Get("Btn_AddSheet");
      if (this.colHeaderSheetQty != null) this.colHeaderSheetQty.Header = Localization.Get("Col_Quantity");
      if (this.colHeaderSheetUnlimited != null) this.colHeaderSheetUnlimited.Header = Localization.Get("Col_Unlimited");
      if (this.colHeaderSheetPriority != null) this.colHeaderSheetPriority.Header = Localization.Get("Col_SheetPriority");
      if (this.colHeaderSheetStatus != null) this.colHeaderSheetStatus.Header = Localization.Get("Col_AvailableUsed");
      if (this.colHeaderSheetActions != null) this.colHeaderSheetActions.Header = Localization.Get("Col_Actions");

      // Screen 3: Nesting
      if (this.cancelNestButton != null) this.cancelNestButton.Content = Localization.Get("Btn_StopNest");
      if (this.runsListTitle != null) this.runsListTitle.Text = Localization.Get("Lbl_RunsList");
      if (this.runsListHint != null) this.runsListHint.Text = Localization.Get("Hint_RunsList");
      this.UpdateRunHeaders();
      this.runsListView?.Items.Refresh(); // "Saved" and "Draft" in the rows follow the language

      // Screen 4: Layout & Report
      if (this.viewTypeDxfRadio != null) this.viewTypeDxfRadio.Content = Localization.Get("Radio_DxfView");
      if (this.viewTypeReportRadio != null) this.viewTypeReportRadio.Content = Localization.Get("Radio_ReportView");
      if (this.btnExportDxf != null) this.btnExportDxf.Content = Localization.Get("Btn_ExportDxf");
      if (this.btnExportPdf != null) this.btnExportPdf.Content = Localization.Get("Btn_ExportPdf");
      if (this.btnPrintReport != null) this.btnPrintReport.Content = Localization.Get("Btn_PrintReport");
      if (this.btnReportZoomFit != null) this.btnReportZoomFit.Content = Localization.Get("Report_PreviewToolbar_ZoomFit");
      if (this.reportEmptyTitle != null) this.reportEmptyTitle.Text = Localization.Get("Report_EmptyTitle");
      if (this.reportEmptySub != null) this.reportEmptySub.Text = Localization.Get("Report_EmptySub");
      this.UpdateReportPageIndicator();

      // Status Bar
      if (this.statusLabelUtilization != null) this.statusLabelUtilization.Text = Localization.Get("Status_Utilization");
      if (this.statusLabelSheets != null) this.statusLabelSheets.Text = Localization.Get("Status_Sheets");
      if (this.statusLabelPlaced != null) this.statusLabelPlaced.Text = Localization.Get("Status_Placed");
      if (this.statusLabelUnplaced != null) this.statusLabelUnplaced.Text = Localization.Get("Status_Unplaced");

      // Update unit labels on columns and summaries
      this.ApplyUnits();
      this.UpdateSummaryBadges();
    }

    private void OnLanguageRuClicked(object sender, RoutedEventArgs e)
    {
      this.SetLanguage(Localization.LangRussian);
    }

    private void OnLanguageBgClicked(object sender, RoutedEventArgs e)
    {
      this.SetLanguage(Localization.LangBulgarian);
    }

    private void OnLanguageEnClicked(object sender, RoutedEventArgs e)
    {
      this.SetLanguage(Localization.LangEnglish);
    }

    private void OnLanguageDeClicked(object sender, RoutedEventArgs e)
    {
      this.SetLanguage(Localization.LangGerman);
    }

    private void OnLanguageFrClicked(object sender, RoutedEventArgs e)
    {
      this.SetLanguage(Localization.LangFrench);
    }

    private void OnLanguageEsClicked(object sender, RoutedEventArgs e)
    {
      this.SetLanguage(Localization.LangSpanish);
    }

    private void OnLanguagePtClicked(object sender, RoutedEventArgs e)
    {
      this.SetLanguage(Localization.LangPortuguese);
    }

    private void SetLanguage(string lang)
    {
      Localization.CurrentLanguage = lang;
      var session = SessionState.Load() ?? new SessionState();
      session.Language = lang;
      session.Save();
      this.ApplyLocalization();
    }

    /// <summary>Persists the user's sheet presets right away (load-modify-save, like the MRU).</summary>
    private void SaveUserSheetPresets()
    {
      var session = SessionState.Load() ?? new SessionState();
      session.SheetPresets = this.userSheetPresets.Select(p => new SessionSheet { Width = p.W, Height = p.H }).ToList();
      session.Save();
    }

    /// <summary>Add Sheet opens a menu: "My sheets" (user presets) + standard stock sizes + "Custom size…".</summary>
    private void OnAddSheetMenu(object sender, RoutedEventArgs e)
    {
      var menu = new ContextMenu();
      string unit = this.unitsMm ? "mm" : "in";

      if (this.userSheetPresets.Count > 0)
      {
        menu.Items.Add(new MenuItem { Header = Localization.Get("Menu_MySheets"), IsEnabled = false, FontWeight = FontWeights.Bold });
        foreach (var preset in this.userSheetPresets.OrderBy(p => p.H).ThenBy(p => p.W))
        {
          var size = preset;
          var item = new MenuItem { Header = $"{size.W} × {size.H} {unit}" };
          item.Click += (_, __) => this.AddSheetOfSize(size.W, size.H, 1);
          menu.Items.Add(item);
        }

        var removeMenu = new MenuItem { Header = Localization.Get("Menu_RemoveMySheets") };
        foreach (var preset in this.userSheetPresets.OrderBy(p => p.H).ThenBy(p => p.W))
        {
          var size = preset;
          var item = new MenuItem { Header = $"{size.W} × {size.H} {unit}" };
          item.Click += (_, __) =>
          {
            this.userSheetPresets.Remove(size);
            this.SaveUserSheetPresets();
          };
          removeMenu.Items.Add(item);
        }

        menu.Items.Add(removeMenu);
        menu.Items.Add(new Separator());
      }

      int lastShortSide = -1;
      foreach (var preset in this.unitsMm ? SheetPresetsMm : SheetPresets)
      {
        if (!this.unitsMm && lastShortSide >= 0 && preset.Width != lastShortSide)
        {
          menu.Items.Add(new Separator()); // visual break between the 48-wide and 60-wide groups
        }

        lastShortSide = preset.Width;
        var size = preset;
        var item = new MenuItem { Header = size.Name };
        item.Click += (_, __) => this.AddSheetOfSize(size.Width, size.Height, 1);
        menu.Items.Add(item);
      }

      menu.Items.Add(new Separator());
      var custom = new MenuItem { Header = Localization.Get("Menu_CustomSize") };
      custom.Click += (_, __) =>
      {
        var dialog = new AddSheetWindow(this.unitsMm) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
          this.AddSheetOfSize(dialog.SheetWidth, dialog.SheetHeight, dialog.SheetQuantity, dialog.SheetUnlimited, dialog.SheetPriority);
          if (dialog.RememberAsPreset && !this.userSheetPresets.Contains((dialog.SheetWidth, dialog.SheetHeight)))
          {
            this.userSheetPresets.Add((dialog.SheetWidth, dialog.SheetHeight));
            this.SaveUserSheetPresets();
          }
        }
      };
      menu.Items.Add(custom);

      // A round offcut by its diameter: drawn as a circle once and added as a sheet from a drawing.
      var round = new MenuItem { Header = Localization.Get("Menu_RoundSheet") };
      round.Click += (_, __) =>
      {
        var dialog = new AddSheetWindow(this.unitsMm) { Owner = this };
        dialog.UseRound();
        if (dialog.ShowDialog() == true)
        {
          string path = DeepNestLib.IO.SheetShape.RoundSheetFile(dialog.SheetWidth, this.unitsMm ? "mm" : "in");
          this.AddSheetOfSize(dialog.SheetWidth, dialog.SheetWidth, dialog.SheetQuantity, dialog.SheetUnlimited, dialog.SheetPriority, path);
          this.SortSheetsByPriority();
        }
      };
      menu.Items.Add(round);

      var fromDrawing = new MenuItem { Header = Localization.Get("Menu_SheetFromDrawing") };
      fromDrawing.Click += (_, __) => this.AddSheetsFromDrawings();
      menu.Items.Add(fromDrawing);

      menu.PlacementTarget = sender as UIElement;
      menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
      menu.IsOpen = true;
    }

    /// <summary>Edits a stock row through the sheet dialog — the panel shows no quantity at all.</summary>
    private void OnEditSheet(object sender, RoutedEventArgs e)
    {
      if ((sender as Button)?.Tag is ISheetLoadInfo row)
      {
        OpenEditSheet(row);
      }
    }

    /// <summary>
    /// Turns a stock row a quarter turn: 1250 × 2500 becomes 2500 × 1250. A sheet read from a drawing turns its
    /// outline and holes with it (<see cref="ISheetLoadInfo.ShapeTurns"/>), so an offcut lying the other way round
    /// is nested as it lies. A nest on screen goes, as with any change to the stock.
    /// </summary>
    private void OnRotateSheet(object sender, RoutedEventArgs e)
    {
      if (!((sender as Button)?.Tag is ISheetLoadInfo row))
      {
        return;
      }

      if (lastNestConsumed != null)
      {
        ClearNestResult();
      }

      if (string.IsNullOrEmpty(row.ShapePath))
      {
        (row.Width, row.Height) = (row.Height, row.Width);
      }
      else
      {
        int turns = (row.ShapeTurns + 1) % 4;
        try
        {
          var shape = DeepNestLib.IO.SheetShape.Load(row.ShapePath, turns);
          row.ShapeTurns = turns;
          row.Width = Math.Max(1, (int)Math.Round(shape.MaxX));
          row.Height = Math.Max(1, (int)Math.Round(shape.MaxY));
        }
        catch (Exception ex)
        {
          ViewModel.MessageService.DisplayMessageBox(
            Localization.Format("Msg_SheetShapeUnreadable", System.IO.Path.GetFileName(row.ShapePath), ex.GetBaseException().Message),
            Localization.Get("Btn_AddSheet"),
            DeepNestLib.MessageBoxIcon.Warning);
          return;
        }
      }

      this.sheetsListView.Items.Refresh();
      this.UpdateSummaryBadges();
    }

    /// <summary>Double-click on a stock row opens the same Edit sheet dialog as the ✎ button.</summary>
    private void OnSheetsListDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
      // Same guard as the parts list: MouseDoubleClick fires for double-clicks on the W/H spinners'
      // repeat arrows or the row buttons too, and those don't move the selection — walk up from the
      // real click target and edit the row that was actually hit.
      var d = e.OriginalSource as System.Windows.DependencyObject;
      while (d != null && !(d is ListViewItem))
      {
        if (d is System.Windows.Controls.Primitives.ButtonBase || d is Xceed.Wpf.Toolkit.IntegerUpDown)
        {
          return;
        }

        d = System.Windows.Media.VisualTreeHelper.GetParent(d);
      }

      if (d is ListViewItem item && item.DataContext is ISheetLoadInfo row)
      {
        OpenEditSheet(row);
      }
    }

    private void OpenEditSheet(ISheetLoadInfo row)
    {
      if (lastNestConsumed != null)
      {
        ClearNestResult();
      }

      var dialog = new AddSheetWindow(this.unitsMm) { Owner = this };
      dialog.PrefillForEdit(row.Width, row.Height, row.Quantity, row.Unlimited, row.Priority);
      if (dialog.ShowDialog() == true)
      {
        // A sheet read from a drawing keeps the box round its outline: the size is the drawing's, not typed.
        if (string.IsNullOrEmpty(row.ShapePath))
        {
          row.Width = dialog.SheetWidth;
          row.Height = dialog.SheetHeight;
        }

        row.Quantity = dialog.SheetQuantity;
        row.Unlimited = dialog.SheetUnlimited;
        row.Priority = dialog.SheetPriority;
        this.sheetsListView?.Items.Refresh();
      }
    }

    private ISheetLoadInfo AddSheetOfSize(int width, int height, int quantity, bool unlimited = false, int priority = 5, string shapePath = null)
    {
      if (lastNestConsumed != null)
      {
        ClearNestResult();
      }

      ISheetLoadInfo sheet = null;
      if (ViewModel.ActiveDocument is NestProjectViewModel doc && doc.AddSheetCommand.CanExecute(null))
      {
        doc.AddSheetCommand.Execute(null);
        sheet = doc.ProjectInfo.SheetLoadInfos.LastOrDefault();
        if (sheet != null)
        {
          sheet.Width = width;
          sheet.Height = height;
          sheet.Quantity = quantity;
          sheet.Unlimited = unlimited;
          sheet.Priority = priority;
          sheet.ShapePath = shapePath;
        }

        this.sheetsListView.Items.Refresh();
      }

      return sheet;
    }

    /// <summary>
    /// Sheets of any shape: each chosen drawing (DXF or CHF) is one offcut, its largest contour the edge and the
    /// contours inside it holes. It goes in at priority 1, as offcuts are cut first, one piece in stock.
    /// </summary>
    private void AddSheetsFromDrawings()
    {
      var dialog = new Microsoft.Win32.OpenFileDialog
      {
        Filter = "Drawings (*.dxf;*.chf)|*.dxf;*.chf;*.DXF;*.CHF|All files (*.*)|*.*",
        Multiselect = true,
      };
      if (!DeepNestSharp.Ui.Services.FileIoService.Show(dialog))
      {
        return;
      }

      foreach (string path in dialog.FileNames)
      {
        DeepNestLib.INfp shape;
        try
        {
          shape = DeepNestLib.IO.SheetShape.Load(path);
        }
        catch (Exception ex)
        {
          ViewModel.MessageService.DisplayMessageBox(
            Localization.Format("Msg_SheetShapeUnreadable", System.IO.Path.GetFileName(path), ex.GetBaseException().Message),
            Localization.Get("Btn_AddSheet"),
            DeepNestLib.MessageBoxIcon.Warning);
          continue;
        }

        // Rounded as the layouts are matched back to their rows ("used / in stock", cut sheets).
        int w = (int)Math.Round(shape.MaxX);
        int h = (int)Math.Round(shape.MaxY);
        this.AddSheetOfSize(Math.Max(1, w), Math.Max(1, h), 1, priority: 1, shapePath: path);
      }

      this.SortSheetsByPriority();
    }

    private sealed class SheetPreset
    {
      public SheetPreset(string name, int width, int height)
      {
        this.Name = name;
        this.Width = width;
        this.Height = height;
      }

      public string Name { get; }

      public int Width { get; }

      public int Height { get; }
    }

    /// <summary>
    /// Reads the job's drawings from disk again, after they were changed in CAD: the parts' sketches and sizes,
    /// the copies made of them (a flipped part, a part split out of a drawing of several) and the sheets drawn
    /// from a drawing. A nest on screen goes, after asking: its export reads the drawings back, and the new
    /// shapes would be cut where the old ones were laid.
    /// </summary>
    private void OnReloadDrawings(object sender, RoutedEventArgs e)
    {
      if (!(ViewModel.ActiveDocument is NestProjectViewModel doc) || doc.ProjectInfo == null || this.nestCts != null)
      {
        return;
      }

      bool hasNest = ViewModel.NestMonitorViewModel.SelectedItem != null || !ViewModel.NestMonitorViewModel.TopNestResults.IsEmpty;
      if (hasNest && ViewModel.MessageService.DisplayOkCancel(
        Localization.Get("Msg_ReloadDropsNest"),
        Localization.Get("Menu_ReloadDrawings"),
        DeepNestLib.MessageBoxIcon.Question) != DeepNestLib.MessageBoxResult.OK)
      {
        return;
      }

      int read = 0, missing = 0;
      foreach (var row in doc.ProjectInfo.DetailLoadInfos)
      {
        bool flipped = row.Flip != DeepNestLib.NestProject.PartFlip.None && !string.IsNullOrEmpty(row.UnflippedPath);

        // A part split out of a drawing of several is cut out of it again, then flipped again if it was.
        if (!string.IsNullOrEmpty(row.SourceDxfPath) && System.IO.File.Exists(row.SourceDxfPath))
        {
          string rebuilt = DeepNestLib.IO.DxfPartSplitter.Rebuild(row.SourceDxfPath, row.PartIndex);
          if (!string.IsNullOrEmpty(rebuilt))
          {
            if (flipped)
            {
              row.UnflippedPath = rebuilt;
            }
            else
            {
              row.Path = rebuilt;
            }
          }
        }

        if (flipped && System.IO.File.Exists(row.UnflippedPath))
        {
          try
          {
            row.Path = DeepNestLib.IO.PartMirror.Write(row.UnflippedPath, row.Flip);
          }
          catch (Exception)
          {
            // The original no longer reads; the row shows as missing.
          }
        }

        if (row is DeepNestSharp.Domain.Models.ObservableDetailLoadInfo observable)
        {
          observable.Reload();
        }

        if (System.IO.File.Exists(row.Path))
        {
          read++;
        }
        else
        {
          missing++;
        }
      }

      if (hasNest)
      {
        this.ClearNestResult();
      }

      DeepNestSharp.Ui.Converters.PartPreviewConverter.Forget();
      this.ApplyPartColours(doc.ProjectInfo.DetailLoadInfos);
      this.partsListView.Items.Refresh();
      this.sheetsListView.Items.Refresh();
      this.UpdateSummaryBadges();
      this.statusBarNestPhaseText.Text = missing == 0
        ? Localization.Format("Msg_DrawingsReloaded", read)
        : Localization.Format("Msg_DrawingsReloadedMissing", read, missing);
      this.statusBarNestPhaseText.Visibility = Visibility.Visible;
    }

    private async void OnAddPartClicked(object sender, RoutedEventArgs e)
    {
      await AddPartsToActiveProject(d => d.AddPartCommand);
      UpdateSummaryBadges();
    }

    /// <summary>
    /// Hands the job's part colours to everything that draws a part: the nest viewer, and the thumbnails in
    /// the parts list — which ARE the legend, one row per colour.
    /// <para>Built from EVERY row that has a path, included or not. Keyed off only the included ones,
    /// ticking a part's checkbox would silently shift all the other colours, and that checkbox is bound
    /// straight to the view model with no hook here to catch it. An excluded part just holds a colour
    /// nobody uses.</para>
    /// </summary>
    private void ApplyPartColours(System.Collections.Generic.IEnumerable<DeepNestLib.NestProject.IDetailLoadInfo> parts)
    {
      var map = PartColors.Build(parts?.Select(o => (o.Path, o.ColorRgb)));

      // Names the operator gave parts replace their files' names on the layout, in the DXF and the report.
      var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      foreach (var row in parts ?? Enumerable.Empty<IDetailLoadInfo>())
      {
        if (!string.IsNullOrWhiteSpace(row.DisplayName) && !string.IsNullOrEmpty(row.Path))
        {
          named[row.Path] = row.DisplayName.Trim();
        }
      }

      DeepNestLib.IO.DxfExporter.PartNames = named;

      // Parts that fill the sheets go unnamed on the layout and in the DXF (see DxfExporter.UnnamedParts).
      DeepNestLib.IO.DxfExporter.UnnamedParts = new HashSet<string>(
        parts?.Where(o => o.FillSheets && !string.IsNullOrEmpty(o.Path)).Select(o => o.Path) ?? Enumerable.Empty<string>(),
        StringComparer.OrdinalIgnoreCase);
      if (this.dxfViewer != null)
      {
        this.dxfViewer.PartColours = map;
      }

      // The Nesting step's preview too: it drew every part grey while the layout step showed them in colour.
      if (this.nestDxfViewer != null)
      {
        this.nestDxfViewer.PartColours = map;
      }

      DeepNestSharp.Ui.Converters.PartPreviewConverter.SetColours(map);

      // Tell each row the colour it ENDED UP with, so its swatch shows the real thing even when the user
      // never picked one. Only the user's own choice is saved with the project; this is display only.
      foreach (var row in parts ?? System.Linq.Enumerable.Empty<DeepNestLib.NestProject.IDetailLoadInfo>())
      {
        if (row is DeepNestSharp.Domain.Models.ObservableDetailLoadInfo observable)
        {
          observable.EffectiveColorRgb = PartColors.ToRgb(PartColors.For(map, row.Path));
        }
      }

      this.partsListView?.Items.Refresh();
    }

    /// <summary>One palette entry as the popup's swatch grid shows it.</summary>
    private sealed class PaletteSwatch
    {
      public int Rgb { get; set; }

      public string Label { get; set; }

      public System.Windows.Media.Brush Brush { get; set; }
    }

    /// <summary>The row whose colour the popup is currently editing.</summary>
    private DeepNestLib.NestProject.IDetailLoadInfo partBeingColoured;

    /// <summary>True while the canvas is being SET to the part's current colour — that is not the user
    /// choosing anything, and acting on it would recolour a part just by opening the picker.</summary>
    private bool suppressPartColorCanvas;

    /// <summary>Opens the colour picker over the swatch that was clicked.</summary>
    private void OnPartColorClick(object sender, RoutedEventArgs e)
    {
      if (!(sender is FrameworkElement swatch) || !(swatch.Tag is DeepNestLib.NestProject.IDetailLoadInfo part))
      {
        return;
      }

      this.partBeingColoured = part;

      if (this.partColorSwatches.ItemsSource == null)
      {
        var palette = new System.Collections.Generic.List<PaletteSwatch>();
        for (int i = 0; i < PartColors.PaletteLength; i++)
        {
          var (r, g, b) = PartColors.PaletteAt(i);
          var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
          brush.Freeze();
          palette.Add(new PaletteSwatch { Rgb = PartColors.ToRgb((r, g, b)), Label = $"Part {i + 1}", Brush = brush });
        }

        this.partColorSwatches.ItemsSource = palette;
      }

      // Start the canvas on the colour the part has now, without that assignment counting as a change.
      var (cr, cg, cb) = PartColors.FromRgb(Math.Max(0, part.ColorRgb >= 0 ? part.ColorRgb : this.EffectiveColorOf(part)));
      this.partColorPopup.PlacementTarget = swatch;
      this.suppressPartColorCanvas = true;
      this.partColorCanvas.SelectedColor = System.Windows.Media.Color.FromRgb(cr, cg, cb);
      this.suppressPartColorCanvas = false;
      this.partColorPreview.Source = Converters.PartPreviewConverter.Large(part);
      if (this.partPreviewSize <= 0)
      {
        double saved = SessionState.Load()?.PartPreviewSize ?? 0;
        this.partPreviewSize = saved >= PartPreviewMin ? saved : 340;
      }

      this.partColorPreviewBox.Width = this.partColorPreviewBox.Height = this.partPreviewSize;
      this.partColorPopup.IsOpen = true;
    }

    private const double PartPreviewMin = 200;
    private double partPreviewSize;

    /// <summary>The colour picker's corner dragged: the part view grows or shrinks, square, within the screen.</summary>
    private void OnPartColorPopupResize(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
      double max = Math.Max(PartPreviewMin, SystemParameters.WorkArea.Height - 80);
      double size = this.partColorPreviewBox.Width + Math.Max(e.HorizontalChange, e.VerticalChange);
      this.partPreviewSize = Math.Clamp(size, PartPreviewMin, max);
      this.partColorPreviewBox.Width = this.partColorPreviewBox.Height = this.partPreviewSize;
    }

    private void OnPartColorPopupResized(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
      var session = SessionState.Load() ?? new SessionState();
      session.PartPreviewSize = this.partPreviewSize;
      session.Save();
    }

    private void OnPartColorSwatchClick(object sender, RoutedEventArgs e)
    {
      if (sender is FrameworkElement swatch && swatch.Tag is int rgb)
      {
        this.ApplyChosenPartColour(rgb);
        this.partColorPopup.IsOpen = false;
      }
    }

    private void OnPartColorCanvasChanged(object sender, RoutedPropertyChangedEventArgs<System.Windows.Media.Color?> e)
    {
      if (!this.suppressPartColorCanvas && e.NewValue.HasValue)
      {
        this.ApplyChosenPartColour(PartColors.ToRgb((e.NewValue.Value.R, e.NewValue.Value.G, e.NewValue.Value.B)));
      }
    }

    /// <summary>Remembers the colour on the part, then repaints everything that draws it — the row's
    /// swatch, its thumbnail and the sheet.</summary>
    private void ApplyChosenPartColour(int rgb)
    {
      var part = this.partBeingColoured;
      if (part == null || part.ColorRgb == rgb)
      {
        return;
      }

      part.ColorRgb = rgb;
      var doc = ViewModel.ActiveDocument as NestProjectViewModel;
      this.ApplyPartColours(doc?.ProjectInfo?.DetailLoadInfos);
      this.dxfViewer?.RefreshRender();
      if (this.partColorPopup.IsOpen)
      {
        this.partColorPreview.Source = Converters.PartPreviewConverter.Large(part);
      }
    }

    private int EffectiveColorOf(DeepNestLib.NestProject.IDetailLoadInfo part)
      => PartColors.ToRgb(PartColors.For(this.dxfViewer?.PartColours, part.Path));

    private async System.Threading.Tasks.Task AddPartsToActiveProject(
      System.Func<NestProjectViewModel, Microsoft.Toolkit.Mvvm.Input.IAsyncRelayCommand> commandSelector)
    {
      var doc = ViewModel.ActiveDocument as NestProjectViewModel;
      if (doc == null)
      {
        return;
      }

      int before = doc.ProjectInfo.DetailLoadInfos.Count;
      await commandSelector(doc).ExecuteAsync(null);

      // The user may have closed the window while the parts loaded — don't touch a dead window.
      if (this.isClosed || !this.IsLoaded)
      {
        return;
      }

      // A new part changes the set of colours, and the thumbnails have to follow.
      this.ApplyPartColours(doc.ProjectInfo.DetailLoadInfos);

      // Insert flow: adding a single part opens Edit Part right away.
      //
      // A drawing that held several parts adds several rows, so this deliberately does not fire: there
      // is no single part to edit, and picking one of them would be a guess. The operator sees the rows
      // and opens whichever they meant.
      var infos = doc.ProjectInfo.DetailLoadInfos;
      if (infos.Count == before + 1 && infos[infos.Count - 1] is IDetailLoadInfo added)
      {
        OpenEditPart(added);
      }
    }

    private void OnEditPart(object sender, RoutedEventArgs e)
    {
      if ((sender as FrameworkElement)?.Tag is IDetailLoadInfo part)
      {
        OpenEditPart(part);
      }
    }

    /// <summary>Flips the part itself, for a drawing that came the wrong hand; flipping the same way again
    /// undoes it. Asked for from Edit Part ("…").</summary>
    private void FlipPart(IDetailLoadInfo part, PartFlip axis)
    {
      if (ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return;
      }

      try
      {
        DeepNestLib.IO.PartMirror.Toggle(part, axis);
      }
      catch (Exception ex)
      {
        MessageBox.Show(Localization.Format("Msg_FlipFailed", part.Name, ex.GetBaseException().Message), "SheetNest", MessageBoxButton.OK, MessageBoxImage.Warning);
        return;
      }

      doc.IsDirty = true;

      // Colours and thumbnails are keyed by the file, and a flipped part is another file.
      this.ApplyPartColours(doc.ProjectInfo.DetailLoadInfos);
    }

    /// <summary>
    /// After a fill the job asks for what the offcuts make: each row's quantity is how many of it went on,
    /// and the rows none of went on leave the job, so the parts table, the report and "cut, nest the rest"
    /// all count the same parts.
    /// </summary>
    private void TakeFillQuantities(IProjectInfo project, INestResult result)
    {
      var placed = result.UsedSheets
        .SelectMany(s => s.PartPlacements)
        .GroupBy(p => (Path: p.Part?.Name ?? string.Empty, p.IsMirrored))
        .ToDictionary(g => g.Key, g => g.Count());
      foreach (var row in project.DetailLoadInfos.ToList())
      {
        int count = placed.Where(kv => string.Equals(kv.Key.Path, row.Path, StringComparison.OrdinalIgnoreCase) && !kv.Key.IsMirrored).Sum(kv => kv.Value);
        if (count == 0)
        {
          project.DetailLoadInfos.Remove(row);
        }
        else
        {
          row.Quantity = count;
          row.Extra = 0;
          row.MirrorQuantity = 0;
        }
      }

      this.UpdateSummaryBadges();
    }

    /// <summary>A row that fills the sheets asks for what the nest put on, so the report, the export and
    /// "cut, nest the rest" count the parts that are really there. It still fills the next nest.</summary>
    private void CountFilledRows(IProjectInfo project, INestResult result)
    {
      var rows = project.DetailLoadInfos.Where(r => r.FillSheets).ToList();
      if (rows.Count == 0)
      {
        return;
      }

      var placed = result.UsedSheets
        .SelectMany(s => s.PartPlacements)
        .GroupBy(p => p.Part?.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
      foreach (var row in rows)
      {
        row.Quantity = placed.TryGetValue(row.Path ?? string.Empty, out int n) ? n : 0;
      }

      this.UpdateSummaryBadges();
    }

    /// <summary>The share of the offcut under which a part is not tried, while a fill is on its way to
    /// <see cref="OnNest"/>; null for an ordinary nest.</summary>
    private double? pendingFillMinShare;

    /// <summary>
    /// "What can this offcut make?": a new job with the offcut as its only stock and the chosen library
    /// groups as its parts, nested as a fill (biggest part first, as many as go on) instead of to a count.
    /// Patterns (tape) are drawn to the offcut's size first. What came out becomes the job's quantities, so
    /// from there it is a job like any other: edited, exported, reported, ticked as cut.
    /// </summary>
    private async void OnFillRemnantClicked(object sender, RoutedEventArgs e)
    {
      if (this.nestCts != null)
      {
        return;
      }

      string folder = (SessionState.Load() ?? new SessionState()).EffectiveLibraryFolder;
      try
      {
        DeepNestLib.IO.PartLibrary.CreateIfMissing(folder, Localization.Get);
      }
      catch (Exception ex)
      {
        MessageBox.Show(this, ex.GetBaseException().Message, "SheetNest", MessageBoxButton.OK, MessageBoxImage.Warning);
        return;
      }

      var dialog = new FillRemnantWindow(this.unitsMm, folder) { Owner = this };
      if (dialog.ShowDialog() != true)
      {
        return;
      }

      // A job of its own: the open one (asked about first if it has an unsaved nest) is not mixed with it.
      var before = ViewModel.ActiveDocument;
      if (ViewModel.CreateNestProjectCommand.CanExecute(null))
      {
        ViewModel.CreateNestProjectCommand.Execute(null);
      }

      if (ReferenceEquals(before, ViewModel.ActiveDocument) || ViewModel.ActiveDocument is not NestProjectViewModel doc)
      {
        return;
      }

      // The tape is drawn to what is left of the offcut (see TapeRoom), its length along the long side.
      double Room(double side) => this.TapeRoom(side);
      double longSide = Room(Math.Max(dialog.PieceWidth, dialog.PieceLength));
      double shortSide = Room(Math.Min(dialog.PieceWidth, dialog.PieceLength));
      var paths = new List<string>();
      foreach (var item in dialog.ChosenGroups.SelectMany(g => g.Items))
      {
        if (item.Pattern == null)
        {
          paths.Add(item.Path);
          continue;
        }

        var kind = item.Pattern.Kind;
        var values = item.Pattern.Realize(longSide, shortSide, this.unitsMm);
        if (values == null || kind.Problem(values) != null)
        {
          continue; // this offcut is too small for this tape
        }

        try
        {
          paths.Add(DeepNestLib.IO.PartShapes.Write(DeepNestLib.IO.PartShapes.DefaultFolder, kind.PartName(values, null, Localization.Get), kind, values, this.unitsMm));
        }
        catch (Exception ex)
        {
          MessageBox.Show(this, ex.GetBaseException().Message, "SheetNest", MessageBoxButton.OK, MessageBoxImage.Warning);
          return;
        }
      }

      paths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
      if (paths.Count == 0)
      {
        ViewModel.MessageService.DisplayMessageBox(
          Localization.Format("Msg_FillNothing", dialog.PieceWidth.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture), dialog.PieceLength.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture)),
          Localization.Get("Fill_Title"),
          DeepNestLib.MessageBoxIcon.Information);
        return;
      }

      await doc.AddPartFilesAsync(paths);
      if (this.isClosed || !this.IsLoaded || !ReferenceEquals(ViewModel.ActiveDocument, doc))
      {
        return;
      }

      this.ApplyPartColours(doc.ProjectInfo.DetailLoadInfos);
      this.AddSheetOfSize((int)Math.Round(dialog.PieceWidth), (int)Math.Round(dialog.PieceLength), dialog.Pieces, unlimited: false, priority: 1);
      this.UpdateSummaryBadges();

      this.pendingFillMinShare = dialog.MinShare;
      this.SetCurrentMode(WorkflowMode.Nesting);
      this.OnNest(this.btnStartNest, e);
    }

    /// <summary>A part the program draws (a rectangle, washers, perforated tape...): 50 squares 100 x 100
    /// without a CAD trip.</summary>
    /// <summary>
    /// The room a shape drawn to its metal (tape) gets on a side of a sheet: less the edge margin at both ends
    /// and one part gap, in whole millimetres (or tenths of an inch), and a little short of that. The engine
    /// packs the outline grown by half a gap and refuses one exactly as long as the room (sparrow gives up on
    /// an item that only just fits its strip).
    /// </summary>
    private double TapeRoom(double side)
    {
      var config = ViewModel.SvgNestConfigViewModel.SvgNestConfig;
      double inset = (2 * Math.Max(0, config.SheetSpacing)) + Math.Max(0, config.Spacing);
      double slack = this.unitsMm ? 0.5 : 0.02;
      double whole = this.unitsMm ? 1 : 0.1;
      return Math.Floor((side - inset - slack) / whole) * whole;
    }

    private async void OnAddShapeClicked(object sender, RoutedEventArgs e) => await this.RunShapeDialog(null, null, e);

    /// <summary>
    /// The shape dialog, to add a shape or, given a row and the record its drawing was made from, to change one
    /// (double-click). The shape is drawn and its record kept beside the drawing. A new one is added as a row,
    /// or to the row already drawing the same file; a changed one replaces the drawing of its own row. A blank
    /// drawn for a sheet (tape, profile) brings its sheet into the job, or moves the one it brought, and the
    /// nest starts.
    /// </summary>
    private async Task RunShapeDialog(IDetailLoadInfo editing, DeepNestLib.IO.ShapeRecord was, RoutedEventArgs e)
    {
      if (ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return;
      }

      if (editing != null)
      {
        AddShapeWindow.Prime(was.Kind, was.ValuesIn(this.unitsMm), was.Preset, editing.Quantity, editing.FillSheets);
      }

      var dialog = new AddShapeWindow(this.unitsMm)
      {
        Owner = this,
        SheetRoom = this.TapeRoom,
        LibraryFolder = (SessionState.Load() ?? new SessionState()).EffectiveLibraryFolder,
      };
      if (editing != null)
      {
        dialog.ForEditing();
      }

      if (dialog.ShowDialog() != true)
      {
        return;
      }

      string name = dialog.Kind.PartName(dialog.Values, dialog.Preset, Localization.Get);
      string path;
      try
      {
        path = DeepNestLib.IO.PartShapes.Write(DeepNestLib.IO.PartShapes.DefaultFolder, name, dialog.Kind, dialog.Values, this.unitsMm);
      }
      catch (Exception ex)
      {
        MessageBox.Show(ex.GetBaseException().Message, "SheetNest", MessageBoxButton.OK, MessageBoxImage.Warning);
        return;
      }

      DeepNestLib.IO.ShapeRecord.Of(dialog.Kind, dialog.Typed, dialog.Preset, this.unitsMm, dialog.FitSheet != null).SaveFor(path);

      // A shape that fills the sheets has no count until a nest has put some on.
      void Take(IDetailLoadInfo row, bool replace)
      {
        if (dialog.FillSheets)
        {
          row.FillSheets = true;
          row.Quantity = 0;
          row.Extra = 0;
          row.MirrorQuantity = 0;
        }
        else
        {
          row.Quantity = replace || row.FillSheets ? dialog.Quantity : row.Quantity + dialog.Quantity;
          row.FillSheets = false;

          // A blank drawn for its sheet goes on that sheet first, before the job's other parts can take it.
          if (dialog.FitSheet != null)
          {
            row.Priority = 1;
          }
        }
      }

      if (editing != null)
      {
        // The row keeps its place, colour and settings; only what it draws changes.
        editing.Path = path;
        Take(editing, true);
        this.ApplyPartColours(doc.ProjectInfo.DetailLoadInfos);
        this.partsListView.Items.Refresh();
      }
      else
      {
        // The same shape again is more of the same part, not a second row drawing the same file.
        IDetailLoadInfo Row() => doc.ProjectInfo.DetailLoadInfos.LastOrDefault(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase));
        if (Row() is IDetailLoadInfo existing)
        {
          Take(existing, false);
        }
        else
        {
          await doc.AddPartFilesAsync(new[] { path });
          if (this.isClosed || !this.IsLoaded)
          {
            return;
          }

          if (Row() is IDetailLoadInfo added)
          {
            Take(added, true);
          }

          this.ApplyPartColours(doc.ProjectInfo.DetailLoadInfos);
        }
      }

      doc.IsDirty = true;
      UpdateSummaryBadges();

      // Tape is drawn for a sheet: that sheet goes into the job, one per blank, and the nest starts at once.
      // A changed blank takes the sheet it brought along with it, when that sheet is still in the job.
      if (dialog.FitSheet is (double sheetLength, double sheetWidth) && !dialog.FillSheets)
      {
        int width = (int)Math.Round(sheetLength), height = (int)Math.Round(sheetWidth);
        var brought = editing != null && was.ForSheet ? this.SheetBroughtBy(doc, was) : null;
        if (brought != null)
        {
          if (lastNestConsumed != null)
          {
            ClearNestResult(); // its stock comes back first, so the count set here is the one that stays
          }

          brought.Width = width;
          brought.Height = height;
          brought.Quantity = dialog.Quantity;
          this.sheetsListView.Items.Refresh();
        }
        else
        {
          this.AddSheetOfSize(width, height, dialog.Quantity, unlimited: false, priority: 1);
        }

        this.SetCurrentMode(WorkflowMode.Nesting);
        this.OnNest(this.btnStartNest, e);
      }
    }

    /// <summary>The sheet a blank drawn for a sheet brought into the job: of the size typed then, first in
    /// line (priority 1). Null when the operator has since changed or removed it.</summary>
    private ISheetLoadInfo SheetBroughtBy(NestProjectViewModel doc, DeepNestLib.IO.ShapeRecord was)
    {
      if (was.Kind?.Fit is not (int length, int width))
      {
        return null;
      }

      var typed = was.ValuesIn(this.unitsMm);
      int w = (int)Math.Round(typed[length]), h = (int)Math.Round(typed[width]);
      return doc.ProjectInfo.SheetLoadInfos.LastOrDefault(s => s.Width == w && s.Height == h && s.Priority == 1 && !s.Unlimited);
    }

    /// <summary>
    /// A part double-clicked on a layout: asks for its new name and gives it to every row drawing that part.
    /// The name shows on the layout, in the DXF and in the report; the drawing keeps its file name. An empty
    /// name, or the file's own, goes back to the file's name.
    /// </summary>
    private void OnPartRenameRequested(object sender, string drawing)
    {
      if (ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return;
      }

      var rows = doc.ProjectInfo.DetailLoadInfos.Where(r => string.Equals(r.Path, drawing, StringComparison.OrdinalIgnoreCase)).ToList();
      if (rows.Count == 0)
      {
        return;
      }

      string fileName = System.IO.Path.GetFileNameWithoutExtension(drawing);
      string current = rows.Select(r => r.DisplayName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? fileName;
      string typed = AskText(Localization.Get("Title_RenamePart"), Localization.Format("Prompt_RenamePart", System.IO.Path.GetFileName(drawing)), current);
      if (typed == null)
      {
        return;
      }

      typed = typed.Trim();
      string name = typed.Length == 0 || typed == fileName ? null : typed;
      foreach (var row in rows)
      {
        row.DisplayName = name;
      }

      doc.IsDirty = true;
      this.ApplyPartColours(doc.ProjectInfo.DetailLoadInfos);
      this.dxfViewer?.RefreshRender();
      this.nestDxfViewer?.RefreshRender();
      this.RefreshLayoutStrip();
    }

    /// <summary>A one-line question: the text typed, or null when cancelled.</summary>
    private string AskText(string title, string prompt, string text)
    {
      var box = new TextBox { Text = text ?? string.Empty, MinWidth = 320, Margin = new Thickness(0, 6, 0, 12) };
      var ok = new Button { Content = Localization.Get("Btn_OK"), IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
      var cancel = new Button { Content = Localization.Get("Btn_Cancel"), IsCancel = true, MinWidth = 90 };
      var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
      buttons.Children.Add(ok);
      buttons.Children.Add(cancel);
      var panel = new StackPanel { Margin = new Thickness(16) };
      panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
      panel.Children.Add(box);
      panel.Children.Add(buttons);
      var window = new Window
      {
        Title = title,
        Content = panel,
        Owner = this,
        SizeToContent = SizeToContent.WidthAndHeight,
        ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        ShowInTaskbar = false,
      };
      ok.Click += (_, __) => window.DialogResult = true;
      window.Loaded += (_, __) =>
      {
        box.Focus();
        box.SelectAll();
      };
      return window.ShowDialog() == true ? box.Text : null;
    }

    private void OnPartsListDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
      // MouseDoubleClick fires even for double-clicks on the qty spinner's repeat arrows or the ✕
      // button inside a row (WPF class handler with handledEventsToo) — and those clicks don't move
      // the selection, so acting on SelectedItem could edit the WRONG part. Walk up from the actual
      // click target: ignore clicks on interactive controls, and edit the row that was hit.
      var d = e.OriginalSource as System.Windows.DependencyObject;
      while (d != null && !(d is ListViewItem))
      {
        if (d is System.Windows.Controls.Primitives.ButtonBase || d is Xceed.Wpf.Toolkit.IntegerUpDown)
        {
          return;
        }

        d = System.Windows.Media.VisualTreeHelper.GetParent(d);
      }

      if (d is ListViewItem item && item.DataContext is IDetailLoadInfo part)
      {
        // A shape the program drew opens its shape dialog, to change the shape; turning, priority and the
        // rest stay on the "..." button.
        if (DeepNestLib.IO.ShapeRecord.LoadFor(part.Path) is DeepNestLib.IO.ShapeRecord shape)
        {
          _ = this.RunShapeDialog(part, shape, e);
        }
        else
        {
          OpenEditPart(part);
        }
      }
    }

    private void OpenEditPart(IDetailLoadInfo part)
    {
      if (this.isClosed || !this.IsLoaded)
      {
        return;
      }

      var cfg = ViewModel.SvgNestConfigViewModel.SvgNestConfig;
      var dialog = new EditPartWindow(part, cfg.Rotations, System.Math.Max(0, cfg.Spacing))
      {
        Owner = this,
      };
      if (dialog.ShowDialog() != true)
      {
        return;
      }

      // Each axis ticked differently from now is one more flip of the file, which undoes itself the same way.
      var wanted = dialog.WantedFlip;
      foreach (var axis in new[] { PartFlip.LeftRight, PartFlip.UpDown })
      {
        if ((wanted & axis) != (part.Flip & axis))
        {
          this.FlipPart(part, axis);
        }
      }

      // A new name reaches the layout, the DXF and the report through the job's name list.
      if (ViewModel?.ActiveDocument is NestProjectViewModel edited)
      {
        this.ApplyPartColours(edited.ProjectInfo.DetailLoadInfos);
        this.dxfViewer?.RefreshRender();
        this.nestDxfViewer?.RefreshRender();
      }

      this.partsListView.Items.Refresh(); // plain (non-observable) fields may have changed
      this.UpdateSummaryBadges(); // "Fill the sheets" may have been ticked: the fill switch shows from two such parts
    }

    /// <summary>
    /// The rows of the job as the engine takes them: a counted row as its quantity plus spares, a second, mirrored
    /// population for its mirrored count, a row that fills the sheets as one copy marked to fill. Rows left out or
    /// without a drawing are not sent, nor a population of none.
    /// </summary>
    private List<RasterPartInfo> Populations(IProjectInfo project)
    {
      return project.DetailLoadInfos
        .Where(o => o.IsIncluded && !string.IsNullOrWhiteSpace(o.Path))
        .SelectMany(o =>
        {
          var cc = o.EffectiveCommonCutting;
          string commonCuttingDomain = CommonCuttingDomainOf(o);
          bool directCommonCutting = RequiresMergedLinesForDirectCommonCutting(o);
          if (o.FillSheets)
          {
            // No count: the engine offers as many as the stock has room for, after every counted part.
            return new List<RasterPartInfo>
            {
              new RasterPartInfo
              {
                Path = o.Path,
                Quantity = 1,
                Fill = true,
                Rotations = o.Rotations,
                Priority = o.Priority,
                Spacing = o.Spacing,
              },
            };
          }

          var populations = new List<RasterPartInfo>
          {
            new RasterPartInfo
            {
              Path = o.Path,
              Quantity = o.Quantity + o.Extra,               // required + spares
              Rotations = o.Rotations,                       // -1 = engine default
              Priority = o.Priority,                         // higher nests first
              Spacing = o.Spacing,                           // kept to whoever it cannot share a cut with; -1 = job default
              Cc = cc,
              CommonCuttingDomain = commonCuttingDomain,
              RequiresMergedLines = directCommonCutting,
            },
          };

          if (o.MirrorQuantity > 0)
          {
            // Second population of the SAME part, nested X-flipped (left/right-hand pairs).
            populations.Add(new RasterPartInfo
            {
              Path = o.Path,
              Quantity = o.MirrorQuantity,
              Rotations = o.Rotations,
              Priority = o.Priority,
              Spacing = o.Spacing,
              Cc = cc,
              CommonCuttingDomain = commonCuttingDomain,
              RequiresMergedLines = directCommonCutting,
              Mirrored = true,
            });
          }

          // A row whose parts are all cut (see CutSheets) asks for none of a kind; the engine is not asked for zero.
          populations.RemoveAll(p => p.Quantity <= 0);
          return populations;
        })
        .ToList();
    }

    /// <summary>
    /// The Nest button: the engine run <see cref="NestRepeats"/> times, each on new seeds (2026-12-03, the user:
    /// "run Sparrow 4 times and pick the best"). Every run is a row of the variants list; when the series ends
    /// its best is shown. Stopping, an engine failure or an error ends the series. A fill from an offcut runs once.
    /// </summary>
    private async void OnNest(object sender, RoutedEventArgs e)
    {
      if (this.nestCts != null)
      {
        return;
      }

      int runs = this.pendingFillMinShare != null ? 1 : this.NestRepeats;
      int firstRow = this.finishedNests + 1;
      bool fill = this.pendingFillMinShare != null;
      for (int run = 1; run <= runs; run++)
      {
        this.nestRunLabel = runs > 1 ? Localization.Format("Nest_RunOf", run, runs) + "  ·  " : string.Empty;
        if (!await this.NestOnce(run, runs))
        {
          break;
        }
      }

      this.nestRunLabel = string.Empty;
      if (runs > 1)
      {
        this.ShowSeriesBest(firstRow, fill);
      }
    }

    /// <summary>The list is best first: the series' best (rows from <paramref name="firstRow"/> on) becomes the nest on screen, as a click on its row would.</summary>
    private void ShowSeriesBest(int firstRow, bool fill)
    {
      if (this.nestRuns.FirstOrDefault(r => r.RunNumber >= firstRow && r.Result != null) is { } best
        && (ViewModel.ActiveDocument as NestProjectViewModel)?.ProjectInfo is { } project)
      {
        this.ShowNestResult(project, best.Result, fill);
        this.runsListView.SelectedItem = best;
        this.runsListView.ScrollIntoView(best);
      }
    }

    /// <summary>Runs one press makes (the "×" field beside the button), 1 to 20.</summary>
    private int NestRepeats => System.Math.Clamp(this.nestRepeatsUpDown?.Value ?? 1, 1, 20);

    private void OnNestRepeatsChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
      // The XAML's Value="1" fires this while the window is built, before the saved number is read.
      if (this.loadingRepeats || !this.IsLoaded)
      {
        return;
      }

      var session = SessionState.Load();
      session.NestRepeats = this.NestRepeats;
      session.Save();
    }

    /// <summary>One run of the engine over the job; false when the series should stop (stopped, failed).</summary>
    private async Task<bool> NestOnce(int run, int runs)
    {
      // Set by "fill an offcut" for this one run: fill the stock with the parts instead of nesting a count.
      double? fillMinShare = this.pendingFillMinShare;
      this.pendingFillMinShare = null;
      this.nestStopsSeries = false;

      // The button pressed says what kind of nest this is: a draft for a quote, or the layout to cut. Both
      // are read from the operator's profile file now, so an edit to it counts from this press on.
      var runEffort = this.nestMode == 1
        ? DeepNestSharp.RasterNest.NestEffort.Draft
        : DeepNestSharp.RasterNest.NestEffort.Fast;
      string profileError = DeepNestSharp.RasterNest.NestProfiles.Load(
        System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "SheetNest"));
      if (profileError != null)
      {
        ViewModel.MessageService.DisplayMessageBox(
          Localization.Format("Msg_ProfileFileBad", DeepNestSharp.RasterNest.NestProfiles.FileName, profileError),
          Localization.Get("Title_Nest"),
          DeepNestLib.MessageBoxIcon.Warning);
      }

      this.lastRunWasDraft = runEffort == DeepNestSharp.RasterNest.NestEffort.Draft;
      this.lastRunEngine = EngineLabel(CurrentEngine);
      this.lastRunMode = this.nestMode;
      this.lastRunEngineKey = CurrentEngine;
      this.lastRunFillShare = fillMinShare;

      // If there is already a nest result, discard it and return the sheets it used to the stock
      // before recalculating from scratch.
      if (!ViewModel.NestMonitorViewModel.TopNestResults.IsEmpty || lastNestConsumed != null)
      {
        ClearNestResult();
      }

      // SheetNest has ONE engine: sparrow, run as a bundled native subprocess.
      var project = (ViewModel.ActiveDocument as NestProjectViewModel)?.ProjectInfo;
      if (project == null || project.DetailLoadInfos.Count == 0)
      {
        ViewModel.MessageService.DisplayMessageBox(Localization.Get("Msg_AddPartsFirst"), Localization.Get("Title_Nest"), DeepNestLib.MessageBoxIcon.Information);
        this.nestStopsSeries = true;
        return false;
      }

      // Read the UI-bound project data on the UI thread, then do the heavy nest off-thread so the app
      // stays responsive (it was freezing because the whole nest ran on the UI thread).

      var parts = this.Populations(project);
      // EVERY sheet entry participates. For each sheet the engine packs the pending work onto every size
      // still in stock and cuts whichever filled most of its own sheet, so list order decides nothing; a
      // size marked Unlimited never runs down, and its Quantity is carried along only to be ignored.
      bool fillToMaximum = project.FillToMaximum;
      bool fromRight = this.nestFromRight;
      var stockRows = project.SheetLoadInfos
        .Where(s => s.Width > 0 && s.Height > 0 && (s.Unlimited || s.Quantity > 0))
        .ToList();
      var sheetStock = stockRows
        .Select(s => (s.Width, s.Height, s.Quantity, s.Unlimited, s.Priority))
        .ToList();
      if (sheetStock.Count == 0)
      {
        ViewModel.MessageService.DisplayMessageBox(Localization.Get("Msg_AddSheetsFirst"), Localization.Get("Title_Nest"), DeepNestLib.MessageBoxIcon.Information);
        this.nestStopsSeries = true;
        return false;
      }

      // Sheets read from a drawing (offcuts of any shape) go to the engine with their outline. The drawing is
      // read again on every nest, as the parts are, so a file that has gone stops the nest and says which.
      var sheetShapes = new List<DeepNestLib.INfp>();
      foreach (var row in stockRows)
      {
        DeepNestLib.INfp shape = null;
        if (!string.IsNullOrEmpty(row.ShapePath))
        {
          try
          {
            shape = DeepNestLib.IO.SheetShape.Load(row.ShapePath, row.ShapeTurns);

            // The drawing may have been changed since it was added: its box is the row's size.
            row.Width = Math.Max(1, (int)Math.Round(shape.MaxX));
            row.Height = Math.Max(1, (int)Math.Round(shape.MaxY));
            sheetStock[sheetShapes.Count] = (row.Width, row.Height, row.Quantity, row.Unlimited, row.Priority);
          }
          catch (Exception ex)
          {
            ViewModel.MessageService.DisplayMessageBox(
              Localization.Format("Msg_SheetShapeUnreadable", System.IO.Path.GetFileName(row.ShapePath), ex.GetBaseException().Message),
              Localization.Get("Title_Nest"),
              DeepNestLib.MessageBoxIcon.Warning);
            this.nestStopsSeries = true;
            return false;
          }
        }

        sheetShapes.Add(shape);
      }

      // Total sheets the job may use — only meaningful when every size is counted, which is why the
      // warning that quotes it is skipped once a size is unlimited.
      int sheetQty = sheetStock.Sum(s => s.Quantity);
      var config = ViewModel.SvgNestConfigViewModel.SvgNestConfig;
      int rotations = config.Rotations;
      double spacing = config.Spacing;          // part spacing (drawing units = inches)
      double margin = config.SheetSpacing;      // sheet edge margin

      // The nester is the external sparrow engine (a bundled native binary). It must be present.
      string sparrowExe = ResolveSparrowExe();
      if (sparrowExe == null)
      {
        ViewModel.MessageService.DisplayMessageBox(
          Localization.Get("Msg_NoEngine"),
          "Nest",
          DeepNestLib.MessageBoxIcon.Warning);
        return false;
      }

      // Both buttons rest while a nest runs: either would only start a second one.
      this.btnStartNest.IsEnabled = false;
      this.btnNestMode.IsEnabled = false;
      this.btnNestAll.IsEnabled = false;
      this.btnNestAllV2.IsEnabled = false;

      nestCts = new System.Threading.CancellationTokenSource();
      this.cancelNestButton.Content = Localization.Get("Btn_StopNest");
      this.cancelNestButton.IsEnabled = true;
      this.cancelNestButton.Visibility = Visibility.Visible;
      this.nestPhaseText.Text = this.nestRunLabel + Localization.Format("Nest_Running", "0:00");
      this.nestPhaseText.Visibility = Visibility.Visible;

      // A stopwatch + timer keep the elapsed clock ticking between engine reports (the engine only reports
      // on sheet/density events, which can be seconds apart).
      this.nestStopwatch = System.Diagnostics.Stopwatch.StartNew();
      this.nestTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
      this.nestTimer.Tick += (_, __) => this.RenderNestProgress();
      this.nestTimer.Start();

      // The status just shows the elapsed clock (the DispatcherTimer keeps it ticking); the engine's per-sheet
      // reports aren't needed for that, but we still refresh on each so the clock updates promptly.
      var nestProgress = new System.Progress<(int Placed, int Total, int Sheet, double Density)>(_ =>
      {
        this.RenderNestProgress();
      });

      bool nestSucceeded = false;
      bool engineFailed = false;
      try
      {
        // Hidden end-to-end test hook for the crash reporter (set SHEETNEST_CRASH_TEST=1).
        if (System.Environment.GetEnvironmentVariable("SHEETNEST_CRASH_TEST") == "1")
        {
          throw new System.InvalidOperationException("Synthetic crash for testing the problem-report dialog.");
        }

        var token = nestCts.Token;

        // Hand the per-part spacings to the viewer BEFORE showing the result, so manual nesting
        // and intermediate candidates enforce the same clearances and part colors.
        this.ApplyPartColours(project.DetailLoadInfos);

        if (this.dxfViewer != null)
        {
          this.dxfViewer.DefaultPartSpacing = System.Math.Max(0, spacing);
          this.dxfViewer.SheetEdgeMargin = System.Math.Max(0, margin);
          this.dxfViewer.OffcutOptions = this.CurrentOffcutOptions();
          this.dxfViewer.PartSpacings = parts
            .GroupBy(p => p.Path, System.StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
              g => g.Key,
              g => g.Min(p => p.Spacing >= 0 ? p.Spacing : System.Math.Max(0, spacing)),
              System.StringComparer.OrdinalIgnoreCase);
        }

        if (this.nestDxfViewer != null)
        {
          this.nestDxfViewer.DefaultPartSpacing = System.Math.Max(0, spacing);
          this.nestDxfViewer.SheetEdgeMargin = System.Math.Max(0, margin);
          this.nestDxfViewer.OffcutOptions = this.CurrentOffcutOptions();
          this.nestDxfViewer.PartSpacings = this.dxfViewer?.PartSpacings;
        }

        // The search's work in progress is only DRAWN, sheet by sheet as it goes. It used to be added to the
        // variants list too, one row per try per sheet, so the list mixed a first sheet on its own (7 of 24
        // parts, "68%") with finished nests, and a partial nest looked better than the finished one.
        Action<INestResult> candidateCallback = candidateResult =>
        {
          this.Dispatcher.BeginInvoke(new Action(() =>
          {
            if (candidateResult == null || this.nestDxfViewer == null || this.nestCts == null) return;
            this.nestDxfViewer.Result = candidateResult;
            this.nestPreviewMetricsText.Text = Localization.Format(
              "Nest_LivePreview",
              candidateResult.TotalPlacedCount,
              candidateResult.TotalPartsCount,
              candidateResult.UsedSheets.Count);
          }));
        };

        // Sheets no try of the engine could lay, noted by the work started below (and only by it).
        // Taken here, once the run really starts: a press stopped by a check above costs the engine no seeds.
        // A repeat takes the row's seeds and leaves the engine's own counter where it was.
        this.runSeedOffset = this.seedOffsetOverride ?? NextSeedOffset(this.runSeedOffsets, this.LastRunKey);
        this.seedOffsetOverride = null;
        var engineFailures = EngineFailures.Collect();
        INestResult repeated = null;
        double repeatedSeconds = 0;
        var (result, error) = await Task.Run(() =>
        {
          // The sparrow engine: dense collision-separation nesting, per-sheet, corner-compacted, with
          // pattern replication across identical sheets. Works in real drawing units (no raster grid).
          // perSheetBudgetSec no longer bounds the search: how hard a sheet is searched is the operator's
          // effort setting, in iterations, so two machines agree on the nest and only the clock differs. What
          // survives here is the scale for the watchdog that kills a hung engine process.
          // Common cutting rides along on each part's own mode; there is no job-wide flag to keep in step.
          double unitScale = this.unitsMm ? CommonLineDefaults.InchesToMillimeters : 1.0;
          if (fillMinShare is double minShare)
          {
            var piece = sheetStock[0];
            var filled = SparrowNestService.Fill(
              parts,
              piece.Width,
              piece.Height,
              piece.Quantity,
              rotations,
              spacing,
              margin,
              minShare,
              5,
              sparrowExe,
              out string fillError,
              token,
              nestProgress,
              runEffort,
              geometryTolerance: CommonLineDefaults.DefaultGeometryToleranceInches * unitScale,
              commonLineGap: config.CommonLineGapInches * unitScale,
              commonLineMaxClusterParts: config.CommonLineMaxClusterParts,
              candidateCallback: candidateCallback,
              seedOffset: this.runSeedOffset,
              fromRight: fromRight);
            return (filled, fillError == SparrowNestService.NothingFits
              ? Localization.Format("Msg_FillNothing", piece.Width, piece.Height)
              : fillError);
          }

          var r = SparrowNestService.Nest(
            parts,
            sheetStock,
            rotations,
            spacing,
            margin,
            5,
            sparrowExe,
            out string err,
            token,
            nestProgress,
            geometryTolerance: CommonLineDefaults.DefaultGeometryToleranceInches * unitScale,
            commonLineGap: config.CommonLineGapInches * unitScale,
            effort: runEffort,
            commonLineMaxClusterParts: config.CommonLineMaxClusterParts,
            candidateCallback: candidateCallback,
            seedOffset: this.runSeedOffset,
            stockShapes: sheetShapes,
            fillAsKit: !fillToMaximum,
            fromRight: fromRight);

          // An order of several identical products is also laid as one sheet repeated and the rest (2026-12-04,
          // the user: "show both, it depends"): its own row in the variants list, once per press.
          // Only where repeats can pay: at least three sheets (two repeated and the rest) and as many products.
          if (r != null && run == runs && !token.IsCancellationRequested && r.UsedSheets.Count >= 3 && SparrowNestService.Products(parts) >= 3)
          {
            var repeatWatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
              repeated = SparrowNestService.RepeatedSheets(
              parts,
              sheetStock,
              sheetShapes,
              rotations,
              spacing,
              margin,
              5,
              sparrowExe,
              out _,
              token,
              runEffort,
              geometryTolerance: CommonLineDefaults.DefaultGeometryToleranceInches * unitScale,
              commonLineGap: config.CommonLineGapInches * unitScale,
              commonLineMaxClusterParts: config.CommonLineMaxClusterParts,
              seedOffset: this.runSeedOffset,
              fromRight: fromRight);
            }
            catch (Exception ex) when (IsCancellation(ex))
            {
              repeated = null; // stopped while the repeats were searched: the nest itself stands
            }

            repeatedSeconds = repeatWatch.Elapsed.TotalSeconds;
          }

          return (r, err);
        });

        EngineFailures.StopCollecting();

        // Stopped with nothing to show: a protocol v2 engine is killed and answers null without throwing, which
        // must read as a stop, not as a failed engine. "All engines" used to go on to the next engine (2026-12-18,
        // the user: "если запустить все движки и нажать отмену - ничего не выйдет, запускается следующий движок").
        if (result == null && token.IsCancellationRequested)
        {
          throw new OperationCanceledException(token);
        }

        if (engineFailures.Count > 0)
        {
          engineFailed = true;
          EngineStats.NoteFailure(this.LastRunKey);
          this.ShowEngineFailure(engineFailures);
          if (result == null)
          {
            return false;
          }
        }
        else if (result == null)
        {
          ViewModel.MessageService.DisplayMessageBox(error ?? Localization.Get("Msg_NoResult"), Localization.Get("Title_Nest"), DeepNestLib.MessageBoxIcon.Information);
          return false;
        }

        nestSucceeded = true;

        if (fillMinShare != null)
        {
          this.TakeFillQuantities(project, result);
        }

        this.ShowNestResult(project, result, fillMinShare != null);
        this.AddFinishedNest(result);
        this.NoteRunStats(project, result);
        if (repeated != null)
        {
          // Beside the nest, as a row of its own; the better of the two goes on screen (2026-12-04, the user:
          // "13 + 1 is easier to cut and a sheet less, why is the ordinary one selected?").
          var shown = this.runsListView.SelectedItem;
          this.AddFinishedNest(repeated, repeatedSeconds);
          var nestRow = this.nestRuns.FirstOrDefault(r => ReferenceEquals(r.Result, result));
          var repeatedRow = this.nestRuns.FirstOrDefault(r => ReferenceEquals(r.Result, repeated));
          if (repeatedRow != null && (nestRow == null || CompareRuns(repeatedRow, nestRow) >= 0))
          {
            this.ShowNestResult(project, repeated, fillMinShare != null);
            this.runsListView.SelectedItem = repeatedRow;
            this.runsListView.ScrollIntoView(repeatedRow);
          }
          else
          {
            this.runsListView.SelectedItem = shown;
          }
        }

        // Not enough sheets for the whole order? Say so clearly — don't let a partial nest pass as done.
        // With an unlimited size in the stock the job never ran OUT of sheets, so telling the operator to
        // raise a quantity would send them to change a number that is already ignored: the only way a part
        // is left over then is that no sheet size is big enough to hold it.
        // After an engine failure the parts left over are the failed sheet's: no shortage to report.
        int unplacedCount = result.UnplacedParts?.Count ?? 0;
        if (unplacedCount > 0 && engineFailures.Count == 0 && run == runs)
        {
          bool anyUnlimited = project.SheetLoadInfos.Any(s => s.Unlimited);

          // The stock ran out: lay what is left on virtual standard sheets, to say how many to buy. Shown with the
          // "not enough material" button and in the report; nothing of it is cut or exported.
          string toBuy = string.Empty;
          if (!anyUnlimited && await this.VirtualNestFor(result) is INestResult shortfall)
          {
            var (vw, vh) = this.VirtualSheetSize;
            toBuy = " " + Localization.Format("Msg_VirtualHint", shortfall.UsedSheets.Count, vw, vh);
            this.ShowVirtualSheets(result);
            this.RefreshShortageButton();
          }

          ViewModel.MessageService.DisplayMessageBox(
            anyUnlimited
              ? Localization.Format("Msg_PartsDoNotFit", unplacedCount)
              : Localization.Format("Msg_NotEnoughSheets", unplacedCount, sheetQty) + toBuy,
            anyUnlimited ? Localization.Get("Title_PartsDoNotFit") : Localization.Get("Title_NotEnoughSheets"),
            DeepNestLib.MessageBoxIcon.Warning);
        }
      }
      catch (System.Exception cancelEx) when (IsCancellation(cancelEx))
      {
        // User pressed Cancel: not an error — discard everything and return to idle. Cancellations
        // can also arrive WRAPPED: a Parallel.For without the token in its options bundles the
        // workers' OperationCanceledExceptions into an AggregateException (user-reported crash
        // dialog on Cancel during the tail sweep).
        this.nestPhaseText.Text = Localization.Get("Nest_Cancelled");
        this.nestStopsSeries = true;
        if (this.nestRuns.Count > 0 && this.runsListView.SelectedItem == null)
        {
          this.runsListView.SelectedItem = this.nestRuns[0];
        }
      }
      catch (System.Exception ex)
      {
        // A third-party DXF the importer chokes on (or an engine bug) must never kill the app —
        // this async void handler would otherwise crash the process (real-world user report).
        // Log it, offer the consent-based GitHub report, and stay alive.
        CrashReporter.Show(ex, "nest", this);
        this.nestStopsSeries = true;
      }
      finally
      {
        string elapsed = NestElapsed();
        this.nestTimer?.Stop();
        this.nestTimer = null;
        this.nestStopwatch?.Stop();
        this.nestStopwatch = null;

        this.cancelNestButton.Visibility = Visibility.Collapsed;

        // Keep the final time on screen after a successful nest; keep "Nest cancelled" if cancelled;
        // otherwise (error) clear the status text.
        if (nestSucceeded)
        {
          CommonLineFallbackNotice[] commonLineFallbacks;
          lock (SparrowNestService.DiagCommonLineFallbacks)
          {
            commonLineFallbacks = SparrowNestService.DiagCommonLineFallbacks.ToArray();
          }

          // Say what common cutting actually managed. Giving a group up used to be completely silent,
          // so a job could come out with no shared cuts on it and look exactly like a job that never
          // had any to make.
          string seams = SparrowNestService.DiagSeamsSnapped > 0
              || SparrowNestService.DiagSeamsGivenUp > 0
              || commonLineFallbacks.Length > 0
            ? Localization.Format("Nest_SharedCuts", SparrowNestService.DiagSeamsSnapped)
              + (SparrowNestService.DiagSeamsGivenUp > 0
                ? Localization.Format("Nest_GivenUp", SparrowNestService.DiagSeamsGivenUp)
                : string.Empty)
              + (commonLineFallbacks.Length > 0
                ? Localization.Format("Nest_KeptNormal", commonLineFallbacks.Select(notice => notice.Drawing).Distinct(StringComparer.OrdinalIgnoreCase).Count())
                : string.Empty)
            : string.Empty;

          this.nestPhaseText.Text = this.nestRunLabel + Localization.Format("Nest_Done", elapsed, seams);

          if (commonLineFallbacks.Length > 0 && run == runs)
          {
            ViewModel.MessageService.DisplayMessageBox(
              CommonLineFallbackMessage(commonLineFallbacks),
              Localization.Get("Title_CommonLine"),
              DeepNestLib.MessageBoxIcon.Warning);
          }

        }
        else if (this.nestPhaseText.Text != Localization.Get("Nest_Cancelled"))
        {
          this.nestPhaseText.Visibility = Visibility.Collapsed;
        }

        // Stop ends a whole series, also when the run still kept what it had found before the stop.
        if (nestCts.IsCancellationRequested)
        {
          this.nestStopsSeries = true;
        }

        nestCts.Dispose();
        nestCts = null;
        this.btnStartNest.IsEnabled = true;
        this.btnNestMode.IsEnabled = true;
        this.btnNestAll.IsEnabled = true;
        this.btnNestAllV2.IsEnabled = true;
      }

      return nestSucceeded && !engineFailed;
    }

    /// <summary>A nest becomes the one on screen: the fill rows' counts, the results list, the viewer and the
    /// "used / in stock" badges.</summary>
    private void ShowNestResult(IProjectInfo project, INestResult result, bool fill)
    {
      if (!fill)
      {
        this.CountFilledRows(project, result);
      }

      // Show it in the results list + viewer + status bar so utilization / placed / sheets / fitness /
      // time all appear. The result must be IN TopNestResults first, otherwise the list's two-way
      // SelectedItem binding resets the selection (and the stats) back to null.
      var vm = ViewModel.NestMonitorViewModel;
      vm.TopNestResults.SetSingleResult(result);
      vm.SelectedItem = result;

      if (this.nestDxfViewer != null)
      {
        this.nestDxfViewer.Result = result;
      }

      // What this nest used, by size, for the "used / in stock" badges. The quantities stay as entered: taking
      // them off summed up over several nests (a sheet added after one nest came on top of the ones it held)
      // and the operator could not tell what was in stock. Sheets go for good only when cut (CutSheets).
      var used = new Dictionary<(int W, int H), int>();
      foreach (var sp in result.UsedSheets)
      {
        var key = ((int)System.Math.Round(sp.Sheet.WidthCalculated), (int)System.Math.Round(sp.Sheet.HeightCalculated));
        used[key] = used.TryGetValue(key, out int n) ? n + 1 : 1;
      }

      lastNestConsumed = ConsumeStock(project.SheetLoadInfos, used);
      project.SheetsKeptWhole = true;
      this.sheetsListView.Items.Refresh();
      this.UpdateNestedInfo(result);
    }

    /// <summary>Renders the live nest status: just the elapsed clock (no progress bar — a global % can't be
    /// known accurately). The final time is kept on screen when the nest ends.</summary>
    private void RenderNestProgress()
    {
      this.nestPhaseText.Text = this.nestRunLabel + Localization.Format("Nest_Running", NestElapsed());
    }

    /// <summary>Elapsed nest time as m:ss (0:00 if the stopwatch isn't running).</summary>
    private string NestElapsed()
    {
      return this.nestStopwatch is { } sw
        ? FormattableString.Invariant($"{(int)sw.Elapsed.TotalMinutes}:{sw.Elapsed.Seconds:00}")
        : "0:00";
    }

    /// <summary>Locates the external quality engine: SHEETNEST_SPARROW env var, else sparrow.exe beside the app.</summary>
    private static string ResolveSparrowExe()
    {
      var env = System.Environment.GetEnvironmentVariable("SHEETNEST_SPARROW");
      if (!string.IsNullOrWhiteSpace(env) && System.IO.File.Exists(env))
      {
        return env;
      }

      if (otherEngine != null && System.IO.File.Exists(otherEngine))
      {
        return otherEngine;
      }

      if (SparrowNestService.UseRNestEngine)
      {
        // Same command line, same job and solution files; falls back to sparrow if it is not installed.
        var rnest = System.IO.Path.Combine(System.AppContext.BaseDirectory, SparrowNestService.RNestEngineExe);
        if (System.IO.File.Exists(rnest))
        {
          return rnest;
        }
      }

      var beside = System.IO.Path.Combine(System.AppContext.BaseDirectory, "sparrow.exe");
      return System.IO.File.Exists(beside) ? beside : null;
    }

    /// <summary>RNest ships beside the app only when it was built (it needs Rust); without it the menu
    /// offers Sparrow's two modes alone.</summary>
    private static bool RNestInstalled
      => System.IO.File.Exists(System.IO.Path.Combine(System.AppContext.BaseDirectory, SparrowNestService.RNestEngineExe));

    /// <summary>The menu's key for RNest; Sparrow is null, any other engine its full path.</summary>
    private const string RNestKey = "rnest";

    /// <summary>An engine from the "engines" folder beside the app, picked in the Nest menu; null = Sparrow or RNest.</summary>
    private static string? otherEngine;

    /// <summary>Engines that are neither Sparrow nor RNest (engine-kit agents' work, 2026-11-18): every .exe in
    /// the "engines" folder beside the app, by name. Each speaks the same job.json protocol.</summary>
    private static IReadOnlyList<string> OtherEngines()
    {
      string dir = System.IO.Path.Combine(System.AppContext.BaseDirectory, "engines");
      try
      {
        return System.IO.Directory.Exists(dir)
          ? System.IO.Directory.GetFiles(dir, "*.exe").OrderBy(p => System.IO.Path.GetFileName(p), System.StringComparer.OrdinalIgnoreCase).ToList()
          : new List<string>();
      }
      catch (System.Exception ex) when (ex is System.IO.IOException || ex is System.UnauthorizedAccessException)
      {
        return new List<string>();
      }
    }

    /// <summary>The default engine's exe in the "engines" folder (<see cref="SessionState.DefaultEngineName"/>);
    /// null when it is not installed, and then Sparrow stays the default.</summary>
    private static string? DefaultEngine()
      => OtherEngines().FirstOrDefault(p => string.Equals(EngineFailures.EngineName(p), SessionState.DefaultEngineName, System.StringComparison.OrdinalIgnoreCase));

    /// <summary>The engine the Nest button runs, as a menu key.</summary>
    private static string? CurrentEngine => otherEngine ?? (SparrowNestService.UseRNestEngine ? RNestKey : null);

    /// <summary>The arrow beside Nest: Nest for each engine installed and one Draft, Sparrow's (the user,
    /// 2026-11-17: two with Sparrow alone, four with RNest; 2026-11-18: Nest for each engine in the "engines"
    /// folder, and "Sparrow only" for Draft: a draft is for the report's area and cut length, and Sparrow's,
    /// at most 2.8 s, came out 4.4 % longer than the best layout on average, opus's 1 % but up to 16 s and
    /// with overlaps, RNest's and dsh's 9 and 13 %). Draft first (2026-11-19). Picking one remembers it; the
    /// button runs it. Last, the engines' statistics.</summary>
    private void OnNestModeMenu(object sender, RoutedEventArgs e)
    {
      var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = this.btnNestMode, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
      var engines = new List<string?> { null };
      if (RNestInstalled)
      {
        engines.Add(RNestKey);
      }

      engines.AddRange(OtherEngines());
      bool named = engines.Count > 1;
      menu.Items.Add(this.NestModeItem(1, null, named));
      menu.Items.Add(new System.Windows.Controls.Separator());

      // engines\order.txt puts the chosen ones first (best first, the user's order); the rest below a line.
      var order = EngineOrder.Read(System.IO.Path.Combine(System.AppContext.BaseDirectory, "engines"));
      var (listed, rest) = EngineOrder.Split(engines, EngineLabel, order);
      foreach (string? engine in listed)
      {
        menu.Items.Add(this.NestModeItem(0, engine, named));
      }

      if (listed.Count > 0 && rest.Count > 0)
      {
        menu.Items.Add(new System.Windows.Controls.Separator());
      }

      foreach (string? engine in rest)
      {
        menu.Items.Add(this.NestModeItem(0, engine, named));
      }

      menu.IsOpen = true;
    }

    private static string EngineLabel(string? engine)
      => engine == null ? "Sparrow" : engine == RNestKey ? "RNest" : EngineFailures.EngineName(engine);

    private static string NestModeText(int mode, string? engine, bool named)
      => Localization.Get(mode == 1 ? "Btn_NestDraft" : "Btn_NestCut") + (named ? "  ·  " + EngineShown(EngineLabel(engine)) : string.Empty);

    /// <summary>An engine's name as the operator reads it (<see cref="EngineOrder.Shown"/>): the
    /// rectangles-and-discs engine "geometry" is «Геометрия» in each language (2026-12-02, the user), the
    /// others their name from engines\names.txt, such as "Neon 2.4" (2026-12-15). The file name stays the key
    /// of order.txt, the saved choice and the statistics.</summary>
    internal static string EngineShown(string label)
      => string.IsNullOrEmpty(label) ? label : EngineOrder.Shown(label, EngineNames.Value, Localization.Get("Engine_Geometry"));

    private static readonly System.Lazy<IReadOnlyDictionary<string, string>> EngineNames =
      new(() => EngineOrder.ReadNames(System.IO.Path.Combine(System.AppContext.BaseDirectory, "engines")));

    private System.Windows.Controls.MenuItem NestModeItem(int mode, string? engine, bool named)
    {
      var item = new System.Windows.Controls.MenuItem
      {
        Header = NestModeText(mode, engine, named),
        IsCheckable = true,
        IsChecked = this.nestMode == mode && string.Equals(CurrentEngine, engine, System.StringComparison.OrdinalIgnoreCase),
        ToolTip = Localization.Get("Tip_NestModeMenu"),
      };
      // Picking only picks; the button runs it (2026-11-19, the user: "a plain menu to choose, run with the button").
      item.Click += (s, e) => this.SetNestMode(mode, engine);
      return item;
    }

    private void SetNestMode(int mode, string? engine)
    {
      this.nestMode = mode;
      if (mode == 1)
      {
        engine = null; // Draft is Sparrow's alone
      }

      SparrowNestService.UseRNestEngine = engine == RNestKey && RNestInstalled;
      otherEngine = engine != null && engine != RNestKey && System.IO.File.Exists(engine) ? engine : null;
      var session = SessionState.Load();
      session.NestMode = mode;
      session.NestEngine = otherEngine != null ? 2 : SparrowNestService.UseRNestEngine ? 1 : 0;
      session.NestEngineName = otherEngine == null ? null : EngineFailures.EngineName(otherEngine);
      session.Save();
      this.RefreshNestModeButton();
    }

    /// <summary>The main button names the mode it will run, and for Nest the engine, Sparrow too whenever
    /// there is another to pick (2026-12-03, the user: "Sparrow is not written on the button, the others
    /// are"). Draft is Sparrow's alone and is not named.</summary>
    private void RefreshNestModeButton()
    {
      if (this.btnStartNest == null)
      {
        return;
      }

      bool named = this.nestMode != 1 && (CurrentEngine != null || RNestInstalled || OtherEngines().Any());
      this.btnStartNest.Content = NestModeText(this.nestMode, CurrentEngine, named);
      this.btnStartNest.ToolTip = Localization.Get(this.nestMode == 1 ? "Tip_NestDraft" : "Tip_StartNest");
    }

    /// <summary>
    /// The engine gave no answer for a sheet (2026-11-18, the user: "just a notice, and a log to fix it; try
    /// another"): which engine, which sheet, why, and the folder that holds the job and the engine's output.
    /// Nothing is laid by another engine in its place.
    /// </summary>
    private void ShowEngineFailure(IReadOnlyList<SheetEngineFailure> failures)
    {
      var f = failures[0];
      string why = f.First.Kind switch
      {
        EngineFailureKind.NotStarted => Localization.Get("EngineFail_NotStarted"),
        EngineFailureKind.NoAnswer => Localization.Format("EngineFail_NoAnswer", f.First.ExitCode),
        _ => Localization.Format("EngineFail_TimedOut", (int)System.Math.Round(f.First.Seconds)),
      };
      string sheet = System.FormattableString.Invariant($"{f.SheetWidth:0.#} × {f.SheetHeight:0.#}");
      string text = Localization.Format("Msg_EngineFailed", EngineShown(f.First.Engine), sheet, why);
      if (failures.Count > 1)
      {
        text += " " + Localization.Format("Msg_EngineFailedMore", failures.Count - 1);
      }

      text += "\n\n" + Localization.Get("Msg_EngineTryAnother");
      if (f.First.Folder is not string folder)
      {
        MessageBox.Show(this, text, Localization.Get("Title_Nest"), MessageBoxButton.OK, MessageBoxImage.Warning);
        return;
      }

      text += "\n\n" + Localization.Format("Msg_EngineFailureKept", folder);
      if (MessageBox.Show(this, text, Localization.Get("Title_Nest"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
      {
        try
        {
          System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
      }
    }

    private void OnCancelNest(object sender, RoutedEventArgs e)
    {
      // Cooperative: the engine checks the token at its phase boundaries (sub-second on real jobs).
      this.cancelNestButton.Content = Localization.Get("Nest_Stopping");
      this.cancelNestButton.IsEnabled = false;
      nestCts?.Cancel();
    }

    private static bool IsCancellation(System.Exception ex)
    {
      return ex is System.OperationCanceledException
        || (ex is System.AggregateException agg
            && agg.Flatten().InnerExceptions.Count > 0
            && agg.Flatten().InnerExceptions.All(e => e is System.OperationCanceledException));
    }

    /// <summary>
    /// Manual editing may leave a part on top of a neighbour or off the sheet — that is what makes
    /// rearranging possible — so the check that used to live in the editor lives here instead: nothing
    /// leaves the app while any layout is still wrong. Checks EVERY layout, not the one on screen.
    /// </summary>
    private bool RefuseWhileAnythingOverlaps(string title)
    {
      var unfit = this.dxfViewer?.FindUnfitLayouts();
      if (unfit == null || unfit.Count == 0)
      {
        return false;
      }

      // Say WHICH fault, per layout. The two are not the same job: an overlap is moved apart by hand, while
      // a part inside the edge margin usually means the margin wants lowering and the nest re-running.
      int parts = unfit.Sum(u => u.Parts);
      var where = string.Join("\n", unfit.Select(u => Localization.Format("Msg_UnfitRow", u.Layout, u.Parts, Why(u))));
      ViewModel.MessageService.DisplayMessageBox(
        Localization.Format("Msg_NotReadyToCut", parts, where),
        title,
        DeepNestLib.MessageBoxIcon.Stop);
      return true;

      static string Why((string Layout, int Parts, int Overlapping, int InMargin) u)
      {
        if (u.Overlapping > 0 && u.InMargin > 0)
        {
          return Localization.Format("Why_Both", u.Overlapping, u.InMargin);
        }

        return u.InMargin > 0 ? Localization.Get("Why_Margin") : Localization.Get("Why_Overlap");
      }
    }

    private void OnNestReportPdf(object sender, RoutedEventArgs e)
    {
      var selected = ViewModel.NestMonitorViewModel?.SelectedItem;
      if (selected == null || selected.UsedSheets == null || selected.UsedSheets.Count == 0)
      {
        ViewModel.MessageService.DisplayMessageBox(
          Localization.Get("Msg_NestFirstReport"),
          Localization.Get("Title_Report"),
          DeepNestLib.MessageBoxIcon.Information);
        return;
      }

      if (this.RefuseWhileAnythingOverlaps(Localization.Get("Title_Report")))
      {
        return;
      }

      // Report exactly what the viewer shows: one entry per distinct layout with its cut count.
      var plan = this.dxfViewer.GetProductionPlan();
      if (plan == null || plan.Count == 0)
      {
        plan = selected.UsedSheets.Select(s => ((DeepNestLib.Placement.ISheetPlacement)s, 1, "Sheet")).ToList();
      }

      var dialog = new Microsoft.Win32.SaveFileDialog
      {
        Filter = "PDF files (*.pdf)|*.pdf",
        FileName = "nest report.pdf",
        Title = "Save nest report",
      };
      if (dialog.ShowDialog(this) != true)
      {
        return;
      }

      try
      {
        Reports.NestReportPdf.Write(
          dialog.FileName,
          plan,
          selected.UnplacedParts?.Count ?? 0,
          this.unitsMm ? "mm" : "in",
          this.dxfViewer?.PartColours,
          this.CurrentReportMaterial(),
          this.CurrentShortage(),
          this.CurrentReportPictures());
      }
      catch (System.Exception ex)
      {
        ViewModel.MessageService.DisplayMessageBox(
          Localization.Format("Msg_ReportWriteFailed", ex.Message),
          Localization.Get("Title_Report"),
          DeepNestLib.MessageBoxIcon.Error);
      }
    }

    private async void OnExportDxf(object sender, RoutedEventArgs e)
    {
      var selected = ViewModel.NestMonitorViewModel?.SelectedItem;
      if (selected == null || selected.UsedSheets == null || selected.UsedSheets.Count == 0)
      {
        ViewModel.MessageService.DisplayMessageBox(
          Localization.Get("Msg_NestFirstExport"),
          Localization.Get("Title_ExportDxf"),
          DeepNestLib.MessageBoxIcon.Information);
        return;
      }

      if (this.RefuseWhileAnythingOverlaps(Localization.Get("Title_ExportDxf")))
      {
        return;
      }

      // One DXF per DISTINCT layout, named with its number, sheet size and how many times it is cut, so two
      // identical sheets don't each produce a duplicate DXF. Fall back to every sheet if no grouping.
      var export = new List<(DeepNestLib.Placement.ISheetPlacement Sheet, int Count, IReadOnlyCollection<DeepNestLib.IO.OffcutLine> Offcut)>();
      var plan = this.dxfViewer.GetProductionPlan();
      // The offcut is not cut off: the shop keeps the last sheet whole and cuts the remnant when it is needed,
      // so no sheet carries the separation line. The viewer still outlines the remnant, for the eye.
      if (plan != null && plan.Count > 0)
      {
        foreach (var (sheet, count, _) in plan)
        {
          export.Add((sheet, count, null));
        }
      }
      else
      {
        foreach (var sheet in selected.UsedSheets)
        {
          export.Add((sheet, 1, null));
        }
      }

      if (await ViewModel.ExportLayoutsAsync(export))
      {
        this.NoteDxfSaved(selected);
      }
    }

    /// <summary>
    /// The contract a part shares a cut under. Only parts naming the same non-empty contract may share
    /// one, so a part that has not confirmed direct common cutting names none and shares with nobody.
    /// </summary>
    internal static string CommonCuttingDomainOf(IDetailLoadInfo part)
    {
      if (part == null || part.EffectiveCommonCutting == CommonCuttingMode.None)
      {
        return string.Empty;
      }

      return part.DirectCommonCuttingEnabled ? "direct" : string.Empty;
    }

    /// <summary>
    /// A direct common-cutting source makes its layout authoritative for DXF line merging. Unsupported
    /// formats must never force an exporter that cannot represent the shared edge once.
    /// </summary>
    internal static bool RequiresMergedLinesForDirectCommonCutting(IDetailLoadInfo part)
      => part != null
        && part.SupportsCommonCutting
        && part.DirectCommonCuttingEnabled
        && part.EffectiveCommonCutting != CommonCuttingMode.None;

    /// <summary>
    /// What a finished nest used of the stock, by size, for the "used / in stock" badge. Since 1.1.51 it does
    /// not change the quantities (see the note in <c>OnNest</c>); a counted row reports at most its quantity,
    /// and two rows of a size share what was used.
    /// <para>An unlimited size is REPORTED and not charged. Those are two different jobs and conflating
    /// them is what put "0 used" on the badge: leaving the size out of the record to stop Clear Result
    /// crediting it also took away the only number the badge had to show.</para>
    /// <para>Lives here, out of the click handler, so it can be tested at all. The whole reason it exists
    /// as a method is that it failed twice in one afternoon inside <c>OnNest</c>, where the suite cannot
    /// reach it without instantiating a WPF Window.</para>
    /// </summary>
    /// <param name="rows">The stock rows; not modified.</param>
    /// <param name="usedBySize">How many sheets of each size the nest consumed. Not modified.</param>
    internal static Dictionary<(int W, int H), int> ConsumeStock(
      IEnumerable<ISheetLoadInfo> rows,
      IReadOnlyDictionary<(int W, int H), int> usedBySize)
    {
      var consumed = new Dictionary<(int W, int H), int>();
      if (rows == null || usedBySize == null)
      {
        return consumed;
      }

      // A copy, because the remaining count is walked down as rows claim it — two rows of the same size
      // must share what was used rather than both taking all of it. Doing that to the caller's dictionary
      // would leave it emptied behind their back.
      var remaining = usedBySize.ToDictionary(kv => kv.Key, kv => kv.Value);

      foreach (var row in rows)
      {
        var key = (row.Width, row.Height);
        if (!remaining.TryGetValue(key, out int n) || n <= 0)
        {
          continue;
        }

        int take = row.Unlimited ? n : Math.Min(row.Quantity, n);

        remaining[key] = n - take;
        if (take > 0)
        {
          consumed[key] = consumed.TryGetValue(key, out int c) ? c + take : take;
        }
      }

      return consumed;
    }

    /// <summary>
    /// Puts back sheets a nest took off the quantities, which up to 1.1.50 every nest did and saved that way.
    /// Used once, when such a project opens.
    /// <para>An unlimited size gets nothing, because nothing was taken from it. That guard has to live
    /// here rather than at the deduction: reopening a saved project rebuilds the consumed record from the
    /// result itself, so this is the only place BOTH routes into a give-back pass through.</para>
    /// </summary>
    internal static void ReturnStock(
      System.Collections.Generic.IList<ISheetLoadInfo> rows,
      IReadOnlyDictionary<(int W, int H), int> consumed)
    {
      if (rows == null || consumed == null)
      {
        return;
      }

      foreach (var kv in consumed)
      {
        var row = rows.FirstOrDefault(s => s.Width == kv.Key.W && s.Height == kv.Key.H);
        if (row == null)
        {
          // The user removed the row after nesting — bring the size back so no stock is lost.
          rows.Add(new SheetLoadInfo(kv.Key.W, kv.Key.H, kv.Value));
        }
        else if (!row.Unlimited)
        {
          row.Quantity += kv.Value;
        }
      }
    }

    /// <summary>Formats the per-drawing reason a requested direct common line retained normal spacing.</summary>
    internal static string CommonLineFallbackMessage(IEnumerable<CommonLineFallbackNotice> notices)
    {
      var rows = (notices ?? Enumerable.Empty<CommonLineFallbackNotice>())
        .Where(notice => notice != null)
        .GroupBy(notice => notice.Drawing, StringComparer.OrdinalIgnoreCase)
        .Select(group => $"    {group.Key} — {string.Join("; ", group.Select(notice => notice.Reason).Distinct(StringComparer.Ordinal))}")
        .ToArray();
      if (rows.Length == 0)
      {
        return string.Empty;
      }

      return Localization.Format("Msg_CommonLineSkipped", string.Join("\n", rows));
    }

    /// <summary>
    /// The size window and edge overlap in force: what was saved, or the recommended figure for the
    /// drawing's units. Resolved HERE, where the geometry is built, and handed to the dialog already
    /// resolved — a default that lived only in the window would be a lie, showing 12 on screen while the
    /// cut was still computed the automatic way.
    /// <para>-1 means never saved and takes the default; an explicit 0 is the user asking for automatic
    /// (the 5% rule on a minimum, no limit on a maximum) and is left alone.</para>
    /// </summary>
    private (OffcutLimits Limits, double Spacing, double EdgeOverlap) EffectiveOffcutLimits()
    {
      var (d, defaultSpacing, defaultOverlap) = OffcutOptions.Defaults(this.unitsMm);
      return (
        new OffcutLimits(
          this.offcutMinX >= 0 ? this.offcutMinX : d.MinX,
          this.offcutMinY >= 0 ? this.offcutMinY : d.MinY,
          this.offcutMaxX >= 0 ? this.offcutMaxX : d.MaxX,
          this.offcutMaxY >= 0 ? this.offcutMaxY : d.MaxY),
        this.offcutSpacing >= 0 ? this.offcutSpacing : defaultSpacing,
        this.offcutEdgeOverlap >= 0 ? this.offcutEdgeOverlap : defaultOverlap);
    }

    /// <summary>The active offcut settings, or null when the option is off.</summary>
    private OffcutOptions CurrentOffcutOptions()
    {
      if (!this.preferRectOffcut)
      {
        return null;
      }

      var (limits, spacing, edgeOverlap) = this.EffectiveOffcutLimits();
      return new OffcutOptions
      {
        Direction = (OffcutDirection)System.Math.Max(0, System.Math.Min(3, this.offcutDirection)),
        Spacing = spacing,
        MinX = limits.MinX > 0 ? limits.MinX : -1,
        MinY = limits.MinY > 0 ? limits.MinY : -1,
        MaxX = limits.MaxX > 0 ? limits.MaxX : -1,
        MaxY = limits.MaxY > 0 ? limits.MaxY : -1,
        EdgeOverlap = System.Math.Max(0, edgeOverlap),
        FromRight = this.nestFromRight,
      };
    }

    #region Workflow Modes & Navigation

    private void SetCurrentMode(WorkflowMode mode)
    {
      this.currentMode = mode;

      if (this.gridModeParts != null)
      {
        this.gridModeParts.Visibility = mode == WorkflowMode.Parts ? Visibility.Visible : Visibility.Collapsed;
      }
      if (this.gridModeSheets != null)
      {
        this.gridModeSheets.Visibility = mode == WorkflowMode.Sheets ? Visibility.Visible : Visibility.Collapsed;
      }
      if (this.gridModeNesting != null)
      {
        this.gridModeNesting.Visibility = mode == WorkflowMode.Nesting ? Visibility.Visible : Visibility.Collapsed;
      }
      if (this.gridModeLayout != null)
      {
        this.gridModeLayout.Visibility = mode == WorkflowMode.Layout ? Visibility.Visible : Visibility.Collapsed;
      }

      this.settingMode = true;
      try
      {
        if (this.navPartsBtn != null) this.navPartsBtn.IsChecked = mode == WorkflowMode.Parts;
        if (this.navSheetsBtn != null) this.navSheetsBtn.IsChecked = mode == WorkflowMode.Sheets;
        if (this.navNestingBtn != null) this.navNestingBtn.IsChecked = mode == WorkflowMode.Nesting;
        if (this.navLayoutBtn != null) this.navLayoutBtn.IsChecked = mode == WorkflowMode.Layout;
      }
      finally
      {
        this.settingMode = false;
      }

      this.UpdateSummaryBadges();

      if (mode == WorkflowMode.Layout && this.viewTypeReportRadio?.IsChecked == true)
      {
        this.UpdateReportPreview();
      }
    }

    /// <summary>
    /// On Checked rather than Click, so a step chosen from the keyboard (arrows within the group) or by a
    /// screen reader switches the screen too, not just the highlight. SetCurrentMode checks the buttons
    /// itself, and the XAML checks step 1 while the window is still being built; both are ignored here.
    /// </summary>
    private void OnNavModeChecked(object sender, RoutedEventArgs e)
    {
      if (!this.IsLoaded || this.settingMode || !(sender is FrameworkElement fe) || fe.Tag == null)
      {
        return;
      }

      SetCurrentMode((WorkflowMode)Convert.ToInt32(fe.Tag));
    }

    private void OnGoToNesting(object sender, RoutedEventArgs e) => SetCurrentMode(WorkflowMode.Nesting);

    private void MainWindow_KeyDown(object sender, KeyEventArgs e)
    {
      if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
      {
        this.OnReloadDrawings(this, new RoutedEventArgs());
        e.Handled = true;
        return;
      }

      if (this.UndoKey(e))
      {
        return;
      }

      this.WorkflowKeys(e);
    }

    private void WorkflowKeys(KeyEventArgs e)
    {
      if (Keyboard.Modifiers == ModifierKeys.Control)
      {
        if (e.Key == Key.D1 || e.Key == Key.NumPad1)
        {
          SetCurrentMode(WorkflowMode.Parts);
          e.Handled = true;
        }
        else if (e.Key == Key.D2 || e.Key == Key.NumPad2)
        {
          SetCurrentMode(WorkflowMode.Sheets);
          e.Handled = true;
        }
        else if (e.Key == Key.D3 || e.Key == Key.NumPad3)
        {
          SetCurrentMode(WorkflowMode.Nesting);
          e.Handled = true;
        }
        else if (e.Key == Key.D4 || e.Key == Key.NumPad4)
        {
          SetCurrentMode(WorkflowMode.Layout);
          e.Handled = true;
        }
      }
    }

    private bool showingFillMode;

    /// <summary>The switch between "as many of each" and "as many as go on" is shown only when it matters: when
    /// more than one part fills the sheets.</summary>
    private void ShowFillMode(bool several, bool toMaximum)
    {
      if (this.fillModeCombo == null)
      {
        return;
      }

      this.showingFillMode = true;
      this.fillModeCombo.SelectedIndex = toMaximum ? 1 : 0;
      this.showingFillMode = false;
      this.fillModeCombo.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFillModeChanged(object sender, SelectionChangedEventArgs e)
    {
      if (this.showingFillMode || !(ViewModel?.ActiveDocument is NestProjectViewModel doc) || doc.ProjectInfo == null)
      {
        return;
      }

      bool toMaximum = this.fillModeCombo.SelectedIndex == 1;
      if (doc.ProjectInfo.FillToMaximum != toMaximum)
      {
        doc.ProjectInfo.FillToMaximum = toMaximum;
        if (lastNestConsumed != null)
        {
          ClearNestResult();
        }
      }
    }

    private void UpdateSummaryBadges()
    {
      if (this.partsCountSummary == null || this.sheetsCountSummary == null)
      {
        return;
      }

      if (ViewModel?.ActiveDocument is NestProjectViewModel doc && doc.ProjectInfo != null)
      {
        var parts = doc.ProjectInfo.DetailLoadInfos;
        this.ShowFillMode(parts.Count(p => p.FillSheets && p.IsIncluded) > 1, doc.ProjectInfo.FillToMaximum);
        int partTypes = parts.Count;
        int totalPartQty = parts.Sum(p => p.Quantity + p.Extra + p.MirrorQuantity);
        this.partsCountSummary.Text = string.Format(
          Localization.Get("Parts_CountSummary"),
          partTypes,
          totalPartQty);

        var sheets = doc.ProjectInfo.SheetLoadInfos;
        int sheetTypes = sheets.Count;
        int totalSheetQty = sheets.Where(s => !s.Unlimited).Sum(s => s.Quantity);
        bool hasUnlimited = sheets.Any(s => s.Unlimited);
        string sheetQtyStr = hasUnlimited
          ? $"{totalSheetQty}+ ({Localization.Get("Sheets_UnlimitedNote")})"
          : $"{totalSheetQty} {Localization.Get("Unit_Pcs")}";
        this.sheetsCountSummary.Text = string.Format(
          Localization.Get("Sheets_CountSummary"),
          sheetTypes,
          sheetQtyStr);
      }
      else
      {
        this.partsCountSummary.Text = string.Format(Localization.Get("Parts_CountSummary"), 0, 0);
        this.sheetsCountSummary.Text = string.Format(Localization.Get("Sheets_CountSummary"), 0, "0");
      }
    }

    #endregion

    #region Part & Sheet Table Actions

    /// <summary>
    /// Delete removes the selected parts (Ctrl/Shift-click to pick several, Ctrl+A for all), asking first when
    /// there is more than one. A field being typed in (a quantity) keeps its Delete for the text.
    /// </summary>
    private void OnPartsListKeyDown(object sender, KeyEventArgs e)
    {
      // Ctrl+A takes every row, so the whole list can go with one Delete; inside a number box it stays the
      // box's own select-all.
      if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control
        && e.OriginalSource is not System.Windows.Controls.Primitives.TextBoxBase)
      {
        this.partsListView.SelectAll();
        e.Handled = true;
        return;
      }

      if (e.Key != Key.Delete || e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase
        || ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return;
      }

      var selected = this.partsListView.SelectedItems.OfType<IDetailLoadInfo>().ToList();
      if (selected.Count == 0)
      {
        return;
      }

      e.Handled = true;
      if (selected.Count > 1
        && MessageBox.Show(this, Localization.Format("Msg_DeletePartsConfirm", selected.Count), "SheetNest", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
      {
        return;
      }

      foreach (var part in selected)
      {
        doc.RemovePartCommand.Execute(part);
      }

      this.ApplyPartColours(doc.ProjectInfo.DetailLoadInfos);
      UpdateSummaryBadges();
    }

    private void OnRemoveSelectedSheet(object sender, RoutedEventArgs e)
    {
      if (ViewModel?.ActiveDocument is NestProjectViewModel doc && this.sheetsListView.SelectedItem is ISheetLoadInfo selected)
      {
        doc.RemoveSheetCommand.Execute(selected);
        UpdateSummaryBadges();
      }
    }

    private void OnPartQuantityChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
      if (ViewModel?.ActiveDocument is NestProjectViewModel doc)
      {
        doc.IsDirty = true;
        UpdateSummaryBadges();
      }
    }

    private void OnApplyPartsMultiplier(object sender, RoutedEventArgs e)
    {
      if (ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return;
      }

      int factor = this.partsMultiplierUpDown?.Value ?? 1;
      if (factor <= 1)
      {
        return;
      }

      var selectedList = this.partsListView.SelectedItems.OfType<ObservableDetailLoadInfo>().ToList();
      var targetParts = (selectedList.Count > 0 && selectedList.Count < doc.ProjectInfo.DetailLoadInfos.Count)
        ? selectedList
        : doc.ProjectInfo.DetailLoadInfos.OfType<ObservableDetailLoadInfo>().ToList();

      if (targetParts.Count == 0)
      {
        return;
      }

      foreach (var part in targetParts)
      {
        part.Quantity = Math.Max(1, part.Quantity * factor);
        if (part.MirrorQuantity > 0)
        {
          part.MirrorQuantity = Math.Max(1, part.MirrorQuantity * factor);
        }
      }

      doc.IsDirty = true;
      UpdateSummaryBadges();
      this.partsListView?.Items.Refresh();
    }

    private void OnClearRunsClicked(object sender, RoutedEventArgs e)
    {
      this.NoteRunsJob();
      this.nestRuns.Clear();
      this.finishedNests = 0;
      if (this.nestDxfViewer != null)
      {
        this.nestDxfViewer.Result = null;
      }

      if (this.nestPreviewMetricsText != null)
      {
        this.nestPreviewMetricsText.Text = Localization.Get("Nest_PreviewPick");
      }
    }

    #endregion

    #region Drag & Drop

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
      if (e.Data.GetDataPresent(DataFormats.FileDrop))
      {
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
      }
      else
      {
        e.Effects = DragDropEffects.None;
      }
    }

    private void OnPartsDragOver(object sender, DragEventArgs e)
    {
      OnWindowDragOver(sender, e);
    }

    private async void OnWindowDrop(object sender, DragEventArgs e)
    {
      if (!(e.Data.GetData(DataFormats.FileDrop) is string[] files) || files.Length == 0)
      {
        return;
      }

      // The parts grid routes here too; without this the Drop bubbles on to the window and every
      // file is added twice.
      e.Handled = true;
      try
      {
        await ProcessDroppedFilesAsync(files);
      }
      catch (Exception ex)
      {
        CrashReporter.Show(ex, "drop-files", this);
      }
    }

    private void OnPartsDrop(object sender, DragEventArgs e) => OnWindowDrop(sender, e);

    /// <summary>Files named on the command line: the same handling as files dropped on the window.</summary>
    internal async void OpenFiles(string[] files)
    {
      try
      {
        await ProcessDroppedFilesAsync(files);
      }
      catch (Exception ex)
      {
        CrashReporter.Show(ex, "open-files", this);
      }
    }

    private async Task ProcessDroppedFilesAsync(string[] files)
    {
      if (files == null || files.Length == 0)
      {
        return;
      }

      // If user dropped a project file (.dnest), open it
      var projectFile = files.FirstOrDefault(f => string.Equals(System.IO.Path.GetExtension(f), ".dnest", StringComparison.OrdinalIgnoreCase) || DeepNestLib.NestProject.ProjectArchive.IsArchive(f));
      if (projectFile != null)
      {
        ViewModel.LoadNestProjectInteractive(projectFile);
        return;
      }

      // Ensure active document exists
      if (ViewModel.ActiveDocument == null && ViewModel.CreateNestProjectCommand.CanExecute(null))
      {
        ViewModel.CreateNestProjectCommand.Execute(null);
      }

      var doc = ViewModel.ActiveDocument as NestProjectViewModel;
      if (doc == null)
      {
        return;
      }

      int before = doc.ProjectInfo.DetailLoadInfos.Count;

      await doc.AddPartFilesAsync(files.Where(DeepNestLib.IO.DxfFileExtensions.IsDxf));

      if (doc.ProjectInfo.DetailLoadInfos.Count > before)
      {
        this.ApplyPartColours(doc.ProjectInfo.DetailLoadInfos);
        UpdateSummaryBadges();

        SetCurrentMode(WorkflowMode.Parts);

        var infos = doc.ProjectInfo.DetailLoadInfos;
        if (infos.Count == before + 1 && infos[infos.Count - 1] is IDetailLoadInfo added)
        {
          OpenEditPart(added);
        }
      }
    }

    #endregion

    #region Narrow and portrait windows

    // At the laser the monitor stands on end (1080 x 1920). The part columns were sized for a landscape screen and
    // ran off its right edge; the name now takes what the others leave.
    private void OnPartsListSizeChanged(object sender, SizeChangedEventArgs e)
    {
      if (!e.WidthChanged)
      {
        return;
      }

      double available = this.partsListView.ActualWidth - SystemParameters.VerticalScrollBarWidth - 10;
      double others = this.colHeaderPartPreview.Width + this.colHeaderPartQty.Width + this.colHeaderDimensions.Width
        + this.colHeaderMirrored.Width + this.colHeaderPriority.Width
        + this.colHeaderPartActions.Width;
      this.colHeaderPartName.Width = Math.Max(220, available - others);
    }

    private bool? nestAreaStacked;

    // Side by side on a landscape screen; on one standing on end the variants go above the preview, which then
    // gets the whole width for the sheet.
    private void OnNestWorkAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
      bool stacked = e.NewSize.Width < 1000 || e.NewSize.Height > e.NewSize.Width;
      if (this.nestAreaStacked == stacked)
      {
        return;
      }

      this.nestAreaStacked = stacked;
      var grid = this.nestWorkArea;
      grid.ColumnDefinitions.Clear();
      grid.RowDefinitions.Clear();
      if (stacked)
      {
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(260), MinHeight = 120 });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 300 });
      }
      else
      {
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(540), MinWidth = 260 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 360 });
      }

      for (int i = 0; i < 3; i++)
      {
        UIElement pane = i == 0 ? this.runsPane : (i == 1 ? this.runsSplitter : this.previewPane);
        Grid.SetRow(pane, stacked ? i : 0);
        Grid.SetColumn(pane, stacked ? 0 : i);
      }

      this.runsPane.BorderThickness = stacked ? new Thickness(0, 0, 0, 1) : new Thickness(0, 0, 1, 0);
      this.runsSplitter.Width = stacked ? double.NaN : 5;
      this.runsSplitter.Height = stacked ? 5 : double.NaN;
      this.runsSplitter.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
      this.runsSplitter.VerticalAlignment = stacked ? VerticalAlignment.Center : VerticalAlignment.Stretch;
      this.runsSplitter.ResizeDirection = stacked ? GridResizeDirection.Rows : GridResizeDirection.Columns;
    }

    #endregion

    #region Runs History & Layout Selection

    private int finishedNests;

    /// <summary>The key of the run just made: its engine, and whether a Draft.</summary>
    private string LastRunKey => EngineStats.Key(this.lastRunEngine, this.lastRunWasDraft);

    /// <summary>
    /// Which of two variants is better: &gt; 0 when <paramref name="a"/> is. Every part placed, then fewest
    /// sheets, then the largest offcut, then the quicker run (2026-11-23, the user: the time did not count;
    /// 2026-12-03, the user: utilisation is the same for every engine that lays the job on as many sheets, so
    /// it is neither a column nor a rule any more). An offcut within 0.2 % of the sheet and times within half
    /// a second count as equal: below that is the grid and the clock.
    /// </summary>
    /// <summary>The seed offset of an engine's next run on this job: 0 for its first, then 50 more each time.</summary>
    internal static int NextSeedOffset(IDictionary<string, int> offsets, string engineKey)
    {
      offsets.TryGetValue(engineKey, out int offset);
      offsets[engineKey] = offset + 50;
      return offset;
    }

    internal static int CompareRuns(NestRunHistoryItem a, NestRunHistoryItem b)
    {
      int c = a.Placed.CompareTo(b.Placed);
      if (c != 0)
      {
        return c;
      }

      c = b.Sheets.CompareTo(a.Sheets);
      if (c != 0)
      {
        return c;
      }

      // On as many sheets, one sheet repeated and the rest is the easier one to cut.
      c = (a.Repeats != null).CompareTo(b.Repeats != null);
      if (c != 0)
      {
        return c;
      }

      double sheetArea = Math.Max(SheetArea(a.Result), SheetArea(b.Result));
      if (a.Offcut != null && b.Offcut != null && Math.Abs(a.OffcutArea - b.OffcutArea) > 0.002 * sheetArea)
      {
        return a.OffcutArea.CompareTo(b.OffcutArea);
      }

      bool aTimed = !double.IsInfinity(a.Seconds), bTimed = !double.IsInfinity(b.Seconds);
      if (aTimed != bTimed)
      {
        return aTimed ? 1 : -1;
      }

      return aTimed && Math.Abs(a.Seconds - b.Seconds) > 0.5 ? b.Seconds.CompareTo(a.Seconds) : 0;
    }

    // The variants list's sort: a header click sorts by that column, a second click the other way, a third
    // puts the list back in its ranked order (2026-11-23, the user: "no sorting of the columns").
    private string runsSortProperty;
    private System.ComponentModel.ListSortDirection runsSortDirection;

    /// <summary>The column's text key and the property it sorts by, and whether it starts from the largest.</summary>
    private (string Key, string Property, bool LargestFirst)? RunColumn(GridViewColumn column)
    {
      if (column == this.colHeaderRunNum) return ("Col_RunNum", nameof(NestRunHistoryItem.RunNumber), false);
      if (column == this.colHeaderRunPlaced) return ("Col_RunPlaced", nameof(NestRunHistoryItem.Placed), true);
      if (column == this.colHeaderRunSheets) return ("Col_RunSheets", nameof(NestRunHistoryItem.Sheets), false);
      if (column == this.colHeaderRunOffcut) return ("Col_RunOffcut", nameof(NestRunHistoryItem.OffcutArea), true);
      if (column == this.colHeaderRunTime) return ("Col_RunTime", nameof(NestRunHistoryItem.Seconds), false);
      if (column == this.colHeaderRunEngine) return ("Col_RunEngine", nameof(NestRunHistoryItem.EngineText), false);
      if (column == this.colHeaderRunSeed) return ("Col_RunSeed", nameof(NestRunHistoryItem.SeedSort), false);
      return null;
    }

    private void UpdateRunHeaders()
    {
      foreach (var column in new[] { this.colHeaderRunNum,this.colHeaderRunPlaced, this.colHeaderRunSheets, this.colHeaderRunOffcut, this.colHeaderRunTime, this.colHeaderRunEngine, this.colHeaderRunSeed })
      {
        if (column == null || this.RunColumn(column) is not { } c)
        {
          continue;
        }

        string text = Localization.Get(c.Key);
        if (c.Property == this.runsSortProperty)
        {
          text += this.runsSortDirection == System.ComponentModel.ListSortDirection.Ascending ? " ▲" : " ▼";
        }

        column.Header = text;
      }
    }

    private void OnRunsHeaderClick(object sender, RoutedEventArgs e)
    {
      if (e.OriginalSource is not GridViewColumnHeader { Column: { } column } || this.RunColumn(column) is not { } c)
      {
        return;
      }

      var first = c.LargestFirst ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
      var view = System.Windows.Data.CollectionViewSource.GetDefaultView(this.nestRuns);
      view.SortDescriptions.Clear();
      if (this.runsSortProperty != c.Property)
      {
        this.runsSortProperty = c.Property;
        this.runsSortDirection = first;
      }
      else if (this.runsSortDirection == first)
      {
        this.runsSortDirection = first == System.ComponentModel.ListSortDirection.Ascending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
      }
      else
      {
        this.runsSortProperty = null; // back to the ranked order, the best on top
      }

      if (this.runsSortProperty != null)
      {
        view.SortDescriptions.Add(new System.ComponentModel.SortDescription(this.runsSortProperty, this.runsSortDirection));
      }

      this.UpdateRunHeaders();
    }

    private static double SheetArea(INestResult r)
      => r?.UsedSheets.Select(s => s.Sheet.WidthCalculated * s.Sheet.HeightCalculated).DefaultIfEmpty(0).Max() ?? 0;

    /// <summary>
    /// Adds a finished nest to the variants list: every run its own row (2026-12-03, the user: "there is no
    /// information about the bad runs", the list kept only each engine's best since 2026-11-19). Rows go best
    /// first (<see cref="CompareRuns"/>), the best starred. Rows laid without an engine keep one row.
    /// </summary>
    private void AddFinishedNest(INestResult result, double? seconds = null)
    {
      bool rowsOnly = SparrowNestService.IsRowsOnly(result);
      string key = rowsOnly ? RowsRunKey : this.LastRunKey;
      int number = ++this.finishedNests;
      var item = new NestRunHistoryItem
      {
        RunNumber = number,
        Result = result,
        UtilizationText = FormattableString.Invariant($"{result.MaterialUtilization * 100:0.#}%"),
        PlacedText = FormattableString.Invariant($"{result.TotalPlacedCount} / {result.TotalPartsCount}"),
        SheetsText = FormattableString.Invariant($"{result.UsedSheets.Count}"),
        TimeText = seconds is double s
          ? FormattableString.Invariant($"{(int)(s / 60)}:{(int)s % 60:00}")
          : NestElapsed(),
        IsDraft = this.lastRunWasDraft && !rowsOnly,
        IsRows = rowsOnly,
        Repeats = SparrowNestService.RepeatsOf(result),
        Seconds = seconds ?? this.nestStopwatch?.Elapsed.TotalSeconds ?? double.PositiveInfinity,
        Offcut = RasterNest.LargestOffcut.Of(result, this.dxfViewer?.DefaultPartSpacing ?? 0),
        EngineText = this.lastRunEngine,
        EngineKey = key,
        FirstSeed = rowsOnly ? null : this.runSeedOffset + 1,
        RunMode = this.lastRunMode,
        RunEngine = this.lastRunEngineKey,
        FillMinShare = this.lastRunFillShare,
      };

      // Rows come out the same every time: one row of them, as before.
      var same = rowsOnly ? this.nestRuns.FirstOrDefault(r => string.Equals(r.EngineKey, key, StringComparison.Ordinal)) : null;
      if (same != null && CompareRuns(same, item) >= 0)
      {
        this.runsListView.SelectedItem = same;
        return;
      }

      if (same != null)
      {
        this.nestRuns.Remove(same);
      }

      int at = 0;
      while (at < this.nestRuns.Count && CompareRuns(this.nestRuns[at], item) >= 0)
      {
        at++;
      }

      this.nestRuns.Insert(at, item);
      for (int i = 0; i < this.nestRuns.Count; i++)
      {
        this.nestRuns[i].IsBest = i == 0;
      }

      this.runsListView.Items.Refresh();
      this.runsListView.SelectedItem = item;
    }

    /// <summary>The variants row of rows kept without an engine: one row of its own, never in the engine statistics.</summary>
    private const string RowsRunKey = "\u0001rows";

    /// <summary>The run's line in the engine statistics: the engine, the job's size, what it laid, how long.</summary>
    private void NoteRunStats(IProjectInfo project, INestResult result)
    {
      if (SparrowNestService.IsRowsOnly(result))
      {
        return; // no engine was run
      }

      var rows = project?.DetailLoadInfos?.Where(p => p.IsIncluded && (p.Quantity > 0 || p.FillSheets)).ToList();
      string? file = (ViewModel.ActiveDocument as NestProjectViewModel)?.FilePath;
      EngineStats.NoteRun(
        this.LastRunKey,
        result.TotalPartsCount,
        rows?.Count ?? 0,
        result.TotalPlacedCount,
        result.UsedSheets.Count,
        result.MaterialUtilization,
        this.nestStopwatch?.Elapsed.TotalSeconds ?? 0,
        string.IsNullOrWhiteSpace(file) ? null : System.IO.Path.GetFileName(file));
    }

    /// <summary>
    /// The job's list is done with (cleared, another job, closing): when two engines or more were run on it, the
    /// starred one counts as best (<see cref="EngineStats.NoteJob"/>). Noted once per list.
    /// </summary>
    private void NoteRunsJob()
    {
      var ran = this.nestRuns.Where(r => !string.IsNullOrEmpty(r.EngineKey) && r.EngineKey != RowsRunKey).ToList();
      var engines = ran.Select(r => r.EngineKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
      if (engines.Count > 1)
      {
        EngineStats.NoteJob(engines, ran[0].EngineKey); // the list is best first
      }
    }

    /// <summary>The engine whose result is on screen goes out as DXF: counted in its statistics.</summary>
    private void NoteDxfSaved(INestResult exported)
    {
      var row = this.nestRuns.FirstOrDefault(r => ReferenceEquals(r.Result, exported))
        ?? this.runsListView.SelectedItem as NestRunHistoryItem;
      if (row != null && !string.IsNullOrEmpty(row.EngineKey) && row.EngineKey != RowsRunKey)
      {
        EngineStats.NoteDxf(row.EngineKey);
      }
    }

    private void OnRunsListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      if (this.runsListView.SelectedItem is NestRunHistoryItem item && item.Result != null)
      {
        if (this.nestDxfViewer != null)
        {
          this.nestDxfViewer.Result = item.Result;
        }
        if (this.nestPreviewMetricsText != null)
        {
          this.nestPreviewMetricsText.Text = Localization.Format("Nest_VariantLine", item.RunNumber, item.UtilizationText, item.PlacedText, item.SheetsText, item.TimeText);
        }
        ViewModel.NestMonitorViewModel.SelectedItem = item.Result;
        this.UpdateNestedInfo(item.Result);
      }
    }

    /// <summary>A right click on a variant: "Repeat with this seed" (2026-12-07, the user: the seeds in the
    /// list, to reproduce a run). Only for a row an engine laid in this session.</summary>
    private void OnRunsListRightClick(object sender, MouseButtonEventArgs e)
    {
      var source = e.OriginalSource as DependencyObject;
      while (source != null && source is not ListViewItem)
      {
        source = System.Windows.Media.VisualTreeHelper.GetParent(source);
      }

      if (source is not ListViewItem { DataContext: NestRunHistoryItem row })
      {
        return;
      }

      this.runsListView.SelectedItem = row;
      var repeat = new MenuItem
      {
        Header = row.FirstSeed is int seed && row.FillMinShare == null ? Localization.Format("Menu_RepeatSeed", seed) : Localization.Get("Menu_RepeatSeedNone"),
        IsEnabled = row.FirstSeed != null && row.FillMinShare == null && this.nestCts == null,
      };
      repeat.Click += async (_, __) => await this.RepeatRun(row);
      var menu = new ContextMenu { PlacementTarget = this.runsListView };
      menu.Items.Add(repeat);
      menu.IsOpen = true;
      e.Handled = true;
    }

    /// <summary>
    /// Runs the job once more as the row was run: its mode, its engine and its seeds (the engine's own counter
    /// is left alone). The engine picked on the button is put back afterwards. Not for a fill of an offcut:
    /// that one depends on the stock it was given. The effort comes from the operator's profile file as on
    /// any press, so an edit to it since changes the repeat too.
    /// </summary>
    private async Task RepeatRun(NestRunHistoryItem row)
    {
      if (this.nestCts != null || row.FirstSeed is not int firstSeed || row.FillMinShare != null)
      {
        return;
      }

      string? engine = row.RunEngine;
      bool engineThere = engine == null
        || (engine == RNestKey ? RNestInstalled : System.IO.File.Exists(engine));
      if (!engineThere)
      {
        ViewModel.MessageService.DisplayMessageBox(
          Localization.Format("Msg_RepeatEngineGone", row.EngineText),
          Localization.Get("Title_Nest"),
          DeepNestLib.MessageBoxIcon.Information);
        return;
      }

      int mode = this.nestMode;
      string? current = CurrentEngine;
      this.SetNestMode(row.RunMode, engine);
      this.seedOffsetOverride = firstSeed - 1;
      double? pendingFill = this.pendingFillMinShare; // a fill asked for and not yet run waits for the button
      this.pendingFillMinShare = null;
      try
      {
        this.nestRunLabel = string.Empty;
        await this.NestOnce(1, 1);
      }
      finally
      {
        this.seedOffsetOverride = null;
        this.pendingFillMinShare = pendingFill;
        this.SetNestMode(mode, current);
      }
    }

    private void OnRunsListDoubleClick(object sender, MouseButtonEventArgs e)
    {
      if (this.runsListView.SelectedItem is NestRunHistoryItem item && item.Result != null)
      {
        ViewModel.NestMonitorViewModel.SelectedItem = item.Result;
        SetCurrentMode(WorkflowMode.Layout);
      }
    }

    #endregion

    #region Screen 4: Layout & Report Preview

    private readonly System.Collections.ObjectModel.ObservableCollection<LayoutCutItem> layoutCutItems = new();

    /// <summary>One layout in the strip under the drawing: its picture, and how many of its sheets are cut.</summary>
    internal sealed class LayoutCutItem : System.ComponentModel.INotifyPropertyChanged
    {
      private int cutCount;
      private bool isCurrent;

      public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

      public DeepNestSharp.Ui.UserControls.DxfViewer.LayoutEntry Layout { get; init; }

      public string Title { get; init; }

      public string SizeText { get; init; }

      public System.Windows.Media.ImageSource Thumbnail => this.Layout.Thumbnail;

      public int Count => this.Layout.Count;

      public string OfCountText => Localization.Format("Cut_OfCount", this.Count);

      /// <summary>A sheet the stock ran short of: shown, never ticked as cut.</summary>
      public bool IsVirtual => this.Layout.IsVirtual;

      public Visibility SingleVisibility => this.Count == 1 && !this.IsVirtual ? Visibility.Visible : Visibility.Collapsed;

      public Visibility VirtualVisibility => this.IsVirtual ? Visibility.Visible : Visibility.Collapsed;

      public Visibility MultiVisibility => this.Count > 1 && !this.IsVirtual ? Visibility.Visible : Visibility.Collapsed;

      public int CutCount
      {
        get => this.cutCount;
        set
        {
          int v = Math.Clamp(value, 0, this.Count);
          if (v == this.cutCount)
          {
            return;
          }

          this.cutCount = v;
          this.Changed(nameof(this.CutCount));
          this.Changed(nameof(this.IsCut));
          this.Changed(nameof(this.IsAnyCut));
          this.Changed(nameof(this.CutBadge));
        }
      }

      public bool IsCut
      {
        get => this.cutCount == this.Count;
        set => this.CutCount = value ? this.Count : 0;
      }

      public bool IsAnyCut => this.cutCount > 0;

      public string CutBadge => this.Count == 1 ? Localization.Get("Cut_Badge") : Localization.Format("Cut_BadgeN", this.cutCount, this.Count);

      public bool IsCurrent
      {
        get => this.isCurrent;
        set
        {
          if (value != this.isCurrent)
          {
            this.isCurrent = value;
            this.Changed(nameof(this.IsCurrent));
          }
        }
      }

      /// <summary>The sheets ticked as cut.</summary>
      public IEnumerable<ISheetPlacement> CutSheets => this.Layout.Sheets.Take(this.cutCount);

      private void Changed(string name) => this.PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// A sheet left empty by moving its last part elsewhere went out of the nest (or came back on undo): give
    /// it back to the stock it was taken from, or take it again.
    /// </summary>
    private void OnNestSheetRemoved(ISheetPlacement sheet, bool removed)
    {
      if (sheet?.Sheet == null || ViewModel?.ActiveDocument is not NestProjectViewModel doc)
      {
        return;
      }

      var key = ((int)Math.Round(sheet.Sheet.WidthCalculated), (int)Math.Round(sheet.Sheet.HeightCalculated));
      var one = new Dictionary<(int W, int H), int> { [key] = 1 };
      if (removed)
      {
        if (this.lastNestConsumed != null && this.lastNestConsumed.TryGetValue(key, out int n) && n > 0)
        {
          if (n == 1)
          {
            this.lastNestConsumed.Remove(key);
          }
          else
          {
            this.lastNestConsumed[key] = n - 1;
          }
        }
      }
      else
      {
        this.lastNestConsumed ??= new Dictionary<(int W, int H), int>();
        this.lastNestConsumed[key] = (this.lastNestConsumed.TryGetValue(key, out int had) ? had : 0) + 1;
      }

      doc.IsDirty = true;
      this.sheetsListView?.Items.Refresh();
      this.UpdateNestedInfo(this.dxfViewer?.Result);
      this.UpdateSummaryBadges();
    }

    private readonly System.Collections.ObjectModel.ObservableCollection<DeepNestSharp.Ui.UserControls.DxfViewer.LayoutEntry> nestLayouts = new();

    /// <summary>Every sheet of the nest previewed on the nesting step, as thumbnails under it.</summary>
    private void RefreshNestLayoutStrip()
    {
      this.nestLayouts.Clear();
      foreach (var layout in this.nestDxfViewer?.GetLayouts() ?? Array.Empty<DeepNestSharp.Ui.UserControls.DxfViewer.LayoutEntry>())
      {
        this.nestLayouts.Add(layout);
      }

      // One card too (2026-12-15): it is where the sheet's size is read.
      this.nestLayoutStrip.Visibility = this.nestLayouts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnNestLayoutCardClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
      if ((sender as FrameworkElement)?.DataContext is DeepNestSharp.Ui.UserControls.DxfViewer.LayoutEntry layout)
      {
        this.nestDxfViewer.SheetIndex = layout.Index;
      }
    }

    /// <summary>Fills the strip with the layouts of the nest now shown, none ticked.</summary>
    private void RefreshLayoutStrip()
    {
      foreach (var old in this.layoutCutItems)
      {
        old.PropertyChanged -= this.OnLayoutCutChanged;
      }

      this.layoutCutItems.Clear();
      var layouts = this.dxfViewer?.GetLayouts() ?? Array.Empty<DeepNestSharp.Ui.UserControls.DxfViewer.LayoutEntry>();
      foreach (var layout in layouts)
      {
        var item = new LayoutCutItem
        {
          Layout = layout,
          Title = layout.Count > 1 ? $"{layout.Name}  ×{layout.Count}" : layout.Name,
          SizeText = FormattableString.Invariant($"{layout.Width:0.#} × {layout.Height:0.#}"),
          IsCurrent = layout.Index == this.dxfViewer.SheetIndex,
        };
        item.PropertyChanged += this.OnLayoutCutChanged;
        this.layoutCutItems.Add(item);
      }

      this.layoutStrip.Visibility = this.layoutCutItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
      this.UpdateLayoutCutSummary();
    }

    private void OnLayoutCutChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
      if (e.PropertyName == nameof(LayoutCutItem.CutCount))
      {
        this.UpdateLayoutCutSummary();
      }
    }

    private void UpdateLayoutCutSummary()
    {
      int sheets = this.layoutCutItems.Sum(i => i.CutCount);
      int parts = this.layoutCutItems.SelectMany(i => i.CutSheets).Sum(s => s.PartPlacements.Count);
      this.btnCutRenest.IsEnabled = sheets > 0;
      this.layoutCutSummary.Text = sheets > 0 ? Localization.Format("Cut_Summary", sheets, parts) : Localization.Get("Hint_MarkCut");
    }

    private void OnLayoutCardClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
      if ((sender as FrameworkElement)?.DataContext is LayoutCutItem item)
      {
        this.dxfViewer.SheetIndex = item.Layout.Index;
      }
    }

    private void OnLayoutShown(object sender, EventArgs e)
    {
      foreach (var item in this.layoutCutItems)
      {
        item.IsCurrent = item.Layout.Index == this.dxfViewer.SheetIndex;
      }
    }

    /// <summary>
    /// The ticked sheets are cut: their parts come off the order, the sheets stay off the stock, and what is
    /// left is nested again on what is left.
    /// </summary>
    private void OnCutAndRenest(object sender, RoutedEventArgs e)
    {
      if (ViewModel?.ActiveDocument is not NestProjectViewModel doc || this.nestCts != null)
      {
        return;
      }

      var cut = this.layoutCutItems.SelectMany(i => i.CutSheets).ToList();
      if (cut.Count == 0)
      {
        return;
      }

      int parts = cut.Sum(s => s.PartPlacements.Count);
      if (MessageBox.Show(
            this,
            Localization.Format("Msg_CutRenestConfirm", cut.Count, parts),
            Localization.Get("Title_CutRenest"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) != MessageBoxResult.Yes)
      {
        return;
      }

      CutSheets.DeductParts(doc.ProjectInfo.DetailLoadInfos, cut);
      CutSheets.TakeCutSheets(doc.ProjectInfo.SheetLoadInfos, cut);
      doc.IsDirty = true;
      this.partsListView?.Items.Refresh();
      this.sheetsListView?.Items.Refresh();
      this.UpdateSummaryBadges();

      bool anyLeft = doc.ProjectInfo.DetailLoadInfos.Any(p => p.IsIncluded && p.Quantity + p.Extra + p.MirrorQuantity > 0);
      if (!anyLeft)
      {
        this.ClearNestResult();
        this.RefreshLayoutStrip();
        MessageBox.Show(this, Localization.Get("Msg_AllCut"), Localization.Get("Title_CutRenest"), MessageBoxButton.OK, MessageBoxImage.Information);
        return;
      }

      // The variants listed so far are of the whole order. Left in the list, the old full nest outranks the
      // nest of the rest (it places more parts) and would sit on top as the best.
      this.OnClearRunsClicked(this, new RoutedEventArgs());
      this.SetCurrentMode(WorkflowMode.Nesting);
      this.OnNest(this.btnStartNest, new RoutedEventArgs());
    }

    private double reportZoom = 1.0;
    private int currentReportPageIndex = 0;

    private void OnLayoutViewTypeChanged(object sender, RoutedEventArgs e)
    {
      bool showReport = this.viewTypeReportRadio?.IsChecked == true;
      if (this.dxfViewerBorder != null)
      {
        this.dxfViewerBorder.Visibility = showReport ? Visibility.Collapsed : Visibility.Visible;
      }
      if (this.reportPreviewGrid != null)
      {
        this.reportPreviewGrid.Visibility = showReport ? Visibility.Visible : Visibility.Collapsed;
      }
      if (showReport)
      {
        UpdateReportPreview();
      }
    }

    private void UpdateReportPreview()
    {
      var selected = ViewModel.NestMonitorViewModel?.SelectedItem;
      if (selected == null || selected.UsedSheets == null || selected.UsedSheets.Count == 0)
      {
        if (this.reportEmptyNotice != null) this.reportEmptyNotice.Visibility = Visibility.Visible;
        if (this.reportPagesStackPanel != null) this.reportPagesStackPanel.Children.Clear();
        this.currentReportPageIndex = 0;
        UpdateReportPageIndicator();
        return;
      }

      if (this.reportEmptyNotice != null) this.reportEmptyNotice.Visibility = Visibility.Collapsed;

      var plan = this.dxfViewer?.GetProductionPlan();
      if (plan == null || plan.Count == 0)
      {
        plan = selected.UsedSheets.Select(s => ((DeepNestLib.Placement.ISheetPlacement)s, 1, "Sheet")).ToList();
      }

      string units = this.unitsMm ? "mm" : "in"; // the report translates the word itself; it computes with this one
      var colours = this.dxfViewer?.PartColours ?? PartColors.Build(plan.SelectMany(l => l.Sheet.PartPlacements).Select(p => p.Part?.Name));
      int unplacedCount = selected.UnplacedParts?.Count ?? 0;

      var pages = Reports.NestReportPdf.BuildWpfPages(plan, unplacedCount, units, colours, this.CurrentReportMaterial(), this.CurrentShortage(), this.CurrentReportPictures());
      if (this.reportPagesStackPanel != null)
      {
        this.reportPagesStackPanel.Children.Clear();
        foreach (var page in pages)
        {
          this.reportPagesStackPanel.Children.Add(page);
        }
      }

      this.currentReportPageIndex = 0;
      UpdateReportPageIndicator();

      int totalSheets = plan.Sum(l => l.Count);
      int totalParts = plan.Sum(l => l.Count * l.Sheet.PartPlacements.Count);
      double placedArea = plan.Sum(l => l.Count * l.Sheet.PartPlacements.Sum(p => System.Math.Abs(p.Part.NetArea)));
      double stockArea = plan.Sum(l => l.Count * l.Sheet.Sheet.WidthCalculated * l.Sheet.Sheet.HeightCalculated);
      double overallUtil = stockArea <= 0 ? 0 : placedArea / stockArea * 100.0;
      if (this.reportSummaryText != null)
      {
        this.reportSummaryText.Text = FormattableString.Invariant(
          $"{Localization.Get("Kpi_Utilization")} {overallUtil:0.#}% | {Localization.Get("Kpi_SheetsUsed")} {totalSheets} | {Localization.Get("Kpi_PartsPlaced")} {totalParts}");
      }

      this.ApplyReportFit();
    }

    // How the report page is fitted to the window. A whole page is the default: the operator reads a sheet
    // at a glance. Zooming by hand stops the fitting until a fit button is pressed again.
    private enum ReportFit
    {
      None,
      Width,
      Page,
    }

    private ReportFit reportFit = ReportFit.Page;

    private void ApplyReportFit()
    {
      if (this.reportFit == ReportFit.None || this.reportPagesScroll == null)
      {
        return;
      }

      // A4 landscape is 842 x 595 points; the pages sit 28 apart inside a 24 margin, with a scroll bar.
      double width = this.reportPagesScroll.ActualWidth - 60;
      double height = this.reportPagesScroll.ActualHeight - 48;
      if (width < 200 || height < 150)
      {
        return; // not laid out yet; the size change that follows fits it
      }

      double zoom = width / 842.0;
      if (this.reportFit == ReportFit.Page)
      {
        zoom = Math.Min(zoom, height / (595.0 + 28.0));
      }

      SetReportZoom(zoom);
    }

    private void OnReportScrollSizeChanged(object sender, SizeChangedEventArgs e) => this.ApplyReportFit();

    private void OnReportZoomPage(object sender, RoutedEventArgs e)
    {
      this.reportFit = ReportFit.Page;
      this.ApplyReportFit();
    }

    private void UpdateReportPageIndicator()
    {
      int total = this.reportPagesStackPanel?.Children.Count ?? 0;
      if (total == 0)
      {
        if (this.reportPageIndicatorText != null) this.reportPageIndicatorText.Text = "—";
        return;
      }
      int cur = Math.Clamp(this.currentReportPageIndex + 1, 1, total);
      if (this.reportPageIndicatorText != null)
      {
        string fmt = Localization.Get("Report_PageXofY");
        this.reportPageIndicatorText.Text = string.Format(fmt, cur, total);
      }
    }

    private void SetReportZoom(double zoom)
    {
      this.reportZoom = Math.Clamp(zoom, 0.35, 2.5);
      if (this.reportScaleTransform != null)
      {
        this.reportScaleTransform.ScaleX = this.reportZoom;
        this.reportScaleTransform.ScaleY = this.reportZoom;
      }
      if (this.reportZoomText != null)
      {
        this.reportZoomText.Text = $"{Math.Round(this.reportZoom * 100)}%";
      }
    }

    private void OnReportZoomIn(object sender, RoutedEventArgs e)
    {
      this.reportFit = ReportFit.None;
      SetReportZoom(this.reportZoom + 0.15);
    }

    private void OnReportZoomOut(object sender, RoutedEventArgs e)
    {
      this.reportFit = ReportFit.None;
      SetReportZoom(this.reportZoom - 0.15);
    }

    private void OnReportZoom100(object sender, RoutedEventArgs e)
    {
      this.reportFit = ReportFit.None;
      SetReportZoom(1.0);
    }

    private void OnReportZoomFit(object sender, RoutedEventArgs e)
    {
      this.reportFit = ReportFit.Width;
      this.ApplyReportFit();
    }

    private void OnReportScrollPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
      if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == System.Windows.Input.ModifierKeys.Control)
      {
        e.Handled = true;
        double delta = e.Delta > 0 ? 0.1 : -0.1;
        this.reportFit = ReportFit.None;
        SetReportZoom(this.reportZoom + delta);
      }
    }

    private void OnReportPagesScrollChanged(object sender, ScrollChangedEventArgs e)
    {
      if (this.reportPagesStackPanel == null || this.reportPagesStackPanel.Children.Count == 0) return;
      double scrollY = this.reportPagesScroll.VerticalOffset;
      double pageHeightWithMargin = (595.0 + 28.0) * this.reportZoom;
      if (pageHeightWithMargin > 0)
      {
        int page = (int)Math.Round(scrollY / pageHeightWithMargin);
        page = Math.Clamp(page, 0, this.reportPagesStackPanel.Children.Count - 1);
        if (page != this.currentReportPageIndex)
        {
          this.currentReportPageIndex = page;
          UpdateReportPageIndicator();
        }
      }
    }

    private void OnReportPrevPage(object sender, RoutedEventArgs e)
    {
      int total = this.reportPagesStackPanel?.Children.Count ?? 0;
      if (total <= 1) return;
      if (this.currentReportPageIndex > 0)
      {
        this.currentReportPageIndex--;
        ScrollToReportPage(this.currentReportPageIndex);
      }
    }

    private void OnReportNextPage(object sender, RoutedEventArgs e)
    {
      int total = this.reportPagesStackPanel?.Children.Count ?? 0;
      if (total <= 1) return;
      if (this.currentReportPageIndex < total - 1)
      {
        this.currentReportPageIndex++;
        ScrollToReportPage(this.currentReportPageIndex);
      }
    }

    private void ScrollToReportPage(int index)
    {
      if (this.reportPagesStackPanel != null && index >= 0 && index < this.reportPagesStackPanel.Children.Count)
      {
        var el = this.reportPagesStackPanel.Children[index] as FrameworkElement;
        el?.BringIntoView();
        UpdateReportPageIndicator();
      }
    }

    private void OnPrintReport(object sender, RoutedEventArgs e)
    {
      var selected = ViewModel.NestMonitorViewModel?.SelectedItem;
      if (selected == null || selected.UsedSheets == null || selected.UsedSheets.Count == 0)
      {
        ViewModel.MessageService.DisplayMessageBox(
          Localization.Get("Msg_NestFirstToPrint"),
          Localization.Get("Btn_PrintReport"),
          DeepNestLib.MessageBoxIcon.Information);
        return;
      }

      if (this.RefuseWhileAnythingOverlaps(Localization.Get("Title_PrintReport")))
      {
        return;
      }

      var plan = this.dxfViewer?.GetProductionPlan();
      if (plan == null || plan.Count == 0)
      {
        plan = selected.UsedSheets.Select(s => ((DeepNestLib.Placement.ISheetPlacement)s, 1, "Sheet")).ToList();
      }

      string units = this.unitsMm ? "mm" : "in"; // the report translates the word itself; it computes with this one
      var colours = this.dxfViewer?.PartColours ?? PartColors.Build(plan.SelectMany(l => l.Sheet.PartPlacements).Select(p => p.Part?.Name));
      int unplacedCount = selected.UnplacedParts?.Count ?? 0;

      var doc = Reports.NestReportPdf.BuildFixedDocument(plan, unplacedCount, units, colours, this.CurrentReportMaterial(), this.CurrentShortage(), this.CurrentReportPictures());

      var printDlg = new System.Windows.Controls.PrintDialog();
      if (printDlg.ShowDialog() == true)
      {
        try
        {
          if (printDlg.PrintTicket != null)
          {
            printDlg.PrintTicket.PageOrientation = System.Printing.PageOrientation.Landscape;
          }
          printDlg.PrintDocument(((System.Windows.Documents.IDocumentPaginatorSource)doc).DocumentPaginator, "SheetNest Production Report");
        }
        catch (System.Exception ex)
        {
          ViewModel.MessageService.DisplayMessageBox(
            $"{Localization.Get("Msg_PrintError")}: {ex.Message}",
            Localization.Get("Btn_PrintReport"),
            DeepNestLib.MessageBoxIcon.Error);
        }
      }
    }

    #endregion
  }
}

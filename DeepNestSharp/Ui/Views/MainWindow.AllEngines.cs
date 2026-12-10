namespace DeepNestSharp.Ui.Views
{
  using System.Collections.Generic;
  using System.Linq;
  using System.Threading.Tasks;
  using System.Windows;
  using DeepNestSharp.RasterNest;
  using Localization = DeepNestSharp.Ui.Localization;

  /// <summary>
  /// "All engines" and "All v2" beside the Nest button (2026-12-10, the user: "запуск всех движков подряд, запуск
  /// всех движков v2"): every engine of the Nest ▾ menu in its order, each the "×" number of times, every run a
  /// row of the variants list; at the end the best of the series is on screen. Stop ends the series; an engine
  /// that fails only ends its own turn. The engine picked for the Nest button stays picked.
  /// </summary>
  public partial class MainWindow
  {
    /// <summary>Set by a run that should end a whole series, not only its engine's turn: stopped, nothing to nest, an error.</summary>
    private bool nestStopsSeries;

    private async void OnNestAll(object sender, RoutedEventArgs e) => await this.RunEngines(v2Only: false);

    private async void OnNestAllV2(object sender, RoutedEventArgs e) => await this.RunEngines(v2Only: true);

    /// <summary>The Nest engines in the menu's order: those order.txt names first, then the rest.</summary>
    private static List<string?> EnginesInMenuOrder()
    {
      var engines = new List<string?> { null };
      if (RNestInstalled)
      {
        engines.Add(RNestKey);
      }

      engines.AddRange(OtherEngines());
      var order = EngineOrder.Read(System.IO.Path.Combine(System.AppContext.BaseDirectory, "engines"));
      var (listed, rest) = EngineOrder.Split(engines, EngineLabel, order);
      return listed.Concat(rest).ToList();
    }

    private async Task RunEngines(bool v2Only)
    {
      if (this.nestCts != null)
      {
        return;
      }

      var engines = EnginesInMenuOrder();
      if (v2Only)
      {
        engines = engines.Where(x => x != null && x != RNestKey && SparrowNestService.SpeaksV2(x)).ToList();
      }

      if (engines.Count == 0)
      {
        ViewModel.MessageService.DisplayMessageBox(Localization.Get("Msg_NoV2Engines"), Localization.Get("Title_Nest"), DeepNestLib.MessageBoxIcon.Information);
        return;
      }

      int repeats = this.NestRepeats;
      int total = engines.Count * repeats;
      int firstRow = this.finishedNests + 1;
      int mode = this.nestMode;
      string? current = CurrentEngine;
      double? pendingFill = this.pendingFillMinShare; // a fill asked for and not yet run waits for the Nest button
      this.pendingFillMinShare = null;
      int run = 0;
      try
      {
        foreach (string? engine in engines)
        {
          this.SetNestMode(0, engine);
          for (int i = 0; i < repeats; i++)
          {
            run++;
            this.nestRunLabel = Localization.Format("Nest_EngineOf", EngineShown(EngineLabel(engine)), run, total) + "  ·  ";
            bool ok = await this.NestOnce(run, total);
            if (this.nestStopsSeries)
            {
              return;
            }

            if (!ok)
            {
              run += repeats - 1 - i; // this engine failed: on to the next
              break;
            }
          }
        }
      }
      finally
      {
        this.nestRunLabel = string.Empty;
        this.pendingFillMinShare = pendingFill;
        this.SetNestMode(mode, current);
        this.ShowSeriesBest(firstRow, fill: false);
      }
    }
  }
}

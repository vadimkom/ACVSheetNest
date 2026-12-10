namespace DeepNestSharp.Ui.Views
{
  using System;
  using System.Collections.Generic;
  using System.Linq;
  using DeepNestLib.NestProject;
  using DeepNestLib.Placement;
  using DeepNestSharp.Domain.ViewModels;
  using DeepNestSharp.RasterNest;

  /// <summary>The variants list in a .dnestz (<see cref="ProjectArchive"/>): every row saved with the project and shown again on opening.</summary>
  public partial class MainWindow
  {
    /// <summary>The variants rows as a .dnestz keeps them; the row whose nest is on screen is marked selected.</summary>
    private IReadOnlyList<ArchivedRun> ArchiveRunRows()
    {
      var onScreen = ViewModel.NestMonitorViewModel.SelectedItem;
      var rows = new List<ArchivedRun>();
      foreach (var r in this.nestRuns)
      {
        if (r.Result == null)
        {
          continue;
        }

        bool selected = ReferenceEquals(r.Result, onScreen);
        rows.Add(new ArchivedRun
        {
          Number = r.RunNumber,
          Engine = r.EngineRaw,
          EngineKey = r.EngineKey,
          IsDraft = r.IsDraft,
          IsRows = r.IsRows,
          IsSaved = r.IsSaved,
          IsBest = r.IsBest,
          Selected = selected,
          FirstSeed = r.FirstSeed,
          Seconds = double.IsInfinity(r.Seconds) ? null : r.Seconds,
          TimeText = r.IsSaved ? null : r.TimeText,
          OffcutWidth = r.Offcut?.W,
          OffcutHeight = r.Offcut?.H,
          RunMode = r.RunMode,
          RunEngine = r.RunEngine,
          FillMinShare = r.FillMinShare,
          ResultJson = selected ? null : (r.Result as NestResult)?.ToJson(false),
        });
      }

      return rows;
    }

    /// <summary>
    /// After a .dnestz opened: its rows go back into the variants list, best first as ever. The row of the nest
    /// on screen (<paramref name="onScreen"/>, made from the project's own nest) takes its saved engine, seed
    /// and time. Seeds and row numbers go on from the saved ones, so a new press never repeats a saved run.
    /// </summary>
    private void RestoreArchivedRuns(NestProjectViewModel doc, NestRunHistoryItem onScreen)
    {
      ViewModel.ArchiveRuns ??= this.ArchiveRunRows;
      var rows = doc?.ArchivedRuns;
      if (doc != null)
      {
        doc.ArchivedRuns = null;
      }

      if (rows == null || rows.Count == 0)
      {
        return;
      }

      double spacing = this.dxfViewer?.DefaultPartSpacing ?? 0;
      var items = new List<NestRunHistoryItem>();
      foreach (var row in rows)
      {
        NestRunHistoryItem item;
        if (row.Selected)
        {
          if (onScreen == null)
          {
            continue;
          }

          item = onScreen;
        }
        else
        {
          NestResult result;
          try
          {
            result = NestResult.FromJson(row.ResultJson);
          }
          catch (Exception)
          {
            continue; // a run that cannot be read is left out; the rest still open
          }

          if (result == null || result.UsedSheets.Count == 0)
          {
            continue;
          }

          item = new NestRunHistoryItem
          {
            Result = result,
            UtilizationText = FormattableString.Invariant($"{result.MaterialUtilization * 100:0.#}%"),
            PlacedText = FormattableString.Invariant($"{result.TotalPlacedCount} / {result.TotalPartsCount}"),
            SheetsText = FormattableString.Invariant($"{result.UsedSheets.Count}"),
            Offcut = row.OffcutWidth is double w && row.OffcutHeight is double h
              ? (w, h)
              : RasterNest.LargestOffcut.Of(result, spacing),
          };
        }

        item.RunNumber = row.Number;
        item.EngineText = row.Engine;
        item.EngineKey = row.EngineKey ?? string.Empty;
        item.IsDraft = row.IsDraft;
        item.IsRows = row.IsRows;
        item.IsSaved = row.IsSaved;
        item.FirstSeed = row.FirstSeed;
        item.Seconds = row.Seconds ?? double.PositiveInfinity;
        item.TimeText = row.TimeText;
        item.RunMode = row.RunMode;
        item.RunEngine = row.RunEngine;
        item.FillMinShare = row.FillMinShare;
        item.Repeats = SparrowNestService.RepeatsOf(item.Result);
        items.Add(item);

        if (!string.IsNullOrEmpty(item.EngineKey) && row.FirstSeed is int seed)
        {
          this.runSeedOffsets.TryGetValue(item.EngineKey, out int next);
          this.runSeedOffsets[item.EngineKey] = Math.Max(next, seed - 1 + 50);
        }
      }

      if (items.Count == 0)
      {
        return;
      }

      // The nest on screen was in no row (the list cleared after it): it stays, as "Saved".
      if (onScreen != null && !items.Contains(onScreen))
      {
        onScreen.RunNumber = items.Max(i => i.RunNumber) + 1;
        items.Add(onScreen);
      }

      // The on-screen row first made as "Saved", number 1: put the saved rows in its place.
      this.nestRuns.Clear();
      foreach (var item in items)
      {
        int at = 0;
        while (at < this.nestRuns.Count && CompareRuns(this.nestRuns[at], item) >= 0)
        {
          at++;
        }

        this.nestRuns.Insert(at, item);
      }

      for (int i = 0; i < this.nestRuns.Count; i++)
      {
        this.nestRuns[i].IsBest = i == 0;
      }

      this.finishedNests = Math.Max(this.finishedNests, items.Max(i => i.RunNumber));
      this.runsListView.Items.Refresh();
      if (onScreen != null && this.nestRuns.Contains(onScreen))
      {
        this.runsListView.SelectedItem = onScreen;
      }
    }
  }
}

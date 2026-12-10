namespace DeepNestSharp.Domain.ViewModels
{
  using System;
  using System.Threading.Tasks;
  using System.Windows.Input;
  using DeepNestLib;
  using DeepNestLib.Placement;
  using DeepNestSharp.Domain.Docking;
  using DeepNestSharp.Domain.Services;

  public interface IMainViewModel
  {
    event EventHandler ActiveDocumentChanged;

    IAboutDialogService AboutDialogService { get; set; }

    IFileViewModel ActiveDocument { get; set; }

    ICommand ActiveDocumentSaveAsCommand { get; }

    ICommand ActiveDocumentSaveCommand { get; }

    ICommand CreateNestProjectCommand { get; }

    IDispatcherService DispatcherService { get; }

    ICommand ExitCommand { get; }

    ICommand LoadNestProjectCommand { get; }

    IMessageService MessageService { get; }

    INestMonitorViewModel NestMonitorViewModel { get; }

    ISvgNestConfigViewModel SvgNestConfigViewModel { get; }

    string Title { get; }

    /// <summary>Writes one file per layout; true when they were written.</summary>
    Task<bool> ExportLayoutsAsync(System.Collections.Generic.IReadOnlyList<(ISheetPlacement Sheet, int Count, System.Collections.Generic.IReadOnlyCollection<DeepNestLib.IO.OffcutLine> Offcut)> layouts);

    void OnLoadNestProject(string filePath);

    /// <summary>Loads a project by path with the same save-your-result confirmation the Open menu uses.</summary>
    void LoadNestProjectInteractive(string filePath);

    Task OnLoadNestProjectAsync();

    /// <summary>Saves the document; returns false when the user cancels the Save As dialog.</summary>
    bool Save(IFileViewModel fileViewModel, bool v);

    /// <summary>The variants list as rows for a .dnestz (set by the window).</summary>
    Func<System.Collections.Generic.IReadOnlyList<DeepNestLib.NestProject.ArchivedRun>> ArchiveRuns { get; set; }

    /// <summary>Writes the project as a .dnestz with its drawings and runs; returns how many drawings went in and those that could not be read.</summary>
    (int Copied, System.Collections.Generic.IReadOnlyList<string> Missing) WriteArchive(NestProjectViewModel project, string target);
  }
}

namespace DeepNestSharp.CiTests
{
  using System.Globalization;
  using DeepNestSharp.Ui;
  using DeepNestSharp.Ui.UserControls;
  using FluentAssertions;
  using Xunit;

  /// <summary>The Nesting step's cards say each sheet's size (2026-12-15).</summary>
  public class SheetSizeTextFixture
  {
    [Fact]
    public void ASheetReadsAsWidthByHeightInTheProjectsUnits()
    {
      var culture = CultureInfo.CurrentCulture;
      string language = Localization.CurrentLanguage;
      try
      {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Localization.CurrentLanguage = "ru";
        DxfViewer.SheetSizeText(2500, 1250, unitsMm: true).Should().Be("2500 × 1250 мм");
        DxfViewer.SheetSizeText(2500.04, 1249.96, unitsMm: true).Should().Be("2500 × 1250 мм");
        DxfViewer.SheetSizeText(1000.5, 600, unitsMm: true).Should().Be("1000.5 × 600 мм");
        DxfViewer.SheetSizeText(48, 96.125, unitsMm: false).Should().StartWith("48 × 96.13 ");
      }
      finally
      {
        CultureInfo.CurrentCulture = culture;
        Localization.CurrentLanguage = language;
      }
    }
  }
}

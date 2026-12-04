using System.Windows.Controls;

namespace PdfToWord.Views;

public partial class TermsView : UserControl
{
    public TermsView() => InitializeComponent();

    void OnCandidatesSizeChanged(object sender, System.Windows.SizeChangedEventArgs e) =>
        ColumnFill.Fill(CandidateList, ExampleColumn, 200);

    void OnMismatchesSizeChanged(object sender, System.Windows.SizeChangedEventArgs e) =>
        ColumnFill.Fill(MismatchList, ChaptersColumn, 160);
}

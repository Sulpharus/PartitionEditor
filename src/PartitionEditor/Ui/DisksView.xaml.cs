using System.Windows.Controls;

namespace PartitionEditor.Ui;

public partial class DisksView : UserControl
{
    public DisksViewModel Vm { get; } = new();

    public DisksView()
    {
        InitializeComponent();
        DataContext = Vm;
    }
}

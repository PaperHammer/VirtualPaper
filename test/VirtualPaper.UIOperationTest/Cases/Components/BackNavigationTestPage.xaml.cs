using Microsoft.UI.Xaml.Controls;
using VirtualPaper.UIComponent.Templates;

namespace VirtualPaper.UIOperationTest.Cases;

public sealed partial class BackNavigationTestPage : ArcPage {
    public override Type ArcType => typeof(BackNavigationTestPage);
    protected override bool IsMultiInstance => true;
    protected override Frame? BackNavigationFrame => InnerFrame;
    internal Frame Navigation => InnerFrame;
    public BackNavigationTestPage() => InitializeComponent();
}

using STranslate.ViewModels.Pages;

namespace STranslate.Views.Pages;

public partial class InlineDictionaryPage
{
    public InlineDictionaryPage(InlineDictionaryViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += (_, _) => viewModel.RefreshTranslationServices();
    }

    private void OnTranslationServicesOpened(object sender, EventArgs e) =>
        ((InlineDictionaryViewModel)DataContext).RefreshTranslationServices();
}

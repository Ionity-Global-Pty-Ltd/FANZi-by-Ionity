using Avalonia.Controls;
using Fanzi.FanControl.ViewModels;

namespace Fanzi.FanControl.Views;

public partial class BrowserView : UserControl
{
    public BrowserView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => AttachClipboard();
        DataContextChanged += (_, _) => AttachClipboard();
    }

    /// <summary>Gives the view model a clipboard writer for the Copy cookies / Copy path buttons.</summary>
    private void AttachClipboard()
    {
        if (DataContext is BrowserViewModel vm)
        {
            vm.CopyToClipboard = async text =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(text);
            };
        }
    }
}

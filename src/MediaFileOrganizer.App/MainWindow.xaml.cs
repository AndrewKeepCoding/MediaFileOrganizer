using MediaFileOrganizer.Presentation;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace MediaFileOrganizer.App;

public sealed partial class MainWindow : Window
{
    public FolderPreviewViewModel ViewModel { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        Title = "Media File Organizer";
        AppWindow.Resize(new SizeInt32(960, 800));
    }
}

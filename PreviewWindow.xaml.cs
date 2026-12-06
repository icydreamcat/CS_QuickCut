using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace CS_QuickCut;

public partial class PreviewWindow : Window
{
    public PreviewWindow()
    {
        InitializeComponent();
    }

    public void SetFrame(BitmapSource bitmap, string info)
    {
        FrameImage.Source = bitmap;
        InfoText.Text = info;
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Hide();
}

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

        // 按实际帧分辨率/宽高比调整窗口，兼容 4:3、16:10、21:9。
        double bw = bitmap.PixelWidth;
        double bh = bitmap.PixelHeight;
        if (bw <= 0 || bh <= 0) return;
        var work = ScreenGeometry.GetWorkArea(this);
        double maxW = Math.Max(320, work.Width * 0.8);
        double maxH = Math.Max(240, work.Height * 0.8);
        double scale = Math.Min(maxW / bw, maxH / bh);
        Width = Math.Max(320, bw * scale + 16);
        Height = Math.Max(240, bh * scale + 52);
        Left = work.Left + (work.Width - Width) / 2;
        Top = work.Top + (work.Height - Height) / 2;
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

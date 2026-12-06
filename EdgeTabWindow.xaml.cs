using System.Windows;
using System.Windows.Input;

namespace CS_QuickCut;

public partial class EdgeTabWindow : Window
{
    public event Action? Clicked;

    public EdgeTabWindow(string text, bool vertical)
    {
        InitializeComponent();
        Label.Text = text;

        if (vertical)
        {
            Width = 30;
            Height = 104;
            Label.Text = string.Join("\n", text.ToCharArray());
        }
        else
        {
            Width = 132;
            Height = 26;
        }
    }

    private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Clicked?.Invoke();
    }
}

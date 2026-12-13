using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeskCorral.Native;

namespace DeskCorral.Views;

public partial class InputDialog : Window
{
    public string InputText => InputBox.Text;

    public InputDialog(string title, string prompt, string defaultValue = "", Window? owner = null)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        PromptLabel.Text = prompt;
        InputBox.Text = defaultValue;
        UpdateConfirmEnabled();

        if (owner != null && owner.IsLoaded && owner.IsVisible)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
        }

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            {
                target.BackgroundColor = Colors.Transparent;
            }
            bool useAcrylic = Motion.EffectiveRenderTier >= 2;
            Win32Interop.ApplyGlassWindowChrome(
                hwnd,
                useAcrylic: useAcrylic,
                acrylicTintAbgr: Win32Interop.MakeAbgrColor(0x0E, 0x16, 0x18, 0x1E),
                isLightTheme: false);
        };

        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnInputTextChanged(object sender, TextChangedEventArgs e) => UpdateConfirmEnabled();

    private void UpdateConfirmEnabled()
    {
        if (ConfirmButton != null)
        {
            ConfirmButton.IsEnabled = !string.IsNullOrWhiteSpace(InputBox.Text);
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InputBox.Text)) return;
        DialogResult = true;
        Close();
    }
}

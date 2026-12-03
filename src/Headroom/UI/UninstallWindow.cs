using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using Headroom.Core;

namespace Headroom.UI
{
    /// <summary>Small branded uninstaller (Apps &amp; features → Headroom → Uninstall runs "Headroom.exe --uninstall").</summary>
    public class UninstallWindow : Window
    {
        public UninstallWindow()
        {
            Title = "Uninstall Headroom"; Width = 520; Height = 400; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = (System.Windows.Media.Brush)FindResource("Bg"); Foreground = (System.Windows.Media.Brush)FindResource("Text");
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 40, GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(0) });
            var root = new Grid();
            root.Children.Add(new WaveField { Lines = 10, Intensity = 0.7 });
            var sp = new StackPanel { Margin = new Thickness(40, 34, 40, 30) };
            sp.Children.Add(new LogoMark { Width = 84, Height = 84, HorizontalAlignment = HorizontalAlignment.Left });
            sp.Children.Add(new TextBlock { Text = "Uninstall Headroom?", Style = (Style)FindResource("H1"), FontSize = 26, Margin = new Thickness(0, 18, 0, 6) });
            var status = new TextBlock { Style = (Style)FindResource("MutedT"), Text = "Your Windows audio settings are restored exactly as Headroom found them." };
            sp.Children.Add(status);
            var cable = new CheckBox { Style = (Style)FindResource("Switch"), Margin = new Thickness(0, 20, 0, 0), Content = new TextBlock { Text = "Also remove VB-CABLE" } };
            sp.Children.Add(cable);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 30, 0, 0) };
            var cancel = new Button { Content = "Keep it", Style = (Style)FindResource("Ghost"), Margin = new Thickness(0, 0, 12, 0) };
            var go = new Button { Content = "Uninstall", Style = (Style)FindResource("Danger") };
            cancel.Click += (_, _) => Close();
            go.Click += async (_, _) =>
            {
                go.IsEnabled = cancel.IsEnabled = cable.IsEnabled = false;
                status.Text = "Restoring audio settings and removing files…";
                try { await Installer.Uninstall(cable.IsChecked == true, Settings.Load()); status.Text = "Headroom was removed. Thanks for trying it."; }
                catch (Exception ex) { status.Text = "Something went wrong: " + ex.Message; }
                cancel.Content = "Close"; cancel.IsEnabled = true;
            };
            row.Children.Add(cancel); row.Children.Add(go);
            sp.Children.Add(row);
            root.Children.Add(sp);
            Content = new Border { BorderBrush = (System.Windows.Media.Brush)FindResource("Line"), BorderThickness = new Thickness(1), Child = root };
        }
    }
}

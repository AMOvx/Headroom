using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Headroom.UI
{
    /// <summary>Dev tool: Headroom.exe --snapshot DIR renders each screen to PNG (README screenshots, visual checks).</summary>
    public static class Snapshot
    {
        public static async void Run(string dir)
        {
            Directory.CreateDirectory(dir);
            var setup = new SetupWindow { Left = -20000, ShowActivated = false };
            setup.Show(); await Task.Delay(2500);
            Save(setup, Path.Combine(dir, "setup-welcome.png"));
            Click(setup, "ToOptions_Click"); await Task.Delay(600); Save(setup, Path.Combine(dir, "setup-options.png"));
            foreach (var n in new[] { "POptions" }) ((FrameworkElement)setup.FindName(n)).Visibility = Visibility.Collapsed;
            ((FrameworkElement)setup.FindName("PFinish")).Visibility = Visibility.Visible; await Task.Delay(500); Save(setup, Path.Combine(dir, "setup-finish.png"));
            setup.Close();

            var main = new MainWindow { Left = -20000, ShowActivated = false };
            main.Show(); await Task.Delay(6000);
            Save(main, Path.Combine(dir, "app-home.png"));
            ((CheckBox)main.FindName("AdvancedSwitch")).IsChecked = true;
            foreach (var (tag, file) in new[] { ("Surround", "app-surround"), ("Tuning", "app-tuning"), ("Mixer", "app-mixer"), ("Doctor", "app-doctor"), ("Settings", "app-settings") })
            {
                foreach (var rb in FindAll<RadioButton>(main)) if ((rb.Tag as string) == tag) { rb.Visibility = Visibility.Visible; rb.IsChecked = true; }
                await Task.Delay(1500); Save(main, Path.Combine(dir, file + ".png"));
            }
            Application.Current.Shutdown();
        }

        static void Click(Window w, string method) => w.GetType().GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, new object[] { w, new RoutedEventArgs() });

        static System.Collections.Generic.IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is T t) yield return t;
                foreach (var x in FindAll<T>(c)) yield return x;
            }
        }

        static void Save(Window w, string path)
        {
            var el = (FrameworkElement)w.Content;
            var bmp = new RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) { dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(3, 4, 5)), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight)); dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight)); }
            bmp.Render(dv);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
            using var f = File.Create(path); enc.Save(f);
        }
    }
}

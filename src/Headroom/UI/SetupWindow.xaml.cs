using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Headroom.Core;
using Headroom.Dsp;

namespace Headroom.UI
{
    public partial class SetupWindow : Window
    {
        readonly string[] stepNames = { "Welcome", "Options", "Install", "Finish" };
        bool installing, rebootNeeded;
        string dir;
        Scan scan;
        readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
        DateTime started;

        public SetupWindow()
        {
            InitializeComponent();
            VersionText.Text = "v" + Installer.Version + "  ·  by AMO";
            DirBox.Text = Paths.InstallDir;
            Pulse(DetectPulse);
            ShowPage(0);
            Loaded += async (_, _) => await Detect();
            clock.Tick += (_, _) => Elapsed.Text = $"elapsed {(DateTime.Now - started):mm\\:ss}";
        }

        static void Pulse(UIElement e)
        {
            var sc = new ScaleTransform(1, 1, 23, 23); e.RenderTransform = sc;
            var a = new DoubleAnimation(0.4, 1.25, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever };
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, a); sc.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            e.BeginAnimation(OpacityProperty, new DoubleAnimation(0.9, 0, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever });
        }

        async Task Detect()
        {
            for (int i = 0; i < 40 && IsLoaded; i++)
            {
                scan = await Task.Run(Devices.Run);
                var h = scan.Headphones.FirstOrDefault();
                bool cable = scan.AllCable.Count > 0;
                OptCable.IsChecked = !cable || scan.CableIn == null;
                CableNote.Text = cable ? "Already installed ✓  Setup will configure it for 7.1." : "Downloaded from vb-audio.com (1.3 MB). Required for games to see 7.1.";
                if (h != null)
                {
                    DetectTitle.Text = $"Found {h.Model}";
                    DetectSub.Text = h.Tuned ? $"{h.Brand} · tuned profile ready · {h.Kind}" : $"{h.Kind} · universal profile";
                    DetectPulse.BeginAnimation(OpacityProperty, null); DetectPulse.Opacity = 0.9;
                    return;
                }
                await Task.Delay(1500);
            }
        }

        void ShowPage(int i)
        {
            var pages = new FrameworkElement[] { PWelcome, POptions, PInstall, PFinish };
            for (int p = 0; p < pages.Length; p++)
            {
                if (p == i)
                {
                    pages[p].Visibility = Visibility.Visible;
                    var tt = new TranslateTransform(0, 14); pages[p].RenderTransform = tt;
                    tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase() });
                    pages[p].BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(280)));
                }
                else pages[p].Visibility = Visibility.Collapsed;
            }
            Steps.Children.Clear();
            for (int s = 0; s < stepNames.Length; s++)
            {
                Steps.Children.Add(new TextBlock
                {
                    Text = stepNames[s], FontSize = 12, Margin = new Thickness(8, 0, 8, 0),
                    Foreground = s == i ? (Brush)FindResource("Accent") : s < i ? (Brush)FindResource("Text") : (Brush)FindResource("Muted"),
                    FontWeight = s == i ? FontWeights.SemiBold : FontWeights.Normal
                });
                if (s < stepNames.Length - 1) Steps.Children.Add(new TextBlock { Text = "—", Foreground = (Brush)FindResource("Line2"), FontSize = 12 });
            }
        }

        void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Close_Click(object s, RoutedEventArgs e)
        {
            if (installing && MessageBox.Show(this, "Setup is still running. Quit anyway?", "Headroom", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            Close();
        }
        void ToOptions_Click(object s, RoutedEventArgs e) => ShowPage(1);
        void Back_Click(object s, RoutedEventArgs e) => ShowPage(0);
        void Browse_Click(object s, RoutedEventArgs e)
        {
            using var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = DirBox.Text, Description = "Install Headroom to…" };
            if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) DirBox.Text = d.SelectedPath.EndsWith("Headroom") ? d.SelectedPath : Path.Combine(d.SelectedPath, "Headroom");
        }

        // ------------------------------------------------------------------ install
        class Row { public TextBlock Icon, Label, Detail; }
        Row AddRow(string label)
        {
            var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var r = new Row
            {
                Icon = new TextBlock { Text = "·", FontFamily = (FontFamily)FindResource("Mono"), Foreground = (Brush)FindResource("Muted"), FontSize = 14 },
                Label = new TextBlock { Text = label, Foreground = (Brush)FindResource("Muted") },
                Detail = new TextBlock { Style = (Style)FindResource("MonoT"), Margin = new Thickness(0, 2, 0, 0) }
            };
            var sp = new StackPanel(); sp.Children.Add(r.Label); sp.Children.Add(r.Detail);
            Grid.SetColumn(sp, 1); g.Children.Add(r.Icon); g.Children.Add(sp);
            StepList.Children.Add(g);
            return r;
        }

        void Active(Row r) { r.Icon.Text = "◌"; r.Icon.Foreground = (Brush)FindResource("Accent"); r.Label.Foreground = (Brush)FindResource("Text"); r.Icon.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(0.5)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }); }
        void Done(Row r, bool ok, string detail = null)
        {
            r.Icon.BeginAnimation(OpacityProperty, null); r.Icon.Opacity = 1;
            r.Icon.Text = ok ? "✓" : "!"; r.Icon.Foreground = (Brush)FindResource(ok ? "Accent" : "Warn");
            if (detail != null) r.Detail.Text = detail;
        }
        void SetProgress(double v, string title = null, string detail = null)
        {
            Progress.Value = v; Percent.Text = $"{v * 100:0}%";
            Logo.Level = v;
            if (title != null) StepTitle.Text = title;
            if (detail != null) StepDetail.Text = detail;
        }

        async void Install_Click(object sender, RoutedEventArgs e)
        {
            dir = DirBox.Text.Trim();
            bool wantCable = OptCable.IsChecked == true, wantChat = OptChat.IsChecked == true, wantDesk = OptDesktop.IsChecked == true;
            installing = true; started = DateTime.Now; clock.Start();
            ShowPage(2);
            Waves.Intensity = 1.6;
            var rCopy = AddRow("Install Headroom");
            var rHrtf = AddRow("Build HRTF surround models");
            var rCable = AddRow("VB-CABLE virtual 7.1 device");
            var rTune = AddRow("Tune Windows audio for gaming");
            var rReg = AddRow("Shortcuts & uninstaller");
            try
            {
                Active(rCopy); SetProgress(0.03, "Installing Headroom", dir);
                await Task.Run(() => { Installer.CopyApp(dir); Installer.ExtractGuide(dir); });
                Done(rCopy, true, dir);

                Active(rHrtf); SetProgress(0.15, "Building surround models", "Brown–Duda head model · pinna cues · rooms");
                int m = 0;
                foreach (var model in Filters.Models)
                {
                    await Task.Run(() => Filters.Synth(model));
                    m++; rHrtf.Detail.Text = $"{model.Label} ✓   ({m}/{Filters.Models.Count})";
                    SetProgress(0.15 + 0.15 * m / Filters.Models.Count);
                }
                Done(rHrtf, true, string.Join(" · ", Filters.Models.Select(x => x.Label)));

                Active(rCable); SetProgress(0.32, "Setting up 7.1", "");
                var before = await Task.Run(Devices.Run);
                if (before.CableIn != null)
                {
                    var r = await Task.Run(() => Cable.Configure(before));
                    Done(rCable, true, "already installed · " + r);
                }
                else if (wantCable)
                {
                    Hint.Text = "";
                    var prog = new Progress<(string msg, double pct)>(p =>
                    {
                        SetProgress(0.32 + 0.38 * p.pct, null, p.msg); rCable.Detail.Text = p.msg;
                        Hint.Text = p.msg.Contains("Approve") ? "⚠ approve the Windows driver prompt" : "";
                    });
                    var res = await Cable.Install(prog);
                    Hint.Text = "";
                    rebootNeeded = res.Contains("Restart");
                    Done(rCable, !res.Contains("fail", StringComparison.OrdinalIgnoreCase) && !res.Contains("cancel"), res);
                }
                else Done(rCable, false, "skipped. You can install it later from Doctor.");

                Active(rTune); SetProgress(0.74, "Tuning Windows audio", "");
                var notes = new List<string>();
                await Task.Run(async () =>
                {
                    var s = Devices.Run();
                    Cable.RepairDefaults(before, s);
                    Fixes.DuckingOff = true; notes.Add("ducking off");
                    if (wantChat)
                    {
                        var cfg = Settings.Load();
                        var checks = Doctor.Run(Devices.Run(), cfg, false, Fixes.HandsFree());
                        var fixable = checks.Where(c => c.Id is "hfp" or "mic" or "out" or "vol").ToList();
                        var log = await Doctor.FixAll(fixable, cfg);
                        notes.AddRange(log);
                    }
                });
                Done(rTune, true, string.Join(" · ", notes.Take(3)));

                Active(rReg); SetProgress(0.9, "Final touches", "");
                await Task.Run(() =>
                {
                    var exe = Path.Combine(dir, "Headroom.exe");
                    Installer.Shortcut(Installer.StartMenuLink, exe);
                    if (wantDesk) Installer.Shortcut(Installer.DesktopLink, exe);
                    Installer.Register(dir);
                });
                Done(rReg, true, "Start menu" + (wantDesk ? " · Desktop" : "") + " · Apps & features");
                SetProgress(1, "Installed", "");
                Progress.Busy = false;
                await Task.Delay(700);
                RebootCard.Visibility = rebootNeeded ? Visibility.Visible : Visibility.Collapsed;
                ShowPage(3);
            }
            catch (Exception ex)
            {
                Paths.Write("setup failed: " + ex);
                StepTitle.Text = "Setup hit a problem";
                StepDetail.Text = ex.Message + "   (details in %AppData%\\Headroom\\headroom.log)";
                Progress.Busy = false;
            }
            finally { installing = false; clock.Stop(); Waves.Intensity = 1; }
        }

        void Finish_Click(object sender, RoutedEventArgs e)
        {
            var exe = Path.Combine(dir, "Headroom.exe");
            try
            {
                AutoStart.Set(FinAuto.IsChecked == true, exe);
                if (FinGuide.IsChecked == true) Installer.LaunchAsUser(Path.Combine(dir, "guide", "index.html"));
                if (FinLaunch.IsChecked == true) Installer.LaunchAsUser(exe);
            }
            catch (Exception ex) { Paths.Write("finish: " + ex); }
            Close();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Threading;
using Headroom.Core;
using Headroom.Dsp;
using NAudio.CoreAudioApi;

namespace Headroom.UI
{
    public partial class MainWindow : Window
    {
        readonly Settings cfg = Settings.Load();
        readonly Engine engine = new();
        readonly SemaphoreSlim cfgLock = new(1, 1);
        Scan scan = new();
        List<HandsFreeDevice> hf = new();
        DateTime hfAt = DateTime.MinValue;
        List<Check> checks = new();
        string page = "Home";
        bool loading = true, quitting, trayHintShown;
        readonly DispatcherTimer fast = new() { Interval = TimeSpan.FromMilliseconds(60) };
        readonly DispatcherTimer slow = new() { Interval = TimeSpan.FromSeconds(30) };   // fallback; Watcher drives real-time
        Watcher watcher;
        DispatcherTimer kick;
        readonly DispatcherTimer mix = new() { Interval = TimeSpan.FromMilliseconds(300) };

        Headphone Hp => scan.Headphones.FirstOrDefault(h => h.Model == cfg.Selected) ?? scan.Headphones.FirstOrDefault();
        Brush R(string k) => (Brush)FindResource(k);

        public MainWindow()
        {
            InitializeComponent();
            AdvancedSwitch.IsChecked = cfg.Advanced;
            ApplyMode();
            SetAuto.IsChecked = AutoStart.Enabled; SetEngine.IsChecked = cfg.EngineOnLaunch; SetGuard.IsChecked = cfg.GuardMic;
            SetAutoFix.IsChecked = cfg.AutoFixOnLaunch; SetTray.IsChecked = cfg.CloseToTray;
            WidthS.Value = cfg.Width; VolS.Value = cfg.Volume;
            (cfg.Mode == "stereo" ? ModeStereo : ModeSurround).IsChecked = true;
            AboutText.Text = $"Headroom v{Installer.Version} · made by AMO · github.com/AMOvx/Headroom";
            Radar.SpeakerClicked += async ch => { await EnsureEngine(); engine.Test(ch); };
            fast.Tick += (_, _) => FastTick();
            slow.Tick += async (_, _) => await SlowTick();
            mix.Tick += (_, _) => { if (page == "Mixer" && IsVisible) RefreshMixer(); };
            Loaded += async (_, _) => await Boot();
            StateChanged += (_, _) => Frame.BorderThickness = new Thickness(WindowState == WindowState.Maximized ? 7 : 1);
        }

        async Task Boot()
        {
            await RefreshAll(true);
            await Reconfigure();
            if (cfg.AutoFixOnLaunch)
            {
                var easy = checks.Where(c => c.Health != Health.Ok && c.Fix != null && c.AdminOps == null && c.Id is "mic" or "out" or "duck" or "fmt").ToList();
                foreach (var c in easy) try { Paths.Write("auto-fix: " + await c.Fix()); } catch { }
                if (easy.Count > 0) await RefreshAll(false);
            }
            if ((cfg.EngineOnLaunch || Environment.GetCommandLineArgs().Contains("--engine")) && Hp?.StereoId != null) await StartEngine();
            loading = false;
            fast.Start(); slow.Start(); mix.Start();
            kick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            kick.Tick += async (_, _) => { kick.Stop(); await SlowTick(); };
            try { watcher = new Watcher(); watcher.Changed += () => Dispatcher.BeginInvoke(() => { kick.Stop(); kick.Start(); }); } catch (Exception ex) { Paths.Write("watcher: " + ex.Message); slow.Interval = TimeSpan.FromSeconds(3); }
        }

        // ================================================================ refresh
        async Task RefreshAll(bool forceHf)
        {
            scan = await Task.Run(Devices.Run);
            if (forceHf || (DateTime.Now - hfAt).TotalSeconds > 20) { hf = await Task.Run(Fixes.HandsFree); hfAt = DateTime.Now; }
            checks = await Task.Run(() => Doctor.Run(scan, cfg, engine.Running, hf));
            RenderHome(); RenderDoctor(); RenderPresets(); RenderModels(); RenderEq();
        }

        void FastTick()
        {
            Array.Copy(engine.Levels, Radar.Levels, 8);
            Radar.Active = engine.Running;
            HeroLogo.Level = Math.Min(1, engine.Levels.Sum() * 3);
            if (engine.Running)
                EngineStats.Text = $"input {(engine.InChannels > 0 ? engine.InChannels + " ch" : "test")}   ·   buffer {engine.BufferMs:0} ms   ·   limiter {engine.LimiterDb:0.0} dB   ·   dropouts {engine.Dropouts}";
            else EngineStats.Text = engine.Error;
        }

        /// <summary>The guard: keeps the setup healthy without the user doing anything.</summary>
        async Task SlowTick()
        {
            if (quitting) return;
            var s = await Task.Run(Devices.Run);
            var h = s.Headphones.FirstOrDefault(x => x.Model == cfg.Selected) ?? s.Headphones.FirstOrDefault();
            if (engine.Running && (h?.StereoId == null))
            {
                await StopEngine(); Toast("Headphones disconnected. 7.1 engine paused and sound sent back to the speakers."); Notify("Headphones disconnected");
            }
            if (cfg.GuardMic)
            {
                var bad = new[] { s.DefIn, s.DefCommIn }.Select(s.Get).FirstOrDefault(e => e != null && (e.IsCable || (e.Transport == Transport.BluetoothHandsFree && hf.Any(d => !d.Enabled))));
                if (bad != null && s.BestMic != null) { Policy.SetDefault(s.BestMic.Id); Toast($"Guard: default mic switched back from '{bad.Name}' to '{s.BestMic.Name}'."); Paths.Write("guard mic " + bad.Name); }
                if (!engine.Running && s.Get(s.DefOut)?.IsCable == true && h?.StereoId != null) { Policy.SetDefault(h.StereoId); Toast("Sound was going into the cable with the engine off (silence). No need to pick the cable yourself: press Start 7.1 and Headroom routes it."); }
            }
            if (!engine.Running && cfg.EngineOnLaunch && h?.StereoId != null && !loading && scan.Headphones.Count == 0) await StartEngine();
            var changed = string.Join("|", s.Endpoints.Select(e => e.Id)) != string.Join("|", scan.Endpoints.Select(e => e.Id)) || s.DefOut != scan.DefOut || s.DefCommIn != scan.DefCommIn;
            scan = s;
            if (changed) await RefreshAll(false);
            else { checks = Doctor.Run(scan, cfg, engine.Running, hf); RenderHome(); if (page == "Doctor") RenderDoctor(); }
            UpdateEngineUi();
        }

        // ================================================================ home
        static Border Chip(string text, Brush b) => new()
        {
            BorderBrush = b, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(11, 4, 11, 4), Margin = new Thickness(0, 0, 8, 8),
            Child = new TextBlock { Text = text, FontSize = 12, Foreground = b }
        };

        void RenderHome()
        {
            var h = Hp;
            SwitchHp.Visibility = scan.Headphones.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            HpChips.Children.Clear(); Tips.Children.Clear();
            if (h == null)
            {
                HpTier.Text = "NOTHING CONNECTED"; HpName.Text = "Connect your headphones"; HpBrand.Text = "Bluetooth or USB. Headroom picks them up automatically."; HpSpecs.Text = "";
            }
            else
            {
                HpTier.Text = h.Tuned ? "DETECTED · TUNED PROFILE" : "DETECTED · UNIVERSAL PROFILE";
                HpName.Text = h.Model; HpBrand.Text = h.Brand; HpSpecs.Text = h.Specs;
                HpChips.Children.Add(Chip(h.Kind, R(h.Kind == "Classic Bluetooth" ? "Muted" : "Accent")));
                HpChips.Children.Add(h.StereoId != null ? Chip("Stereo ready", R("Accent")) : Chip("No stereo output", R("Bad")));
                var hfOn = HfOn(h);
                if (h.Kind == "Classic Bluetooth") HpChips.Children.Add(hfOn ? Chip("Hands-Free trap armed", R("Warn")) : Chip("Locked to stereo", R("Accent")));
                foreach (var t in h.Tips) Tips.Children.Add(new TextBlock { Text = "—  " + t, Margin = new Thickness(0, 0, 0, 8), Foreground = new SolidColorBrush(Color.FromRgb(201, 208, 217)) });
            }
            // game chat tile
            var micBad = checks.FirstOrDefault(c => c.Id == "mic")?.Health == Health.Bad;
            bool chatOk = h != null && !HfOn(h) && !micBad;
            ChatState.Text = h == null ? "—" : chatOk ? "Fixed ✓" : "Needs fixing";
            ChatState.Foreground = chatOk ? R("Accent") : R("Text");
            ChatSub.Text = chatOk ? $"Stereo stays on. Your voice uses {Short(scan.NameOf(scan.DefCommIn))}." : "Discord or games can drop your headset to phone-call quality.";
            ChatBtn.Content = chatOk ? "Undo" : "Fix game chat";
            ChatBtn.Style = (Style)FindResource(chatOk ? "Ghost" : "Primary");
            // health tile
            int bad = checks.Count(c => c.Health == Health.Bad), warn = checks.Count(c => c.Health == Health.Warn && c.Fix != null);
            HealthState.Text = bad + warn == 0 ? "All good ✓" : $"{bad + warn} issue{(bad + warn > 1 ? "s" : "")}";
            HealthState.Foreground = bad > 0 ? R("Bad") : warn > 0 ? R("Warn") : R("Accent");
            HealthSub.Text = bad + warn == 0 ? "Headphones, mic, cable and Windows audio all check out." : string.Join(" · ", checks.Where(c => c.Health != Health.Ok && c.Fix != null).Select(c => c.Title).Take(3));
            HealthBtn.IsEnabled = bad + warn > 0;
            DocBadge.Visibility = bad + warn > 0 ? Visibility.Visible : Visibility.Collapsed; DocBadgeText.Text = (bad + warn).ToString();
            TuneFor.Text = h == null ? "" : "tuned for " + h.Model;
            UpdateEngineUi();
        }

        bool HfOn(Headphone h) => h != null && hf.Any(d => d.Model.Equals(h.Model, StringComparison.OrdinalIgnoreCase) && d.Enabled);
        static string Short(string s) => s.Length > 30 ? s[..30] + "…" : s;

        void UpdateEngineUi()
        {
            bool on = engine.Running;
            string preview = on && engine.InChannels == 0 ? "Preview" : on ? $"Live · {engine.InChannels}ch" : "Engine off";
            EngineText.Text = preview; EngineText.Foreground = on ? R("Accent") : R("Muted");
            EngineDot.Fill = on ? R("Accent") : new SolidColorBrush(Color.FromRgb(58, 63, 72));
            EnginePill.BorderBrush = on ? R("Accent") : R("Line2");
            SurState.Text = on ? (engine.InChannels >= 8 ? "On · 7.1 ✓" : engine.InChannels > 0 ? $"On · {engine.InChannels}ch" : "Preview") : "Off";
            SurState.Foreground = on ? R("Accent") : R("Text");
            var model = Filters.Models.FirstOrDefault(m => m.Id == cfg.Model)?.Label ?? cfg.Model;
            SurSub.Text = scan.CableIn == null ? "VB-CABLE isn't set up yet. The Doctor can install it. Until then, preview mode lets you test the speakers."
                : on ? $"Games see 7.1 · {model} model · {(cfg.Mode == "stereo" ? "Stereo + EQ" : "virtual surround")}" : "Games will see a real 7.1 device while the engine runs.";
            foreach (var b in new[] { SurBtn, EngineBtn2 })
            {
                b.Content = on ? "Stop engine" : "Start 7.1";
                b.Style = (Style)FindResource(on ? "Danger" : "Primary");
            }
            EngineBtn2.Content = on ? "Stop engine" : "Start 7.1 engine";
        }

        void RenderPresets()
        {
            var d = cfg.For(Hp);
            var was0 = loading; loading = true;
            foreach (var grid in new[] { HomePresets, TunePresets })
            {
                grid.Children.Clear();
                foreach (var p in Devices.Presets.Values)
                {
                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock { Text = p.Label, FontSize = 16, FontWeight = FontWeights.SemiBold });
                    sp.Children.Add(new TextBlock { Text = p.Desc, Style = (Style)FindResource("MutedT"), Margin = new Thickness(0, 4, 0, 0) });
                    var rb = new RadioButton { Style = (Style)FindResource("Pick"), Content = sp, GroupName = "preset" + grid.Name, IsChecked = d.Preset == p.Id, Margin = new Thickness(0, 0, 10, 0), Tag = p.Id };
                    rb.Checked += async (_, _) => { if (loading) return; cfg.For(Hp).Preset = (string)rb.Tag; cfg.Save(); RenderPresets(); RenderEq(); await Reconfigure(); Toast($"{p.Label} profile applied"); };
                    grid.Children.Add(rb);
                }
            }
            BassS.Value = d.Bass; StepsS.Value = d.Steps; AirS.Value = d.Air;
            loading = was0;
            BassV.Text = Db(d.Bass); StepsV.Text = Db(d.Steps); AirV.Text = Db(d.Air);
        }
        static string Db(double v) => $"{(v > 0 ? "+" : "")}{v:0.0} dB";

        List<Band> Bands()
        {
            var h = Hp;
            var prof = Devices.MatchProfile(h?.Model ?? "");
            var d = cfg.For(h);
            var preset = Devices.Presets.TryGetValue(d.Preset ?? "", out var p) ? p : Devices.Presets["competitive"];
            return Devices.ParseBands(prof["correction"]).Concat(preset.Bands).Concat(new[]
            {
                new Band { Type = "lowshelf", F = 100, G = d.Bass, Q = 0.7 }, new Band { Type = "peak", F = 3500, G = d.Steps, Q = 1.0 },
                new Band { Type = "highshelf", F = 8000, G = d.Air, Q = 0.7 } }).ToList();
        }

        void RenderEq() => Eq.SetCurve(Filters.EqCurve(Bands()));

        void RenderModels()
        {
            ModelList.Children.Clear();
            var was = loading; loading = true;
            foreach (var (id, label, desc) in engine.ListModels())
            {
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold });
                sp.Children.Add(new TextBlock { Text = desc, Style = (Style)FindResource("MutedT") });
                var rb = new RadioButton { Style = (Style)FindResource("Pick"), Content = sp, GroupName = "model", IsChecked = cfg.Model == id, Margin = new Thickness(0, 0, 0, 8), Tag = id };
                rb.Checked += async (_, _) => { if (loading) return; cfg.Model = (string)rb.Tag; cfg.Save(); await Reconfigure(); Toast($"HRTF model: {label}"); UpdateEngineUi(); };
                ModelList.Children.Add(rb);
            }
            loading = was;
        }

        async Task Reconfigure()
        {
            await cfgLock.WaitAsync();
            try
            {
                var bands = Bands(); string mode = cfg.Mode, model = cfg.Model; double width = cfg.Width;
                await Task.Run(() => engine.Configure(mode, model, width, bands));
                engine.Volume = (float)cfg.Volume;
            }
            catch (Exception ex) { Toast("Engine config: " + ex.Message); }
            finally { cfgLock.Release(); }
        }

        // ================================================================ engine
        public async void ToggleEngine() { if (engine.Running) await StopEngine(); else await StartEngine(); }
        async void Engine_Click(object s, RoutedEventArgs e) => ToggleEngine();
        async Task EnsureEngine() { if (!engine.Running) await StartEngine(); }

        async Task StartEngine()
        {
            scan = await Task.Run(Devices.Run);
            var h = Hp;
            if (h?.StereoId == null) { Toast("Connect your headphones first."); return; }
            using var en = new MMDeviceEnumerator();
            var outDev = en.GetDevice(h.StereoId);
            MMDevice inDev = null;
            if (scan.CableIn != null && scan.CableOut != null)
            {
                if (Policy.MixFormat(scan.CableIn.Id).channels != 8 || Policy.MixFormat(scan.CableOut.Id).channels != 8) Cable.Configure(scan);
                if (!scan.Get(scan.DefOut).IsCable) cfg.PrevDefaultOut = scan.DefOut;
                Policy.SetDefault(scan.CableIn.Id, 0, 1);
                inDev = en.GetDevice(scan.CableOut.Id);
            }
            // Start on THIS thread: Core Audio objects belong to the thread that created them.
            // Passing them to a worker thread is what caused "Specified cast is not valid".
            bool ok = engine.Start(outDev, inDev);
            Paths.Write($"ui engine start ok={ok} in={engine.InChannels} err='{engine.Error}'");
            if (!ok)
            {
                if (inDev != null) Policy.SetDefault(h.StereoId, 0, 1);
                Toast("Engine couldn't start: " + engine.Error);
            }
            else Toast(inDev == null ? "Preview mode: click the speakers to test 7.1. The Doctor can install VB-CABLE so games use it too."
                                     : $"Live. Games now see {engine.InChannels} channels and play through {h.Model}.");
            cfg.Save();
            UpdateEngineUi();
        }

        async Task StopEngine()
        {
            engine.Stop();
            var s = await Task.Run(Devices.Run);
            var h = s.Headphones.FirstOrDefault(x => x.Model == cfg.Selected) ?? s.Headphones.FirstOrDefault();
            if (s.Get(s.DefOut)?.IsCable == true)
            {
                var back = h?.StereoId ?? (s.Get(cfg.PrevDefaultOut) != null ? cfg.PrevDefaultOut : s.Endpoints.FirstOrDefault(e => !e.Capture && !e.IsCable)?.Id);
                if (back != null) Policy.SetDefault(back, 0, 1);
            }
            UpdateEngineUi();
        }

        async void Sweep_Click(object s, RoutedEventArgs e)
        {
            await EnsureEngine();
            foreach (var ch in new[] { 0, 2, 1, 7, 5, 4, 6 }) { engine.Test(ch); await Task.Delay(1100); }
        }

        void Mode_Checked(object s, RoutedEventArgs e)
        {
            if (loading) return;
            cfg.Mode = (string)((RadioButton)s).Tag; cfg.Save(); _ = Reconfigure(); UpdateEngineUi();
        }

        void Stage_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
        {
            if (WidthV == null || VolV == null) return;
            WidthV.Text = $"{WidthS.Value * 100:0}%"; VolV.Text = Db(20 * Math.Log10(VolS.Value));
            if (loading) return;
            engine.Volume = (float)VolS.Value; cfg.Volume = VolS.Value;
            if (Math.Abs(cfg.Width - WidthS.Value) > 0.02) { cfg.Width = WidthS.Value; Debounce(); }
            cfg.Save();
        }

        CancellationTokenSource deb;
        async void Debounce()
        {
            deb?.Cancel(); deb = new(); var t = deb.Token;
            try { await Task.Delay(180, t); await Reconfigure(); } catch (TaskCanceledException) { }
        }

        void Knob_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
        {
            if (BassV == null || loading) return;
            var d = cfg.For(Hp);
            d.Bass = Math.Round(BassS.Value * 2) / 2; d.Steps = Math.Round(StepsS.Value * 2) / 2; d.Air = Math.Round(AirS.Value * 2) / 2;
            BassV.Text = Db(d.Bass); StepsV.Text = Db(d.Steps); AirV.Text = Db(d.Air);
            cfg.Save(); RenderEq(); Debounce();
        }

        // ================================================================ game chat / doctor
        async void Chat_Click(object s, RoutedEventArgs e)
        {
            var h = Hp; if (h == null) return;
            ChatBtn.IsEnabled = false;
            if ((string)ChatBtn.Content == "Undo")
            {
                var ids = hf.Where(d => d.Model.Equals(h.Model, StringComparison.OrdinalIgnoreCase) && !d.Enabled).Select(d => "hf-on:" + d.Pnp).ToArray();
                Toast(await Elevation.Run(ids) ? "Hands-Free re-enabled. The headset mic works again, in mono." : "Admin permission was declined.");
                cfg.DisabledHandsFree.RemoveAll(id => ids.Any(o => o.EndsWith(id))); cfg.Save();
            }
            else
            {
                Toast("Approve the Windows prompt to lock your headset to stereo…");
                var log = await Doctor.FixAll(checks.Where(c => c.Id is "hfp" or "mic" or "duck" or "vol").ToList(), cfg);
                Toast(string.Join("  ·  ", log));
            }
            await RefreshAll(true);
            ChatBtn.IsEnabled = true;
        }

        public async void FixAllFromTray() => await FixAll();
        async void FixAll_Click(object s, RoutedEventArgs e) => await FixAll();
        async Task FixAll()
        {
            DocLog.Text = "Repairing…";
            var log = await Doctor.FixAll(checks, cfg);
            DocLog.Text = string.Join(Environment.NewLine, log.Select(l => "→ " + l));
            Toast(log.Count == 0 ? "Nothing to fix." : string.Join("  ·  ", log.Take(3)));
            await RefreshAll(true);
        }

        void RenderDoctor()
        {
            CheckList.Children.Clear();
            int issues = checks.Count(c => c.Health != Health.Ok);
            DocTitle.Text = issues == 0 ? "Everything is healthy." : $"{issues} thing{(issues > 1 ? "s" : "")} to look at.";
            foreach (var c in checks)
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var col = c.Health == Health.Ok ? R("Accent") : c.Health == Health.Warn ? R("Warn") : R("Bad");
                g.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = col, VerticalAlignment = VerticalAlignment.Center, Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = ((SolidColorBrush)col).Color, BlurRadius = 12, ShadowDepth = 0 } });
                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(new TextBlock { Text = c.Title + (c.NeedsAdmin && c.Health != Health.Ok ? "   🛡" : ""), FontWeight = FontWeights.SemiBold });
                sp.Children.Add(new TextBlock { Text = c.Detail, Style = (Style)FindResource("MutedT") });
                Grid.SetColumn(sp, 1); g.Children.Add(sp);
                if (c.Health != Health.Ok && c.Fix != null)
                {
                    var b = new Button { Content = c.FixLabel, Style = (Style)FindResource("Small"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                    b.Click += async (_, _) =>
                    {
                        b.IsEnabled = false; DocLog.Text = c.Title + "…";
                        try { var r = await c.Fix(); DocLog.Text = "→ " + r; Toast(r); } catch (Exception ex) { DocLog.Text = "✕ " + ex.Message; }
                        await RefreshAll(true);
                    };
                    Grid.SetColumn(b, 2); g.Children.Add(b);
                }
                CheckList.Children.Add(new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(18, 13, 18, 13), Margin = new Thickness(0, 0, 0, 8), Child = g });
            }
        }

        async void RestartAudio_Click(object s, RoutedEventArgs e)
        {
            bool was = engine.Running; if (was) engine.Stop();
            DocLog.Text = "Restarting Windows Audio…";
            DocLog.Text = await Elevation.Run("restart-audio") ? "→ Windows Audio restarted" : "✕ Admin permission was declined";
            await Task.Delay(1500); await RefreshAll(true);
            if (was) await StartEngine();
        }

        async void ReinstallCable_Click(object s, RoutedEventArgs e)
        {
            if (engine.Running) await StopEngine();
            var prog = new Progress<(string msg, double pct)>(p => DocLog.Text = p.msg);
            if (Cable.SetupExe is string exe && scan.AllCable.Count > 0)
            {
                DocLog.Text = "Removing the old driver…";
                await Elevation.Run("cable-uninstall:" + exe);
                await Task.Delay(2000);
            }
            DocLog.Text = "→ " + await Cable.Install(prog);
            await RefreshAll(true);
        }

        async void CableFormat_Click(object s, RoutedEventArgs e)
        {
            var sc = await Task.Run(Devices.Run);
            DocLog.Text = sc.CableIn == null ? "✕ VB-CABLE isn't installed" : "→ " + Cable.Configure(sc);
            await RefreshAll(false);
        }

        async void HfOn_Click(object s, RoutedEventArgs e)
        {
            var ids = hf.Where(d => !d.Enabled).Select(d => "hf-on:" + d.Pnp).ToArray();
            if (ids.Length == 0) { DocLog.Text = "→ Hands-Free is already enabled everywhere"; return; }
            DocLog.Text = await Elevation.Run(ids) ? "→ Hands-Free re-enabled" : "✕ declined";
            cfg.DisabledHandsFree.Clear(); cfg.Save();
            await RefreshAll(true);
        }

        void SoundPanel_Click(object s, RoutedEventArgs e) => Open("mmsys.cpl");
        void Log_Click(object s, RoutedEventArgs e) => Open(Paths.Log);
        void Guide_Click(object s, RoutedEventArgs e)
        {
            var g = File.Exists(Paths.Guide) ? Paths.Guide : null;
            if (g == null) { var dir = Path.Combine(Paths.Data, "guide-cache"); Installer.ExtractGuide(dir); g = Path.Combine(dir, "guide", "index.html"); }
            Open(g);
        }
        void Models_Click(object s, RoutedEventArgs e) { Open(Paths.Models); Toast("Drop HeSuVi 14-channel .wav HRIRs here. They show up in the model list."); }
        static void Open(string target) { try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { } }

        async void Restore_Click(object s, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, "Stop the engine and put Windows audio back the way it was before Headroom?", "Restore everything", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            if (engine.Running) await StopEngine();
            var log = await Doctor.RestoreAll(cfg);
            DocLog.Text = string.Join(Environment.NewLine, log.Select(l => "→ " + l));
            Toast("Restored: " + string.Join(" · ", log.Take(3)));
            await RefreshAll(true);
        }

        void Uninstall_Click(object s, RoutedEventArgs e)
        {
            var exe = Installer.InstalledExe ?? Paths.Exe;
            try { Process.Start(new ProcessStartInfo(exe, "--uninstall") { UseShellExecute = true, Verb = "runas" }); ((App)Application.Current).Quit(); } catch { }
        }

        void SwitchHp_Click(object s, RoutedEventArgs e)
        {
            var list = scan.Headphones; if (list.Count < 2) return;
            var i = list.IndexOf(Hp); cfg.Selected = list[(i + 1) % list.Count].Model; cfg.Save();
            RenderHome(); RenderPresets(); RenderEq(); _ = Reconfigure();
        }

        // ================================================================ mixer
        string mixSig;
        readonly Dictionary<string, (Slider s, Meter m, TextBlock pct, Button mute)> strips = new();

        void RefreshMixer()
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                var devs = scan.Endpoints.Select(e => { try { return (e, d: en.GetDevice(e.Id)); } catch { return (e, d: null); } }).Where(x => x.d != null).ToList();
                var model = devs.Select(x =>
                {
                    var apps = new List<(uint pid, AudioSessionControl sc)>();
                    try
                    {
                        var mgr = x.d.AudioSessionManager; mgr.RefreshSessions();
                        var ss = mgr.Sessions;
                        for (int i = 0; i < ss.Count; i++)
                        {
                            var sc = ss[i];
                            if (sc.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) continue;
                            if (sc.GetProcessID == Environment.ProcessId) continue;
                            apps.Add((sc.GetProcessID, sc));
                        }
                    }
                    catch { }
                    return (x.e, x.d, apps: apps.GroupBy(a => a.pid).Select(g => g.First()).ToList());
                }).OrderBy(x => x.e.Capture).ThenBy(x => x.e.Id != scan.DefOut && x.e.Id != scan.DefIn).ToList();

                var sig = string.Join("|", model.Select(m => m.e.Id + ":" + string.Join(",", m.apps.Select(a => a.pid))));
                if (sig != mixSig)
                {
                    mixSig = sig; strips.Clear(); MixerGrid.Children.Clear();
                    foreach (var m in model)
                    {
                        var card = new StackPanel();
                        bool def = m.e.Id == scan.DefOut || m.e.Id == scan.DefIn;
                        var head = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                        var title = new StackPanel();
                        title.Children.Add(new TextBlock { Text = (m.e.Capture ? "INPUT" : "OUTPUT") + (def ? " · DEFAULT" : ""), Style = (Style)FindResource("Cap"), Margin = new Thickness(0), Foreground = def ? R("Accent") : R("Muted") });
                        title.Children.Add(new TextBlock { Text = m.e.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(0, 0, 110, 0) });
                        head.Children.Add(title);
                        if (!def)
                        {
                            var mk = new Button { Content = "Make default", Style = (Style)FindResource("Small"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
                            var id = m.e.Id; mk.Click += (_, _) => { Policy.SetDefault(id); mixSig = null; Toast("Default device changed"); _ = RefreshAll(false); };
                            head.Children.Add(mk);
                        }
                        card.Children.Add(head);
                        card.Children.Add(Strip(m.e.Id + "|master", m.e.Capture ? "Mic level" : "Master", m.d, null));
                        foreach (var a in m.apps) card.Children.Add(Strip(m.e.Id + "|" + a.pid, AppName(a.pid, a.sc), m.d, a.sc));
                        if (m.apps.Count == 0) card.Children.Add(new TextBlock { Text = m.e.Capture ? "No app is using this mic" : "No apps playing here", Style = (Style)FindResource("MutedT"), Margin = new Thickness(0, 6, 0, 0) });
                        MixerGrid.Children.Add(new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 0, 14, 14), Child = card });
                    }
                }
                foreach (var m in model)
                {
                    Update(m.e.Id + "|master", m.d.AudioEndpointVolume.MasterVolumeLevelScalar, m.d.AudioEndpointVolume.Mute, m.d.AudioMeterInformation.MasterPeakValue);
                    foreach (var a in m.apps) Update(m.e.Id + "|" + a.pid, a.sc.SimpleAudioVolume.Volume, a.sc.SimpleAudioVolume.Mute, a.sc.AudioMeterInformation.MasterPeakValue);
                }
            }
            catch (Exception ex) { Paths.Write("mixer: " + ex.Message); }
        }

        void Update(string key, float vol, bool mute, float peak)
        {
            if (!strips.TryGetValue(key, out var st)) return;
            if (!st.s.IsMouseCaptureWithin) st.s.Value = vol;
            st.pct.Text = $"{vol * 100:0}%"; st.m.Value = peak;
            st.mute.Background = mute ? R("Bad") : Brushes.Transparent;
        }

        static string AppName(uint pid, AudioSessionControl sc)
        {
            if (sc.IsSystemSoundsSession) return "System sounds";
            try
            {
                var p = Process.GetProcessById((int)pid);
                var n = p.MainWindowTitle;
                var fn = p.MainModule?.FileVersionInfo.FileDescription;
                return !string.IsNullOrWhiteSpace(fn) ? fn : !string.IsNullOrWhiteSpace(sc.DisplayName) && !sc.DisplayName.StartsWith("@") ? sc.DisplayName : p.ProcessName;
            }
            catch { return "PID " + pid; }
        }

        FrameworkElement Strip(string key, string name, MMDevice dev, AudioSessionControl sc)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            var av = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(9), BorderBrush = R("Line2"), BorderThickness = new Thickness(1), Background = R("Panel2"),
                Child = new TextBlock { Text = name.Length > 0 ? name[..1].ToUpper() : "?", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold, Foreground = R("Cyan") } };
            g.Children.Add(av);
            var mid = new StackPanel();
            mid.Children.Add(new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
            var sl = new Slider { Minimum = 0, Maximum = 1, Height = 22 };
            var meter = new Meter { Height = 3, Margin = new Thickness(0, 2, 0, 0) };
            mid.Children.Add(sl); mid.Children.Add(meter);
            Grid.SetColumn(mid, 1); g.Children.Add(mid);
            var pct = new TextBlock { Style = (Style)FindResource("MonoT"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(pct, 2); g.Children.Add(pct);
            var mute = new Button { Content = "M", Style = (Style)FindResource("Small"), Padding = new Thickness(0), Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(mute, 3); g.Children.Add(mute);
            sl.ValueChanged += (_, e) =>
            {
                if (!sl.IsMouseCaptureWithin && !sl.IsKeyboardFocusWithin) return;
                try { if (sc == null) dev.AudioEndpointVolume.MasterVolumeLevelScalar = (float)e.NewValue; else sc.SimpleAudioVolume.Volume = (float)e.NewValue; } catch { }
            };
            mute.Click += (_, _) =>
            {
                try { if (sc == null) dev.AudioEndpointVolume.Mute = !dev.AudioEndpointVolume.Mute; else sc.SimpleAudioVolume.Mute = !sc.SimpleAudioVolume.Mute; } catch { }
            };
            strips[key] = (sl, meter, pct, mute);
            return g;
        }

        // ================================================================ chrome / nav / settings
        void Nav_Checked(object s, RoutedEventArgs e)
        {
            page = (string)((RadioButton)s).Tag;
            if (PageHome == null) return;
            foreach (var (name, el) in new (string, FrameworkElement)[] { ("Home", PageHome), ("Surround", PageSurround), ("Tuning", PageTuning), ("Mixer", PageMixer), ("Doctor", PageDoctor), ("Settings", PageSettings) })
            {
                el.Visibility = name == page ? Visibility.Visible : Visibility.Collapsed;
                if (name == page) { el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))); }
            }
            Scroller.ScrollToTop();
            if (page == "Mixer") { mixSig = null; RefreshMixer(); }
            if (page == "Doctor") RenderDoctor();
        }

        void Advanced_Click(object s, RoutedEventArgs e) { cfg.Advanced = AdvancedSwitch.IsChecked == true; cfg.Save(); ApplyMode(); }
        void ApplyMode()
        {
            var v = cfg.Advanced ? Visibility.Visible : Visibility.Collapsed;
            NavSurround.Visibility = v; NavTuning.Visibility = v;
            if (!cfg.Advanced && (page == "Surround" || page == "Tuning")) NavHome.IsChecked = true;
        }

        void Setting_Click(object s, RoutedEventArgs e)
        {
            AutoStart.Enabled = SetAuto.IsChecked == true;
            cfg.EngineOnLaunch = SetEngine.IsChecked == true; cfg.GuardMic = SetGuard.IsChecked == true;
            cfg.AutoFixOnLaunch = SetAutoFix.IsChecked == true; cfg.CloseToTray = SetTray.IsChecked == true;
            cfg.Save(); Toast("Saved");
        }

        void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Max_Click(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void Close_Click(object s, RoutedEventArgs e) => Close();

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!quitting && cfg.CloseToTray)
            {
                e.Cancel = true; Hide();
                if (!trayHintShown) { trayHintShown = true; Notify("Headroom keeps running in the tray", engine.Running ? "The 7.1 engine is still on." : "Your audio stays protected."); }
                return;
            }
            if (!quitting) { ((App)Application.Current).Quit(); e.Cancel = true; }
            base.OnClosing(e);
        }

        public void Shutdown()
        {
            quitting = true;
            fast.Stop(); slow.Stop(); mix.Stop(); watcher?.Dispose();
            if (engine.Running) { engine.Stop(); try { var s = Devices.Run(); var h = Hp; if (s.Get(s.DefOut)?.IsCable == true && h?.StereoId != null) Policy.SetDefault(h.StereoId, 0, 1); } catch { } }
            cfg.Save();
            Close();
        }

        void Notify(string t, string x = "") => ((App)Application.Current).Notify(t, x);

        void Toast(string msg)
        {
            ToastText.Text = msg;
            var sb = new DoubleAnimationUsingKeyFrames();
            sb.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
            sb.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3.6))));
            sb.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.0))));
            ToastBox.BeginAnimation(OpacityProperty, sb);
        }
    }
}

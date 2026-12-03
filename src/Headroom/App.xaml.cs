using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using Headroom.Core;
using Headroom.UI;

namespace Headroom
{
    public partial class App : Application
    {
        Mutex single;
        EventWaitHandle showSignal;
        System.Windows.Forms.NotifyIcon tray;
        public static MainWindow Shell;

        protected override void OnStartup(StartupEventArgs e)
        {
            var args = e.Args;
            DispatcherUnhandledException += (s, ex) => { Paths.Write("UI error: " + ex.Exception); ex.Handled = true; };

            if (args.Length > 1 && args[0] == "--diagnose") { Diagnose(args[1], args.Contains("audio")); Shutdown(); return; }
            if (args.Length > 1 && args[0] == "--snapshot") { Snapshot.Run(args[1]); return; }
            // 1) elevated helper: run the requested admin operations and exit
            if (args.Length > 0 && args[0] == "--admin") { Shutdown(Elevation.Execute(args.Skip(1))); return; }

            bool setup = Installer.IsSetupMode(args), uninstall = args.Contains("--uninstall");
            // 2) setup and uninstall need admin: relaunch elevated
            if ((setup || uninstall) && !Elevation.IsAdmin)
            {
                try { Process.Start(new ProcessStartInfo(Paths.Exe, string.Join(" ", args)) { UseShellExecute = true, Verb = "runas" }); } catch { }
                Shutdown(); return;
            }
            if (setup) { var w = new SetupWindow(); w.Closed += (_, _) => Shutdown(); w.Show(); return; }
            if (uninstall) { var w = new UninstallWindow(); w.Closed += (_, _) => Shutdown(); w.Show(); return; }

            // 3) normal app: single instance; a second launch just brings the window forward
            single = new Mutex(true, "Headroom.SingleInstance", out bool first);
            showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Headroom.Show");
            if (!first) { showSignal.Set(); Shutdown(); return; }
            new Thread(() => { while (showSignal.WaitOne()) Dispatcher.Invoke(ShowMain); }) { IsBackground = true }.Start();

            CreateTray();
            Shell = new MainWindow();
            if (!args.Contains("--tray")) ShowMain();
        }

        /// <summary>Headroom.exe --diagnose report.txt : timed device/health report for bug reports.</summary>
        static void Diagnose(string file, bool audio)
        {
            var sb = new System.Text.StringBuilder();
            var sw = Stopwatch.StartNew();
            try
            {
                using (var en = new NAudio.CoreAudioApi.MMDeviceEnumerator())
                {
                    sb.AppendLine($"enumerator {sw.ElapsedMilliseconds} ms"); sw.Restart();
                    var act = en.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.All, NAudio.CoreAudioApi.DeviceState.Active).ToList();
                    sb.AppendLine($"active list {act.Count} in {sw.ElapsedMilliseconds} ms"); sw.Restart();
                    foreach (var d in act) _ = d.FriendlyName;
                    sb.AppendLine($"active names {sw.ElapsedMilliseconds} ms"); sw.Restart();
                    foreach (var d in act) _ = d.Properties.Count;
                    sb.AppendLine($"active props {sw.ElapsedMilliseconds} ms"); sw.Restart();
                    var all = en.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.All, NAudio.CoreAudioApi.DeviceState.Disabled | NAudio.CoreAudioApi.DeviceState.Unplugged).ToList();
                    foreach (var d in all) { try { _ = d.FriendlyName; } catch { } }
                    sb.AppendLine($"inactive {all.Count} names {sw.ElapsedMilliseconds} ms"); sw.Restart();
                }
                var s = Devices.Run(); sb.AppendLine($"scan {sw.ElapsedMilliseconds} ms");
                foreach (var e in s.Endpoints) sb.AppendLine($"  {(e.Capture ? "IN " : "OUT")} {e.Transport,-18} {e.Name}  [{Policy.MixFormat(e.Id)}]");
                foreach (var h in s.Headphones) sb.AppendLine($"  HEADPHONE {h.Model} brand={h.Brand} tier={h.Tier} kind={h.Kind} stereo={h.StereoId != null} mic={h.MicId != null}");
                sb.AppendLine($"  defaults out={s.NameOf(s.DefOut)} in={s.NameOf(s.DefIn)} commIn={s.NameOf(s.DefCommIn)} cable={s.CableIn?.Name}/{s.CableOut?.Name} bestMic={s.BestMic?.Name}");
                sw.Restart(); var hf = Fixes.HandsFree(); sb.AppendLine($"handsfree {sw.ElapsedMilliseconds} ms: " + string.Join(", ", hf.Select(d => d.Name + (d.Enabled ? " on" : " off"))));
                sw.Restart(); var checks = Doctor.Run(s, Settings.Load(), false, hf); sb.AppendLine($"doctor {sw.ElapsedMilliseconds} ms");
                foreach (var c in checks) sb.AppendLine($"  [{c.Health}] {c.Title}: {c.Detail}");
                sw.Restart(); foreach (var m in Headroom.Dsp.Filters.Models) Headroom.Dsp.Filters.Synth(m); sb.AppendLine($"hrtf synth all {sw.ElapsedMilliseconds} ms");
                if (audio && s.Headphones.FirstOrDefault()?.StereoId is string outId)
                {
                    using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    var eng = new Headroom.Dsp.Engine();
                    eng.Configure("surround", "arena", 1, new());
                    var inDev = s.CableOut != null ? en.GetDevice(s.CableOut.Id) : null;
                    var ok = eng.Start(en.GetDevice(outId), inDev);
                    sb.AppendLine($"engine start={ok} in_ch={eng.InChannels} err='{eng.Error}'");
                    eng.Test(6); Thread.Sleep(400);
                    float maxSl = 0; for (int i = 0; i < 10; i++) { Thread.Sleep(100); maxSl = Math.Max(maxSl, eng.Levels[6]); }
                    sb.AppendLine($"engine after 1.4s: dropouts={eng.Dropouts} buffer={eng.BufferMs:0}ms SL level={maxSl:0.000} limiter={eng.LimiterDb:0.0}dB err='{eng.Error}'");
                    eng.Stop();
                }
            }
            catch (Exception ex) { sb.AppendLine("ERROR " + ex); }
            File.WriteAllText(file, sb.ToString());
        }

        void CreateTray()
        {
            using var ico = Assembly.GetExecutingAssembly().GetManifestResourceStream("headroom.ico");
            tray = new System.Windows.Forms.NotifyIcon { Icon = new System.Drawing.Icon(ico), Text = "Headroom", Visible = true };
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("Open Headroom", null, (_, _) => ShowMain());
            menu.Items.Add("Toggle 7.1 engine", null, (_, _) => Shell?.ToggleEngine());
            menu.Items.Add("Fix everything", null, (_, _) => Shell?.FixAllFromTray());
            menu.Items.Add("-");
            menu.Items.Add("Quit", null, (_, _) => Quit());
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) ShowMain(); };
        }

        public void Notify(string title, string text)
        {
            try { tray.ShowBalloonTip(3000, title, text, System.Windows.Forms.ToolTipIcon.None); } catch { }
        }

        void ShowMain()
        {
            Shell ??= new MainWindow();
            Shell.Show();
            if (Shell.WindowState == WindowState.Minimized) Shell.WindowState = WindowState.Normal;
            Shell.Activate();
        }

        public void Quit()
        {
            Shell?.Shutdown();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            Shutdown();
        }
    }
}

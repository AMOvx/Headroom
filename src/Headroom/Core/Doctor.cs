using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;

namespace Headroom.Core
{
    public enum Health { Ok, Warn, Bad }

    public class Check
    {
        public string Id, Title, Detail, FixLabel;
        public Health Health;
        public bool NeedsAdmin;
        public Func<Task<string>> Fix;           // returns a human-readable result
        public string[] AdminOps;                // batched into one UAC prompt by FixAll
    }

    /// <summary>Diagnoses every known way headphone/VB-CABLE/mic setups break, and repairs them.</summary>
    public static class Doctor
    {
        public static List<Check> Run(Scan s, Settings cfg, bool engineRunning, List<HandsFreeDevice> hf)
        {
            var list = new List<Check>();
            var h = s.Headphones.FirstOrDefault(x => x.Model == cfg.Selected) ?? s.Headphones.FirstOrDefault();
            Check Add(string id, string title, Health hl, string detail, string fixLabel = null, Func<Task<string>> fix = null)
            { var c = new Check { Id = id, Title = title, Health = hl, Detail = detail, FixLabel = fixLabel, Fix = fix }; list.Add(c); return c; }

            // 1. headphones
            if (h == null) Add("hp", "Headphones", Health.Bad, "No Bluetooth or USB headphones are connected.", "Open Bluetooth",
                () => { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); return Task.FromResult("Bluetooth settings opened"); });
            else Add("hp", "Headphones", Health.Ok, $"{h.Model} · {h.Kind}");

            // 2. volume / mute on the headset (silent headphones are the #1 'it doesn't work')
            if (h?.StereoId != null)
                try
                {
                    using var en = new MMDeviceEnumerator();
                    var vol = en.GetDevice(h.StereoId).AudioEndpointVolume;
                    if (vol.Mute || vol.MasterVolumeLevelScalar < 0.05f)
                        Add("vol", "Headphone volume", Health.Bad, vol.Mute ? "Muted in Windows" : "Volume is at 0%", "Unmute · 60%", () =>
                        {
                            using var e2 = new MMDeviceEnumerator(); var v = e2.GetDevice(h.StereoId).AudioEndpointVolume;
                            v.Mute = false; if (v.MasterVolumeLevelScalar < 0.05f) v.MasterVolumeLevelScalar = 0.6f; return Task.FromResult("Headphones unmuted");
                        });
                    else Add("vol", "Headphone volume", Health.Ok, $"{vol.MasterVolumeLevelScalar * 100:0}%");
                }
                catch { }

            // 3. the Hands-Free trap
            if (h != null && h.Kind == "Classic Bluetooth")
            {
                var mine = hf.Where(d => d.Model.Equals(h.Model, StringComparison.OrdinalIgnoreCase)).ToList();
                var on = mine.Where(d => d.Enabled).ToList();
                if (on.Count > 0)
                {
                    var c = Add("hfp", "Hands-Free trap", Health.Bad, "Any app that opens the headset mic drops ALL audio to mono phone quality.", "Lock to stereo", null);
                    c.NeedsAdmin = true;
                    c.AdminOps = on.Select(d => "hf-off:" + d.Pnp).ToArray();
                    c.Fix = async () =>
                    {
                        var ok = await Elevation.Run(c.AdminOps);
                        if (ok) { cfg.DisabledHandsFree = cfg.DisabledHandsFree.Union(on.Select(d => d.Pnp)).ToList(); cfg.Save(); }
                        return ok ? "Hands-Free disabled, headset locked to stereo" : "Admin permission was declined";
                    };
                }
                else Add("hfp", "Hands-Free trap", Health.Ok, mine.Count > 0 ? "Disabled. Headset is locked to stereo." : "Not present");
            }

            // 4. default mic
            var badMic = new[] { s.DefIn, s.DefCommIn }.Where(id => id != null).Select(s.Get).FirstOrDefault(e => e != null && (e.IsCable || e.Transport == Transport.BluetoothHandsFree));
            if (badMic != null && s.BestMic != null)
                Add("mic", "Default microphone", Health.Bad, $"'{badMic.Name}' is the default mic. " +
                    (badMic.IsCable ? "That's the virtual cable, so it hears nothing." : "That forces the headset into Hands-Free."), $"Use {Short(s.BestMic.Name)}",
                    () => { Policy.SetDefault(s.BestMic.Id); return Task.FromResult($"Default mic is now {s.BestMic.Name}"); });
            else if (s.BestMic == null) Add("mic", "Default microphone", Health.Warn, "No separate mic found. Plug in any USB or wired mic.");
            else Add("mic", "Default microphone", Health.Ok, s.NameOf(s.DefCommIn));

            // 5. default output
            var defOut = s.Get(s.DefOut);
            if (!engineRunning && defOut != null && defOut.IsCable && h?.StereoId != null)
                Add("out", "Default output", Health.Bad, "Windows is sending sound into the cable, but the engine is off, so everything is silent.", "Send to headphones",
                    () => { Policy.SetDefault(h.StereoId); return Task.FromResult("Sound goes to your headphones again"); });
            else if (defOut != null && s.Conflicts.Contains(defOut.Name) && h?.StereoId != null)
                Add("out", "Default output", Health.Warn, $"{defOut.Name} is processing your audio on top of Headroom.", "Send to headphones",
                    () => { Policy.SetDefault(h.StereoId); return Task.FromResult("Default output set to your headphones"); });
            else Add("out", "Default output", Health.Ok, engineRunning ? "Headroom engine" : s.NameOf(s.DefOut));

            // 6-8. VB-CABLE
            if (s.AllCable.Count == 0)
            {
                var c = Add("cable", "VB-CABLE driver", Health.Warn, "Not installed. Needed for games to see 7.1. Headroom installs it for you.", "Install VB-CABLE", null);
                c.NeedsAdmin = true;
                c.Fix = async () => await Cable.Install(null);
            }
            else if (s.CableIn == null || s.CableOut == null)
            {
                var disabled = s.AllCable.Where(e => e.State == DeviceState.Disabled).ToList();
                if (disabled.Count > 0)
                    Add("cable", "VB-CABLE devices", Health.Bad, "The cable devices are disabled in Windows.", "Enable them",
                        () => { foreach (var e in disabled) Policy.SetVisible(e.Id, true); return Task.FromResult("Cable devices enabled"); });
                else
                {
                    var c = Add("cable", "VB-CABLE devices", Health.Bad, "The driver is installed but Windows hasn't created its devices. Usually fixed by restarting Windows Audio, otherwise a reboot.", "Restart audio", null);
                    c.NeedsAdmin = true; c.AdminOps = new[] { "restart-audio" };
                    c.Fix = async () => await Elevation.Run(c.AdminOps) ? "Windows Audio restarted" : "Couldn't restart audio. Please reboot.";
                }
            }
            else
            {
                Add("cable", "VB-CABLE driver", Health.Ok, s.CableIn.Name);
                var (chIn, rateIn) = Policy.MixFormat(s.CableIn.Id);
                var (chOut, _) = Policy.MixFormat(s.CableOut.Id);
                if (chIn != 8 || chOut != 8 || rateIn != 48000)
                    Add("fmt", "Cable 7.1 format", Health.Warn, $"Cable is {chIn}ch/{chOut}ch @ {rateIn / 1000.0:0.#} kHz. Games will only output stereo.", "Make it 7.1",
                        () => Task.FromResult(Cable.Configure(s)));
                else Add("fmt", "Cable 7.1 format", Health.Ok, "8 channels · 48 kHz. Games see 7.1.");
            }

            // 9. ducking
            if (!Fixes.DuckingOff)
                Add("duck", "Windows ducking", Health.Warn, "Windows lowers your game by 80% whenever someone talks.", "Turn off",
                    () => { Fixes.DuckingOff = true; return Task.FromResult("Ducking turned off"); });
            else Add("duck", "Windows ducking", Health.Ok, "Off");

            // 10. other spatializers
            if (s.Conflicts.Count > 0) Add("conf", "Other spatial software", Health.Warn, string.Join(", ", s.Conflicts) + " is installed. Don't use it on the same audio as Headroom.");
            return list;
        }

        static string Short(string n) => n.Length > 22 ? n[..22] + "…" : n;

        /// <summary>Fix everything: plain fixes first, then all admin operations in ONE elevation prompt.</summary>
        public static async Task<List<string>> FixAll(List<Check> checks, Settings cfg)
        {
            var log = new List<string>();
            foreach (var c in checks.Where(c => c.Health != Health.Ok && c.Fix != null && c.AdminOps == null && c.Id != "cable"))
                try { log.Add(await c.Fix()); } catch (Exception ex) { log.Add($"{c.Title}: {ex.Message}"); }
            var admin = checks.Where(c => c.Health != Health.Ok && c.AdminOps != null).ToList();
            if (admin.Count > 0)
            {
                var ok = await Elevation.Run(admin.SelectMany(c => c.AdminOps).ToArray());
                foreach (var c in admin.Where(c => c.Id == "hfp"))
                    if (ok) cfg.DisabledHandsFree = cfg.DisabledHandsFree.Union(c.AdminOps.Select(o => o[7..])).ToList();
                cfg.Save();
                log.Add(ok ? "Admin fixes applied" : "Admin permission was declined");
            }
            var cable = checks.FirstOrDefault(c => c.Id == "cable" && c.Health != Health.Ok && c.AdminOps == null && c.Fix != null);
            if (cable != null) log.Add(await cable.Fix());
            return log;
        }

        /// <summary>Put Windows audio back the way it was before Headroom touched it.</summary>
        public static async Task<List<string>> RestoreAll(Settings cfg)
        {
            var log = new List<string>();
            var s = Devices.Run();
            if (cfg.DisabledHandsFree.Count > 0)
            {
                var ok = await Elevation.Run(cfg.DisabledHandsFree.Select(id => "hf-on:" + id).ToArray());
                if (ok) cfg.DisabledHandsFree.Clear();
                log.Add(ok ? "Bluetooth Hands-Free re-enabled" : "Hands-Free not restored (admin declined)");
            }
            Fixes.DuckingOff = false; log.Add("Windows ducking back to default");
            var h = s.Headphones.FirstOrDefault(x => x.Model == cfg.Selected) ?? s.Headphones.FirstOrDefault();
            var outId = h?.StereoId ?? cfg.PrevDefaultOut;
            if (outId != null) try { Policy.SetDefault(outId); log.Add("Default output: " + s.NameOf(outId)); } catch { }
            if (s.BestMic != null) try { Policy.SetDefault(s.BestMic.Id); log.Add("Default mic: " + s.BestMic.Name); } catch { }
            foreach (var c in new[] { s.CableIn, s.CableOut }.Where(c => c != null)) Policy.ResetFormat(c.Id);
            log.Add("Cable format reset");
            cfg.Save();
            return log;
        }
    }

    public static class Cable
    {
        public static readonly string[] Urls = {
            "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip",
            "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip" };

        public static string SetupExe => Directory.Exists(Paths.Redist)
            ? Directory.GetFiles(Paths.Redist, "VBCABLE_Setup_x64.exe", SearchOption.AllDirectories).FirstOrDefault() : null;

        /// <summary>Downloads (official vb-audio.com URL), installs, waits for the devices, then sets 7.1 and repairs defaults.</summary>
        public static async Task<string> Install(IProgress<(string msg, double pct)> progress)
        {
            var before = Devices.Run();
            string exe = SetupExe;
            if (exe == null)
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Headroom/1.0");
                Exception last = null;
                foreach (var url in Urls)
                    try
                    {
                        progress?.Report(("Downloading VB-CABLE from vb-audio.com", 0));
                        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                        resp.EnsureSuccessStatusCode();
                        long total = resp.Content.Headers.ContentLength ?? 1_300_000, got = 0;
                        var zip = Path.Combine(Paths.Redist, Path.GetFileName(url));
                        await using (var src = await resp.Content.ReadAsStreamAsync())
                        await using (var dst = File.Create(zip))
                        {
                            var buf = new byte[65536]; int n;
                            while ((n = await src.ReadAsync(buf)) > 0)
                            { await dst.WriteAsync(buf.AsMemory(0, n)); got += n; progress?.Report(($"Downloading VB-CABLE  {got / 1024} / {total / 1024} KB", got / (double)total)); }
                        }
                        var dir = Path.Combine(Paths.Redist, Path.GetFileNameWithoutExtension(zip));
                        if (Directory.Exists(dir)) Directory.Delete(dir, true);
                        ZipFile.ExtractToDirectory(zip, dir);
                        exe = SetupExe; last = null; break;
                    }
                    catch (Exception ex) { last = ex; }
                if (exe == null) return "Download failed: " + (last?.Message ?? "setup not found in package") + ". Check your internet connection and retry.";
            }
            progress?.Report(("Installing the VB-CABLE driver. Approve the Windows prompt.", 1));
            if (!await Elevation.Run("cable-install:" + exe)) return "VB-CABLE install was cancelled or failed.";
            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(1000);
                var s = Devices.Run();
                if (s.CableIn != null && s.CableOut != null)
                {
                    progress?.Report(("Configuring the cable for 7.1", 1));
                    RepairDefaults(before, s);
                    return "VB-CABLE installed · " + Configure(s);
                }
            }
            return "VB-CABLE installed. Restart Windows to finish (its devices appear after a reboot).";
        }

        /// <summary>VB-CABLE's installer makes itself the default mic and speaker. Undo that.</summary>
        public static void RepairDefaults(Scan before, Scan now)
        {
            void Back(string oldId, string curId, params int[] roles)
            {
                var cur = now.Get(curId);
                if (cur != null && cur.IsCable && oldId != null && now.Get(oldId) != null) Policy.SetDefault(oldId, roles);
            }
            Back(before.DefOut, now.DefOut, 0, 1); Back(before.DefCommOut, now.DefCommOut, 2);
            Back(before.DefIn, now.DefIn, 0, 1); Back(before.DefCommIn, now.DefCommIn, 2);
            var after = Devices.Run();
            if (after.BestMic != null && new[] { after.DefIn, after.DefCommIn }.Any(id => after.Get(id)?.IsCable == true)) Policy.SetDefault(after.BestMic.Id);
        }

        public static string Configure(Scan s)
        {
            try
            {
                var r = Policy.SetFormat(s.CableIn.Id, 8);
                Policy.SetFormat(s.CableOut.Id, 8);
                return "cable set to " + r;
            }
            catch (Exception ex) { return "couldn't set 7.1 format: " + ex.Message; }
        }
    }
}

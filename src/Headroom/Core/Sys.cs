using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Headroom.Core
{
    public static class Paths
    {
        public static string Data { get; } = Dir(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Headroom");
        public static string InstallDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Headroom");
        public static string Models => Dir(Data, "models");
        public static string Redist => Dir(Data, "redist");
        public static string Log => Path.Combine(Data, "headroom.log");
        public static string Exe => Environment.ProcessPath;
        public static string Guide => Path.Combine(Path.GetDirectoryName(Exe)!, "guide", "index.html");
        static string Dir(params string[] p) { var d = Path.Combine(p); Directory.CreateDirectory(d); return d; }

        public static void Write(string msg)
        {
            try { File.AppendAllText(Log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}"); } catch { }
        }
    }

    public class DevCfg { public string Preset; public double Bass, Steps, Air; }

    public class Settings
    {
        public string Selected;
        public Dictionary<string, DevCfg> PerDevice = new();
        public string Model = "arena", Mode = "surround";
        public double Width = 1.0, Volume = 1.0;
        public bool Advanced, CloseToTray = true, StartMinimized = true, EngineOnLaunch, GuardMic = true, AutoFixOnLaunch = true;
        public List<string> DisabledHandsFree = new();      // PnP ids Headroom disabled, so Restore can undo exactly that
        public string PrevDefaultOut;

        static string FilePath => Path.Combine(Paths.Data, "settings.json");
        static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, IncludeFields = true };
        public static Settings Load()
        {
            try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Opt) ?? new(); } catch { }
            return new();
        }
        public void Save() { try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Opt)); } catch { } }

        public DevCfg For(Headphone h)
        {
            var key = h?.Model ?? "_none";
            if (!PerDevice.TryGetValue(key, out var c)) PerDevice[key] = c = new DevCfg { Preset = h?.DefaultPreset ?? "competitive" };
            return c;
        }
    }

    /// <summary>Admin operations run in a second, elevated copy of Headroom: one UAC prompt per batch.</summary>
    public static class Elevation
    {
        public static bool IsAdmin => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

        public static Task<bool> Run(params string[] ops) => Task.Run(() =>
        {
            if (ops.Length == 0) return true;
            if (IsAdmin) return Execute(ops) == 0;
            try
            {
                var psi = new ProcessStartInfo(Paths.Exe) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                psi.ArgumentList.Add("--admin");
                foreach (var o in ops) psi.ArgumentList.Add(o);
                using var p = Process.Start(psi);
                p.WaitForExit();
                return p.ExitCode == 0;
            }
            catch (Exception ex) { Paths.Write("elevation cancelled/failed: " + ex.Message); return false; }
        });

        /// <summary>Called in the elevated instance. Ops: hf-off:ID, hf-on:ID, restart-audio, cable-install:EXE, cable-uninstall:EXE.</summary>
        public static int Execute(IEnumerable<string> ops)
        {
            int fails = 0;
            foreach (var op in ops)
            {
                var i = op.IndexOf(':');
                string verb = i < 0 ? op : op[..i], arg = i < 0 ? "" : op[(i + 1)..];
                try
                {
                    bool ok = verb switch
                    {
                        "hf-off" => Cmd("pnputil.exe", $"/disable-device \"{arg}\"") == 0,
                        "hf-on" => Cmd("pnputil.exe", $"/enable-device \"{arg}\"") == 0,
                        "restart-audio" => RestartAudio(),
                        "cable-install" => Cmd(arg, "-i -h", 300) is 0 or 1,
                        "cable-uninstall" => Cmd(arg, "-u -h", 300) is 0 or 1,
                        _ => false
                    };
                    Paths.Write($"admin {verb} {arg} -> {(ok ? "ok" : "FAILED")}");
                    if (!ok) fails++;
                }
                catch (Exception ex) { Paths.Write($"admin {verb} error {ex.Message}"); fails++; }
            }
            return fails;
        }

        public static int Cmd(string exe, string args, int timeoutSec = 60)
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            if (File.Exists(exe)) psi.WorkingDirectory = Path.GetDirectoryName(exe);
            using var p = Process.Start(psi);
            p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutSec * 1000)) { try { p.Kill(); } catch { } return -1; }
            return p.ExitCode;
        }

        public static string Capture(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi);
            var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(30000); return o;
        }

        static bool RestartAudio()
        {
            Cmd("net.exe", "stop AudioEndpointBuilder /y");   // also stops Audiosrv (dependent)
            Cmd("net.exe", "start AudioEndpointBuilder");
            return Cmd("net.exe", "start Audiosrv") is 0 or 2;  // 2 = already running
        }
    }

    public static class AutoStart
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static bool Enabled
        {
            get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("Headroom") != null; }
            set
            {
                using var k = Registry.CurrentUser.CreateSubKey(Key);
                if (value) k.SetValue("Headroom", $"\"{Paths.Exe}\" --tray"); else k.DeleteValue("Headroom", false);
            }
        }
        public static void Set(bool on, string exe)
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (on) k.SetValue("Headroom", $"\"{exe}\" --tray"); else k.DeleteValue("Headroom", false);
        }
    }

    public record HandsFreeDevice(string Name, string Pnp, string Model, bool Enabled);

    public static class Fixes
    {
        const string DuckKey = @"Software\Microsoft\Multimedia\Audio";

        /// <summary>Present Bluetooth Hands-Free (HFP) devices, including ones that are disabled.</summary>
        public static List<HandsFreeDevice> HandsFree()
        {
            try
            {
                var json = Elevation.Capture("powershell.exe", "-NoProfile -NonInteractive -Command \"Get-PnpDevice -Class MEDIA | " +
                    "Where-Object { $_.InstanceId -like 'BTHHFENUM*' -and $_.Present } | Select-Object FriendlyName,InstanceId,ConfigManagerErrorCode | ConvertTo-Json -Compress\"").Trim();
                if (json.Length == 0) return new();
                var doc = JsonDocument.Parse(json.StartsWith("[") ? json : "[" + json + "]");
                return doc.RootElement.EnumerateArray().Select(d =>
                {
                    var name = d.GetProperty("FriendlyName").GetString() ?? "";
                    return new HandsFreeDevice(name, d.GetProperty("InstanceId").GetString(), name.Replace(" Hands-Free", "").Trim(),
                        d.GetProperty("ConfigManagerErrorCode").GetInt32() != 22);   // 22 = CM_PROB_DISABLED
                }).ToList();
            }
            catch (Exception ex) { Paths.Write("HandsFree query failed: " + ex.Message); return new(); }
        }

        public static bool DuckingOff
        {
            get { using var k = Registry.CurrentUser.OpenSubKey(DuckKey); return k?.GetValue("UserDuckingPreference") is int v && v == 3; }
            set { using var k = Registry.CurrentUser.CreateSubKey(DuckKey); k.SetValue("UserDuckingPreference", value ? 3 : 1, RegistryValueKind.DWord); }
        }
    }
}

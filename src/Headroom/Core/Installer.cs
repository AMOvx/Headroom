using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Headroom.Core
{
    /// <summary>Headroom installs itself: HeadroomSetup.exe and Headroom.exe are the same binary.</summary>
    public static class Installer
    {
        const string ArpKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Headroom";
        public static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        public static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Headroom.lnk");
        public static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Headroom.lnk");

        public static bool IsSetupMode(string[] args) =>
            args.Contains("--setup") || Path.GetFileNameWithoutExtension(Paths.Exe).Contains("setup", StringComparison.OrdinalIgnoreCase);

        public static string InstalledExe
        {
            get
            {
                using var k = Registry.LocalMachine.OpenSubKey(ArpKey);
                var dir = k?.GetValue("InstallLocation") as string;
                var exe = dir == null ? null : Path.Combine(dir, "Headroom.exe");
                return exe != null && File.Exists(exe) ? exe : null;
            }
        }

        public static void CopyApp(string dir)
        {
            Directory.CreateDirectory(dir);
            foreach (var p in Process.GetProcessesByName("Headroom").Where(p => p.Id != Environment.ProcessId))
                try { p.Kill(); p.WaitForExit(3000); } catch { }
            var target = Path.Combine(dir, "Headroom.exe");
            if (!string.Equals(Path.GetFullPath(Paths.Exe), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                File.Copy(Paths.Exe, target, true);
        }

        public static void ExtractGuide(string dir)
        {
            var asm = Assembly.GetExecutingAssembly();
            foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("guide/")))
            {
                var path = Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var src = asm.GetManifestResourceStream(name);
                using var dst = File.Create(path);
                src!.CopyTo(dst);
            }
            using (var ico = asm.GetManifestResourceStream("headroom.ico"))
            using (var f = File.Create(Path.Combine(dir, "headroom.ico"))) ico!.CopyTo(f);
        }

        public static void Shortcut(string link, string target, string args = "")
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            dynamic sh = Activator.CreateInstance(t!)!;
            dynamic s = sh.CreateShortcut(link);
            s.TargetPath = target; s.Arguments = args; s.WorkingDirectory = Path.GetDirectoryName(target);
            s.IconLocation = target + ",0"; s.Description = "Headroom - headphone audio command center";
            s.Save();
        }

        public static void Register(string dir)
        {
            var exe = Path.Combine(dir, "Headroom.exe");
            using var k = Registry.LocalMachine.CreateSubKey(ArpKey);
            k.SetValue("DisplayName", "Headroom");
            k.SetValue("DisplayVersion", Version);
            k.SetValue("Publisher", "AMO");
            k.SetValue("DisplayIcon", exe + ",0");
            k.SetValue("InstallLocation", dir);
            k.SetValue("UninstallString", $"\"{exe}\" --uninstall");
            k.SetValue("URLInfoAbout", "https://github.com/AMOvx/Headroom");
            k.SetValue("HelpLink", "https://github.com/AMOvx/Headroom");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
        }

        /// <summary>Starts a program as the normal (non-elevated) desktop user, even from the elevated installer.</summary>
        public static void LaunchAsUser(string path, string args = "")
        {
            if (Elevation.IsAdmin)
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = true });
        }

        public static async Task Uninstall(bool removeCable, Settings cfg)
        {
            await Doctor.RestoreAll(cfg);
            AutoStart.Enabled = false;
            if (removeCable && Cable.SetupExe is string exe) await Elevation.Run("cable-uninstall:" + exe);
            foreach (var l in new[] { StartMenuLink, DesktopLink }) try { File.Delete(l); } catch { }
            var dir = Path.GetDirectoryName(Paths.Exe)!;
            try { Registry.LocalMachine.DeleteSubKeyTree(ArpKey, false); } catch { }
            // delete our own folder once this process has exited
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c for /l %i in (1,1,60) do (timeout /t 1 /nobreak >nul & rmdir /s /q \"{dir}\" 2>nul & if not exist \"{dir}\" exit)") { CreateNoWindow = true, UseShellExecute = false });
        }
    }
}

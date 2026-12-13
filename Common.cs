using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Wallpaper3D
{
    static class Native
    {
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SystemParametersInfo(int action, int param, string vparam, int winIni);
    }

    // 1.0 öncesi denemelerde oluşturulan "Atmos" zamanlanmış görevini kaldırır (artık yalnızca Run girdisi kullanılıyor).
    static class StartupTask
    {
        public static void Delete()
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Query /TN \"Atmos\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var q = Process.Start(psi)) { q.StandardOutput.ReadToEnd(); q.StandardError.ReadToEnd(); q.WaitForExit(10000); if (q.ExitCode != 0) return; }
                psi.Arguments = "/Delete /TN \"Atmos\" /F";
                using (var d = Process.Start(psi)) { d.StandardOutput.ReadToEnd(); d.StandardError.ReadToEnd(); d.WaitForExit(10000); }
                Store.Log("startup: removed legacy scheduled task");
            }
            catch (Exception ex) { Store.Log("startup task cleanup: " + ex.Message); }
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;

namespace CnyThawPet
{
    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            try
            {
                RunApp();
            }
            catch (Exception ex)
            {
                try
                {
                    File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log"), ex.ToString());
                }
                catch { }
            }
        }

        private static void RunApp()
        {
            try
            {
                Process cur = Process.GetCurrentProcess();
                Process[] old = Process.GetProcessesByName(cur.ProcessName);
                for (int i = 0; i < old.Length; i++)
                {
                    if (old[i].Id != cur.Id)
                    {
                        try { old[i].Kill(); old[i].WaitForExit(1200); } catch { }
                    }
                }
            }
            catch { }

            bool createdNew;
            using (Mutex m = new Mutex(true, "Local\\Cny2027AndyDefrostPet", out createdNew))
            {
                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string assetsDir = Path.Combine(baseDir, "assets");

                DefrostSpriteBank sprites = new DefrostSpriteBank(assetsDir);
                using (DefrostAudioEngine audio = new DefrostAudioEngine(assetsDir))
                {
                    CnyThawWindow win = new CnyThawWindow(sprites, audio);
                    using (CnyThawTrayController tray = new CnyThawTrayController(win, app))
                    {
                        win.Show();
                        app.Run();
                    }
                }
            }
        }
    }
}

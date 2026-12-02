using System;
using System.Globalization;
using System.IO;
using System.Windows;

namespace MihomoLauncher.Services
{
    // Where the main window was when the launcher was closed (2026-11-28: «запоминай в DataUser
    // место положение самой утилиты, когда её закрыли, чтобы там же открыть»). Its top-left in
    // screen DIP. Width comes from the tile columns (config) and height from the content, so only
    // the place is kept.
    //
    // DataUser\window.txt, not config.xml: the config may live in a cloud folder shared by several
    // PCs, and where a window stands belongs to this PC's screens. A screen that is gone since is
    // handled by the window (BringOnScreen / KeepOnScreen).
    public static class WindowPlace
    {
        private static string FilePath => Path.Combine(VersionInfo.DataUserDir, "window.txt");

        public static Point? Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                var p = File.ReadAllText(FilePath).Trim().Split(';');
                double x, y;
                if (p.Length >= 2
                    && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                    && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)
                    && !double.IsNaN(x) && !double.IsNaN(y))
                    return new Point(x, y);
            }
            catch (Exception ex) { Log.Error("window-place-read", ex); }
            return null;
        }

        private static string _last;

        public static void Save(double x, double y)
        {
            if (double.IsNaN(x) || double.IsNaN(y) || x < -30000 || y < -30000) return;   // minimized: -32000
            var text = Math.Round(x, 1).ToString(CultureInfo.InvariantCulture) + ";" + Math.Round(y, 1).ToString(CultureInfo.InvariantCulture);
            if (text == _last) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, text);
                _last = text;
            }
            catch (Exception ex) { Log.Error("window-place-write", ex); }
        }
    }
}

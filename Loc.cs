using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Wallpaper3D
{
    // Çok dilli metinler: gömülü Strings.txt (anahtar¦en¦tr¦...) tablosundan okunur; eksik çeviride İngilizce kullanılır.
    static class Loc
    {
        public static readonly string[] Codes = { "en", "tr", "de", "es", "fr", "pt", "it", "ru", "ja", "zh", "ko", "pl" };
        public static readonly string[] Native = { "English", "Türkçe", "Deutsch", "Español", "Français", "Português", "Italiano", "Русский", "日本語", "简体中文", "한국어", "Polski" };

        static readonly Dictionary<string, string[]> table = new Dictionary<string, string[]>();
        static int col = 0;
        public static string Lang { get { return Codes[col]; } }

        public static void Load()
        {
            if (table.Count > 0) return;
            using (var s = typeof(Loc).Assembly.GetManifestResourceStream("Atmos.Strings.txt"))
            using (var r = new StreamReader(s, Encoding.UTF8))
            {
                string line; bool header = true;
                while ((line = r.ReadLine()) != null)
                {
                    if (header) { header = false; continue; }
                    if (line.Trim() == "") continue;
                    var parts = line.Split('¦');
                    var vals = new string[Codes.Length];
                    for (int i = 0; i < Codes.Length; i++)
                        vals[i] = i + 1 < parts.Length ? parts[i + 1].Replace("\\n", "\n") : null;
                    table[parts[0]] = vals;
                }
            }
        }

        // Windows arayüz dilinden desteklenen dili seç
        public static string Detect()
        {
            var c = CultureInfo.CurrentUICulture;
            string two = c.TwoLetterISOLanguageName.ToLowerInvariant();
            return Array.IndexOf(Codes, two) >= 0 ? two : "en";
        }

        public static void Set(string code)
        {
            if (code == null || code == "auto") code = Detect();
            int i = Array.IndexOf(Codes, code);
            col = i < 0 ? 0 : i;
        }

        public static string T(string key)
        {
            string[] v;
            if (!table.TryGetValue(key, out v)) return key;
            return !string.IsNullOrEmpty(v[col]) ? v[col] : (v[0] ?? key);
        }

        public static string T(string key, params object[] args)
        {
            try { return string.Format(T(key), args); } catch { return T(key); }
        }

        // XAML'deki {DynamicResource s.xxx} bağlarını günceller
        public static void Apply(ResourceDictionary res)
        {
            foreach (var k in table.Keys) res["s." + k] = T(k);
        }

        // Tanı: her dil için eksik anahtarlar
        public static List<string> Missing()
        {
            var list = new List<string>();
            foreach (var kv in table)
                for (int i = 1; i < Codes.Length; i++)
                    if (string.IsNullOrEmpty(kv.Value[i])) list.Add(Codes[i] + ": " + kv.Key);
            return list;
        }

        public static int Count { get { return table.Count; } }
    }

    // Açık / koyu tema: sıcak kâğıt ve mürekkep tonları, tek vurgu rengi
    static class Theme
    {
        public static bool IsDark { get; private set; }

        public static bool SystemDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return false; }
        }

        static SolidColorBrush B(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public static void Apply(ResourceDictionary r, string mode)
        {
            bool dark = mode == "dark" || (mode != "light" && SystemDark());
            IsDark = dark;
            if (!dark)
            {
                r["Bg"] = B("#F4F1EA"); r["Surface"] = B("#FBF9F5"); r["Surface2"] = B("#E9E4DA"); r["Line"] = B("#DCD5C8");
                r["Hover"] = B("#ECE7DE"); r["Ink"] = B("#1C1A17"); r["SubInk"] = B("#6E675C"); r["Faint"] = B("#A59E92");
                r["Track"] = B("#D3CCBF"); r["Accent"] = B("#D5502A"); r["AccentHover"] = B("#C2441F"); r["AccentSoft"] = B("#F6DDD2");
                r["OnAccent"] = B("#FFFFFF"); r["AccentOnInk"] = B("#FF8A5C"); r["Live"] = B("#2E8B57"); r["Scrim"] = B("#8C1C1A17");
            }
            else
            {
                r["Bg"] = B("#141312"); r["Surface"] = B("#1C1B19"); r["Surface2"] = B("#252321"); r["Line"] = B("#302D2A");
                r["Hover"] = B("#242220"); r["Ink"] = B("#EDE8E0"); r["SubInk"] = B("#9C958B"); r["Faint"] = B("#6B655D");
                r["Track"] = B("#3B3733"); r["Accent"] = B("#FF6B3F"); r["AccentHover"] = B("#FF835D"); r["AccentSoft"] = B("#3A2319");
                r["OnAccent"] = B("#FFFFFF"); r["AccentOnInk"] = B("#C2441F"); r["Live"] = B("#4CC38A"); r["Scrim"] = B("#B3000000");
            }
        }

        public static Color Caption { get { return (Color)ColorConverter.ConvertFromString(IsDark ? "#141312" : "#F4F1EA"); } }
        public static Color CaptionText { get { return (Color)ColorConverter.ConvertFromString(IsDark ? "#EDE8E0" : "#1C1A17"); } }
    }
}

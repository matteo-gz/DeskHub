using System;
using System.Windows.Media;

namespace DeskHub
{
    public sealed class ThemePalette
    {
        public string Name { get; private set; }
        public bool IsDark { get; private set; }

        public Brush WindowBg { get; private set; }
        public Brush HeaderBg { get; private set; }
        public Brush CardBg { get; private set; }
        public Brush CardHoverBg { get; private set; }
        public Brush InputBg { get; private set; }
        public Brush BorderBrush { get; private set; }
        public Brush TextPrimary { get; private set; }
        public Brush TextSecondary { get; private set; }
        public Brush TextMuted { get; private set; }

        public Brush PrimaryAccent { get; private set; }
        public Brush PrimaryAccentHover { get; private set; }
        public Brush PrimarySoftBg { get; private set; }
        public Brush UpdateGreen { get; private set; }
        public Brush UpdateGreenSoft { get; private set; }
        public Brush WarningAmber { get; private set; }
        public Brush DangerRed { get; private set; }
        public Brush DangerSoft { get; private set; }

        public static readonly ThemePalette Dark = CreateDark();
        public static readonly ThemePalette Light = CreateLight();

        public static ThemePalette FromName(string name)
        {
            if (string.Equals(name, "Light", StringComparison.OrdinalIgnoreCase))
            {
                return Light;
            }
            return Dark;
        }

        public static SolidColorBrush BrushFromHex(string hex, SolidColorBrush fallback)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(hex)) return fallback;
                object converted = ColorConverter.ConvertFromString(hex.Trim());
                if (converted is Color)
                {
                    SolidColorBrush b = new SolidColorBrush((Color)converted);
                    b.Freeze();
                    return b;
                }
            }
            catch
            {
            }
            return fallback;
        }

        private static SolidColorBrush Frozen(byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static SolidColorBrush FrozenAlpha(byte a, byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static ThemePalette CreateDark()
        {
            ThemePalette p = new ThemePalette();
            p.Name = "Dark";
            p.IsDark = true;
            p.WindowBg = Frozen(15, 23, 42);
            p.HeaderBg = Frozen(19, 28, 49);
            p.CardBg = Frozen(26, 36, 59);
            p.CardHoverBg = Frozen(33, 46, 74);
            p.InputBg = Frozen(15, 23, 42);
            p.BorderBrush = Frozen(45, 59, 88);
            p.TextPrimary = Frozen(241, 245, 249);
            p.TextSecondary = Frozen(203, 213, 225);
            p.TextMuted = Frozen(148, 163, 184);
            p.PrimaryAccent = Frozen(59, 130, 246);
            p.PrimaryAccentHover = Frozen(96, 165, 250);
            p.PrimarySoftBg = FrozenAlpha(46, 59, 130, 246);
            p.UpdateGreen = Frozen(16, 185, 129);
            p.UpdateGreenSoft = FrozenAlpha(44, 16, 185, 129);
            p.WarningAmber = Frozen(245, 158, 11);
            p.DangerRed = Frozen(239, 68, 68);
            p.DangerSoft = FrozenAlpha(42, 239, 68, 68);
            return p;
        }

        private static ThemePalette CreateLight()
        {
            ThemePalette p = new ThemePalette();
            p.Name = "Light";
            p.IsDark = false;
            p.WindowBg = Frozen(244, 247, 252);
            p.HeaderBg = Frozen(255, 255, 255);
            p.CardBg = Frozen(255, 255, 255);
            p.CardHoverBg = Frozen(241, 245, 249);
            p.InputBg = Frozen(241, 245, 251);
            p.BorderBrush = Frozen(221, 228, 240);
            p.TextPrimary = Frozen(15, 23, 42);
            p.TextSecondary = Frozen(71, 85, 105);
            p.TextMuted = Frozen(100, 116, 139);
            p.PrimaryAccent = Frozen(37, 99, 235);
            p.PrimaryAccentHover = Frozen(29, 78, 216);
            p.PrimarySoftBg = FrozenAlpha(30, 37, 99, 235);
            p.UpdateGreen = Frozen(5, 150, 105);
            p.UpdateGreenSoft = FrozenAlpha(32, 16, 185, 129);
            p.WarningAmber = Frozen(217, 119, 6);
            p.DangerRed = Frozen(220, 38, 38);
            p.DangerSoft = FrozenAlpha(28, 220, 38, 38);
            return p;
        }
    }
}

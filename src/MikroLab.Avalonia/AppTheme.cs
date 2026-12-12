using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MikroLab.Studio
{
    /// <summary>
    /// Central palette and typography for the cross-platform studio. The
    /// values mirror the WinForms theme so both builds look like one product.
    /// </summary>
    internal static class AppTheme
    {
        // Readability-first palette (2026 redesign), mirrored from WinForms:
        // every text/background pair passes WCAG AA (>= 4.5:1).
        public static readonly Color Window = Color.FromRgb(13, 15, 20);
        public static readonly Color Surface = Color.FromRgb(26, 30, 40);
        public static readonly Color SurfaceRaised = Color.FromRgb(36, 42, 56);
        public static readonly Color SurfaceHover = Color.FromRgb(47, 55, 71);
        public static readonly Color Border = Color.FromRgb(78, 88, 110);
        public static readonly Color BorderSoft = Color.FromRgb(54, 62, 80);

        public static readonly Color Text = Color.FromRgb(242, 245, 252);
        public static readonly Color TextMuted = Color.FromRgb(174, 184, 204);
        public static readonly Color TextDim = Color.FromRgb(142, 152, 174);

        public static readonly Color Accent = Color.FromRgb(84, 142, 255);
        public static readonly Color AccentHover = Color.FromRgb(110, 166, 255);
        public static readonly Color AccentSoft = Color.FromRgb(38, 62, 118);
        public static readonly Color Green = Color.FromRgb(84, 224, 172);
        public static readonly Color Amber = Color.FromRgb(248, 192, 100);
        public static readonly Color Red = Color.FromRgb(255, 122, 122);
        public static readonly Color Violet = Color.FromRgb(198, 162, 255);
        public static readonly Color Cyan = Color.FromRgb(112, 227, 242);

        public static readonly Color EditorBackground = Color.FromRgb(18, 21, 29);
        public static readonly Color GutterBackground = Color.FromRgb(25, 29, 38);
        public static readonly Color Selection = Color.FromRgb(50, 84, 148);

        public static readonly FontFamily UiFamily = FontFamily.Parse(
            "Segoe UI Variable Text, Segoe UI, Inter, DejaVu Sans, Noto Sans, Liberation Sans, sans-serif");
        public static readonly FontFamily DisplayFamily = FontFamily.Parse(
            "Segoe UI Variable Display, Segoe UI, Inter, DejaVu Sans, Noto Sans, Liberation Sans, sans-serif");
        public static readonly FontFamily MonoFamily = FontFamily.Parse(
            "Cascadia Mono, Consolas, DejaVu Sans Mono, Menlo, Liberation Mono, Courier New, monospace");

        public const double UiSize = 14;
        public const double SmallSize = 12.5;
        public const double MonoSize = 15;
        public const double MonoSmallSize = 13;
        public const double MonoBoldSize = 15.5;
        public const double TitleSize = 20;
        public const double BrandSize = 22;
        public const double DisplaySize = 24;

        public static readonly Typeface UiFace = new Typeface(UiFamily, FontStyle.Normal, FontWeight.Normal);
        public static readonly Typeface UiMediumFace = new Typeface(UiFamily, FontStyle.Normal, FontWeight.SemiBold);
        public static readonly Typeface SmallFace = new Typeface(UiFamily, FontStyle.Normal, FontWeight.Normal);
        public static readonly Typeface SmallBoldFace = new Typeface(UiFamily, FontStyle.Normal, FontWeight.SemiBold);
        public static readonly Typeface TitleFace = new Typeface(DisplayFamily, FontStyle.Normal, FontWeight.Bold);
        public static readonly Typeface BrandFace = new Typeface(DisplayFamily, FontStyle.Normal, FontWeight.Bold);
        public static readonly Typeface MonoFace = new Typeface(MonoFamily, FontStyle.Normal, FontWeight.Normal);
        public static readonly Typeface MonoBoldFace = new Typeface(MonoFamily, FontStyle.Normal, FontWeight.Bold);
        public static readonly Typeface DisplayFace = new Typeface(MonoFamily, FontStyle.Normal, FontWeight.Bold);

        private static readonly Dictionary<Color, IBrush> BrushCache = new Dictionary<Color, IBrush>();

        public static IBrush Brush(Color color)
        {
            if (!BrushCache.TryGetValue(color, out IBrush brush))
            {
                brush = new SolidColorBrush(color);
                BrushCache[color] = brush;
            }
            return brush;
        }

        public static IPen Pen(Color color, double thickness = 1)
        {
            return new Pen(Brush(color), thickness);
        }

        public static Color Mix(Color a, Color b, double amount)
        {
            amount = Math.Max(0, Math.Min(1, amount));
            return Color.FromRgb(
                (byte)(a.R + (b.R - a.R) * amount),
                (byte)(a.G + (b.G - a.G) * amount),
                (byte)(a.B + (b.B - a.B) * amount));
        }

        public static FormattedText MakeText(
            string text,
            double size,
            IBrush brush,
            bool bold = false,
            bool mono = false,
            FontFamily family = null)
        {
            Typeface face = mono
                ? (bold ? MonoBoldFace : MonoFace)
                : (bold ? SmallBoldFace : new Typeface(family ?? UiFamily, FontStyle.Normal, FontWeight.Normal));
            return new FormattedText(
                text ?? string.Empty,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                face,
                size,
                brush);
        }

        public static FormattedText MakeText(string text, Typeface face, double size, IBrush brush)
        {
            return new FormattedText(
                text ?? string.Empty,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                face,
                size,
                brush);
        }

        public static void DrawText(DrawingContext context, FormattedText text, Point origin)
        {
            context.DrawText(text, origin);
        }

        public static void DrawText(
            DrawingContext context,
            string text,
            Point origin,
            double size,
            IBrush brush,
            bool bold = false,
            bool mono = false)
        {
            context.DrawText(MakeText(text, size, brush, bold, mono), origin);
        }

        public static void FillRounded(DrawingContext context, Rect bounds, double radius, IBrush brush)
        {
            context.DrawRectangle(brush, null, bounds, radius, radius);
        }

        public static void DrawRoundedBorder(DrawingContext context, Rect bounds, double radius, IPen pen)
        {
            context.DrawRectangle(null, pen, bounds, radius, radius);
        }

        public static TextBlock Label(string text, Color color, double size = UiSize, bool bold = false, bool mono = false)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = Brush(color),
                FontFamily = mono ? MonoFamily : UiFamily,
                FontSize = size,
                FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        public static Border Card(Control child, Thickness? padding = null, Color? background = null)
        {
            return new Border
            {
                Background = Brush(background ?? Surface),
                BorderBrush = Brush(Border),
                BorderThickness = new Thickness(1),
                Padding = padding ?? new Thickness(0),
                Child = child
            };
        }

        public static Border Separator(bool vertical = true)
        {
            return new Border
            {
                Background = Brush(Border),
                Width = vertical ? 1 : double.NaN,
                Height = vertical ? double.NaN : 1,
                Margin = vertical ? new Thickness(8, 6) : new Thickness(0, 8)
            };
        }
    }
}

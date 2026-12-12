using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MikroLab.App
{
    /// <summary>
    /// Central palette and typography for the application. Keeping the theme in
    /// one place makes the Studio and Laboratory workspaces feel like a single
    /// product instead of two unrelated windows.
    /// </summary>
    internal static class AppTheme
    {
        // Readability-first palette (2026 redesign): every text/background
        // pair passes WCAG AA (>= 4.5:1) — TextDim was 3.5:1 before, and
        // panel borders were nearly invisible at ~1.2:1.
        public static readonly Color Window = Color.FromArgb(13, 15, 20);
        public static readonly Color Surface = Color.FromArgb(26, 30, 40);
        public static readonly Color SurfaceRaised = Color.FromArgb(36, 42, 56);
        public static readonly Color SurfaceHover = Color.FromArgb(47, 55, 71);
        public static readonly Color Border = Color.FromArgb(78, 88, 110);
        public static readonly Color BorderSoft = Color.FromArgb(54, 62, 80);

        public static readonly Color Text = Color.FromArgb(242, 245, 252);
        public static readonly Color TextMuted = Color.FromArgb(174, 184, 204);
        public static readonly Color TextDim = Color.FromArgb(142, 152, 174);

        public static readonly Color Accent = Color.FromArgb(84, 142, 255);
        public static readonly Color AccentHover = Color.FromArgb(110, 166, 255);
        public static readonly Color AccentSoft = Color.FromArgb(38, 62, 118);
        public static readonly Color Green = Color.FromArgb(84, 224, 172);
        public static readonly Color Amber = Color.FromArgb(248, 192, 100);
        public static readonly Color Red = Color.FromArgb(255, 122, 122);
        public static readonly Color Violet = Color.FromArgb(198, 162, 255);
        public static readonly Color Cyan = Color.FromArgb(112, 227, 242);

        public static readonly Color EditorBackground = Color.FromArgb(18, 21, 29);
        public static readonly Color GutterBackground = Color.FromArgb(25, 29, 38);
        public static readonly Color Selection = Color.FromArgb(50, 84, 148);

        public static readonly Font UiFont = CreateFont("Segoe UI Variable Text", "Segoe UI", 10.5f);
        public static readonly Font UiFontMedium = CreateFont("Segoe UI Variable Text", "Segoe UI", 10.5f, FontStyle.Bold);
        public static readonly Font SmallFont = CreateFont("Segoe UI Variable Text", "Segoe UI", 9.5f);
        public static readonly Font SmallBoldFont = CreateFont("Segoe UI Variable Text", "Segoe UI", 9.5f, FontStyle.Bold);
        public static readonly Font TitleFont = CreateFont("Segoe UI Variable Display", "Segoe UI", 15f, FontStyle.Bold);
        public static readonly Font BrandFont = CreateFont("Segoe UI Variable Display", "Segoe UI", 17f, FontStyle.Bold);
        public static readonly Font MonoFont = CreateFont("Cascadia Mono", "Consolas", 11f);
        public static readonly Font MonoSmall = CreateFont("Cascadia Mono", "Consolas", 9.5f);
        public static readonly Font MonoBold = CreateFont("Cascadia Mono", "Consolas", 11.5f, FontStyle.Bold);
        public static readonly Font DisplayFont = CreateFont("Consolas", "Consolas", 18f, FontStyle.Bold);

        private static Font CreateFont(string preferred, string fallback, float size, FontStyle style = FontStyle.Regular)
        {
            string family = fallback;
            try
            {
                foreach (FontFamily candidate in FontFamily.Families)
                {
                    if (string.Equals(candidate.Name, preferred, StringComparison.OrdinalIgnoreCase))
                    {
                        family = preferred;
                        break;
                    }
                }
            }
            catch
            {
                family = fallback;
            }

            return new Font(family, size, style, GraphicsUnit.Point);
        }

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int diameter = Math.Max(1, radius * 2);
            var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRounded(Graphics graphics, Rectangle bounds, int radius, Color color)
        {
            using (GraphicsPath path = RoundedRect(bounds, radius))
            using (var brush = new SolidBrush(color))
            {
                graphics.FillPath(brush, path);
            }
        }

        public static void DrawRoundedBorder(Graphics graphics, Rectangle bounds, int radius, Color color)
        {
            using (GraphicsPath path = RoundedRect(bounds, radius))
            using (var pen = new Pen(color))
            {
                graphics.DrawPath(pen, path);
            }
        }

        public static Color Mix(Color a, Color b, double amount)
        {
            amount = Math.Max(0, Math.Min(1, amount));
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * amount),
                (int)(a.G + (b.G - a.G) * amount),
                (int)(a.B + (b.B - a.B) * amount));
        }

        public static Label Label(string text, Color color, Font font = null)
        {
            return new Label
            {
                Text = text,
                ForeColor = color,
                Font = font ?? UiFont,
                AutoSize = true,
                BackColor = Color.Transparent,
                Margin = new Padding(0)
            };
        }

        public static Panel Card()
        {
            var panel = new Panel
            {
                BackColor = Surface,
                Padding = new Padding(16)
            };
            panel.Paint += (sender, args) =>
            {
                var p = (Panel)sender;
                using (var pen = new Pen(Border))
                {
                    args.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
                }
            };
            return panel;
        }

        /// <summary>
        /// Asks DWM for a dark title bar. Windows 10 builds 1809+ use
        /// attribute 20, earlier builds use the undocumented 19.
        /// </summary>
        public static void EnableDarkTitleBar(Form form)
        {
            if (form == null || !form.IsHandleCreated) return;

            try
            {
                int enabled = 1;
                if (DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(form.Handle, 19, ref enabled, sizeof(int));
                }
            }
            catch
            {
                // Dark title bars are cosmetic and unavailable on older Windows.
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}

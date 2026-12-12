using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using MikroLab.App.Controls;
using MikroLab.Core.Machine;

namespace MikroLab.App
{
    /// <summary>
    /// Memory profile settings: default ORG, entry point (PC) and stack
    /// pointer (SP), with one-click board presets (VNTU / UMK).
    /// </summary>
    internal sealed class ProfileDialog : Form
    {
        private readonly TextBox _name;
        private readonly TextBox _origin;
        private readonly TextBox _entry;
        private readonly TextBox _stack;

        public MachineProfile Result { get; private set; }

        public ProfileDialog(MachineProfile current)
        {
            current = current ?? MachineProfile.Vntu;
            Text = "Настройки памяти";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = AppTheme.Surface;
            ForeColor = AppTheme.Text;
            Font = AppTheme.UiFont;
            ClientSize = new Size(480, 348);

            Label heading = AppTheme.Label("Настройки памяти и программы", AppTheme.Text, AppTheme.TitleFont);
            heading.AutoSize = true;
            heading.Location = new Point(20, 14);
            Controls.Add(heading);

            Label intro = AppTheme.Label(
                "Профиль задаёт адрес загрузки программ (ORG), точку входа PC\n" +
                "и указатель стека SP. После применения программа собирается заново.",
                AppTheme.TextMuted, AppTheme.SmallFont);
            intro.AutoSize = true;
            intro.Location = new Point(20, 44);
            Controls.Add(intro);

            int presetY = 92;
            var vntu = MakePreset("ВНТУ  ·  8000h / 83F0h", new Point(20, presetY), MachineProfile.Vntu);
            var umk = MakePreset("УМК  ·  0800h / 0FFFh", new Point(248, presetY), MachineProfile.Umk);
            Controls.Add(vntu);
            Controls.Add(umk);

            int labelY = presetY + 48;
            AddFieldLabel("Название профиля", 20, labelY);
            _name = MakeBox(current.Name, 20, labelY + 20, 440);
            Controls.Add(_name);

            int fieldsY = labelY + 68;
            AddFieldLabel("ORG — адрес загрузки", 20, fieldsY);
            AddFieldLabel("PC — точка входа", 176, fieldsY);
            AddFieldLabel("SP — указатель стека", 332, fieldsY);

            _origin = MakeBox(current.Origin.ToString("X4"), 20, fieldsY + 20, 140);
            _entry = MakeBox(current.EntryPoint.ToString("X4"), 176, fieldsY + 20, 140);
            _stack = MakeBox(current.StackPointer.ToString("X4"), 332, fieldsY + 20, 128);
            Controls.Add(_origin);
            Controls.Add(_entry);
            Controls.Add(_stack);

            Label hint = AppTheme.Label(
                "Адреса вводятся в шестнадцатеричном виде: 0800, 8000, 0FFF…",
                AppTheme.TextDim, AppTheme.SmallFont);
            hint.AutoSize = true;
            hint.Location = new Point(20, fieldsY + 58);
            Controls.Add(hint);

            var ok = new UiButton
            {
                Text = "Применить",
                Kind = UiButtonKind.Primary,
                Width = 128,
                Height = 34,
                Location = new Point(212, 304)
            };
            var cancel = new UiButton
            {
                Text = "Отмена",
                Kind = UiButtonKind.Secondary,
                Width = 120,
                Height = 34,
                Location = new Point(340, 304),
                DialogResult = DialogResult.Cancel
            };
            Controls.Add(ok);
            Controls.Add(cancel);

            ok.Click += (sender, args) =>
            {
                if (!TryReadHex(_origin, out ushort origin) ||
                    !TryReadHex(_entry, out ushort entry) ||
                    !TryReadHex(_stack, out ushort stack))
                {
                    return;
                }

                Result = new MachineProfile(_name.Text, origin, entry, stack);
                DialogResult = DialogResult.OK;
                Close();
            };

            AcceptButton = ok;
            CancelButton = cancel;
        }

        private UiButton MakePreset(string text, Point location, MachineProfile profile)
        {
            var button = new UiButton
            {
                Text = text,
                Kind = UiButtonKind.Secondary,
                Width = 212,
                Height = 36,
                Location = location,
                Font = AppTheme.SmallBoldFont
            };
            button.Click += (sender, args) => Fill(profile);
            return button;
        }

        private void AddFieldLabel(string text, int x, int y)
        {
            Label label = AppTheme.Label(text, AppTheme.TextMuted, AppTheme.SmallBoldFont);
            label.AutoSize = true;
            label.Location = new Point(x, y);
            Controls.Add(label);
        }

        private void Fill(MachineProfile profile)
        {
            _name.Text = profile.Name;
            _origin.Text = profile.Origin.ToString("X4");
            _entry.Text = profile.EntryPoint.ToString("X4");
            _stack.Text = profile.StackPointer.ToString("X4");
        }

        private static TextBox MakeBox(string text, int x, int y, int width)
        {
            return new TextBox
            {
                Text = text,
                Location = new Point(x, y),
                Width = width,
                Height = 28,
                BackColor = AppTheme.EditorBackground,
                ForeColor = AppTheme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = AppTheme.MonoFont
            };
        }

        private static bool TryReadHex(TextBox box, out ushort value)
        {
            string text = (box.Text ?? string.Empty).Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(2);
            text = text.TrimEnd('h', 'H');
            if (ushort.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
            {
                box.BackColor = AppTheme.EditorBackground;
                return true;
            }

            box.BackColor = Color.FromArgb(76, 36, 42);
            return false;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.EnableDarkTitleBar(this);
        }
    }
}

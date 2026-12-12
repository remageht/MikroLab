using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MikroLab.Core.Machine;
using MikroLab.Studio.Controls;

namespace MikroLab.Studio.Dialogs
{
    /// <summary>
    /// Memory profile settings: default ORG, entry point (PC) and stack
    /// pointer (SP), with one-click board presets (VNTU / UMK).
    /// </summary>
    internal sealed class ProfileDialog : DialogWindow
    {
        private readonly TextBox _name;
        private readonly TextBox _origin;
        private readonly TextBox _entry;
        private readonly TextBox _stack;

        private ProfileDialog(MachineProfile current)
            : base("Настройки памяти", 480, 360)
        {
            current = current ?? MachineProfile.Vntu;

            var root = new StackPanel { Margin = new Thickness(20), Spacing = 10 };

            TextBlock heading = AppTheme.Label("Настройки памяти и программы", AppTheme.Text, AppTheme.TitleSize, true);
            root.Children.Add(heading);

            TextBlock intro = MakeLabel(
                "Профиль задаёт адрес загрузки программ (ORG), точку входа PC\n" +
                "и указатель стека SP. После применения программа собирается заново.",
                AppTheme.TextMuted);
            root.Children.Add(intro);

            var presets = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Margin = new Thickness(0, 4, 0, 0)
            };
            presets.Children.Add(MakeButton("ВНТУ  ·  8000h / 83F0h", UiButtonKind.Secondary, 212, () => Fill(MachineProfile.Vntu)));
            presets.Children.Add(MakeButton("УМК  ·  0800h / 0FFFh", UiButtonKind.Secondary, 212, () => Fill(MachineProfile.Umk)));
            root.Children.Add(presets);

            root.Children.Add(MakeLabel("Название профиля", AppTheme.TextMuted, true));
            _name = MakeInput(current.Name, 436);
            _name.Height = 32;
            root.Children.Add(_name);

            var addresses = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("140,140,128"),
                ColumnSpacing = 12,
                Margin = new Thickness(0, 4, 0, 0)
            };

            var originPanel = new StackPanel { Spacing = 4 };
            originPanel.Children.Add(MakeLabel("ORG — адрес загрузки", AppTheme.TextMuted, true));
            _origin = MakeInput(current.Origin.ToString("X4"), 136);
            _origin.Height = 32;
            originPanel.Children.Add(_origin);
            addresses.Children.Add(originPanel);
            Grid.SetColumn(originPanel, 0);

            var entryPanel = new StackPanel { Spacing = 4 };
            entryPanel.Children.Add(MakeLabel("PC — точка входа", AppTheme.TextMuted, true));
            _entry = MakeInput(current.EntryPoint.ToString("X4"), 136);
            _entry.Height = 32;
            entryPanel.Children.Add(_entry);
            addresses.Children.Add(entryPanel);
            Grid.SetColumn(entryPanel, 1);

            var stackPanel = new StackPanel { Spacing = 4 };
            stackPanel.Children.Add(MakeLabel("SP — указатель стека", AppTheme.TextMuted, true));
            _stack = MakeInput(current.StackPointer.ToString("X4"), 124);
            _stack.Height = 32;
            stackPanel.Children.Add(_stack);
            addresses.Children.Add(stackPanel);
            Grid.SetColumn(stackPanel, 2);

            root.Children.Add(addresses);
            root.Children.Add(MakeLabel("Адреса вводятся в шестнадцатеричном виде: 0800, 8000, 0FFF…", AppTheme.TextDim));

            var ok = MakeButton("Применить", UiButtonKind.Primary, 128, Accept);
            ok.Height = 34;
            var cancel = MakeButton("Отмена", UiButtonKind.Secondary, 120, () => Close(null));
            cancel.Height = 34;
            root.Children.Add(MakeButtonRow(cancel, ok));

            Content = root;
        }

        public static async Task<MachineProfile> ShowAsync(Window owner, MachineProfile current)
        {
            var dialog = new ProfileDialog(current);
            return await dialog.ShowDialog<MachineProfile>(owner);
        }

        private void Fill(MachineProfile profile)
        {
            _name.Text = profile.Name;
            _origin.Text = profile.Origin.ToString("X4");
            _entry.Text = profile.EntryPoint.ToString("X4");
            _stack.Text = profile.StackPointer.ToString("X4");
        }

        private void Accept()
        {
            bool valid = true;
            valid &= TryReadHex(_origin, out ushort origin);
            valid &= TryReadHex(_entry, out ushort entry);
            valid &= TryReadHex(_stack, out ushort stack);
            if (!valid) return;

            Close(new MachineProfile(_name.Text, origin, entry, stack));
        }

        private static bool TryReadHex(TextBox box, out ushort value)
        {
            string text = (box.Text ?? string.Empty).Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text.Substring(2);
            text = text.TrimEnd('h', 'H');

            bool ok = ushort.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
            MarkInvalid(box, !ok);
            return ok;
        }
    }
}

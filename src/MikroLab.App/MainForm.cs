using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MikroLab.App.Controls;
using MikroLab.App.Workspaces;
using MikroLab.Core.Machine;

namespace MikroLab.App
{
    /// <summary>
    /// Product shell: one window, two workspaces. Studio gives the full
    /// editor/debugger, Laboratory gives the guided lab bench. Both share the
    /// same <see cref="MachineHost"/>, so a program assembled in Studio keeps
    /// running when the user switches to the bench.
    /// </summary>
    internal sealed partial class MainForm : Form
    {
        private enum Workspace
        {
            Studio,
            Laboratory,
            I8086,
            X64
        }

        private readonly MachineHost _host;
        private readonly IFileDialogService _files;
        private readonly IScreenshotService _screenshots;
        private readonly StudioWorkspace _studio;
        private readonly LaboratoryWorkspace _laboratory;
        private readonly I8086Workspace _i8086;
        private readonly X64Workspace _x64;
        private readonly Panel _content;
        private readonly Panel _header;
        private readonly Panel _switchBar;
        private readonly UiButton _studioTab;
        private readonly UiButton _labTab;
        private readonly UiButton _i8086Tab;
        private readonly UiButton _x64Tab;
        private readonly UiButton _fileButton;
        private readonly ThemedDropDown _speedBox;
        private readonly Label _speedLabel;
        private readonly Timer _uiTimer;
        private readonly ToolTip _toolTips;

        private readonly Label _stateLabel;
        private readonly Label _profileLabel;
        private readonly Label _cyclesLabel;
        private readonly Label _pcLabel;
        private readonly Label _breakpointLabel;
        private readonly Label _reasonLabel;
        private readonly Label _workspaceLabel;
        private readonly Label _tagline;
        private readonly Label _brandLabel;
        private readonly UiButton _aboutButton;
        private readonly UiButton _settingsButton;
        private readonly MikroLabSettings _settings = MikroLabSettings.Load();
        private bool _restoringSession;

        private Workspace _workspace = Workspace.Studio;
        private MachineSnapshot _snapshot;

        // Screenshot harness state.
        private Timer _captureTimer;
        private System.Threading.Timer _captureWatchdog;
        private string _captureDirectory;
        private int _captureStep;
        private int _captureSample;
        private string _captureWorkspace;

        public MainForm()
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Text = "MikroLab — КР580ВМ80А";
            BackColor = AppTheme.Window;
            ForeColor = AppTheme.Text;
            Font = AppTheme.UiFont;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1420, 880);
            MinimumSize = new Size(640, 480);
            DoubleBuffered = true;
            KeyPreview = true;

            _host = new MachineHost();
            _files = new Services.WinFormsFileDialogService(() => this);
            _screenshots = new Services.WinFormsScreenshotService(() => this);
            _toolTips = new ToolTip
            {
                AutoPopDelay = 8000,
                InitialDelay = 450,
                ReshowDelay = 120
            };

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = AppTheme.Window,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));

            // ------------------------------------------------------------------ header

            _header = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0)
            };
            _header.Paint += (sender, args) =>
            {
                using (var pen = new Pen(AppTheme.Border))
                {
                    args.Graphics.DrawLine(pen, 0, _header.Height - 1, _header.Width, _header.Height - 1);
                }
            };

            var mark = new BrandMark
            {
                Size = new Size(42, 42),
                Location = new Point(18, 11),
                BackColor = Color.Transparent
            };

            _brandLabel = new Label
            {
                Text = "MikroLab",
                Font = AppTheme.BrandFont,
                ForeColor = AppTheme.Text,
                AutoSize = true,
                BackColor = Color.Transparent,
                Location = new Point(70, 8)
            };
            _tagline = new Label
            {
                Text = WorkspaceTagline(Workspace.Studio),
                Font = AppTheme.SmallFont,
                ForeColor = AppTheme.TextMuted,
                AutoSize = true,
                BackColor = Color.Transparent,
                Location = new Point(72, 34)
            };

            _studioTab = new UiButton
            {
                Text = "Студия",
                Kind = UiButtonKind.Ghost,
                Width = 128,
                Height = 32,
                Font = AppTheme.SmallFont,
                CornerRadius = 7,
                Margin = new Padding(0),
                ClearColor = AppTheme.SurfaceRaised
            };
            _labTab = new UiButton
            {
                Text = "Лаборатория",
                Kind = UiButtonKind.Ghost,
                Width = 128,
                Height = 32,
                Font = AppTheme.SmallFont,
                CornerRadius = 7,
                Margin = new Padding(0),
                ClearColor = AppTheme.SurfaceRaised
            };
            _i8086Tab = new UiButton
            {
                Text = "i8086",
                Kind = UiButtonKind.Ghost,
                Width = 92,
                Height = 32,
                Font = AppTheme.SmallFont,
                CornerRadius = 7,
                Margin = new Padding(0),
                ClearColor = AppTheme.SurfaceRaised
            };
            _x64Tab = new UiButton
            {
                Text = "x64",
                Kind = UiButtonKind.Ghost,
                Width = 78,
                Height = 32,
                Font = AppTheme.SmallFont,
                CornerRadius = 7,
                Margin = new Padding(0),
                ClearColor = AppTheme.SurfaceRaised
            };
            _studioTab.Click += (sender, args) => SwitchTo(Workspace.Studio);
            _labTab.Click += (sender, args) => SwitchTo(Workspace.Laboratory);
            _i8086Tab.Click += (sender, args) => SwitchTo(Workspace.I8086);
            _x64Tab.Click += (sender, args) => SwitchTo(Workspace.X64);

            _switchBar = new Panel
            {
                Width = 450,
                Height = 40,
                BackColor = AppTheme.Surface
            };
            _switchBar.Paint += (sender, args) =>
            {
                args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle bounds = new Rectangle(0, 0, _switchBar.Width - 1, _switchBar.Height - 1);
                AppTheme.FillRounded(args.Graphics, bounds, 10, AppTheme.SurfaceRaised);
                AppTheme.DrawRoundedBorder(args.Graphics, bounds, 10, AppTheme.BorderSoft);
            };
            _studioTab.Location = new Point(4, 4);
            _labTab.Location = new Point(132, 4);
            _i8086Tab.Location = new Point(264, 4);
            _x64Tab.Location = new Point(360, 4);
            _switchBar.Controls.Add(_studioTab);
            _switchBar.Controls.Add(_labTab);
            _switchBar.Controls.Add(_i8086Tab);
            _switchBar.Controls.Add(_x64Tab);

            _aboutButton = new UiButton
            {
                Text = "Справка · F1",
                Kind = UiButtonKind.Ghost,
                Width = 104,
                Height = 32,
                Font = AppTheme.SmallFont,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _settingsButton = new UiButton
            {
                Text = "Настройки",
                Kind = UiButtonKind.Ghost,
                Width = 100,
                Height = 32,
                Font = AppTheme.SmallFont,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _settingsButton.Click += (sender, args) => ShowSettings();
            _toolTips.SetToolTip(_settingsButton,
                "Скорость, автосборка, адрес загрузки, тумблеры стенда");

            _aboutButton.Click += (sender, args) => ShowHelp();
            _toolTips.SetToolTip(_aboutButton, "Горячие клавиши, возможности и лицензия");
            _fileButton = new UiButton
            {
                Text = "Файл",
                Kind = UiButtonKind.Ghost,
                Width = 82,
                Height = 32,
                Font = AppTheme.SmallFont,
                Location = new Point(352, 16)
            };
            _fileButton.Click += (sender, args) => ShowFileMenu();
            _toolTips.SetToolTip(_fileButton, "Intel HEX, состояние машины и файлы программ");

            _speedLabel = AppTheme.Label("Скорость", AppTheme.TextDim, AppTheme.SmallFont);
            _speedLabel.AutoSize = true;
            _speedLabel.BackColor = Color.Transparent;

            _speedBox = new ThemedDropDown
            {
                Width = 148,
                Height = 30,
                Font = AppTheme.SmallFont
            };
            _speedBox.SetItems(SpeedLabels);
            _speedBox.SelectIndex(0);
            _speedBox.SelectionChanged += OnSpeedSelected;
            _speedBox.SetToolTip("Скорость выполнения: от оригинала до максимума");

            _header.Controls.Add(mark);
            _header.Controls.Add(_brandLabel);
            _header.Controls.Add(_tagline);
            _header.Controls.Add(_fileButton);
            _header.Controls.Add(_switchBar);
            _header.Controls.Add(_speedLabel);
            _header.Controls.Add(_speedBox);
            _header.Controls.Add(_aboutButton);
            _header.Controls.Add(_settingsButton);
            _header.Resize += (sender, args) => LayoutHeader();

            // ------------------------------------------------------------------ workspaces

            _content = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = AppTheme.Window,
                Margin = new Padding(0)
            };

            _studio = new StudioWorkspace(_host, _files) { Dock = DockStyle.Fill };
            _laboratory = new LaboratoryWorkspace(_host) { Dock = DockStyle.Fill, Visible = false };
            _i8086 = new I8086Workspace(_files) { Dock = DockStyle.Fill, Visible = false };
            _x64 = new X64Workspace(_files) { Dock = DockStyle.Fill, Visible = false };
            _studio.DocumentTitleChanged += UpdateTitle;
            _laboratory.OpenInStudioRequested += OpenLabInStudio;

            _content.Controls.Add(_studio);
            _content.Controls.Add(_laboratory);
            _content.Controls.Add(_i8086);
            _content.Controls.Add(_x64);

            // ------------------------------------------------------------------ status bar

            var status = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0)
            };
            status.Paint += (sender, args) =>
            {
                using (var pen = new Pen(AppTheme.BorderSoft))
                {
                    args.Graphics.DrawLine(pen, 0, 0, status.Width, 0);
                }
            };

            var statusLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 8,
                RowCount = 1,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0),
                Padding = new Padding(14, 0, 14, 0)
            };
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _stateLabel = MakeStatusLabel("● ОСТАНОВЛЕНО", AppTheme.TextMuted);
            _profileLabel = MakeStatusLabel("Режим: Newest", AppTheme.Cyan);
            _cyclesLabel = MakeStatusLabel("тактов: 0", AppTheme.TextMuted);
            _pcLabel = MakeStatusLabel("PC 8000h", AppTheme.Cyan);
            _breakpointLabel = MakeStatusLabel("точек останова: 0", AppTheme.TextMuted);
            _reasonLabel = MakeStatusLabel(string.Empty, AppTheme.TextMuted);
            _reasonLabel.Dock = DockStyle.Fill;
            _reasonLabel.TextAlign = ContentAlignment.MiddleLeft;
            _workspaceLabel = MakeStatusLabel("Студия", AppTheme.TextDim);
            _workspaceLabel.TextAlign = ContentAlignment.MiddleRight;
            _workspaceLabel.Dock = DockStyle.Fill;

            statusLayout.Controls.Add(_stateLabel, 0, 0);

            var separator = new Panel
            {
                Dock = DockStyle.Fill,
                Width = 1,
                BackColor = AppTheme.Border,
                Margin = new Padding(12, 9, 12, 9)
            };
            statusLayout.Controls.Add(separator, 1, 0);
            statusLayout.Controls.Add(_profileLabel, 2, 0);
            statusLayout.Controls.Add(_pcLabel, 3, 0);
            statusLayout.Controls.Add(_cyclesLabel, 4, 0);
            statusLayout.Controls.Add(_breakpointLabel, 5, 0);
            statusLayout.Controls.Add(_reasonLabel, 6, 0);
            statusLayout.Controls.Add(_workspaceLabel, 7, 0);
            status.Controls.Add(statusLayout);

            root.Controls.Add(_header, 0, 0);
            root.Controls.Add(_content, 0, 1);
            root.Controls.Add(status, 0, 2);
            Controls.Add(root);

            _uiTimer = new Timer { Interval = 50 };
            _uiTimer.Tick += (sender, args) => PumpUi();
            _uiTimer.Start();

            _host.Session.PublishSnapshot();
            ApplySettings();
            _studio.InspectorChanged += index => { _settings.InspectorTab = index; _settings.Save(); };
            _host.CpuProfileChanged += profile => { _settings.CpuProfile = profile.ToString(); _settings.Save(); };
            RestoreSession();
            LayoutHeader();
            CheckForUpdateAsync();
            UpdateTitle();
            PumpUi();
        }

        public StudioWorkspace Studio => _studio;
        public LaboratoryWorkspace Laboratory => _laboratory;

        // ================================================================== shell

        private static Label MakeStatusLabel(string text, Color color)
        {
            return new Label
            {
                Text = text,
                ForeColor = color,
                Font = AppTheme.SmallFont,
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0),
                BackColor = Color.Transparent
            };
        }

        /// <summary>
        /// Arranges the header for the current width. The window may be made
        /// half as wide as before (for side-by-side work), so secondary
        /// controls hide progressively and the tab strip shrinks instead of
        /// overlapping the buttons on the right.
        /// </summary>
        private void LayoutHeader()
        {
            if (_header == null || _aboutButton == null || _header.Width <= 0)
                return;

            int width = _header.Width;
            bool showTagline = width >= 1200;
            bool showAbout = width >= 860;
            bool showSpeed = width >= 980;

            _tagline.Visible = showTagline;
            _brandLabel.Visible = width >= 800;
            _aboutButton.Visible = showAbout;
            _speedLabel.Visible = showSpeed;
            _speedBox.Visible = showSpeed;
            _fileButton.Visible = true;

            int right = width - 14;
            if (showAbout)
            {
                _aboutButton.Location = new Point(right - _aboutButton.Width, 16);
                right = _aboutButton.Left - 8;
            }

            bool ultraSettings = width < 800;
            _settingsButton.Text = ultraSettings ? "⚙" : "Настройки";
            int settingsWidth = ultraSettings ? 40 : 100;
            _settingsButton.Width = settingsWidth;
            _settingsButton.Location = new Point(right - settingsWidth, 16);
            right = _settingsButton.Left - 6;

            if (showSpeed)
            {
                _speedBox.Location = new Point(right - _speedBox.Width, 17);
                right = _speedBox.Left - 10;
                _speedLabel.Location = new Point(right - _speedLabel.Width, 24);
                right = _speedLabel.Left - 8;
            }

            int fileWidth = width < 800 ? 68 : 82;
            _fileButton.Width = fileWidth;
            _fileButton.Location = new Point(right - fileWidth, 16);
            right = _fileButton.Left - 8;

            bool ultraCompact = width < 800;
            bool compact = width < 1180;
            int studioWidth = ultraCompact ? 80 : (compact ? 104 : 128);
            int labWidth = ultraCompact ? 92 : (compact ? 112 : 128);
            int i8086Width = ultraCompact ? 60 : (compact ? 76 : 92);
            int x64Width = ultraCompact ? 50 : (compact ? 62 : 78);

            _studioTab.Text = "Студия";
            _labTab.Text = ultraCompact ? "Лаб" : "Лаборатория";
            _i8086Tab.Text = "i8086";
            _x64Tab.Text = "x64";

            _studioTab.Width = studioWidth;
            _labTab.Width = labWidth;
            _i8086Tab.Width = i8086Width;
            _x64Tab.Width = x64Width;

            int x = 4;
            _studioTab.Location = new Point(x, 4);
            x += studioWidth;
            _labTab.Location = new Point(x, 4);
            x += labWidth + 4;
            _i8086Tab.Location = new Point(x, 4);
            x += i8086Width + 4;
            _x64Tab.Location = new Point(x, 4);
            int barWidth = x + x64Width + 8;

            int left = Math.Max(ultraCompact ? 72 : 170, showTagline ? _tagline.Left + _tagline.PreferredWidth + 14 : 0);
            int available = Math.Max(barWidth, right - left);
            _switchBar.Width = barWidth;
            _switchBar.Left = left + Math.Max(0, (available - barWidth) / 2);
            _switchBar.Top = 12;
        }

        /// <summary>
        /// Opens the settings dialog and applies the chosen values.
        /// </summary>
        public void ShowSettings()
        {
            using (var dialog = new SettingsDialog(_settings))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
            }

            ApplySettings();
            _studio.Output.Log("Настройки применены");
        }

        /// <summary>Applies the stored settings to the machine and the studio.</summary>
        private void ApplySettings()
        {
            int speedIndex = Math.Max(0, Math.Min(SpeedValues.Length - 1, _settings.SpeedIndex));
            if (_speedBox.SelectedIndex != speedIndex)
                _speedBox.SelectIndex(speedIndex);
            else
                OnSpeedSelected(speedIndex);

            _host.Session.LogExecution = _settings.TraceEveryInstruction;

            _host.WithMachine(machine =>
            {
                machine.Ppi.Tumbler1 = _settings.Tumbler1;
                machine.Ppi.Tumbler2 = _settings.Tumbler2;
                machine.Ppi.Tumbler3 = _settings.Tumbler3;
            });

            _studio.HostSetFontScale(_settings.EditorFontScale);
        }

        /// <summary>
        /// Checks GitHub for a newer release. The check runs in the background
        /// and never blocks the studio.
        /// </summary>
        private async void CheckForUpdateAsync()
        {
            UpdateInfo info = await UpdateChecker.CheckAsync().ConfigureAwait(true);
            if (info == null || !info.UpdateAvailable)
                return;

            string message = "Доступна новая версия MikroLab " + info.LatestVersion +
                " (установлена " + info.CurrentVersion + ")." +
                Environment.NewLine + Environment.NewLine +
                "Открыть страницу релиза?";

            if (MessageBox.Show(this, message, "Обновление MikroLab",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
                return;

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = info.Url,
                    UseShellExecute = true
                });
            }
            catch
            {
                MessageBox.Show(this, "Не удалось открыть страницу: " + info.Url,
                    "Обновление MikroLab", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void RestoreSession()
        {
            _restoringSession = true;
            try
            {
                if (Enum.TryParse(_settings.CpuProfile, out MikroLab.Core.Cpu.CpuProfile profile) &&
                    profile != _host.CpuProfile)
                {
                    _host.SwitchCpuProfile(profile);
                }

                _studio.HostSelectInspector(Math.Max(0, Math.Min(3, _settings.InspectorTab)));

                Workspace workspace = Enum.TryParse(_settings.LastWorkspace, out Workspace parsed)
                    ? parsed
                    : Workspace.Studio;
                SwitchTo(workspace);
            }
            finally
            {
                _restoringSession = false;
            }
        }

        private void SwitchTo(Workspace workspace)
        {
            _workspace = workspace;
            if (!_restoringSession)
            {
                _settings.LastWorkspace = workspace.ToString();
                _settings.Save();
            }
            bool studio = workspace == Workspace.Studio;
            bool laboratory = workspace == Workspace.Laboratory;
            bool i8086 = workspace == Workspace.I8086;
            bool x64 = workspace == Workspace.X64;

            _studio.Visible = studio;
            _laboratory.Visible = laboratory;
            _i8086.Visible = i8086;
            _x64.Visible = x64;
            if (studio)
            {
                _studio.BringToFront();
            }
            else if (laboratory)
            {
                _laboratory.BringToFront();
            }
            else if (i8086)
            {
                _i8086.BringToFront();
            }
            else
            {
                _x64.BringToFront();
            }

            _studioTab.Active = studio;
            _labTab.Active = laboratory;
            _i8086Tab.Active = i8086;
            _x64Tab.Active = x64;
            _studioTab.Invalidate();
            _labTab.Invalidate();
            _i8086Tab.Invalidate();
            _x64Tab.Invalidate();
            _workspaceLabel.Text = studio ? "Студия"
                : laboratory ? "Лаборатория"
                : i8086 ? "Intel 8086" : "Intel x86-64";
            _tagline.Text = WorkspaceTagline(workspace);

            PumpUi();
            if (studio)
            {
                _studio.Editor.FocusEditor();
            }
        }

        private void OpenLabInStudio(string sampleName)
        {
            SampleLibraryLoad(sampleName);
            // Each lab runs under its catalog profile (lab 3 needs the full
            // 8080 set; labs 1, 2, 4 reproduce the legacy board behaviour).
            // Load first so the machine is stopped before the profile switch.
            LabDefinition lab = LabCatalog.FindBySampleName(sampleName);
            _host.SwitchCpuProfile(lab != null
                ? LabCatalog.ProfileFor(lab)
                : MikroLab.Core.Cpu.CpuProfile.Extended);
            SwitchTo(Workspace.Studio);
            _studio.Output.Log("Открыта лабораторная программа · " + sampleName);
        }

        private void SampleLibraryLoad(string sampleName)
        {
            for (int i = 0; i < SampleLibrary.All.Length; i++)
            {
                if (string.Equals(SampleLibrary.All[i].Name, sampleName, StringComparison.OrdinalIgnoreCase))
                {
                    _studio.HostLoadSample(i);
                    return;
                }
            }
            _studio.HostLoadSample(0);
        }

        private void PumpUi()
        {
            if (IsDisposed || Disposing) return;

            MachineSnapshot snapshot = _host.Snapshot();
            if (snapshot != null)
            {
                _snapshot = snapshot;
            }

            if (_snapshot != null && _workspace != Workspace.I8086 && _workspace != Workspace.X64)
            {
                if (_workspace == Workspace.Studio)
                {
                    _studio.UpdateFromSnapshot(_snapshot);
                }
                else
                {
                    _laboratory.UpdateFromSnapshot(_snapshot);
                }

                UpdateStatus(_snapshot);
            }
        }

        private void UpdateStatus(MachineSnapshot snapshot)
        {
            RunState state = _host.State;
            string label;
            Color color;
            switch (state)
            {
                case RunState.Running:
                    label = "● ВЫПОЛНЯЕТСЯ";
                    color = AppTheme.Green;
                    break;
                case RunState.Paused:
                    label = "● ПАУЗА";
                    color = AppTheme.Amber;
                    break;
                case RunState.Halted:
                    label = "● HLT";
                    color = AppTheme.Red;
                    break;
                default:
                    label = "● ОСТАНОВЛЕНО";
                    color = AppTheme.TextMuted;
                    break;
            }

            if (_stateLabel.Text != label) _stateLabel.Text = label;
            if (_stateLabel.ForeColor != color) _stateLabel.ForeColor = color;

            bool isLegacy = _host.CpuProfile == MikroLab.Core.Cpu.CpuProfile.Legacy;
            string profText = isLegacy ? "Режим: Legacy" : "Режим: Newest";
            Color profColor = isLegacy ? AppTheme.Amber : AppTheme.Cyan;
            if (_profileLabel.Text != profText) _profileLabel.Text = profText;
            if (_profileLabel.ForeColor != profColor) _profileLabel.ForeColor = profColor;

            _pcLabel.Text = "PC " + snapshot.PC.ToString("X4", CultureInfo.InvariantCulture) + "h";
            _cyclesLabel.Text = "тактов: " + snapshot.Cycles.ToString("N0", CultureInfo.InvariantCulture);
            _breakpointLabel.Text = "точек останова: " + _host.ActiveBreakpointCount;

            string reason = state == RunState.Paused || state == RunState.Halted
                ? _host.StopReason
                : string.Empty;
            if (_reasonLabel.Text != reason) _reasonLabel.Text = reason;
            _reasonLabel.ForeColor = state == RunState.Halted ? AppTheme.Red : AppTheme.TextMuted;
        }

        private void UpdateTitle()
        {
            string name = _studio.DocumentName;
            Text = "MikroLab — " + name;
        }

        private void RunToAddress()
        {
            using (var dialog = new AddressDialog("Выполнить до адреса", "Адрес останова (hex):", _host.CurrentPc()))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                if (_workspace == Workspace.Studio)
                {
                    _studio.HostRunTo(dialog.Value);
                }
                else
                {
                    _host.RunTo(dialog.Value);
                }
                PumpUi();
            }
        }

        private void ShowDebugPoints()
        {
            if (_workspace != Workspace.Studio) SwitchTo(Workspace.Studio);
            _studio.HostShowDebugPoints();
            PumpUi();
        }

        private void StepBack()
        {
            if (_workspace == Workspace.Studio) _studio.HostStepBack();
            else _host.StepBack();
            PumpUi();
        }

        private void ShowHelp()
        {
            using (var dialog = new HelpDialog())
            {
                dialog.ShowDialog(this);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_captureTimer != null)
            {
                return base.ProcessCmdKey(ref msg, keyData);
            }

            switch (keyData)
            {
                case Keys.F1:
                    ShowHelp();
                    return true;
                case Keys.F5:
                    if (_workspace == Workspace.Studio) _studio.HostRun();
                    else _host.Run();
                    PumpUi();
                    return true;
                case Keys.F6:
                    _host.Pause();
                    PumpUi();
                    return true;
                case Keys.F7:
                    if (_workspace == Workspace.Studio) _studio.HostAssemble();
                    PumpUi();
                    return true;
                case Keys.F8:
                    if (_workspace == Workspace.Studio) _studio.HostStep();
                    else _host.Step();
                    PumpUi();
                    return true;
                case Keys.F9:
                    if (_workspace == Workspace.Studio)
                    {
                        _studio.HostToggleBreakpoint(_studio.Editor.CaretLine);
                        PumpUi();
                    }
                    return true;
                case Keys.Control | Keys.R:
                    if (_workspace == Workspace.Studio) _studio.HostReset();
                    else _host.Reset();
                    PumpUi();
                    return true;
                case Keys.Control | Keys.N:
                    if (_workspace == Workspace.Studio) _studio.HostNew();
                    return true;
                case Keys.Control | Keys.O:
                    if (_workspace == Workspace.Studio) _studio.HostOpen();
                    return true;
                case Keys.Control | Keys.S:
                    if (_workspace == Workspace.Studio) _studio.HostSave();
                    return true;
                case Keys.Control | Keys.I:
                    ImportHex();
                    return true;
                case Keys.Control | Keys.E:
                    ExportHex();
                    return true;
                case Keys.Control | Keys.Shift | Keys.I:
                    Import580();
                    return true;
                case Keys.Control | Keys.Shift | Keys.E:
                    Export580();
                    return true;
                case Keys.Control | Keys.Alt | Keys.I:
                    ImportBinary();
                    return true;
                case Keys.Control | Keys.Alt | Keys.E:
                    ExportBinary();
                    return true;
                case Keys.Control | Keys.Shift | Keys.P:
                    EditProfile();
                    return true;
                case Keys.Control | Keys.F5:
                    RunToAddress();
                    return true;
                case Keys.Control | Keys.B:
                    ShowDebugPoints();
                    return true;
                case Keys.Control | Keys.F:
                    if (_workspace == Workspace.Studio) _studio.HostFocusMemorySearch();
                    return true;
                case Keys.F3:
                    if (_workspace == Workspace.Studio) _studio.HostSearchNextInMemory();
                    return true;
                case Keys.Control | Keys.F10:
                    StepBack();
                    return true;
                case Keys.Control | Keys.Shift | Keys.S:
                    SaveState();
                    return true;
                case Keys.Control | Keys.Shift | Keys.O:
                    LoadState();
                    return true;
                case Keys.Control | Keys.D1:
                    SwitchTo(Workspace.Studio);
                    return true;
                case Keys.Control | Keys.D2:
                    SwitchTo(Workspace.Laboratory);
                    return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ================================================================== screenshot harness

        /// <summary>
        /// Drives the app through a fixed set of scenes and writes PNG files.
        /// Used by docs/screens generation and by the visual regression check.
        /// A watchdog guarantees the process can never hang in CI.
        /// </summary>
        /// <summary>
        /// Subtitle under the product name: it follows the selected workspace so
        /// the current architecture is always visible.
        /// </summary>
        private static string WorkspaceTagline(Workspace workspace)
        {
            switch (workspace)
            {
                case Workspace.Laboratory:
                    return "Лабораторные работы 1–5 · КР580ВМ80А · Intel 8080";
                case Workspace.I8086:
                    return "Intel 8086 · 16-разрядный реальный режим · DOS-сервисы";
                case Workspace.X64:
                    return "Intel x86-64 · long mode · 64-разрядные регистры";
                default:
                    return "КР580ВМ80А · Intel 8080 · учебный эмулятор";
            }
        }

        /// <summary>Switches to a workspace by name: studio, laboratory, i8086 or x64.</summary>
        public void SelectWorkspace(string name)
        {
            if (string.Equals(name, "i8086", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "8086", StringComparison.OrdinalIgnoreCase))
            {
                SwitchTo(Workspace.I8086);
                return;
            }

            if (string.Equals(name, "x64", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "x86-64", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "amd64", StringComparison.OrdinalIgnoreCase))
            {
                SwitchTo(Workspace.X64);
                return;
            }

            if (string.Equals(name, "lab", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "laboratory", StringComparison.OrdinalIgnoreCase))
            {
                SwitchTo(Workspace.Laboratory);
                return;
            }

            SwitchTo(Workspace.Studio);
        }

        /// <summary>Loads an Intel 8086 source file into the i8086 workspace.</summary>
        public void LoadI8086Program(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;
            SwitchTo(Workspace.I8086);
            _i8086.HostLoadFile(path);
        }

        /// <summary>Runs the program loaded in the i8086 workspace.</summary>
        public void RunI8086Program()
        {
            SwitchTo(Workspace.I8086);
            _i8086.HostRun();
        }

        /// <summary>Loads an Intel x86-64 source file into the x64 workspace.</summary>
        public void LoadX64Program(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;
            SwitchTo(Workspace.X64);
            _x64.HostLoadFile(path);
        }

        /// <summary>Runs the program loaded in the x64 workspace.</summary>
        public void RunX64Program()
        {
            SwitchTo(Workspace.X64);
            _x64.HostRun();
        }

        public void BeginCapture(string directory, int sample, string workspace)
        {
            _captureDirectory = directory;
            _captureSample = sample;
            _captureWorkspace = workspace ?? "studio";
            Directory.CreateDirectory(_captureDirectory);

            _captureWatchdog = new System.Threading.Timer(
                state => Environment.Exit(3),
                null,
                TimeSpan.FromSeconds(45),
                TimeSpan.FromMilliseconds(-1));

            _captureTimer = new Timer { Interval = 260 };
            _captureTimer.Tick += (sender, args) => CaptureStep();
            _captureTimer.Start();
        }

        private void CaptureStep()
        {
            if (_captureTimer != null) _captureTimer.Stop();

            try
            {
                switch (_captureStep)
                {
                    case 0:
                        WindowState = FormWindowState.Normal;
                        StartPosition = FormStartPosition.Manual;
                        Bounds = new Rectangle(40, 40, 1440, 900);
                        TopMost = true;
                        Activate();
                        if (_captureWorkspace == "lab" || _captureWorkspace == "laboratory")
                        {
                            SwitchTo(Workspace.Laboratory);
                        }
                        else if (_captureWorkspace == "i8086" || _captureWorkspace == "8086")
                        {
                            SwitchTo(Workspace.I8086);
                        }
                        else
                        {
                            SwitchTo(Workspace.Studio);
                            _studio.HostLoadSample(_captureSample);
                        }
                        break;

                    case 1:
                        CaptureScene("01-studio-editor.png");
                        break;

                    case 2:
                        _studio.HostSelectInspector(1);
                        break;

                    case 3:
                        CaptureScene("02-studio-memory.png");
                        break;

                    case 4:
                        _studio.HostSelectInspector(2);
                        break;

                    case 5:
                        CaptureScene("03-studio-devices.png");
                        break;

                    case 6:
                        _studio.HostSelectInspector(0);
                        _studio.HostLoadSample(4);
                        _studio.HostRun();
                        break;

                    case 7:
                        CaptureScene("04-studio-display.png");
                        break;

                    case 8:
                        _studio.HostLoadSample(1);
                        _studio.HostRun();
                        SwitchTo(Workspace.Laboratory);
                        _laboratory.SelectLab(1);
                        break;

                    case 9:
                        CaptureScene("05-laboratory.png");
                        break;

                    case 10:
                        _studio.HostLoadSample(2);
                        _host.WithMachine(machine =>
                        {
                            machine.Ppi.Tumbler1 = true;
                            machine.Ppi.Tumbler3 = true;
                        });
                        _studio.HostRun();
                        _laboratory.SelectLab(4);
                        break;

                    case 11:
                        CaptureScene("06-laboratory-switches.png");
                        break;

                    case 12:
                        _studio.HostLoadSample(9);
                        _laboratory.SelectLab(5);
                        _host.WithMachine(machine =>
                        {
                            machine.Analog.SetChannel(2, 6.4);
                            machine.Analog.SelectedMuxChannel = 2;
                        });
                        _studio.HostRun();
                        break;

                    case 13:
                        break;

                    case 14:
                        CaptureScene("07-laboratory-analog.png");
                        break;

                    case 15:
                        _host.Pause();
                        _captureTimer.Stop();
                        _captureWatchdog.Dispose();
                        _uiTimer.Stop();
                        _host.Dispose();
                        Close();
                        Environment.Exit(0);
                        break;
                }
            }
            catch (Exception exception)
            {
                try
                {
                    File.WriteAllText(
                        Path.Combine(_captureDirectory ?? ".", "capture-error.txt"),
                        exception.ToString());
                }
                catch
                {
                    // Ignore logging failures, exit status is enough.
                }
                Environment.Exit(4);
            }

            _captureStep++;
            if (_captureTimer != null)
            {
                _captureTimer.Start();
            }
        }

        private void CaptureScene(string fileName)
        {
            _uiTimer.Stop();
            PumpUi();
            Invalidate(true);
            Update();
            Application.DoEvents();
            System.Threading.Thread.Sleep(90);

            _screenshots.Capture(Path.Combine(_captureDirectory, fileName));

            _uiTimer.Start();
        }

        // ================================================================== disposal

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.EnableDarkTitleBar(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _uiTimer?.Stop();
                _uiTimer?.Dispose();
                _captureTimer?.Stop();
                _captureTimer?.Dispose();
                _captureWatchdog?.Dispose();
                _toolTips?.Dispose();
                _fileMenu?.Dispose();
                _host?.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class BrandMark : Control
        {
            public BrandMark()
            {
                SetStyle(
                    ControlStyles.UserPaint |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw |
                    ControlStyles.SupportsTransparentBackColor,
                    true);
                BackColor = Color.Transparent;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics graphics = e.Graphics;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;

                Rectangle bounds = new Rectangle(0, 0, Width - 1, Height - 1);
                AppTheme.FillRounded(graphics, bounds, 10, AppTheme.AccentSoft);
                AppTheme.DrawRoundedBorder(graphics, bounds, 10, AppTheme.Mix(AppTheme.Accent, AppTheme.Surface, 0.45));

                Rectangle chip = new Rectangle(11, 12, 20, 18);
                using (var body = new SolidBrush(AppTheme.Accent))
                using (var pen = new Pen(AppTheme.Text, 1.2f))
                {
                    graphics.FillRectangle(body, chip);
                    graphics.DrawRectangle(pen, chip);
                }

                using (var pen = new Pen(AppTheme.Accent))
                {
                    for (int i = 0; i < 3; i++)
                    {
                        int y = 15 + i * 6;
                        graphics.DrawLine(pen, 7, y, 11, y);
                        graphics.DrawLine(pen, 31, y, 35, y);
                    }
                }

                using (var dot = new SolidBrush(AppTheme.Text))
                {
                    graphics.FillEllipse(dot, chip.X + 7, chip.Y + 7, 5, 5);
                }
            }
        }
    }
}

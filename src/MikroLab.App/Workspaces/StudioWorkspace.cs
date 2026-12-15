using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using MikroLab.App.Controls;
using MikroLab.Core.Assembler;
using MikroLab.Core.Debugging;
using MikroLab.Core.Machine;

namespace MikroLab.App.Workspaces
{
    internal sealed class StudioWorkspace : UserControl
    {
        private readonly MachineHost _host;
        private readonly IFileDialogService _files;
        private readonly CodeEditor _editor;
        private readonly OutputPanel _output;
        private readonly RegisterPanel _registers;
        private readonly MemoryPanel _memory;
        private readonly DevicesPanel _devices;
        private readonly StackPanel _stack;
        private readonly ExecutionLogPanel _logPanel;
        private readonly Panel _inspectorContent;
        private readonly UiButton[] _inspectorTabs;
        private readonly TableLayoutPanel _rootLayout;
        private readonly Control _inspectorCard;
        private readonly Control _memoryCard;
        private readonly Label _sampleLabel;
        private readonly Label _profileLabel;
        private readonly Control _rightFlow;
        private int _responsiveWidth = -1;
        private int _currentInspector;

        public int CurrentInspectorIndex => _currentInspector;

        public event Action<int> InspectorChanged;
        private TableLayoutPanel _leftLayout;
        private bool _inspectorCustomWidth;
        private bool _memoryCustomWidth;
        private bool _inspectorCollapsed;
        private bool _memoryCollapsed;
        private bool _outputCollapsed;
        private float _savedInspectorWidth = 320f;
        private float _savedMemoryWidth = 480f;
        private float _savedOutputHeight = 166f;
        private readonly MikroLabSettings.StudioLayoutSettings _layout = MikroLabSettings.LoadLayout();
        private readonly Label _fileLabel;
        private readonly Label _dirtyLabel;
        private readonly Label _cursorLabel;
        private readonly Label _breakLabel;
        private readonly ThemedDropDown _sampleBox;
        private readonly ThemedDropDown _profileBox;
        private readonly UiButton _btnRun;
        private readonly UiButton _btnPause;
        private readonly UiButton _btnStep;
        private readonly UiButton _btnReset;
        private readonly UiButton _btnAssemble;
        private readonly UiButton _btnStepBack;

        private string _filePath;
        private bool _dirty;
        private bool _suppressDirty;
        private bool _loadingSample;
        private bool _programLoaded;
        private int _currentSampleIndex = -1;
        private string _lastAssembledText = string.Empty;

        public event Action DocumentTitleChanged;

        public StudioWorkspace(MachineHost host, IFileDialogService files)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _files = files ?? throw new ArgumentNullException(nameof(files));
            BackColor = AppTheme.Window;

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 5,
                RowCount = 2,
                BackColor = AppTheme.Window,
                Padding = new Padding(12, 10, 12, 10),
                Margin = new Padding(0)
            };
            _rootLayout = root;
            EnableDoubleBuffering(root);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 6));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 6));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 510));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var left = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                BackColor = AppTheme.Window,
                Margin = new Padding(0, 0, 12, 0),
                Padding = new Padding(0)
            };
            _leftLayout = left;
            EnableDoubleBuffering(left);
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 6));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 166));

            _btnRun = MakeAction("Пуск", UiButtonKind.Primary, 72, () => RunProgram());
            _btnPause = MakeAction("Пауза", UiButtonKind.Secondary, 68, () => PauseProgram());
            _btnStep = MakeAction("Шаг", UiButtonKind.Secondary, 62, () => StepProgram());
            _btnReset = MakeAction("Сброс", UiButtonKind.Secondary, 74, () => ResetProgram());
            _btnAssemble = MakeAction("Собрать", UiButtonKind.Secondary, 76, () => AssembleProgram());
            _btnStepBack = MakeAction("Шаг назад", UiButtonKind.Secondary, 88, () => StepBackProgram());

            var actionBar = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(8, 8, 8, 8), Margin = new Padding(0) };
            var actionLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0)
            };
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actionLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            actionLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));

            var leftFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoScroll = false,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            leftFlow.Controls.Add(_btnAssemble);
            leftFlow.Controls.Add(_btnRun);
            leftFlow.Controls.Add(_btnPause);
            leftFlow.Controls.Add(_btnStep);
            leftFlow.Controls.Add(_btnStepBack);
            leftFlow.Controls.Add(_btnReset);
            // Sample/profile selectors live in the second action row so the
            // run buttons never collide with them on narrow windows.
            var rightFlow2 = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            _sampleLabel = AppTheme.Label("Пример", AppTheme.TextDim, AppTheme.SmallFont);
            _sampleLabel.Margin = new Padding(4, 10, 6, 0);
            rightFlow2.Controls.Add(_sampleLabel);

            _sampleBox = new ThemedDropDown
            {
                Width = 180,
                Height = 30,
                Font = AppTheme.SmallFont,
                Margin = new Padding(0, 3, 0, 0),
                Placeholder = "Свой код"
            };
            foreach (SampleProgram sample in SampleLibrary.All)
            {
                _sampleBox.AddItem(sample.Name);
            }
            _sampleBox.SelectionChanged += OnSampleSelected;
            rightFlow2.Controls.Add(_sampleBox);

            _profileLabel = AppTheme.Label("Режим", AppTheme.TextDim, AppTheme.SmallFont);
            _profileLabel.Margin = new Padding(4, 10, 6, 0);
            rightFlow2.Controls.Add(_profileLabel);

            _profileBox = new ThemedDropDown
            {
                Width = 136,
                Height = 30,
                Font = AppTheme.SmallFont,
                Margin = new Padding(0, 3, 0, 0)
            };
            _profileBox.AddItem("Legacy (Лаб. 1, 2, 4)");
            _profileBox.AddItem("Newest (Лаб. 1–7)");
            _profileBox.SelectIndex(_host.CpuProfile == MikroLab.Core.Cpu.CpuProfile.Legacy ? 0 : 1);
            _profileBox.SelectionChanged += OnProfileSelected;
            rightFlow2.Controls.Add(_profileBox);

            _rightFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            _rightFlow.Controls.Add(MakeSmallButton("Новый", () => NewDocument()));
            _rightFlow.Controls.Add(MakeSmallButton("Открыть", () => OpenDocument()));
            _rightFlow.Controls.Add(MakeSmallButton("Сохранить", () => SaveDocument()));

            var debugFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoScroll = false,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            debugFlow.Controls.Add(MakeSmallButton("В точку…", () => RunToAddress()));
            debugFlow.Controls.Add(MakeSmallButton("Точки…", () => ShowDebugPoints()));
            debugFlow.Controls.Add(MakeSmallButton("Журнал", () => SelectInspector(3)));
            debugFlow.Controls.Add(MakeSmallButton("Очистить", () => { _host.ClearExecutionLog(); if (_logPanel != null) _logPanel.RefreshLog(_host.ExecutionLog, true); }));

            actionLayout.Controls.Add(leftFlow, 0, 0);
            actionLayout.Controls.Add(_rightFlow, 1, 0);
            actionLayout.Controls.Add(debugFlow, 0, 1);
            actionLayout.Controls.Add(rightFlow2, 1, 1);
            actionBar.Controls.Add(actionLayout);

            var editorHeader = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 0) };
            var editorHeaderLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0)
            };
            editorHeaderLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            editorHeaderLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            editorHeaderLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _fileLabel = AppTheme.Label("main.asm", AppTheme.Text, AppTheme.SmallBoldFont);
            _fileLabel.AutoSize = true;
            _fileLabel.TextAlign = ContentAlignment.MiddleLeft;
            _fileLabel.Location = new Point(0, 8);

            _dirtyLabel = AppTheme.Label("● не сохранено", AppTheme.Amber, AppTheme.SmallFont);
            _dirtyLabel.AutoSize = true;
            _dirtyLabel.Visible = false;
            _dirtyLabel.Location = new Point(0, 9);

            _cursorLabel = AppTheme.Label("Строка 1, кол. 1", AppTheme.TextDim, AppTheme.MonoSmall);
            _cursorLabel.AutoSize = true;
            _cursorLabel.Margin = new Padding(0, 7, 0, 0);

            var fileFlow = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = AppTheme.Surface,
                Padding = new Padding(0),
                Margin = new Padding(0)
            };
            fileFlow.Controls.Add(_fileLabel);
            fileFlow.Controls.Add(_dirtyLabel);

            editorHeaderLayout.Controls.Add(fileFlow, 0, 0);
            editorHeaderLayout.Controls.Add(_cursorLabel, 1, 0);
            editorHeader.Controls.Add(editorHeaderLayout);

            var editorCard = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(0) };
            _editor = new CodeEditor { Dock = DockStyle.Fill };
            _editor.CodeChanged += OnCodeChanged;
            _editor.CaretMoved += UpdateCursorLabel;
            _editor.BreakpointToggled += ToggleBreakpoint;
            editorCard.Controls.Add(_editor);

            var outputCard = new CardPanel { Dock = DockStyle.Fill };
            _output = new OutputPanel { Dock = DockStyle.Fill };
            _output.ErrorActivated += line =>
            {
                _editor.GoToLine(line);
                _editor.FocusEditor();
            };
            outputCard.Controls.Add(_output);

            left.Controls.Add(editorHeader, 0, 0);
            left.Controls.Add(editorCard, 0, 1);
            left.Controls.Add(MakeRowSplitter(), 0, 2);
            left.Controls.Add(outputCard, 0, 3);

            // ---------------------------------------------------------- memory panel (always visible, on the right)

            var memoryCard = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0) };
            _memoryCard = memoryCard;
            var memoryLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            memoryLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            memoryLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var memoryHeader = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = AppTheme.SurfaceRaised,
                Padding = new Padding(12, 0, 12, 0)
            };
            Label memoryTitle = AppTheme.Label("ЯЧЕЙКИ ПАМЯТИ (ОЗУ 64 КБ)", AppTheme.Text, AppTheme.SmallBoldFont);
            memoryTitle.Location = new Point(12, 10);
            memoryTitle.AutoSize = true;
            memoryHeader.Controls.Add(memoryTitle);

            _memory = new MemoryPanel { Dock = DockStyle.Fill };
            _memory.ByteWriteRequested += OnMemoryWrite;
            _memory.ClearMemoryRequested += () => _host.ClearMemory();

            memoryLayout.Controls.Add(memoryHeader, 0, 0);
            memoryLayout.Controls.Add(_memory, 0, 1);
            memoryCard.Controls.Add(memoryLayout);

            // ---------------------------------------------------------- inspector (on the left)

            var inspector = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 12, 0) };
            _inspectorCard = inspector;
            var inspectorLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = AppTheme.Surface,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            inspectorLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            inspectorLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            inspectorLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var tabBar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 4,
                RowCount = 1,
                BackColor = AppTheme.SurfaceRaised,
                Margin = new Padding(0),
                Padding = new Padding(3)
            };
            for (int i = 0; i < 4; i++) tabBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            tabBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _inspectorTabs = new UiButton[4];
            string[] labels = { "Регистры", "Устройства", "Стек", "Журнал" };
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                var tab = new UiButton
                {
                    Text = labels[i],
                    Kind = UiButtonKind.Ghost,
                    Dock = DockStyle.Fill,
                    Height = 32,
                    Font = AppTheme.SmallFont,
                    Margin = new Padding(2, 0, 2, 0),
                    CornerRadius = 6
                };
                tab.Click += (sender, args) => SelectInspector(index);
                _inspectorTabs[i] = tab;
                tabBar.Controls.Add(tab, i, 0);
            }

            var inspectorHeader = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = AppTheme.Surface,
                Padding = new Padding(12, 0, 12, 0)
            };
            Label inspectorTitle = AppTheme.Label("ИНСПЕКТОР", AppTheme.TextDim, AppTheme.SmallBoldFont);
            inspectorTitle.Location = new Point(12, 9);
            _breakLabel = AppTheme.Label("Точки останова: 0", AppTheme.TextDim, AppTheme.SmallFont);
            _breakLabel.AutoSize = false;
            _breakLabel.TextAlign = ContentAlignment.MiddleRight;
            _breakLabel.Dock = DockStyle.Right;
            _breakLabel.Width = 140;
            inspectorHeader.Controls.Add(inspectorTitle);
            inspectorHeader.Controls.Add(_breakLabel);

            _inspectorContent = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.Surface };
            _registers = new RegisterPanel { Dock = DockStyle.Fill };
            _registers.RegisterEdited += OnRegisterEdited;
            _registers.FlagToggled += OnFlagToggled;
            _devices = new DevicesPanel { Dock = DockStyle.Fill };
            _devices.AttachKeyboard(_host.Keyboard);
            _devices.TumblerChanged += OnTumblerChanged;
            _devices.AnalogChanged += OnAnalogChanged;
            _devices.KeyChanged += OnKeyChanged;
            _stack = new StackPanel { Dock = DockStyle.Fill };
            _logPanel = new ExecutionLogPanel { Dock = DockStyle.Fill };
            _logPanel.ClearRequested += () => { _host.ClearExecutionLog(); _logPanel.RefreshLog(_host.ExecutionLog, true); };
            _logPanel.ExportRequested += format =>
            {
                string path = _files.SaveFile(new FileDialogRequest
                {
                    Title = "Экспорт журнала",
                    Filter = format == ExecutionLogFormat.Csv
                        ? "CSV (*.csv)|*.csv|Все файлы (*.*)|*.*"
                        : "Markdown (*.md)|*.md|Все файлы (*.*)|*.*",
                    DefaultFileName = format == ExecutionLogFormat.Csv
                        ? "execution-log.csv"
                        : "execution-log.md"
                });
                if (path == null) return;
                try
                {
                    _host.ExportExecutionLog(path, format);
                }
                catch (Exception ex)
                {
                    _output.Log("Не удалось экспортировать журнал: " + ex.Message, LogLevel.Error);
                }
            };

            _inspectorContent.Controls.Add(_registers);
            _inspectorContent.Controls.Add(_devices);
            _inspectorContent.Controls.Add(_stack);
            _inspectorContent.Controls.Add(_logPanel);

            inspectorLayout.Controls.Add(tabBar, 0, 0);
            inspectorLayout.Controls.Add(inspectorHeader, 0, 1);
            inspectorLayout.Controls.Add(_inspectorContent, 0, 2);
            inspector.Controls.Add(inspectorLayout);

            root.Controls.Add(actionBar, 0, 0);
            root.SetColumnSpan(actionBar, 5);
            root.Controls.Add(inspector, 0, 1);
            root.Controls.Add(MakeColumnSplitter(
                () => (int)_rootLayout.ColumnStyles[0].Width,
                width => { _rootLayout.ColumnStyles[0].Width = width; _inspectorCustomWidth = true; _savedInspectorWidth = width; },
                240, 640, ToggleInspectorCollapsed, invert: false), 1, 1);
            root.Controls.Add(left, 2, 1);
            root.Controls.Add(MakeColumnSplitter(
                () => (int)_rootLayout.ColumnStyles[4].Width,
                width => { _rootLayout.ColumnStyles[4].Width = width; _memoryCustomWidth = true; _savedMemoryWidth = width; },
                470, 820, ToggleMemoryCollapsed, invert: true), 3, 1);
            root.Controls.Add(memoryCard, 4, 1);
            Controls.Add(root);

            Resize += (sender, args) => ApplyResponsiveLayout();

            _host.Output += SafeLog;
            _host.CpuProfileChanged += profile =>
            {
                int idx = profile == MikroLab.Core.Cpu.CpuProfile.Legacy ? 0 : 1;
                if (_profileBox.SelectedIndex != idx)
                {
                    _profileBox.SelectIndex(idx);
                }
            };
            SelectInspector(0);
            LoadSample(0, false);
            UpdateButtons();
            ApplyResponsiveLayout();
            ApplyLayout();
        }

        private void ApplyLayout()
        {
            if (_layout.InspectorWidth > 0)
            {
                int width = Math.Max(240, Math.Min(640, _layout.InspectorWidth));
                _rootLayout.ColumnStyles[0].Width = width;
                _savedInspectorWidth = width;
                _inspectorCustomWidth = true;
            }

            if (_layout.MemoryWidth > 0)
            {
                int width = Math.Max(300, Math.Min(820, _layout.MemoryWidth));
                _rootLayout.ColumnStyles[4].Width = width;
                _savedMemoryWidth = width;
                _memoryCustomWidth = true;
            }

            if (_layout.OutputHeight > 0)
            {
                int height = Math.Max(70, Math.Min(600, _layout.OutputHeight));
                _leftLayout.RowStyles[3].Height = height;
                _savedOutputHeight = height;
            }

            if (_layout.InspectorCollapsed) ToggleInspectorCollapsed();
            if (_layout.MemoryCollapsed) ToggleMemoryCollapsed();
        }

        private void SaveLayoutState()
        {
            MikroLabSettings.StudioLayoutSettings layout = MikroLabSettings.LoadLayout();
            layout.InspectorWidth = (int)(_inspectorCollapsed
                ? _savedInspectorWidth : _rootLayout.ColumnStyles[0].Width);
            layout.MemoryWidth = (int)(_memoryCollapsed
                ? _savedMemoryWidth : _rootLayout.ColumnStyles[4].Width);
            layout.OutputHeight = (int)(_outputCollapsed
                ? _savedOutputHeight : _leftLayout.RowStyles[3].Height);
            layout.InspectorCollapsed = _inspectorCollapsed;
            layout.MemoryCollapsed = _memoryCollapsed;
            MikroLabSettings.SaveLayout(layout);
        }

        /// <summary>
        /// Keeps the studio usable when the window is narrowed for two-window
        /// work: adjusts inspector and memory panel widths dynamically so that
        /// memory (with auto 16/8/4 hex columns) and inspector stay visible
        /// without crushing the code editor.
        /// </summary>
        private void ApplyResponsiveLayout()
        {
            if (_rootLayout == null || _memoryCard == null || _inspectorCard == null)
                return;

            int width = Width;
            if (width <= 0 || width == _responsiveWidth)
                return;
            _responsiveWidth = width;

            bool showMemory = width >= 660 && !_memoryCollapsed;
            _memoryCard.Visible = showMemory;

            // Once the user drags a splitter, their width wins over the presets.
            if (!_inspectorCustomWidth && !_inspectorCollapsed)
            {
                _rootLayout.ColumnStyles[0].Width = width >= 1200 ? 320 : width >= 900 ? 270 : 240;
            }
            if (!_memoryCustomWidth && !_memoryCollapsed)
            {
                _rootLayout.ColumnStyles[4].Width =
                    width >= 1200 ? 480 : width >= 900 ? 300 : width >= 660 ? 210 : 0;
            }

            _inspectorCard.Visible = !_inspectorCollapsed;

            bool showSample = width >= 1500;
            if (_rightFlow != null) _rightFlow.Visible = width >= 1500;
            _sampleLabel.Visible = showSample;
            _sampleBox.Visible = showSample;
            _profileLabel.Visible = showSample;
            _profileBox.Visible = showSample;
        }

        // ---------------------------------------------------------- panel splitters
        // Drag a 6px seam to resize neighbouring panels; double-click it to
        // collapse/expand the panel. Splitter widths chosen by the user are
        // respected by ApplyResponsiveLayout via the *_CustomWidth flags.

        private Panel MakeColumnSplitter(Func<int> getWidth, Action<int> setWidth, int min, int max, Action toggleCollapsed, bool invert)
        {
            var splitter = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = AppTheme.BorderSoft,
                Cursor = Cursors.SizeWE,
                Margin = new Padding(0)
            };

            int startX = 0;
            int startSize = 0;
            bool dragging = false;

            splitter.MouseDown += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left) return;
                dragging = true;
                startX = MousePosition.X;
                startSize = getWidth();
                splitter.Capture = true;
            };
            splitter.MouseMove += (sender, args) =>
            {
                if (!dragging) return;
                int delta = MousePosition.X - startX;
                int width = invert ? startSize - delta : startSize + delta;
                width = Math.Max(min, Math.Min(max, width));
                // TableLayoutPanel does not erase transparent-label trails on
                // its own while widths change mid-drag; force a clean repaint.
                _rootLayout.SuspendLayout();
                setWidth(width);
                _rootLayout.ResumeLayout(false);
                _rootLayout.Invalidate(true);
            };
            splitter.MouseUp += (sender, args) =>
            {
                dragging = false;
                SaveLayoutState();
                _rootLayout.Refresh();
            };
            splitter.MouseDoubleClick += (sender, args) => { toggleCollapsed(); SaveLayoutState(); _rootLayout.Refresh(); };
            splitter.Paint += (sender, args) =>
            {
                int cx = splitter.Width / 2;
                int cy = splitter.Height / 2;
                using (var brush = new SolidBrush(AppTheme.TextDim))
                {
                    for (int i = -1; i <= 1; i++)
                    {
                        args.Graphics.FillRectangle(brush, cx - 1, cy + i * 6 - 1, 2, 2);
                    }
                }
            };
            return splitter;
        }

        private Panel MakeRowSplitter()
        {
            var splitter = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = AppTheme.BorderSoft,
                Cursor = Cursors.SizeNS,
                Margin = new Padding(0)
            };

            int startY = 0;
            int startHeight = 0;
            bool dragging = false;

            splitter.MouseDown += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left) return;
                dragging = true;
                startY = MousePosition.Y;
                startHeight = (int)_leftLayout.RowStyles[3].Height;
                splitter.Capture = true;
            };
            splitter.MouseMove += (sender, args) =>
            {
                if (!dragging) return;
                int delta = MousePosition.Y - startY;
                int max = Math.Max(120, _leftLayout.Height - 160);
                int height = Math.Max(70, Math.Min(max, startHeight - delta));
                _leftLayout.SuspendLayout();
                _leftLayout.RowStyles[3].Height = height;
                _leftLayout.ResumeLayout(false);
                _leftLayout.Invalidate(true);
                _savedOutputHeight = height;
            };
            splitter.MouseUp += (sender, args) =>
            {
                dragging = false;
                SaveLayoutState();
                _leftLayout.Refresh();
            };
            splitter.MouseDoubleClick += (sender, args) => { ToggleOutputCollapsed(); SaveLayoutState(); _leftLayout.Refresh(); };
            splitter.Paint += (sender, args) =>
            {
                int cx = splitter.Width / 2;
                int cy = splitter.Height / 2;
                using (var brush = new SolidBrush(AppTheme.TextDim))
                {
                    for (int i = -1; i <= 1; i++)
                    {
                        args.Graphics.FillRectangle(brush, cx + i * 6 - 1, cy - 1, 2, 2);
                    }
                }
            };
            return splitter;
        }

        private static void EnableDoubleBuffering(Control control)
        {
            PropertyInfo property = typeof(Control).GetProperty(
                "DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);
            property?.SetValue(control, true);
        }

        private void ToggleInspectorCollapsed()
        {
            if (_inspectorCollapsed)
            {
                _rootLayout.ColumnStyles[0].Width = _savedInspectorWidth;
                _inspectorCard.Visible = true;
                _inspectorCollapsed = false;
            }
            else
            {
                float current = _rootLayout.ColumnStyles[0].Width;
                if (current > 0) _savedInspectorWidth = current;
                _rootLayout.ColumnStyles[0].Width = 0;
                _inspectorCard.Visible = false;
                _inspectorCollapsed = true;
                _inspectorCustomWidth = true;
            }
        }

        private void ToggleMemoryCollapsed()
        {
            if (_memoryCollapsed)
            {
                _rootLayout.ColumnStyles[4].Width = _savedMemoryWidth;
                if (Width >= 660) _memoryCard.Visible = true;
                _memoryCollapsed = false;
            }
            else
            {
                float current = _rootLayout.ColumnStyles[4].Width;
                if (current > 0) _savedMemoryWidth = current;
                _rootLayout.ColumnStyles[4].Width = 0;
                _memoryCard.Visible = false;
                _memoryCollapsed = true;
                _memoryCustomWidth = true;
            }
        }

        private void ToggleOutputCollapsed()
        {
            if (_outputCollapsed)
            {
                _leftLayout.RowStyles[3].Height = _savedOutputHeight;
                _outputCollapsed = false;
            }
            else
            {
                float current = _leftLayout.RowStyles[3].Height;
                if (current > 0) _savedOutputHeight = current;
                _leftLayout.RowStyles[3].Height = 0;
                _outputCollapsed = true;
            }
        }

        public CodeEditor Editor => _editor;
        public OutputPanel Output => _output;
        public string DocumentName => _filePath != null ? Path.GetFileName(_filePath)
            : (_sampleBox.SelectedItem ?? "main.asm");

        private static UiButton MakeAction(string text, UiButtonKind kind, int width, Action action)
        {
            var button = new UiButton
            {
                Text = text,
                Kind = kind,
                Width = width,
                Height = 34,
                Margin = new Padding(0, 0, 6, 0),
                Font = AppTheme.SmallFont
            };
            button.Click += (sender, args) => action();
            return button;
        }

        private static UiButton MakeSmallButton(string text, Action action)
        {
            var button = new UiButton
            {
                Text = text,
                Kind = UiButtonKind.Ghost,
                Width = 70,
                Height = 30,
                Margin = new Padding(0, 4, 2, 0),
                Font = AppTheme.SmallFont
            };
            button.Click += (sender, args) => action();
            return button;
        }

        private static Control MakeSeparator()
        {
            return new Panel
            {
                Width = 1,
                Height = 22,
                BackColor = AppTheme.Border,
                Margin = new Padding(8, 6, 8, 0)
            };
        }

        // ------------------------------------------------------------------ actions

        private void AssembleProgram()
        {
            AssembleResult result = _host.Assemble(_editor.Code);
            _output.SetErrors(result.Errors);
            _editor.SetErrorLine(result.Errors.Count > 0 ? result.Errors[0].LineNumber : (int?)null);

            if (!result.Success)
            {
                _programLoaded = false;
                if (result.Errors.Count > 0)
                {
                    _editor.GoToLine(result.Errors[0].LineNumber);
                    _output.Log("Первая ошибка: строка " + result.Errors[0].LineNumber + " · " + result.Errors[0].Message, LogLevel.Error);
                }
                UpdateButtons();
                return;
            }

            _programLoaded = true;
            _lastAssembledText = _editor.Code;
            _editor.SetBreakpointLines(_host.BreakpointLines);
            UpdateBreakpointLabel();
            UpdateExecutionLine(_host.CurrentPc());
            UpdateButtons();
        }

        private void RunProgram()
        {
            if (!_programLoaded || _lastAssembledText != _editor.Code)
            {
                AssembleProgram();
                if (!_programLoaded || _lastAssembledText != _editor.Code)
                {
                    return;
                }
            }

            if (_host.Run())
            {
                _output.Log("Пуск · PC=" + _host.CurrentPc().ToString("X4") + "h");
                UpdateButtons();
            }
        }

        private void PauseProgram()
        {
            if (_host.State != RunState.Running) return;
            _host.Pause();
            _output.Log("Пауза · PC=" + _host.CurrentPc().ToString("X4") + "h");
            UpdateButtons();
        }

        private void StepProgram()
        {
            _host.Step();
            UpdateExecutionLine(_host.CurrentPc());
            UpdateButtons();
        }

        private void StepBackProgram()
        {
            _host.StepBack();
            UpdateExecutionLine(_host.CurrentPc());
            _logPanel.RefreshLog(_host.ExecutionLog, true);
            UpdateButtons();
        }

        private void RunToAddress()
        {
            using (var dialog = new AddressDialog("Выполнить до адреса", "Адрес останова (hex):", _host.CurrentPc()))
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
                _host.RunTo(dialog.Value);
            }
        }

        private void ShowDebugPoints()
        {
            using (var dialog = new DebugPointsDialog(_host))
            {
                dialog.ShowDialog(FindForm());
                _logPanel.RefreshLog(_host.ExecutionLog, true);
                UpdateButtons();
            }
        }

        private void ResetProgram()
        {
            _host.Reset();
            _output.Log("Сброс · PC=" + _host.EntryPoint.ToString("X4") + "h");
            UpdateExecutionLine(_host.EntryPoint);
            UpdateButtons();
        }

        private void ToggleBreakpoint(int line)
        {
            bool added = _host.ToggleBreakpointLine(line);
            _editor.SetBreakpointLines(_host.BreakpointLines);
            UpdateBreakpointLabel();
            if (added)
            {
                _output.Log("Точка останова · строка " + line);
            }
            else
            {
                _output.Log("Точка останова снята · строка " + line);
            }
        }

        private void OnMemoryWrite(ushort address, byte value)
        {
            if (_host.State == RunState.Running)
            {
                _output.Log("Остановите выполнение, чтобы редактировать память.", LogLevel.Warning);
                return;
            }

            _host.WithMachine(machine => machine.Memory.WriteByte(address, value));
            _output.Log("Память · " + address.ToString("X4") + "h ← " + value.ToString("X2") + "h");
        }

        private void OnRegisterEdited(string name, ushort value)
        {
            if (!_host.SetRegister(name, value)) return;

            UpdateExecutionLine(_host.CurrentPc());
            _registers.UpdateSnapshot(_host.Snapshot());
            UpdateButtons();
        }

        private void OnFlagToggled(string name)
        {
            _host.ToggleFlag(name);
            _registers.UpdateSnapshot(_host.Snapshot());
            UpdateButtons();
        }

        private void OnTumblerChanged(int index, bool value)
        {
            _host.WithMachine(machine =>
            {
                if (index == 0) machine.Ppi.Tumbler1 = value;
                else if (index == 1) machine.Ppi.Tumbler2 = value;
                else if (index == 2) machine.Ppi.Tumbler3 = value;
            });
        }

        private void OnAnalogChanged(int channel, double value)
        {
            _host.WithMachine(machine => machine.Analog.SetChannel(channel, value));
        }

        private void OnKeyChanged(int row, int column, bool pressed)
        {
            _host.SetKeyState(row, column, pressed);
        }

        // ------------------------------------------------------------------ files

        private void NewDocument()
        {
            if (!ConfirmDiscard()) return;

            _filePath = null;
            _suppressDirty = true;
            _editor.Code = SamplePrograms.NewTemplateFor(_host.Origin);
            _suppressDirty = false;
            _loadingSample = true;
            _currentSampleIndex = -1;
            _sampleBox.SelectIndex(-1);
            _loadingSample = false;
            _dirty = false;
            _programLoaded = false;
            _output.Log("Новый проект");
            UpdateDocumentHeader();
            AssembleProgram();
        }

        private void OpenDocument()
        {
            if (!ConfirmDiscard()) return;

            string path = _files.OpenFile(new FileDialogRequest
            {
                Title = "Открыть программу",
                Filter = "Ассемблер 8080 (*.asm;*.a80)|*.asm;*.a80|Все файлы (*.*)|*.*",
                CheckFileExists = true
            });
            if (path == null) return;

            try
            {
                _suppressDirty = true;
                _editor.Code = File.ReadAllText(path);
                _suppressDirty = false;
                _filePath = path;
                _loadingSample = true;
                _currentSampleIndex = -1;
                _sampleBox.SelectIndex(-1);
                _loadingSample = false;
                _dirty = false;
                _programLoaded = false;
                _output.Log("Открыто · " + path);
                UpdateDocumentHeader();
                AssembleProgram();
            }
            catch (Exception ex)
            {
                _suppressDirty = false;
                _output.Log("Не удалось открыть файл: " + ex.Message, LogLevel.Error);
            }
        }

        private void SaveDocument()
        {
            if (_filePath == null)
            {
                SaveDocumentAs();
                return;
            }

            try
            {
                File.WriteAllText(_filePath, _editor.Code, new UTF8Encoding(false));
                _dirty = false;
                UpdateDocumentHeader();
                _output.Log("Сохранено · " + _filePath, LogLevel.Success);
            }
            catch (Exception ex)
            {
                _output.Log("Не удалось сохранить файл: " + ex.Message, LogLevel.Error);
            }
        }

        private void SaveDocumentAs()
        {
            string path = _files.SaveFile(new FileDialogRequest
            {
                Title = "Сохранить программу",
                Filter = "Ассемблер 8080 (*.asm)|*.asm|Все файлы (*.*)|*.*",
                DefaultFileName = Path.GetFileName(_filePath ?? "main.asm")
            });
            if (path == null) return;

            _filePath = path;
            SaveDocument();
            UpdateDocumentHeader();
        }

        private bool ConfirmDiscard()
        {
            if (!_dirty) return true;

            DialogResult answer = MessageBox.Show(
                FindForm(),
                "В документе есть несохранённые изменения. Продолжить?",
                "MikroLab",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            return answer == DialogResult.Yes;
        }

        // ------------------------------------------------------------------ samples/docs

        public void LoadSample(int index, bool announce = true)
        {
            if (index < 0 || index >= SampleLibrary.All.Length) return;

            SampleProgram sample = SampleLibrary.All[index];
            _suppressDirty = true;
            _editor.Code = sample.Code;
            _suppressDirty = false;
            _filePath = null;
            _loadingSample = true;
            _currentSampleIndex = index;
            _sampleBox.SelectIndex(index);
            _loadingSample = false;
            _dirty = false;
            _programLoaded = false;
            UpdateDocumentHeader();

            if (announce)
            {
                _output.Log("Пример · " + sample.Name);
            }
            AssembleProgram();
        }

        private void OnSampleSelected(int index)
        {
            if (_loadingSample || index < 0) return;
            if (!ConfirmDiscard())
            {
                _sampleBox.SelectIndex(_currentSampleIndex);
                return;
            }
            LoadSample(index);
        }

        private void OnCodeChanged()
        {
            if (_suppressDirty) return;
            _dirty = true;
            UpdateDocumentHeader();
            UpdateButtons();
        }

        private void UpdateCursorLabel()
        {
            _cursorLabel.Text = "Строка " + _editor.CaretLine + ", кол. " + _editor.CaretColumn;
        }

        private void UpdateDocumentHeader()
        {
            _fileLabel.Text = DocumentName;
            _dirtyLabel.Visible = _dirty;
            _dirtyLabel.Location = new Point(_fileLabel.Right + 8, 9);
            DocumentTitleChanged?.Invoke();
        }

        private void UpdateBreakpointLabel()
        {
            int count = _host.ActiveBreakpointCount;
            _breakLabel.Text = "Точки останова: " + count;
            _breakLabel.ForeColor = count > 0 ? AppTheme.Amber : AppTheme.TextDim;
        }

        private void OnProfileSelected(int index)
        {
            if (index < 0) return;
            var target = index == 0 ? MikroLab.Core.Cpu.CpuProfile.Legacy : MikroLab.Core.Cpu.CpuProfile.Extended;
            _host.SwitchCpuProfile(target);
        }

        private void SelectInspector(int index)
        {
            _currentInspector = index;
            InspectorChanged?.Invoke(index);

            for (int i = 0; i < _inspectorTabs.Length; i++)
            {
                _inspectorTabs[i].Active = i == index;
                _inspectorTabs[i].Invalidate();
            }

            _registers.Visible = index == 0;
            _devices.Visible = index == 1;
            _stack.Visible = index == 2;
            _logPanel.Visible = index == 3;
            if (index == 0) _registers.BringToFront();
            else if (index == 1) _devices.BringToFront();
            else if (index == 2) _stack.BringToFront();
            else _logPanel.BringToFront();
        }

        // ------------------------------------------------------------------ update loop

        public void UpdateFromSnapshot(MachineSnapshot snapshot)
        {
            if (snapshot == null) return;

            _registers.UpdateSnapshot(snapshot, _host.LastLogEntry);
            _memory.UpdateSnapshot(snapshot);
            _devices.UpdateSnapshot(snapshot);

            if (_host.State != RunState.Running)
            {
                _stack.UpdateStack(snapshot, _host.CallStack());
            }

            _logPanel.RefreshLog(_host.ExecutionLog);
            _btnStepBack.Enabled = _host.CanStepBack && _host.State != RunState.Running;

            UpdateExecutionLine(snapshot.PC);
            UpdateButtons();
            UpdateBreakpointLabel();
        }

        private void UpdateExecutionLine(ushort pc)
        {
            int? line = _host.FindLineForAddress(pc);
            _editor.SetExecutionLine(line);
        }

        private void UpdateButtons()
        {
            RunState state = _host.State;
            bool running = state == RunState.Running;
            bool halted = state == RunState.Halted;

            _btnRun.Enabled = !running && !halted;
            _btnPause.Enabled = running;
            _btnStep.Enabled = !halted;
            _btnStepBack.Enabled = _host.CanStepBack && !running;
            _btnReset.Enabled = true;
            _btnAssemble.Enabled = !running;
        }

        private void SafeLog(string message, LogLevel level)
        {
            if (IsDisposed || Disposing) return;

            if (IsHandleCreated && InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (!IsDisposed && !Disposing) _output.Log(message, level);
                    }));
                }
                catch (InvalidOperationException)
                {
                    // The form is closing.
                }
            }
            else
            {
                _output.Log(message, level);
            }
        }

        // ------------------------------------------------------------------ host automation

        public void HostLoadSample(int index) => LoadSample(index, true);
        public void HostAssemble() => AssembleProgram();
        public void HostRun() => RunProgram();
        public void HostPause() => PauseProgram();
        public void HostStep() => StepProgram();
        public void HostReset() => ResetProgram();
        public void HostToggleBreakpoint(int line) => ToggleBreakpoint(line);
        public void HostStepBack() => StepBackProgram();
        public void HostRunTo(ushort address) => RunToAddress();
        public void HostShowDebugPoints() => ShowDebugPoints();
        public void HostSelectInspector(int index) => SelectInspector(index);
        public void HostFocusMemorySearch() => _memory.FocusSearch();
        public void HostSearchNextInMemory() => _memory.SearchNext();
        public void HostSetFontScale(int percent) => _editor.SetFontScale(percent);
        public void HostNew() => NewDocument();
        public void HostOpen() => OpenDocument();
        public void HostSave() => SaveDocument();

        /// <summary>
        /// Applies a memory/stack profile and rebuilds the current source with
        /// the profile's default ORG so the editor, listing and machine agree.
        /// </summary>
        public void HostApplyProfile(MachineProfile profile)
        {
            _host.ApplyProfile(profile);
            AssembleProgram();
            UpdateDocumentHeader();
        }

        /// <summary>
        /// Synchronises the Studio after a non-assembler image was loaded
        /// (.580, Intel HEX or a saved state) so "Run" executes the imported
        /// bytes instead of reassembling the editor buffer.
        /// </summary>
        public void HostExternalProgramLoaded()
        {
            _programLoaded = _host.IsProgramLoaded;
            if (_programLoaded)
            {
                _lastAssembledText = _editor.Code;
            }
            UpdateFromSnapshot(_host.Snapshot());
            UpdateButtons();
        }

        public string HostCode => _editor.Code;
        public bool IsRunning => _host.State == RunState.Running;
    }
}

using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using MikroLab.App.Controls;
using MikroLab.Core.Assembler;
using MikroLab.Core.Assembler.X64;
using MikroLab.Core.Cpu.I8086;
using MikroLab.Core.Cpu.X64;
using MikroLab.Core.Debugging;
using MikroLab.Core.Memory;
using MikroLab.Presentation;
using MikroLab.Presentation.Services;

namespace MikroLab.App.Workspaces
{
    /// <summary>
    /// Workspace for the x86-64 architecture: a source editor, the processor
    /// state, a memory dump and the output of the emulated DOS services.
    /// </summary>
    internal sealed class X64Workspace : UserControl
    {
        private const ulong ProgramOrigin = 0x0040_0000;
        private const int MaxSteps = 1000000;

        // порядок совпадает с индексами регистров процессора:
        // RAX, RCX, RDX, RBX, RSP, RBP, RSI, RDI, R8…R15
        private static readonly string[] RegisterNames =
        {
            "RAX", "RCX", "RDX", "RBX", "RSP", "RBP", "RSI", "RDI",
            "R8", "R9", "R10", "R11", "R12", "R13", "R14", "R15"
        };

        private static readonly string[] SegmentNames = { "CS", "DS", "ES", "FS", "GS", "SS" };

        private readonly IFileDialogService _files;
        private readonly CodeEditor _editor;
        private readonly TextBox _consoleView;
        private readonly Label[] _registerValues = new Label[RegisterNames.Length];
        private readonly Label[] _specialValues = new Label[2];      // RIP, RFLAGS
        private readonly Label[] _segmentValues = new Label[SegmentNames.Length];
        private readonly Label[] _flagValues = new Label[7];
        private readonly TextBox _memoryView;
        private readonly Label _statusLabel;
        private readonly SplitContainer _split;

        private TextBox _inputBox;
        private Label _inputStatus;
        private TextBox _gotoBox;
        private TextBox _searchBox;
        private Label _memoryStatus;
        private ToggleSwitch _followPc;
        private TableLayoutPanel _inspectorRoot;
        private bool _splitterCustom;
        private bool _followMemory = true;
        private ulong _memoryTop;
        private ulong _dumpStart;
        private long _highlightAddress = -1;
        private long _lastFound = -1;
        private int _outputHeight = 150;
        private readonly MikroLabSettings.StudioLayoutSettings _layout = MikroLabSettings.LoadLayout();

        private readonly BreakpointSet _breakpoints = new BreakpointSet();
        private long _skipBreakpoint = -1;
        private bool _assemblyFailed;
        private X64Memory _memory = new X64Memory();
        private I8086Console _console = new I8086Console();
        private X64Cpu _cpu;
        private X64AssembleResult _assembly;
        private string _filePath;

        public X64Workspace(IFileDialogService files)
        {
            _files = files;
            _cpu = new X64Cpu(_memory, _console);

            Dock = DockStyle.Fill;
            BackColor = AppTheme.Window;

            _editor = new CodeEditor { Dock = DockStyle.Fill };
            _editor.BreakpointToggled += ToggleBreakpoint;
            _consoleView = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                Dock = DockStyle.Fill,
                BackColor = AppTheme.EditorBackground,
                ForeColor = AppTheme.Text,
                BorderStyle = BorderStyle.None,
                Font = AppTheme.MonoSmall,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = false
            };
            _memoryView = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                Dock = DockStyle.Fill,
                BackColor = AppTheme.EditorBackground,
                ForeColor = AppTheme.Text,
                BorderStyle = BorderStyle.None,
                Font = AppTheme.MonoSmall,
                ScrollBars = ScrollBars.Both,
                WordWrap = false
            };

            _statusLabel = AppTheme.Label("Готово", AppTheme.TextDim, AppTheme.SmallFont);
            _statusLabel.AutoSize = true;
            _statusLabel.BackColor = Color.Transparent;

            Control toolbar = BuildToolbar();
            _split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                BackColor = AppTheme.Border
            };
            _split.SplitterMoved += (sender, args) =>
            {
                _splitterCustom = true;
                SaveArchLayout();
            };
            _split.Panel1.Controls.Add(_editor);
            _split.Panel2.Controls.Add(BuildInspector());

            Controls.Add(_split);
            Controls.Add(toolbar);

            LoadSample();
            RefreshPanels();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplySplitterDistance();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplySplitterDistance();
        }

        private void ApplySplitterDistance()
        {
            if (_split == null || _split.Width < 200)
                return;

            int minLeft = Math.Min(120, _split.Width / 3);
            int minRight = Math.Min(160, _split.Width / 3);
            if (_split.Panel1MinSize != minLeft)
                _split.Panel1MinSize = minLeft;
            if (_split.Panel2MinSize != minRight)
                _split.Panel2MinSize = minRight;

            if (_splitterCustom)
            {
                int clamped = Math.Max(minLeft, Math.Min(_split.Width - minRight, _split.SplitterDistance));
                if (clamped != _split.SplitterDistance) _split.SplitterDistance = clamped;
                return;
            }

            if (_layout.ArchSplitFraction > 0.05 && _layout.ArchSplitFraction < 0.95)
            {
                _splitterCustom = true;
                int restored = (int)(_split.Width * _layout.ArchSplitFraction);
                _split.SplitterDistance = Math.Max(minLeft, Math.Min(_split.Width - minRight, restored));
                return;
            }

            int right = Math.Max(minRight, Math.Min(340, (int)(_split.Width * 0.45)));
            int desired = Math.Max(minLeft, _split.Width - right);
            if (desired > _split.Width - minRight)
                desired = _split.Width - minRight;

            if (Math.Abs(_split.SplitterDistance - desired) > 4)
                _split.SplitterDistance = desired;
        }

        // ------------------------------------------------------------------

        private Control BuildToolbar()
        {
            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = AppTheme.Surface,
                Padding = new Padding(12, 9, 12, 3),
                Margin = new Padding(0)
            };

            UiButton Make(string text, Action action, int width = 96)
            {
                var button = new UiButton
                {
                    Text = text,
                    Kind = UiButtonKind.Ghost,
                    Width = width,
                    Height = 30,
                    Font = AppTheme.SmallFont,
                    Margin = new Padding(0, 0, 8, 6)
                };
                button.Click += (sender, args) => action();
                return button;
            }

            UiButton open = Make("Открыть", OpenFile, 92);
            UiButton save = Make("Сохранить", SaveFile, 100);
            UiButton assemble = Make("Собрать", AssembleProgram, 92);
            UiButton run = Make("Выполнить", RunProgram, 104);
            UiButton step = Make("Шаг", StepOnce, 74);
            UiButton reset = Make("Сброс", ResetMachine, 74);
            UiButton disasm = Make("Дизассемблировать", ShowDisassembly, 132);
            UiButton code = Make("Код → мнемоника", ShowMachineCode, 128);
            UiButton point = Make("Точка", ToggleCaretBreakpoint, 68);

            panel.Controls.Add(open);
            panel.Controls.Add(save);
            panel.Controls.Add(assemble);
            panel.Controls.Add(run);
            panel.Controls.Add(step);
            panel.Controls.Add(reset);
            panel.Controls.Add(disasm);
            panel.Controls.Add(code);
            panel.Controls.Add(point);
            _statusLabel.Margin = new Padding(8, 7, 0, 0);
            panel.Controls.Add(_statusLabel);
            return panel;
        }

        private Control BuildInspector()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                BackColor = AppTheme.Window,
                Padding = new Padding(10)
            };
            _inspectorRoot = root;
            if (_layout.ArchOutputHeight >= 70 && _layout.ArchOutputHeight <= 400)
                _outputHeight = _layout.ArchOutputHeight;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 236));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 6));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, _outputHeight));

            root.Controls.Add(BuildRegisterCard(), 0, 0);
            root.Controls.Add(BuildSegmentCard(), 0, 1);
            root.Controls.Add(BuildMemoryCard(), 0, 2);
            root.Controls.Add(MakeOutputSplitter(), 0, 3);
            root.Controls.Add(BuildOutputCard(), 0, 4);
            return root;
        }

        private static Control MakeCard(string title, Control content)
        {
            var card = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.Surface };
            card.Paint += (sender, args) =>
            {
                using (var pen = new Pen(AppTheme.Border))
                    args.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
            };

            var label = AppTheme.Label(title, AppTheme.TextMuted, AppTheme.SmallFont);
            label.Dock = DockStyle.Top;
            label.Height = 26;
            label.Padding = new Padding(8, 5, 0, 0);
            label.BackColor = Color.Transparent;

            content.Dock = DockStyle.Fill;
            card.Controls.Add(content);
            card.Controls.Add(label);
            return card;
        }

        private Control BuildRegisterCard()
        {
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 8,
                RowCount = 5,
                BackColor = Color.Transparent,
                Padding = new Padding(6, 0, 6, 4)
            };
            for (int i = 0; i < 8; i++)
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12.5f));

            for (int i = 0; i < RegisterNames.Length; i++)
            {
                int row = i / 4;
                int column = (i % 4) * 2;

                var name = AppTheme.Label(RegisterNames[i], AppTheme.TextDim, AppTheme.SmallFont);
                name.AutoSize = false;
                name.Dock = DockStyle.Fill;
                name.TextAlign = ContentAlignment.MiddleLeft;

                var value = AppTheme.Label("0000000000000000h", AppTheme.Text, AppTheme.MonoSmall);
                value.AutoSize = false;
                value.Dock = DockStyle.Fill;
                value.TextAlign = ContentAlignment.MiddleLeft;
                _registerValues[i] = value;
                int registerIndex = i;
                value.DoubleClick += (sender, args) => EditRegister64(registerIndex);

                grid.Controls.Add(name, column, row);
                grid.Controls.Add(value, column + 1, row);
            }

            string[] special = { "RIP", "RFLAGS" };
            for (int i = 0; i < special.Length; i++)
            {
                var name = AppTheme.Label(special[i], AppTheme.TextDim, AppTheme.SmallFont);
                name.AutoSize = false;
                name.Dock = DockStyle.Fill;
                name.TextAlign = ContentAlignment.MiddleLeft;

                var value = AppTheme.Label("0000h", AppTheme.Text, AppTheme.MonoSmall);
                value.AutoSize = false;
                value.Dock = DockStyle.Fill;
                value.TextAlign = ContentAlignment.MiddleLeft;
                _specialValues[i] = value;
                int specialIndex = 16 + i;
                value.DoubleClick += (sender, args) => EditRegister64(specialIndex);

                grid.Controls.Add(name, i * 2, 4);
                grid.Controls.Add(value, i * 2 + 1, 4);
            }

            return MakeCard("Регистры Intel x86-64", grid);
        }

        private Control BuildSegmentCard()
        {
            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                BackColor = Color.Transparent,
                Padding = new Padding(6, 0, 0, 0)
            };

            for (int i = 0; i < SegmentNames.Length; i++)
            {
                var name = AppTheme.Label(SegmentNames[i], AppTheme.TextDim, AppTheme.SmallFont);
                name.AutoSize = true;
                name.Margin = new Padding(2, 6, 2, 2);

                var value = AppTheme.Label("0000h", AppTheme.Text, AppTheme.MonoSmall);
                value.AutoSize = true;
                value.Margin = new Padding(0, 6, 10, 2);
                _segmentValues[i] = value;

                panel.Controls.Add(name);
                panel.Controls.Add(value);
            }

            panel.Controls.Add(new Panel { Width = 16 });

            string[] flags = { "CF", "PF", "AF", "ZF", "SF", "DF", "OF" };
            for (int i = 0; i < flags.Length; i++)
            {
                var name = AppTheme.Label(flags[i], AppTheme.TextDim, AppTheme.SmallFont);
                name.AutoSize = true;
                name.Margin = new Padding(2, 6, 2, 2);

                var value = AppTheme.Label("0", AppTheme.TextMuted, AppTheme.MonoSmall);
                value.AutoSize = true;
                value.Margin = new Padding(0, 6, 8, 2);
                _flagValues[i] = value;

                panel.Controls.Add(name);
                panel.Controls.Add(value);
            }

            return MakeCard("Сегментные регистры · флаги", panel);
        }

        // ------------------------------------------------------------------

        private void LoadSample()
        {
            _editor.Code = SampleProgram;
            AssembleProgram();
        }

        private const string SampleProgram = @"; Пример для Intel x86-64 (long mode)
        bits 64
        default rel

start:
        mov     rax, 5
        mov     rbx, 7
        add     rax, rbx          ; RAX = 12
        imul    rax, rbx          ; RAX = 84
        mov     rcx, rax
        lea     rdx, [rel message]
        mov     ah, 09h
        int     21h               ; вывод строки через DOS
        mov     ax, 4C00h
        int     21h               ; завершение программы

message: db      'RAX = ', '$'
";

        public void AssembleProgram()
        {
            _consoleView.Clear();
            _editor.SetErrorLine(null);

            string source = _editor.Code;
            string directory = _filePath != null ? Path.GetDirectoryName(Path.GetFullPath(_filePath)) : null;
            X64AssembleResult result = X64Assembler.Assemble(source, ProgramOrigin, directory);

            if (!result.Success)
            {
                foreach (AssemblerError error in result.Errors)
                    _consoleView.AppendText("Строка " + error.LineNumber + ": " + error.Message + Environment.NewLine);
                if (result.Errors.Count > 0)
                    _editor.SetErrorLine(result.Errors[0].LineNumber);
                _statusLabel.Text = "Ошибок: " + result.Errors.Count;
                _assemblyFailed = true;
                return;
            }

            _assemblyFailed = false;

            _assembly = result;
            _memory = new X64Memory();
            _console = new I8086Console();
            _cpu = new X64Cpu(_memory, _console);
            _cpu.LoadProgram(result.Image, result.Origin);

            _consoleView.AppendText("Собрано: " + result.Image.Length + " байт, начало " +
                result.Origin.ToString("X") + "h" + Environment.NewLine);
            UpdateBreakpointAddresses();
            _statusLabel.Text = "Собрано: " + result.Image.Length + " байт · точек: " + _breakpoints.Count;
            RefreshPanels();
        }

        private void RunProgram()
        {
            if (_assemblyFailed)
            {
                _consoleView.AppendText("Сборка не удалась — исправьте ошибки и нажмите «Собрать»." +
                    Environment.NewLine);
                return;
            }

            if (_assembly == null)
            {
                AssembleProgram();
                if (_assembly == null)
                    return;
            }

            int executed = 0;
            bool stopped = false;
            ulong stopAddress = 0;

            while (executed < MaxSteps)
            {
                ulong pc = _cpu.State.RIP;
                if (pc == (ulong)_skipBreakpoint)
                {
                    // продолжение с места останова: текущую точку пропускаем один раз
                    _skipBreakpoint = -1;
                }
                else if (_breakpoints.Contains(pc))
                {
                    stopped = true;
                    stopAddress = pc;
                    break;
                }

                if (!_cpu.Step())
                    break;
                executed++;
            }

            if (stopped)
            {
                _skipBreakpoint = (long)stopAddress;
                _consoleView.AppendText("Останов на точке останова: " +
                    stopAddress.ToString("X8") + "h" + Environment.NewLine);
            }

            _consoleView.AppendText("Выполнено команд: " + executed + Environment.NewLine);
            string text = _cpu.Console.Output;
            if (!string.IsNullOrEmpty(text))
                _consoleView.AppendText(text + Environment.NewLine);
            if (!string.IsNullOrEmpty(_cpu.Fault))
                _consoleView.AppendText("Ошибка: " + _cpu.Fault + Environment.NewLine);

            RefreshPanels();
        }

        private void StepOnce()
        {
            if (_assemblyFailed)
            {
                _consoleView.AppendText("Сборка не удалась — исправьте ошибки и нажмите «Собрать»." +
                    Environment.NewLine);
                return;
            }

            if (_assembly == null)
            {
                AssembleProgram();
                return;
            }

            _cpu.Step();
            RefreshPanels();
        }

        /// <summary>Marks or unmarks a breakpoint on the line of the caret.</summary>
        private void ToggleCaretBreakpoint()
        {
            ToggleBreakpoint(_editor.CaretLine);
        }

        /// <summary>Marks or unmarks a breakpoint on an editor line.</summary>
        private void ToggleBreakpoint(int line)
        {
            bool added = _breakpoints.ToggleLine(line);
            _editor.SetBreakpointLines(_breakpoints.Lines);
            UpdateBreakpointAddresses();
            _statusLabel.Text = "Собрано: " + (_assembly != null ? _assembly.Image.Length : 0) +
                " байт · точек: " + _breakpoints.Count;
            string note = added ? "Точка останова · строка " : "Точка останова снята · строка ";
            if (added && !_breakpoints.HasCode(line))
                note = "Строка без машинного кода · точка останова не сработает · строка ";

            _consoleView.AppendText(note + line + Environment.NewLine);
        }

        /// <summary>Maps the marked lines to the addresses of the last assembly.</summary>
        private void UpdateBreakpointAddresses()
        {
            _breakpoints.MapAddresses(line =>
            {
                if (_assembly == null)
                    return null;

                foreach (X64ListingLine item in _assembly.Listing)
                {
                    if (item.HasAddress && item.LineNumber == line)
                        return item.Offset;
                }

                return null;
            });
        }

        private void ResetMachine()
        {
            _skipBreakpoint = -1;
            if (_assembly != null)
            {
                _memory = new X64Memory();
                _console = new I8086Console();
                _cpu = new X64Cpu(_memory, _console);
                _cpu.LoadProgram(_assembly.Image, _assembly.Origin);
            }

            _consoleView.Clear();
            RefreshPanels();
        }

        private void OpenFile()
        {
            string path = _files.OpenFile(new FileDialogRequest
            {
                Title = "Открыть программу x86-64",
                Filter = "Исходный текст (*.asm)|*.asm;*.ASM|Все файлы (*.*)|*.*",
                CheckFileExists = true
            });

            if (string.IsNullOrEmpty(path))
                return;

            HostLoadFile(path);
        }

        private void SaveFile()
        {
            string path = _files.SaveFile(new FileDialogRequest
            {
                Title = "Сохранить программу x86-64",
                Filter = "Исходный текст (*.asm)|*.asm",
                DefaultFileName = _filePath != null ? Path.GetFileName(_filePath) : "program.asm",
                CheckFileExists = false
            });

            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                File.WriteAllText(path, _editor.Code);
                _filePath = path;
                _consoleView.AppendText("Сохранено: " + path + Environment.NewLine);
            }
            catch (Exception ex)
            {
                _consoleView.AppendText("Не удалось сохранить файл: " + ex.Message + Environment.NewLine);
            }
        }

        /// <summary>Loads a source file into the editor and assembles it.</summary>
        public void HostLoadFile(string path)
        {
            try
            {
                _editor.Code = File.ReadAllText(path);
                _filePath = path;
                AssembleProgram();
            }
            catch (Exception ex)
            {
                _consoleView.AppendText("Не удалось открыть файл: " + ex.Message + Environment.NewLine);
            }
        }

        /// <summary>Runs the assembled program to completion.</summary>
        public void HostRun()
        {
            RunProgram();
        }

        // ------------------------------------------------------------------

        /// <summary>
        /// Shows the machine code of the assembled program: the address, the
        /// bytes of every instruction and the source line.
        /// </summary>
        /// <summary>
        /// Decodes the machine code of the assembled program back into
        /// instructions.
        /// </summary>
        private void ShowMachineCode()
        {
            if (_assembly == null)
            {
                AssembleProgram();
                if (_assembly == null)
                    return;
            }

            StringBuilder builder = new StringBuilder();
            builder.AppendLine();
            builder.AppendLine("Машинный код (сплошной разбор):");
            byte[] image = _assembly.Image;
            int offset = 0;
            while (offset < image.Length)
            {
                DecodedInstruction instruction = X64Disassembler.Decode(
                    image, offset, _assembly.Origin + (ulong)offset);
                builder.Append(instruction.Address.ToString("X8")).Append("h  ");
                builder.Append(instruction.BytesText).Append(' ');
                builder.Append(instruction.Text).AppendLine();
                offset += Math.Max(1, instruction.Length);
            }

            _consoleView.AppendText(builder.ToString());
        }

        private void ShowDisassembly()
        {
            if (_assembly == null)
            {
                AssembleProgram();
                if (_assembly == null)
                    return;
            }

            StringBuilder builder = new StringBuilder();
            builder.AppendLine();
            builder.AppendLine("Дизассемблирование:");
            foreach (X64ListingLine line in _assembly.Listing)
            {
                if (!line.HasAddress || line.Bytes.Length == 0)
                    continue;
                builder.Append(line.Offset.ToString("X8")).Append("h  ");
                foreach (byte value in line.Bytes)
                    builder.Append(value.ToString("X2")).Append(' ');
                builder.Append(' ').Append(line.Source.Trim()).AppendLine();
            }

            _consoleView.AppendText(builder.ToString());
        }

        private void RefreshPanels()
        {
            X64CpuState state = _cpu.State;
            for (int i = 0; i < RegisterNames.Length; i++)
                _registerValues[i].Text = state.GetGpr(i).ToString("X") + "h";

            _specialValues[0].Text = state.RIP.ToString("X") + "h";
            _specialValues[1].Text = state.Flags.ToString("X4") + "h";

            ushort[] segments = { state.CS, state.DS, state.ES, state.FS, state.GS, state.SS };
            for (int i = 0; i < segments.Length; i++)
                _segmentValues[i].Text = segments[i].ToString("X4") + "h";

            bool[] flags =
            {
                state.Carry, state.Parity, state.Auxiliary, state.Zero,
                state.Sign, state.Direction, state.Overflow
            };

            for (int i = 0; i < flags.Length; i++)
            {
                _flagValues[i].Text = flags[i] ? "1" : "0";
                _flagValues[i].ForeColor = flags[i] ? AppTheme.Green : AppTheme.TextDim;
            }

            _memoryView.Text = BuildMemoryDump();
            ApplyMemoryHighlight();
        }

        private void SaveArchLayout()
        {
            var layout = MikroLabSettings.LoadLayout();
            if (_split != null && _split.Width > 0)
                layout.ArchSplitFraction = (double)_split.SplitterDistance / _split.Width;
            layout.ArchOutputHeight = _outputHeight;
            MikroLabSettings.SaveLayout(layout);
        }

        private Panel MakeOutputSplitter()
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
                startHeight = (int)_inspectorRoot.RowStyles[4].Height;
                splitter.Capture = true;
            };
            splitter.MouseMove += (sender, args) =>
            {
                if (!dragging) return;
                int height = Math.Max(70, Math.Min(400, startHeight - (MousePosition.Y - startY)));
                _inspectorRoot.SuspendLayout();
                _inspectorRoot.RowStyles[4].Height = height;
                _inspectorRoot.ResumeLayout(false);
                _inspectorRoot.Invalidate(true);
                _outputHeight = height;
            };
            splitter.MouseUp += (sender, args) =>
            {
                dragging = false;
                SaveArchLayout();
                _inspectorRoot.Refresh();
            };
            return splitter;
        }

        private static TextBox MakeSmallBox(string text, int width)
        {
            return new TextBox
            {
                Text = text,
                Width = width,
                Height = 24,
                BackColor = AppTheme.EditorBackground,
                ForeColor = AppTheme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = AppTheme.MonoSmall,
                Margin = new Padding(0, 1, 6, 0)
            };
        }

        private static UiButton MakeToolbarButton(string text, Action action, int width)
        {
            var button = new UiButton
            {
                Text = text,
                Kind = UiButtonKind.Ghost,
                Width = width,
                Height = 24,
                Font = AppTheme.SmallFont,
                Margin = new Padding(0, 0, 8, 0)
            };
            button.Click += (sender, args) => action();
            return button;
        }

        private Control BuildMemoryCard()
        {
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = Color.Transparent,
                Padding = new Padding(6, 2, 6, 6),
                Margin = new Padding(0)
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var toolbar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                BackColor = Color.Transparent,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };

            _gotoBox = MakeSmallBox("400000", 76);
            _gotoBox.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Enter) { args.SuppressKeyPress = true; GoToMemoryAddress(); }
            };
            toolbar.Controls.Add(_gotoBox);
            toolbar.Controls.Add(MakeToolbarButton("Перейти", GoToMemoryAddress, 64));

            _searchBox = MakeSmallBox("48 8B", 80);
            _searchBox.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Enter) { args.SuppressKeyPress = true; FindNextInMemory(); }
            };
            toolbar.Controls.Add(_searchBox);
            toolbar.Controls.Add(MakeToolbarButton("Найти", FindNextInMemory, 62));

            _followPc = new ToggleSwitch
            {
                Text = "За RIP",
                Checked = true,
                Width = 84,
                Height = 24,
                Margin = new Padding(0, 1, 6, 0)
            };
            _followPc.CheckedChanged += (sender, args) =>
            {
                _followMemory = _followPc.Checked;
                if (_followMemory) _highlightAddress = -1;
                RefreshPanels();
            };
            toolbar.Controls.Add(_followPc);

            _memoryStatus = AppTheme.Label(string.Empty, AppTheme.TextMuted, AppTheme.SmallFont);
            _memoryStatus.Margin = new Padding(2, 5, 0, 0);
            toolbar.Controls.Add(_memoryStatus);

            layout.Controls.Add(toolbar, 0, 0);
            layout.Controls.Add(_memoryView, 0, 1);
            return MakeCard("Память (RIP)", layout);
        }

        private void GoToMemoryAddress()
        {
            string text = (_gotoBox.Text ?? string.Empty).Trim().TrimEnd('h', 'H');
            if (!ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong address))
            {
                SetMemoryStatus("Адрес — hex, например 400000", AppTheme.Red);
                return;
            }

            _memoryTop = address;
            _highlightAddress = -1;
            _followMemory = false;
            if (_followPc != null) _followPc.Checked = false;
            SetMemoryStatus(string.Empty, AppTheme.TextMuted);
            RefreshPanels();
        }

        private void FindNextInMemory()
        {
            if (!MemorySearch.TryParseHexPattern(_searchBox.Text, out byte[] pattern))
            {
                SetMemoryStatus("Некорректный HEX-шаблон", AppTheme.Red);
                return;
            }

            if (!FindNextInSparseMemory(pattern, out ulong found))
            {
                _lastFound = -1;
                SetMemoryStatus("Не найдено: " + BitConverter.ToString(pattern).Replace("-", " "), AppTheme.Amber);
                return;
            }

            _lastFound = (long)found;
            _followMemory = false;
            if (_followPc != null) _followPc.Checked = false;
            _memoryTop = found >= 16 ? found - 16 : 0;
            _highlightAddress = (long)found;
            SetMemoryStatus("Найдено: " + found.ToString("X8") + "h", AppTheme.Green);
            RefreshPanels();
        }

        private bool FindNextInSparseMemory(byte[] pattern, out ulong address)
        {
            X64MemorySnapshot snapshot = _memory.Capture();
            var order = new int[snapshot.PageNumbers.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, (a, b) => snapshot.PageNumbers[a].CompareTo(snapshot.PageNumbers[b]));

            ulong start = _lastFound < 0 ? 0UL : (ulong)_lastFound + 1;
            foreach (int index in order)
            {
                ulong pageBase = (ulong)(uint)snapshot.PageNumbers[index] << 12;
                byte[] data = snapshot.PageData[index];
                int from = start > pageBase ? (int)Math.Min((ulong)data.Length, start - pageBase) : 0;
                int found = MemorySearch.Find(data, pattern, from);
                if (found >= 0)
                {
                    address = pageBase + (ulong)found;
                    return true;
                }
            }

            foreach (int index in order)
            {
                ulong pageBase = (ulong)(uint)snapshot.PageNumbers[index] << 12;
                byte[] data = snapshot.PageData[index];
                int found = MemorySearch.Find(data, pattern, 0);
                if (found >= 0 && pageBase + (ulong)found < start)
                {
                    address = pageBase + (ulong)found;
                    return true;
                }
            }

            address = 0;
            return false;
        }

        private void SetMemoryStatus(string text, Color color)
        {
            if (_memoryStatus == null) return;
            _memoryStatus.ForeColor = color;
            _memoryStatus.Text = text;
        }

        private void ApplyMemoryHighlight()
        {
            if (_highlightAddress < 0) return;
            ulong address = (ulong)_highlightAddress;
            if (address < _dumpStart || address >= _dumpStart + 12 * 16) return;

            int offset = (int)(address - _dumpStart);
            int line = offset / 16;
            int column = offset % 16;
            int position = line * 77 + 10 + column * 3;
            if (position + 2 > _memoryView.TextLength) return;

            _memoryView.Select(position, 2);
            _memoryView.ScrollToCaret();
        }

        private void EditRegister64(int index)
        {
            string name;
            ulong current;
            int digits;
            if (index < 16)
            {
                name = RegisterNames[index];
                current = _cpu.State.GetGpr(index);
                digits = 16;
            }
            else if (index == 16)
            {
                name = "RIP";
                current = _cpu.State.RIP;
                digits = 16;
            }
            else
            {
                name = "RFLAGS";
                current = _cpu.State.Flags;
                digits = 4;
            }

            using (var dialog = new ArchHexPromptDialog(name, current, digits))
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
                if (index < 16) _cpu.State.SetGpr(index, dialog.Value);
                else if (index == 16) _cpu.State.RIP = dialog.Value;
                else _cpu.State.Flags = (ushort)dialog.Value;
            }
            RefreshPanels();
        }

        private Control BuildOutputCard()
        {
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = Color.Transparent,
                Padding = new Padding(6, 2, 6, 6),
                Margin = new Padding(0)
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));

            var inputRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                BackColor = Color.Transparent,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };

            Label inputLabel = AppTheme.Label("Ввод:", AppTheme.TextMuted, AppTheme.SmallFont);
            inputLabel.Margin = new Padding(0, 6, 6, 0);
            inputRow.Controls.Add(inputLabel);

            _inputBox = MakeSmallBox(string.Empty, 190);
            _inputBox.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Enter) { args.SuppressKeyPress = true; SendConsoleInput(); }
            };
            inputRow.Controls.Add(_inputBox);
            inputRow.Controls.Add(MakeToolbarButton("Отправить", SendConsoleInput, 92));

            _inputStatus = AppTheme.Label(string.Empty, AppTheme.TextMuted, AppTheme.SmallFont);
            _inputStatus.Margin = new Padding(2, 6, 0, 0);
            inputRow.Controls.Add(_inputStatus);

            layout.Controls.Add(_consoleView, 0, 0);
            layout.Controls.Add(inputRow, 0, 1);
            return MakeCard("Вывод программы (DOS)", layout);
        }

        private void SendConsoleInput()
        {
            string line = _inputBox.Text ?? string.Empty;
            foreach (char c in line)
                _console.InjectKey(c);
            _console.InjectKey('\r');

            _inputBox.Clear();
            _inputBox.Focus();
            _inputStatus.Text = "Отправлено: " + (line.Length + 1) + " симв. — нажмите «Выполнить»";
        }

        private string BuildMemoryDump()
        {
            ulong start;
            if (_followMemory)
            {
                ulong rip = _cpu.State.RIP;
                start = rip >= 16 ? rip - 16 : 0;
            }
            else
            {
                start = _memoryTop;
            }
            _dumpStart = start;

            StringBuilder builder = new StringBuilder();
            for (int row = 0; row < 12; row++)
            {
                ulong address = start + (ulong)(row * 16);
                builder.Append(address.ToString("X8")).Append('h');
                for (int i = 0; i < 16; i++)
                    builder.Append(' ').Append(_memory.ReadByte(address + (ulong)i).ToString("X2"));
                builder.Append("  ");
                for (int i = 0; i < 16; i++)
                {
                    byte value = _memory.ReadByte(address + (ulong)i);
                    builder.Append(value >= 32 && value < 127 ? (char)value : '.');
                }

                builder.Append("\r\n");
            }

            return builder.ToString();
        }
    }
}

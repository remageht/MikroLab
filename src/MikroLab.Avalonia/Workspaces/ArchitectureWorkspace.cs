using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MikroLab.Core.Assembler;
using MikroLab.Core.Assembler.I8086;
using MikroLab.Core.Assembler.X64;
using MikroLab.Core.Cpu.I8086;
using MikroLab.Core.Cpu.X64;
using MikroLab.Core.Debugging;
using MikroLab.Core.Memory;
using MikroLab.Presentation;
using MikroLab.Studio.Controls;
using MikroLab.Studio.Dialogs;
using MikroLab.Presentation.Services;
using MikroLab.Studio.Services;

namespace MikroLab.Studio.Workspaces
{
    /// <summary>Architecture served by the workspace.</summary>
    internal enum ArchitectureKind
    {
        I8086,
        X64
    }

    /// <summary>
    /// Workspace for the 16-bit architectures: the Intel 8086 and the
    /// x86-64 in long mode. The layout mirrors the WinForms studio: an action
    /// bar and the source editor on the left, the processor state, the memory
    /// dump and the program output on the right.
    /// </summary>
    internal sealed class ArchitectureWorkspace : UserControl
    {
        private const int MaxSteps = 1000000;

        private static readonly string[] Register8Names = { "AL", "CL", "DL", "BL" };
        private static readonly string[] Register16Names = { "AX", "CX", "DX", "BX", "SP", "BP", "SI", "DI" };
        private static readonly string[] Register32Names = { "EAX", "ECX", "EDX", "EBX" };
        private static readonly string[] Register64Names =
        {
            "RAX", "RCX", "RDX", "RBX", "RSP", "RBP", "RSI", "RDI",
            "R8", "R9", "R10", "R11", "R12", "R13", "R14", "R15"
        };

        private readonly ArchitectureKind _kind;
        private readonly IAvaloniaFileService _files;
        private readonly CodeEditor _editor;
        private readonly TextBox _consoleView;
        private readonly TextBox _consoleMain;
        private readonly TextBox _memoryView;
        private readonly TextBlock _status;
        private readonly List<TextBlock> _registerValues = new List<TextBlock>();
        private readonly List<TextBlock> _flagValues = new List<TextBlock>();
        private readonly List<TextBlock> _segmentValues = new List<TextBlock>();

        private I8086Memory _memory = new I8086Memory();
        private X64Memory _memory64 = new X64Memory();
        private I8086Console _console = new I8086Console();
        private I8086Cpu _cpu;
        private X64Cpu _cpu64;
        private I8086AssembleResult _assembly;
        private X64AssembleResult _assembly64;
        private string _filePath;
        private readonly BreakpointSet _breakpoints = new BreakpointSet();
        private long _skipBreakpoint = -1;
        private bool _assemblyFailed;
        private string _assembledSource;
        private int _assembledBytes;
        private TextBox _inputBox;
        private TextBlock _inputStatus;
        private TextBox _gotoBox;
        private TextBox _searchBox;
        private TextBlock _memoryStatus;
        private MikroLab.Studio.Controls.ToggleSwitch _followPc;
        private Grid _rootGrid;
        private Grid _leftGrid;
        private Grid _inspectorGrid;
        private bool _rightCustomWidth;
        private bool _followMemory = true;
        private int _memoryTop16;
        private ulong _memoryTop64;
        private int _dumpStart16;
        private ulong _dumpStart64;
        private long _highlightAddress = -1;
        private long _lastFound16 = -1;
        private long _lastFound64 = -1;
        private readonly MikroLabSettings.StudioLayoutSettings _layout = MikroLabSettings.LoadLayout();

        public ArchitectureWorkspace(ArchitectureKind kind, IAvaloniaFileService files)
        {
            _kind = kind;
            _files = files ?? throw new ArgumentNullException(nameof(files));
            Background = AppTheme.Brush(AppTheme.Window);

            _cpu = new I8086Cpu(_memory, _console);
            _cpu64 = new X64Cpu(_memory64, _console);

            _editor = new CodeEditor();
            _editor.BreakpointToggled += ToggleBreakpoint;
            _consoleView = MakeReadOnlyBox();
            _consoleMain = MakeReadOnlyBox();
            _memoryView = MakeReadOnlyBox();
            _status = AppTheme.Label("Готово", AppTheme.TextDim, AppTheme.SmallSize);

            var root = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("*,6,560"),
                ColumnSpacing = 12,
                Margin = new Thickness(12, 10, 12, 10)
            };
            _rootGrid = root;
            root.SizeChanged += (sender, args) =>
            {
                double w = args.NewSize.Width;
                if (w <= 0 || _rightCustomWidth) return;

                double rightWidth;
                if (_layout.ArchSplitFraction > 0.05 && _layout.ArchSplitFraction < 0.95)
                {
                    rightWidth = Math.Max(260, Math.Min(760, w * (1 - _layout.ArchSplitFraction)));
                }
                else
                {
                    rightWidth = w >= 1200 ? 560 : (w >= 900 ? 440 : Math.Max(260, w * 0.45));
                }
                root.ColumnDefinitions[2].Width = new GridLength(rightWidth);
            };

            var left = new Grid
            {
                RowDefinitions = RowDefinitions.Parse("Auto,*,6,150")
            };
            _leftGrid = left;
            left.RowDefinitions[2].MinHeight = 0;
            left.RowDefinitions[3].MinHeight = 70;
            if (_layout.ArchConsoleHeight >= 70 && _layout.ArchConsoleHeight <= 400)
                left.RowDefinitions[3].Height = new GridLength(_layout.ArchConsoleHeight);

            var actions = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                ItemHeight = 34
            };
            actions.Children.Add(MakeButton("Открыть", OpenFileAsync));
            actions.Children.Add(MakeButton("Сохранить", SaveFileAsync));
            actions.Children.Add(MakeButton("Собрать", AssembleProgram));
            actions.Children.Add(MakeButton("Выполнить", RunProgram));
            actions.Children.Add(MakeButton("Шаг", StepOnce));
            actions.Children.Add(MakeButton("Сброс", ResetMachine));
            actions.Children.Add(MakeButton("Дизассемблировать", ShowDisassembly, 128));
            actions.Children.Add(MakeButton("Код → мнемоника", ShowMachineCode, 124));
            actions.Children.Add(MakeButton("Точка", ToggleCaretBreakpoint));
            actions.Children.Add(_status);
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.Margin = new Thickness(12, 0, 0, 0);

            left.Children.Add(actions);
            Grid.SetRow(actions, 0);
            left.Children.Add(_editor);
            Grid.SetRow(_editor, 1);
            left.Children.Add(MakeCard("Вывод программы (DOS)", _consoleMain));
            Grid.SetRow(left.Children[^1], 3);

            var consoleSplitter = MakeRowSplitter();
            left.Children.Add(consoleSplitter);
            Grid.SetRow(consoleSplitter, 2);

            root.Children.Add(left);
            Grid.SetColumn(left, 0);

            var mainSplitter = MakeColumnSplitter(() => _rightCustomWidth = true);
            root.Children.Add(mainSplitter);
            Grid.SetColumn(mainSplitter, 1);

            var inspector = BuildInspector();
            root.Children.Add(inspector);
            Grid.SetColumn(inspector, 2);

            Content = root;

            _editor.Code = SampleProgram;
            AssembleProgram();
        }

        private void AppendConsole(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            _consoleView.Text += text;
            _consoleMain.Text += text;
        }

        private void ClearConsole()
        {
            _consoleView.Text = string.Empty;
            _consoleMain.Text = string.Empty;
        }

        private TextBox MakeReadOnlyBox()
        {
            var box = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                Background = AppTheme.Brush(AppTheme.EditorBackground),
                Foreground = AppTheme.Brush(AppTheme.Text),
                BorderThickness = new Thickness(0),
                FontFamily = AppTheme.MonoFamily,
                FontSize = AppTheme.MonoSize,
                TextWrapping = TextWrapping.NoWrap
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(box, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            return box;
        }

        private UiButton MakeButton(string text, Action action, double width = 92)
        {
            var button = new UiButton
            {
                Text = text,
                Kind = UiButtonKind.Ghost,
                Width = width,
                Height = 30,
                FontSize = AppTheme.SmallSize,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 4)
            };
            button.Click += action;
            return button;
        }

        private UiButton MakeButton(string text, Func<Task> action)
        {
            var button = MakeButton(text, () => { });
            button.Click += () => _ = action();
            return button;
        }

        private static Control MakeCard(string title, Control content)
        {
            var panel = new StackPanel
            {
                Spacing = 4,
                Background = AppTheme.Brush(AppTheme.Surface)
            };
            panel.Children.Add(AppTheme.Label(title, AppTheme.TextMuted, AppTheme.SmallSize));
            panel.Children.Add(content);
            return panel;
        }

        private Control BuildInspector()
        {
            var root = new Grid
            {
                RowDefinitions = RowDefinitions.Parse("236,104,*,6,150"),
                RowSpacing = 10
            };
            _inspectorGrid = root;
            root.RowDefinitions[4].MinHeight = 70;
            if (_layout.ArchOutputHeight >= 70 && _layout.ArchOutputHeight <= 400)
                root.RowDefinitions[4].Height = new GridLength(_layout.ArchOutputHeight);

            var registerGrid = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse(_kind == ArchitectureKind.X64
                    ? "28,118,28,118,28,118,28,118"
                    : "34,100,34,100,34,100,34,100"),
                RowDefinitions = RowDefinitions.Parse("*,*,*,*,*")
            };

            string[] names = _kind == ArchitectureKind.X64 ? Register64Names : Register16Names;
            const int perRow = 4;                       // четыре пары «имя — значение» в строке
            for (int i = 0; i < names.Length; i++)
            {
                int row = i / perRow;
                int column = (i % perRow) * 2;

                var name = AppTheme.Label(names[i], AppTheme.TextDim, AppTheme.SmallSize);
                name.Width = 34;
                name.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
                var value = AppTheme.Label("0000h", AppTheme.Text,
                    _kind == ArchitectureKind.X64 ? AppTheme.MonoSmallSize : AppTheme.MonoSize - 1, mono: true);
                _registerValues.Add(value);
                int registerIndex = i;
                value.PointerPressed += async (sender, args) =>
                {
                    if (args.ClickCount >= 2) await EditRegisterAsync(registerIndex);
                };

                registerGrid.Children.Add(name);
                Grid.SetColumn(name, column);
                Grid.SetRow(name, row);
                registerGrid.Children.Add(value);
                Grid.SetColumn(value, column + 1);
                Grid.SetRow(value, row);
            }

            string[] special = _kind == ArchitectureKind.X64 ? new[] { "RIP", "RFLAGS" } : new[] { "IP", "FLAGS" };
            for (int i = 0; i < special.Length; i++)
            {
                var name = AppTheme.Label(special[i], AppTheme.TextDim, AppTheme.SmallSize);
                var value = AppTheme.Label("0000h", AppTheme.Text,
                    _kind == ArchitectureKind.X64 ? AppTheme.MonoSmallSize : AppTheme.MonoSize - 1, mono: true);
                _registerValues.Add(value);
                int specialIndex = (_kind == ArchitectureKind.X64 ? 16 : 8) + i;
                value.PointerPressed += async (sender, args) =>
                {
                    if (args.ClickCount >= 2) await EditRegisterAsync(specialIndex);
                };

                registerGrid.Children.Add(name);
                Grid.SetColumn(name, i * 2);
                Grid.SetRow(name, 4);
                registerGrid.Children.Add(value);
                Grid.SetColumn(value, i * 2 + 1);
                Grid.SetRow(value, 4);
            }

            root.Children.Add(MakeCard(_kind == ArchitectureKind.X64
                ? "Регистры Intel x86-64" : "Регистры Intel 8086", registerGrid));
            Grid.SetRow(root.Children[^1], 0);

            var segmentPanel = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                ItemHeight = 26
            };
            string[] segments = _kind == ArchitectureKind.X64
                ? new[] { "CS", "DS", "ES", "FS", "GS", "SS" }
                : new[] { "CS", "DS", "ES", "SS" };
            for (int i = 0; i < segments.Length; i++)
            {
                var name = AppTheme.Label(segments[i], AppTheme.TextDim, AppTheme.SmallSize);
                name.Margin = new Thickness(0, 0, 2, 0);
                var value = AppTheme.Label("0000h", AppTheme.Text, AppTheme.MonoSize - 1, mono: true);
                value.Margin = new Thickness(0, 0, 10, 0);
                _segmentValues.Add(value);
                segmentPanel.Children.Add(name);
                segmentPanel.Children.Add(value);
            }

            string[] flags = { "CF", "PF", "AF", "ZF", "SF", "DF", "OF" };
            for (int i = 0; i < flags.Length; i++)
            {
                var name = AppTheme.Label(flags[i], AppTheme.TextDim, AppTheme.SmallSize);
                name.Margin = new Thickness(0, 0, 2, 0);
                var value = AppTheme.Label("0", AppTheme.TextMuted, AppTheme.MonoSize, mono: true);
                value.Margin = new Thickness(0, 0, 10, 0);
                _flagValues.Add(value);
                segmentPanel.Children.Add(name);
                segmentPanel.Children.Add(value);
            }

            root.Children.Add(MakeCard("Сегментные регистры · флаги", segmentPanel));
            Grid.SetRow(root.Children[^1], 1);
            root.Children.Add(BuildMemoryCard());
            Grid.SetRow(root.Children[^1], 2);

            var outputSplitter = MakeRowSplitter();
            root.Children.Add(outputSplitter);
            Grid.SetRow(outputSplitter, 3);

            root.Children.Add(BuildOutputCard());
            Grid.SetRow(root.Children[^1], 4);
            return root;
        }

        // ------------------------------------------------------------------
        // sample program
        // ------------------------------------------------------------------

        private string SampleProgram
        {
            get
            {
                if (_kind == ArchitectureKind.X64)
                {
                    return @"; Пример для Intel x86-64 (long mode)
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

message: db      'RAX = 84', '$'
";
                }

                return @"; Пример для Intel 8086
        org 100h

start:
        mov     ax, [A_IN]
        imul    word [B_IN]
        add     ax, 3
        adc     dx, 0
        idiv    word [D_IN]
        mov     cx, [A_IN]
        sub     ax, cx
        mov     [F_RES], ax
        mov     dx, T1
        mov     ah, 09h
        int     21h
        mov     ax, [F_RES]
        add     ax, 30h
        mov     [T2], ax
        mov     dx, T2
        mov     ah, 09h
        int     21h
        mov     ax, 4C00h
        int     21h

A_IN:   dw      5
B_IN:   dw      7
D_IN:   dw      3
F_RES:  dw      0
T1:     db      'F = ', '$'
T2:     db      0, 0, '$'
";
            }
        }

        // ------------------------------------------------------------------
        // commands
        // ------------------------------------------------------------------

        private void AssembleProgram()
        {
            ClearConsole();
            _editor.SetErrorLine(null);

            string source = _editor.Code;
            string directory = _filePath != null ? Path.GetDirectoryName(Path.GetFullPath(_filePath)) : null;

            if (_kind == ArchitectureKind.X64)
            {
                X64AssembleResult result = X64Assembler.Assemble(source, 0x00400000, directory);
                foreach (AssemblerError error in result.Errors)
                    AppendConsole("Строка " + error.LineNumber + ": " + error.Message + Environment.NewLine);
                if (!result.Success)
                {
                    if (result.Errors.Count > 0)
                        _editor.SetErrorLine(result.Errors[0].LineNumber);
                    _status.Text = "Ошибок: " + result.Errors.Count;
                    _assemblyFailed = true;
                    return;
                }

                _assembly64 = result;
                _memory64 = new X64Memory();
                _console = new I8086Console();
                _cpu64 = new X64Cpu(_memory64, _console);
                _cpu64.LoadProgram(result.Image, result.Origin);
                _status.Text = "Собрано: " + result.Image.Length + " байт";
            }
            else
            {
                I8086AssembleResult result = I8086Assembler.Assemble(source, 0x0100, directory);
                foreach (AssemblerError error in result.Errors)
                    AppendConsole("Строка " + error.LineNumber + ": " + error.Message + Environment.NewLine);
                if (!result.Success)
                {
                    if (result.Errors.Count > 0)
                        _editor.SetErrorLine(result.Errors[0].LineNumber);
                    _status.Text = "Ошибок: " + result.Errors.Count;
                    _assemblyFailed = true;
                    return;
                }

                _assembly = result;
                _memory = new I8086Memory();
                _console = new I8086Console();
                _cpu = new I8086Cpu(_memory, _console);
                _cpu.LoadProgram(result.Image, 0x0000, result.Origin);
                _status.Text = "Собрано: " + result.Image.Length + " байт";
            }

            _assemblyFailed = false;
            _assembledSource = source;
            _assembledBytes = _kind == ArchitectureKind.X64
                ? (_assembly64 != null ? _assembly64.Image.Length : 0)
                : (_assembly != null ? _assembly.Image.Length : 0);
            UpdateBreakpointAddresses();
            _status.Text = "Собрано: " + _assembledBytes + " байт · точек: " + _breakpoints.Count;
            RefreshPanels();
        }

        private void RunProgram()
        {
            // пересобираем только если текст программы изменился
            if (_editor.Code != _assembledSource)
                AssembleProgram();

            if (_assemblyFailed)
            {
                AppendConsole("Сборка не удалась — исправьте ошибки и нажмите «Собрать»." +
                    Environment.NewLine);
                return;
            }

            int executed = 0;
            bool stopped = false;
            ulong stopAddress = 0;

            if (_kind == ArchitectureKind.X64)
            {
                while (executed < MaxSteps)
                {
                    ulong pc = _cpu64.State.RIP;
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

                    if (!_cpu64.Step())
                        break;
                    executed++;
                }

                string text = _cpu64.Console.Output;
                if (!string.IsNullOrEmpty(text))
                    AppendConsole(text + Environment.NewLine);
                if (!string.IsNullOrEmpty(_cpu64.Fault))
                    AppendConsole("Ошибка: " + _cpu64.Fault + Environment.NewLine);
            }
            else
            {
                while (executed < MaxSteps)
                {
                    ushort pc = _cpu.State.IP;
                    if (pc == (ushort)_skipBreakpoint)
                    {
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

                string text = _cpu.Console.Output;
                if (!string.IsNullOrEmpty(text))
                    AppendConsole(text + Environment.NewLine);
            }

            if (stopped)
            {
                _skipBreakpoint = (long)stopAddress;
                AppendConsole("Останов на точке останова: " +
                    stopAddress.ToString(_kind == ArchitectureKind.X64 ? "X8" : "X4") + "h" + Environment.NewLine);
            }

            AppendConsole("Выполнено команд: " + executed + Environment.NewLine);
            RefreshPanels();
        }

        private void StepOnce()
        {
            if (_editor.Code != _assembledSource)
                AssembleProgram();

            if (_assemblyFailed)
            {
                AppendConsole("Сборка не удалась — исправьте ошибки и нажмите «Собрать»." +
                    Environment.NewLine);
                return;
            }
            if (_kind == ArchitectureKind.X64)
                _cpu64.Step();
            else
                _cpu.Step();
            RefreshPanels();
        }

        private void ResetMachine()
        {
            ClearConsole();
            _skipBreakpoint = -1;
            AssembleProgram();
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
            _status.Text = "Собрано: " + _assembledBytes + " байт · точек: " + _breakpoints.Count;
            string note = added ? "Точка останова · строка " : "Точка останова снята · строка ";
            if (added && !_breakpoints.HasCode(line))
                note = "Строка без машинного кода · точка останова не сработает · строка ";

            AppendConsole(note + line + Environment.NewLine);
        }

        /// <summary>Maps the marked lines to the addresses of the last assembly.</summary>
        private void UpdateBreakpointAddresses()
        {
            _breakpoints.MapAddresses(line =>
            {
                if (_kind == ArchitectureKind.X64)
                {
                    if (_assembly64 == null)
                        return null;

                    foreach (X64ListingLine item in _assembly64.Listing)
                    {
                        if (item.HasAddress && item.LineNumber == line)
                            return item.Offset;
                    }

                    return null;
                }

                if (_assembly == null)
                    return null;

                foreach (I8086ListingLine item in _assembly.Listing)
                {
                    if (item.HasAddress && item.LineNumber == line)
                        return (ulong)item.Offset;
                }

                return null;
            });
        }

        private async Task OpenFileAsync()
        {
            string path = await _files.OpenFileAsync(new FileDialogRequest
            {
                Title = "Открыть программу",
                Filter = "Исходный текст (*.asm)|*.asm;*.ASM|Все файлы (*.*)|*.*",
                CheckFileExists = true
            });

            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                _editor.Code = File.ReadAllText(path);
                _filePath = path;
                AssembleProgram();
            }
            catch (Exception failure)
            {
                _consoleView.Text += "Не удалось открыть файл: " + failure.Message + Environment.NewLine;
            }
        }

        private async Task SaveFileAsync()
        {
            string path = await _files.SaveFileAsync(new FileDialogRequest
            {
                Title = "Сохранить программу",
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
                AppendConsole("Сохранено: " + path + Environment.NewLine);
            }
            catch (Exception failure)
            {
                _consoleView.Text += "Не удалось сохранить файл: " + failure.Message + Environment.NewLine;
            }
        }

        /// <summary>
        /// Decodes the machine code of the assembled program back into
        /// instructions.
        /// </summary>
        private void ShowMachineCode()
        {
            AssembleProgram();

            StringBuilder builder = new StringBuilder();
            builder.Append(Environment.NewLine).AppendLine("Машинный код (сплошной разбор):");

            if (_kind == ArchitectureKind.X64)
            {
                if (_assembly64 == null)
                    return;

                byte[] image = _assembly64.Image;
                int offset = 0;
                while (offset < image.Length)
                {
                    DecodedInstruction instruction = X64Disassembler.Decode(
                        image, offset, _assembly64.Origin + (ulong)offset);
                    builder.Append(instruction.Address.ToString("X8")).Append("h  ");
                    builder.Append(instruction.BytesText).Append(' ');
                    builder.Append(instruction.Text).Append(Environment.NewLine);
                    offset += Math.Max(1, instruction.Length);
                }
            }
            else
            {
                if (_assembly == null)
                    return;

                byte[] image = _assembly.Image;
                int offset = 0;
                while (offset < image.Length)
                {
                    DecodedInstruction instruction = I8086Disassembler.Decode(
                        image, offset, (ushort)(_assembly.Origin + offset));
                    builder.Append(instruction.Address.ToString("X4")).Append("h  ");
                    builder.Append(instruction.BytesText).Append(' ');
                    builder.Append(instruction.Text).Append(Environment.NewLine);
                    offset += Math.Max(1, instruction.Length);
                }
            }

            AppendConsole(builder.ToString());
        }

        private void ShowDisassembly()
        {
            AssembleProgram();

            StringBuilder builder = new StringBuilder();
            if (_kind == ArchitectureKind.X64)
            {
                if (_assembly64 == null)
                    return;
                foreach (X64ListingLine line in _assembly64.Listing)
                {
                    if (!line.HasAddress || line.Bytes.Length == 0)
                        continue;
                    builder.Append(line.Offset.ToString("X8")).Append("h  ");
                    foreach (byte b in line.Bytes)
                        builder.Append(b.ToString("X2")).Append(' ');
                    builder.Append(' ').Append(line.Source.Trim()).Append(Environment.NewLine);
                }
            }
            else
            {
                if (_assembly == null)
                    return;
                foreach (I8086ListingLine line in _assembly.Listing)
                {
                    if (!line.HasAddress || line.Bytes.Length == 0)
                        continue;
                    builder.Append(line.Offset.ToString("X4")).Append("h  ");
                    foreach (byte b in line.Bytes)
                        builder.Append(b.ToString("X2")).Append(' ');
                    builder.Append(' ').Append(line.Source.Trim()).Append(Environment.NewLine);
                }
            }

            AppendConsole(Environment.NewLine + "Дизассемблирование:" + Environment.NewLine + builder);
        }

        // ------------------------------------------------------------------

        private void RefreshPanels()
        {
            if (_kind == ArchitectureKind.X64)
            {
                X64CpuState state = _cpu64.State;
                for (int i = 0; i < 16; i++)
                    _registerValues[i].Text = state.GetGpr(i).ToString("X") + "h";
                _registerValues[16].Text = state.RIP.ToString("X") + "h";
                _registerValues[17].Text = state.Flags.ToString("X4") + "h";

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
                    _flagValues[i].Foreground = AppTheme.Brush(flags[i] ? AppTheme.Green : AppTheme.TextDim);
                }

                _memoryView.Text = BuildMemoryDump64(state.RIP);
                ApplyMemoryHighlight();
            }
            else
            {
                I8086CpuState state = _cpu.State;
                ushort[] registers =
                {
                    state.AX, state.CX, state.DX, state.BX,
                    state.SP, state.BP, state.SI, state.DI
                };
                for (int i = 0; i < 8; i++)
                    _registerValues[i].Text = registers[i].ToString("X") + "h";
                _registerValues[8].Text = state.IP.ToString("X") + "h";
                _registerValues[9].Text = state.Flags.ToString("X4") + "h";

                ushort[] segments = { state.CS, state.DS, state.ES, state.SS };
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
                    _flagValues[i].Foreground = AppTheme.Brush(flags[i] ? AppTheme.Green : AppTheme.TextDim);
                }

                _memoryView.Text = BuildMemoryDump16(state.IP);
                ApplyMemoryHighlight();
            }
        }

        private GridSplitter MakeColumnSplitter(Action onDragStart)
        {
            var splitter = new GridSplitter
            {
                ResizeDirection = GridResizeDirection.Columns,
                ShowsPreview = true,
                Background = AppTheme.Brush(AppTheme.BorderSoft)
            };
            splitter.PointerPressed += (sender, args) => onDragStart();
            splitter.PointerReleased += (sender, args) => SaveArchLayoutState();
            return splitter;
        }

        private GridSplitter MakeRowSplitter()
        {
            var splitter = new GridSplitter
            {
                ResizeDirection = GridResizeDirection.Rows,
                ShowsPreview = true,
                Background = AppTheme.Brush(AppTheme.BorderSoft)
            };
            splitter.PointerReleased += (sender, args) => SaveArchLayoutState();
            return splitter;
        }

        private void SaveArchLayoutState()
        {
            if (_rootGrid == null) return;

            MikroLabSettings.StudioLayoutSettings layout = MikroLabSettings.LoadLayout();
            double width = _rootGrid.Bounds.Width;
            if (width > 0)
                layout.ArchSplitFraction = _rootGrid.ColumnDefinitions[0].ActualWidth / width;
            if (_inspectorGrid != null && _inspectorGrid.RowDefinitions[4].Height.IsAbsolute)
                layout.ArchOutputHeight = (int)_inspectorGrid.RowDefinitions[4].Height.Value;
            if (_leftGrid != null && _leftGrid.RowDefinitions[3].Height.IsAbsolute)
                layout.ArchConsoleHeight = (int)_leftGrid.RowDefinitions[3].Height.Value;
            MikroLabSettings.SaveLayout(layout);
        }

        private static TextBox MakeSmallBox(string text, double width)
        {
            return new TextBox
            {
                Text = text,
                Width = width,
                Height = 26,
                Background = AppTheme.Brush(AppTheme.EditorBackground),
                Foreground = AppTheme.Brush(AppTheme.Text),
                BorderBrush = AppTheme.Brush(AppTheme.Border),
                BorderThickness = new Thickness(1),
                FontFamily = AppTheme.MonoFamily,
                FontSize = AppTheme.MonoSmallSize,
                Padding = new Thickness(6, 3),
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private static UiButton MakeSmallButton(string text, Action action, double width)
        {
            var button = new UiButton
            {
                Text = text,
                Kind = UiButtonKind.Ghost,
                Width = width,
                Height = 26,
                FontSize = AppTheme.SmallSize,
                VerticalAlignment = VerticalAlignment.Center
            };
            button.Click += action;
            return button;
        }

        private Control BuildMemoryCard()
        {
            var layout = new Grid
            {
                RowDefinitions = RowDefinitions.Parse("Auto,*"),
                RowSpacing = 4
            };

            var toolbar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6
            };

            _gotoBox = MakeSmallBox(_kind == ArchitectureKind.X64 ? "400000" : "0100", 76);
            _gotoBox.KeyDown += (sender, args) =>
            {
                if (args.Key == Key.Enter) { GoToMemoryAddress(); args.Handled = true; }
            };
            toolbar.Children.Add(_gotoBox);
            toolbar.Children.Add(MakeSmallButton("Перейти", GoToMemoryAddress, 64));

            _searchBox = MakeSmallBox(_kind == ArchitectureKind.X64 ? "48 8B" : "3E 90", 92);
            _searchBox.KeyDown += (sender, args) =>
            {
                if (args.Key == Key.Enter) { FindNextInMemory(); args.Handled = true; }
            };
            toolbar.Children.Add(_searchBox);
            toolbar.Children.Add(MakeSmallButton("Найти", FindNextInMemory, 62));

            _followPc = new MikroLab.Studio.Controls.ToggleSwitch
            {
                Text = _kind == ArchitectureKind.X64 ? "За RIP" : "За IP",
                Checked = true,
                Width = 92,
                Height = 26,
                VerticalAlignment = VerticalAlignment.Center
            };
            _followPc.CheckedChanged += value =>
            {
                _followMemory = value;
                if (value) _highlightAddress = -1;
                RefreshPanels();
            };
            toolbar.Children.Add(_followPc);

            _memoryStatus = AppTheme.Label(string.Empty, AppTheme.TextMuted, AppTheme.SmallSize);
            _memoryStatus.VerticalAlignment = VerticalAlignment.Center;
            _memoryStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            toolbar.Children.Add(_memoryStatus);

            layout.Children.Add(toolbar);
            layout.Children.Add(_memoryView);
            Grid.SetRow(_memoryView, 1);
            return MakeCard("Память", layout);
        }

        private void GoToMemoryAddress()
        {
            string text = (_gotoBox.Text ?? string.Empty).Trim().TrimEnd('h', 'H');
            if (_kind == ArchitectureKind.X64)
            {
                if (!ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong address))
                {
                    SetMemoryStatus("Адрес — hex, например 400000", AppTheme.Red);
                    return;
                }
                _memoryTop64 = address;
            }
            else
            {
                if (!int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int address))
                {
                    SetMemoryStatus("Адрес — hex, например 0100", AppTheme.Red);
                    return;
                }
                _memoryTop16 = address;
            }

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

            if (_kind == ArchitectureKind.X64)
            {
                if (!FindNextInSparseMemory(pattern, out ulong found))
                {
                    _lastFound64 = -1;
                    SetMemoryStatus("Не найдено: " + BitConverter.ToString(pattern).Replace("-", " "), AppTheme.Amber);
                    return;
                }

                _lastFound64 = (long)found;
                _memoryTop64 = found >= 16 ? found - 16 : 0;
                _highlightAddress = (long)found;
                SetMemoryStatus("Найдено: " + found.ToString("X8") + "h", AppTheme.Green);
            }
            else
            {
                int found = MemorySearch.FindNext(_memory.Capture(), pattern, (int)_lastFound16);
                if (found < 0)
                {
                    _lastFound16 = -1;
                    SetMemoryStatus("Не найдено: " + BitConverter.ToString(pattern).Replace("-", " "), AppTheme.Amber);
                    return;
                }

                _lastFound16 = found;
                _memoryTop16 = Math.Max(0, found - 16);
                _highlightAddress = found;
                SetMemoryStatus("Найдено: " + found.ToString("X6") + "h", AppTheme.Green);
            }

            _followMemory = false;
            if (_followPc != null) _followPc.Checked = false;
            RefreshPanels();
        }

        private bool FindNextInSparseMemory(byte[] pattern, out ulong address)
        {
            X64MemorySnapshot snapshot = _memory64.Capture();
            var order = new int[snapshot.PageNumbers.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, (a, b) => snapshot.PageNumbers[a].CompareTo(snapshot.PageNumbers[b]));

            ulong start = _lastFound64 < 0 ? 0UL : (ulong)_lastFound64 + 1;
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

        private void SetMemoryStatus(string text, Avalonia.Media.Color color)
        {
            if (_memoryStatus == null) return;
            _memoryStatus.Foreground = AppTheme.Brush(color);
            _memoryStatus.Text = text;
        }

        private void ApplyMemoryHighlight()
        {
            if (_highlightAddress < 0) return;

            long dumpStart = _kind == ArchitectureKind.X64 ? (long)_dumpStart64 : _dumpStart16;
            if (_highlightAddress < dumpStart || _highlightAddress >= dumpStart + 12 * 16) return;

            string text = _memoryView.Text ?? string.Empty;
            int newline = text.IndexOf('\n');
            if (newline < 0) return;
            int lineLength = newline + 1;

            int offset = (int)(_highlightAddress - dumpStart);
            int line = offset / 16;
            int column = offset % 16;
            int position = line * lineLength + (_kind == ArchitectureKind.X64 ? 10 : 6) + column * 3;
            if (position + 2 > text.Length) return;

            _memoryView.SelectionBrush = AppTheme.Brush(AppTheme.Amber);
            _memoryView.SelectionStart = position;
            _memoryView.SelectionEnd = position + 2;
        }

        private async Task EditRegisterAsync(int index)
        {
            Window owner = TopLevel.GetTopLevel(this) as Window;
            if (_kind == ArchitectureKind.X64)
            {
                if (index < 16)
                {
                    ulong? value = await RegisterEditDialog.ShowAsync64(owner, Register64Names[index], _cpu64.State.GetGpr(index));
                    if (value.HasValue) _cpu64.State.SetGpr(index, value.Value);
                }
                else if (index == 16)
                {
                    ulong? value = await RegisterEditDialog.ShowAsync64(owner, "RIP", _cpu64.State.RIP);
                    if (value.HasValue) _cpu64.State.RIP = value.Value;
                }
                else
                {
                    ushort? value = await RegisterEditDialog.ShowAsync(owner, "RFLAGS", _cpu64.State.Flags, 4);
                    if (value.HasValue) _cpu64.State.Flags = value.Value;
                }
            }
            else
            {
                string name = index < Register16Names.Length ? Register16Names[index] : (index == 8 ? "IP" : "FLAGS");
                ushort? value = await RegisterEditDialog.ShowAsync(owner, name, GetRegister16(index), 4);
                if (value.HasValue) SetRegister16(index, value.Value);
            }

            RefreshPanels();
        }

        private ushort GetRegister16(int index)
        {
            I8086CpuState state = _cpu.State;
            switch (index)
            {
                case 0: return state.AX;
                case 1: return state.CX;
                case 2: return state.DX;
                case 3: return state.BX;
                case 4: return state.SP;
                case 5: return state.BP;
                case 6: return state.SI;
                case 7: return state.DI;
                case 8: return state.IP;
                default: return state.Flags;
            }
        }

        private void SetRegister16(int index, ushort value)
        {
            I8086CpuState state = _cpu.State;
            switch (index)
            {
                case 0: state.AX = value; break;
                case 1: state.CX = value; break;
                case 2: state.DX = value; break;
                case 3: state.BX = value; break;
                case 4: state.SP = value; break;
                case 5: state.BP = value; break;
                case 6: state.SI = value; break;
                case 7: state.DI = value; break;
                case 8: state.IP = value; break;
                default: state.Flags = value; break;
            }
        }

        private Control BuildOutputCard()
        {
            var layout = new Grid
            {
                RowDefinitions = RowDefinitions.Parse("*,Auto"),
                RowSpacing = 4
            };
            layout.Children.Add(_consoleView);

            var inputRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6
            };

            var inputLabel = AppTheme.Label("Ввод:", AppTheme.TextMuted, AppTheme.SmallSize);
            inputLabel.VerticalAlignment = VerticalAlignment.Center;
            inputRow.Children.Add(inputLabel);

            _inputBox = MakeSmallBox(string.Empty, 190);
            _inputBox.KeyDown += (sender, args) =>
            {
                if (args.Key == Key.Enter) { SendConsoleInput(); args.Handled = true; }
            };
            ToolTip.SetTip(_inputBox, "Строка для DOS-программы (INT 21h): Enter — отправить");
            inputRow.Children.Add(_inputBox);
            inputRow.Children.Add(MakeSmallButton("Отправить", SendConsoleInput, 92));

            _inputStatus = AppTheme.Label(string.Empty, AppTheme.TextMuted, AppTheme.SmallSize);
            _inputStatus.VerticalAlignment = VerticalAlignment.Center;
            _inputStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            inputRow.Children.Add(_inputStatus);

            layout.Children.Add(inputRow);
            Grid.SetRow(inputRow, 1);
            return MakeCard("Вывод программы (DOS)", layout);
        }

        private void SendConsoleInput()
        {
            string line = _inputBox.Text ?? string.Empty;
            foreach (char c in line)
                _console.InjectKey(c);
            _console.InjectKey('\r');

            _inputBox.Text = string.Empty;
            _inputBox.Focus();
            _inputStatus.Text = "Отправлено: " + (line.Length + 1) + " симв. — нажмите «Выполнить»";
        }

        private string BuildMemoryDump16(int ip)
        {
            StringBuilder builder = new StringBuilder();
            int start = _followMemory ? Math.Max(0, ip - 16) : Math.Max(0, _memoryTop16);
            _dumpStart16 = start;
            for (int row = 0; row < 12; row++)
            {
                int address = start + row * 16;
                builder.Append(address.ToString("X4")).Append('h');
                for (int i = 0; i < 16; i++)
                    builder.Append(' ').Append(_memory.ReadByte((ushort)(address + i)).ToString("X2"));
                builder.Append("  ");
                for (int i = 0; i < 16; i++)
                {
                    byte value = _memory.ReadByte((ushort)(address + i));
                    builder.Append(value >= 32 && value < 127 ? (char)value : '.');
                }

                builder.Append(Environment.NewLine);
            }

            return builder.ToString();
        }

        private string BuildMemoryDump64(ulong rip)
        {
            StringBuilder builder = new StringBuilder();
            ulong start = _followMemory ? (rip >= 16 ? rip - 16 : 0UL) : _memoryTop64;
            _dumpStart64 = start;
            for (int row = 0; row < 12; row++)
            {
                ulong address = start + (ulong)(row * 16);
                builder.Append(address.ToString("X8")).Append('h');
                for (int i = 0; i < 16; i++)
                    builder.Append(' ').Append(_memory64.ReadByte(address + (ulong)i).ToString("X2"));
                builder.Append("  ");
                for (int i = 0; i < 16; i++)
                {
                    byte value = _memory64.ReadByte(address + (ulong)i);
                    builder.Append(value >= 32 && value < 127 ? (char)value : '.');
                }

                builder.Append(Environment.NewLine);
            }

            return builder.ToString();
        }
    }
}

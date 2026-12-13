using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using MikroLab.Core.Machine;
using MikroLab.Presentation;

namespace MikroLab.App.Controls
{
    /// <summary>
    /// Virtual hex viewer: only visible rows are painted, so the full 64K
    /// memory map costs nothing until it is scrolled into view. The row width
    /// adapts to the panel: 16 bytes when there is room, 8 in the narrow
    /// Studio inspector.
    /// </summary>
    internal sealed class HexViewer : Control
    {
        private const int HeaderHeight = 26;
        private const int RowHeight = 22;

        private readonly VScrollBar _scroll;
        private byte[] _memory = new byte[65536];
        private ushort _pc;
        private ushort _topAddress;
        private int _selectedAddress = -1;
        private bool _followPc = true;
        private int _columns = 16;
        private int _charWidth = 8;
        private bool _updatingScroll;
        private int _nibbleHigh = -1;
        private int _highlightStart = -1;
        private int _highlightLength;

        public event Action<ushort, byte> ByteEditRequested;
        public event Action<ushort, byte> CellSelected;

        public bool FollowPc
        {
            get => _followPc;
            set
            {
                _followPc = value;
                if (value) ScrollToAddress(_pc);
            }
        }

        public ushort TopAddress => _topAddress;
        public ushort SelectedAddress => _selectedAddress >= 0 ? (ushort)_selectedAddress : (ushort)0;
        public int RawSelectedAddress => _selectedAddress;
        public byte SelectedByte => GetByte(SelectedAddress);

        public byte GetByte(ushort address) => _memory != null && address < _memory.Length ? _memory[address] : (byte)0;

        public byte[] GetMemorySnapshot() => _memory;

        public void SetByteLocal(ushort address, byte value)
        {
            if (_memory != null && address < _memory.Length)
            {
                _memory[address] = value;
                Invalidate();
            }
        }

        public HexViewer()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);
            BackColor = AppTheme.Surface;
            Font = AppTheme.MonoSmall;
            TabStop = true;

            _scroll = new VScrollBar
            {
                Dock = DockStyle.Right,
                Width = 14,
                SmallChange = 1,
                LargeChange = 10
            };
            _scroll.ValueChanged += (sender, args) =>
            {
                if (_updatingScroll) return;
                _topAddress = (ushort)(_scroll.Value * _columns);
                _followPc = false;
                Invalidate();
            };
            Controls.Add(_scroll);
            RecomputeColumns();
            UpdateScrollRange();
        }

        public void UpdateSnapshot(MachineSnapshot snapshot)
        {
            if (snapshot == null) return;
            _memory = snapshot.Memory ?? _memory;
            _pc = snapshot.PC;
            if (_followPc)
            {
                ScrollToAddress(_pc);
            }
            Invalidate();
        }

        public void GoTo(ushort address)
        {
            _selectedAddress = address;
            _followPc = false;
            _topAddress = AlignDown(address);
            SyncScroll();
            Invalidate();
            if (_memory != null && address < _memory.Length)
            {
                CellSelected?.Invoke(address, _memory[address]);
            }
        }

        public void ScrollToAddress(ushort address)
        {
            _topAddress = AlignDown(address);
            SyncScroll();
            Invalidate();
        }

        public void SetSearchHighlight(int start, int length)
        {
            _highlightStart = length > 0 && start >= 0 ? start : -1;
            _highlightLength = length > 0 ? length : 0;
            Invalidate();
        }

        public void ClearSearchHighlight() => SetSearchHighlight(-1, 0);

        private ushort AlignDown(ushort address)
        {
            return (ushort)(address - (address % _columns));
        }

        private int VisibleRows => Math.Max(1, (Height - HeaderHeight) / RowHeight);

        private void RecomputeColumns()
        {
            if (Font == null) return;

            int tenChars = TextRenderer.MeasureText("0000000000", Font).Width - TextRenderer.MeasureText("", Font).Width;
            _charWidth = Math.Max(6, tenChars / 10);
            int available = Math.Max(120, Width - _scroll.Width - 16);

            int chosen = 4;
            foreach (int candidate in new[] { 16, 8, 4 })
            {
                int required = 10 + _charWidth * 5 + _charWidth * 3 * candidate + 12 + _charWidth * candidate;
                if (available >= required)
                {
                    chosen = candidate;
                    break;
                }
            }

            if (chosen == _columns) return;
            _columns = chosen;
            _topAddress = AlignDown(_topAddress);
            UpdateScrollRange();
        }

        private void UpdateScrollRange()
        {
            int totalRows = 65536 / _columns;
            _updatingScroll = true;
            try
            {
                _scroll.Minimum = 0;
                _scroll.Maximum = Math.Max(0, totalRows - 1);
                _scroll.LargeChange = Math.Max(1, Math.Min(VisibleRows, totalRows));
                _scroll.SmallChange = 1;

                int row = _topAddress / _columns;
                if (row < _scroll.Minimum) row = _scroll.Minimum;
                if (row > _scroll.Maximum) row = _scroll.Maximum;
                if (_scroll.Value != row) _scroll.Value = row;
            }
            finally
            {
                _updatingScroll = false;
            }
        }

        private void SyncScroll()
        {
            int row = _topAddress / _columns;
            if (row < _scroll.Minimum) row = _scroll.Minimum;
            if (row > _scroll.Maximum) row = _scroll.Maximum;
            if (_scroll.Value == row) return;

            _updatingScroll = true;
            try
            {
                _scroll.Value = row;
            }
            finally
            {
                _updatingScroll = false;
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RecomputeColumns();
            UpdateScrollRange();
            SyncScroll();
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int delta = e.Delta > 0 ? -3 : 3;
            int value = Math.Max(_scroll.Minimum, Math.Min(_scroll.Maximum, _scroll.Value + delta));
            _scroll.Value = value;
            _followPc = false;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (!TryAddressAt(e.X, e.Y, out ushort address)) return;

            _selectedAddress = address;
            Invalidate();
            if (_memory != null && address < _memory.Length)
            {
                CellSelected?.Invoke(address, _memory[address]);
            }

            if (e.Clicks >= 2)
            {
                ByteEditRequested?.Invoke(address, _memory[address]);
            }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (_selectedAddress < 0) return;

            char c = char.ToUpperInvariant(e.KeyChar);
            if (Uri.IsHexDigit(c))
            {
                // Type two hex digits directly over a selected byte.
                if (_nibbleHigh < 0)
                {
                    _nibbleHigh = Convert.ToInt32(c.ToString(), 16);
                }
                else
                {
                    int value = (_nibbleHigh << 4) | Convert.ToInt32(c.ToString(), 16);
                    _nibbleHigh = -1;
                    ByteEditRequested?.Invoke((ushort)_selectedAddress, (byte)value);
                }
                e.Handled = true;
            }
            else if (e.KeyChar == (char)Keys.Enter)
            {
                ByteEditRequested?.Invoke((ushort)_selectedAddress, _memory[_selectedAddress]);
                e.Handled = true;
            }
            else
            {
                _nibbleHigh = -1;
            }
        }

        private bool TryAddressAt(int x, int y, out ushort address)
        {
            address = 0;
            if (y < HeaderHeight) return false;

            int bytesX = 10 + _charWidth * 6;
            int asciiX = bytesX + _charWidth * 3 * _columns + 12;
            int row = (y - HeaderHeight) / RowHeight;
            int top = _topAddress + row * _columns;
            if (top >= 65536) return false;

            if (x < bytesX)
            {
                address = AlignDown((ushort)top);
                return true;
            }

            if (x < asciiX)
            {
                int column = (x - bytesX) / (_charWidth * 3);
                if (column >= 0 && column < _columns)
                {
                    address = (ushort)(top + column);
                    return true;
                }
            }
            else
            {
                int column = (x - asciiX) / _charWidth;
                if (column >= 0 && column < _columns && asciiX + column * _charWidth < Width - _scroll.Width)
                {
                    address = (ushort)(top + column);
                    return true;
                }
            }

            return false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            graphics.Clear(AppTheme.Surface);

            int addressX = 10;
            int bytesX = addressX + _charWidth * 6;
            int asciiX = bytesX + _charWidth * 3 * _columns + 12;
            int lineHeight = RowHeight;

            using (var headerBrush = new SolidBrush(AppTheme.SurfaceRaised))
            {
                graphics.FillRectangle(headerBrush, 0, 0, Width, HeaderHeight);
            }
            using (var borderPen = new Pen(AppTheme.BorderSoft))
            {
                graphics.DrawLine(borderPen, 0, HeaderHeight - 1, Width, HeaderHeight - 1);
            }

            TextRenderer.DrawText(graphics, "АДРЕС", Font, new Point(addressX, 5), AppTheme.TextMuted);
            for (int i = 0; i < _columns; i++)
            {
                TextRenderer.DrawText(
                    graphics,
                    i.ToString("X2"),
                    Font,
                    new Point(bytesX + i * _charWidth * 3, 5),
                    AppTheme.TextDim);
            }
            TextRenderer.DrawText(graphics, "ASCII", Font, new Point(asciiX, 5), AppTheme.TextDim);

            int rows = VisibleRows + 1;
            int pcRow = _pc / _columns;
            int topRow = _topAddress / _columns;

            for (int r = 0; r < rows; r++)
            {
                int row = topRow + r;
                if (row >= 65536 / _columns) break;

                int y = HeaderHeight + r * lineHeight;
                int baseAddress = row * _columns;

                if (row == pcRow)
                {
                    using (var pcBrush = new SolidBrush(Color.FromArgb(31, 48, 83)))
                    {
                        graphics.FillRectangle(pcBrush, 0, y, Width - _scroll.Width, lineHeight);
                    }
                }
                else if ((row & 1) == 1)
                {
                    using (var stripe = new SolidBrush(Color.FromArgb(27, 30, 38)))
                    {
                        graphics.FillRectangle(stripe, 0, y, Width - _scroll.Width, lineHeight);
                    }
                }

                TextRenderer.DrawText(
                    graphics,
                    baseAddress.ToString("X4"),
                    Font,
                    new Point(addressX, y + 2),
                    AppTheme.Cyan);

                for (int i = 0; i < _columns; i++)
                {
                    int address = baseAddress + i;
                    byte value = _memory[address];
                    Color color = value == 0 ? AppTheme.TextDim : AppTheme.Text;
                    if (address == _pc) color = AppTheme.Cyan;
                    if (address == _selectedAddress) color = AppTheme.Amber;

                    if (_highlightStart >= 0 && address >= _highlightStart &&
                        address < _highlightStart + _highlightLength)
                    {
                        using (var highlightBrush = new SolidBrush(Color.FromArgb(74, 58, 24)))
                        {
                            graphics.FillRectangle(
                                highlightBrush,
                                bytesX + i * _charWidth * 3 - 2,
                                y + 1,
                                _charWidth * 2 + 3,
                                lineHeight - 2);
                        }
                    }

                    TextRenderer.DrawText(
                        graphics,
                        value.ToString("X2"),
                        Font,
                        new Point(bytesX + i * _charWidth * 3, y + 2),
                        color);

                    if (address == _pc)
                    {
                        using (var pcPen = new Pen(AppTheme.Cyan, 1.5f))
                        {
                            graphics.DrawRectangle(pcPen,
                                bytesX + i * _charWidth * 3 - 2,
                                y + 1,
                                _charWidth * 2 + 3,
                                lineHeight - 2);
                        }
                    }

                    if (address == _selectedAddress)
                    {
                        using (var pen = new Pen(AppTheme.Amber, 1.5f))
                        {
                            graphics.DrawRectangle(pen,
                                bytesX + i * _charWidth * 3 - 2,
                                y + 1,
                                _charWidth * 2 + 3,
                                lineHeight - 2);
                        }
                    }
                }

                char[] ascii = new char[_columns];
                for (int i = 0; i < _columns; i++)
                {
                    byte value = _memory[baseAddress + i];
                    ascii[i] = value >= 32 && value <= 126 ? (char)value : '.';
                }
                TextRenderer.DrawText(
                    graphics,
                    new string(ascii),
                    Font,
                    new Point(asciiX, y + 2),
                    AppTheme.TextMuted);
            }
        }
    }

    /// <summary>Memory inspector with address navigation and direct byte editing.</summary>
    internal sealed class MemoryPanel : UserControl
    {
        private readonly HexViewer _hex;
        private readonly TextBox _addressBox;
        private readonly ToggleSwitch _followPc;
        private readonly TextBox _editAddressBox;
        private readonly TextBox _editByteBox;
        private readonly Label _infoLabel;
        private readonly TextBox _searchBox;
        private readonly Label _searchStatus;

        public event Action<ushort, byte> ByteWriteRequested;
        public event Action ClearMemoryRequested;

        private MachineSnapshot _snapshot;

        public MemoryPanel()
        {
            BackColor = AppTheme.Surface;

            // ---------------- Top Bar (Navigation) ----------------
            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 38,
                BackColor = AppTheme.Surface,
                Padding = new Padding(8, 5, 8, 5)
            };

            Label addressLabel = AppTheme.Label("Адрес", AppTheme.TextMuted, AppTheme.SmallFont);
            addressLabel.Location = new Point(8, 10);
            addressLabel.AutoSize = true;

            _addressBox = new TextBox
            {
                Text = "8000",
                Width = 56,
                BackColor = AppTheme.EditorBackground,
                ForeColor = AppTheme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = AppTheme.MonoSmall,
                Location = new Point(52, 7)
            };
            _addressBox.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Enter)
                {
                    args.SuppressKeyPress = true;
                    GoToAddress();
                }
            };

            var go = new UiButton
            {
                Text = "Перейти",
                Kind = UiButtonKind.Subtle,
                Width = 66,
                Height = 26,
                Location = new Point(114, 5)
            };
            go.Click += (sender, args) => GoToAddress();

            var prevPage = new UiButton
            {
                Text = "< -256",
                Kind = UiButtonKind.Ghost,
                Width = 58,
                Height = 26,
                Location = new Point(184, 5)
            };
            prevPage.Click += (sender, args) =>
            {
                ushort target = (ushort)Math.Max(0, _hex.TopAddress - 256);
                SetAddress(target);
            };

            var nextPage = new UiButton
            {
                Text = "+256 >",
                Kind = UiButtonKind.Ghost,
                Width = 58,
                Height = 26,
                Location = new Point(246, 5)
            };
            nextPage.Click += (sender, args) =>
            {
                ushort target = (ushort)Math.Min(65536 - 256, _hex.TopAddress + 256);
                SetAddress(target);
            };

            _followPc = new ToggleSwitch
            {
                Text = "Следить за PC",
                Checked = true,
                Width = 140,
                Height = 26,
                ForeColor = AppTheme.TextMuted,
                Font = AppTheme.SmallFont,
                Location = new Point(310, 5)
            };
            _followPc.CheckedChanged += (sender, args) => _hex.FollowPc = _followPc.Checked;

            topBar.Controls.Add(addressLabel);
            topBar.Controls.Add(_addressBox);
            topBar.Controls.Add(go);
            topBar.Controls.Add(prevPage);
            topBar.Controls.Add(nextPage);
            topBar.Controls.Add(_followPc);

            // ---------------- Jump Bar (Registers) ----------------
            var jumpBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 28,
                BackColor = AppTheme.Surface,
                Padding = new Padding(8, 2, 8, 4)
            };

            Label jumpLabel = AppTheme.Label("Перейти к:", AppTheme.TextMuted, AppTheme.SmallFont);
            jumpLabel.Location = new Point(8, 6);
            jumpLabel.AutoSize = true;
            jumpBar.Controls.Add(jumpLabel);

            int jumpX = 74;
            foreach (var pair in new[] { "PC", "HL", "DE", "BC", "SP" })
            {
                string target = pair;
                var button = new UiButton
                {
                    Text = target,
                    Kind = UiButtonKind.Ghost,
                    Width = 44,
                    Height = 22,
                    Font = AppTheme.SmallFont,
                    Location = new Point(jumpX, 3)
                };
                button.Click += (sender, args) => JumpToRegister(target);
                jumpBar.Controls.Add(button);
                jumpX += 48;
            }

            // ---------------- Search Bar (hex pattern) ----------------
            var searchBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 34,
                BackColor = AppTheme.Surface,
                Padding = new Padding(8, 2, 8, 4)
            };

            Label searchLabel = AppTheme.Label("Поиск:", AppTheme.TextMuted, AppTheme.SmallFont);
            searchLabel.Location = new Point(8, 10);
            searchLabel.AutoSize = true;
            searchBar.Controls.Add(searchLabel);

            _searchBox = new TextBox
            {
                Text = string.Empty,
                Width = 150,
                BackColor = AppTheme.EditorBackground,
                ForeColor = AppTheme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = AppTheme.MonoSmall,
                Location = new Point(54, 7)
            };
            _searchBox.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Enter)
                {
                    args.SuppressKeyPress = true;
                    FindNextSearch();
                }
            };
            searchBar.Controls.Add(_searchBox);

            var btnFindNext = new UiButton
            {
                Text = "Найти далее",
                Kind = UiButtonKind.Subtle,
                Width = 104,
                Height = 26,
                Location = new Point(210, 5)
            };
            btnFindNext.Click += (sender, args) => FindNextSearch();
            searchBar.Controls.Add(btnFindNext);

            _searchStatus = AppTheme.Label(string.Empty, AppTheme.TextMuted, AppTheme.SmallFont);
            _searchStatus.Location = new Point(322, 10);
            _searchStatus.AutoSize = true;
            searchBar.Controls.Add(_searchStatus);

            // ---------------- Bottom Bar (Cell Edit & Clear) ----------------
            var bottomBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 142,
                BackColor = AppTheme.SurfaceRaised,
                Padding = new Padding(10, 4, 10, 6)
            };

            Label sectionTitle = AppTheme.Label("--- ВВОД ЗНАЧЕНИЯ В ВЫБРАННУЮ ЯЧЕЙКУ ---", AppTheme.TextDim, AppTheme.SmallBoldFont);
            sectionTitle.Location = new Point(10, 4);
            sectionTitle.AutoSize = true;

            Label editAddrLabel = AppTheme.Label("Адрес:", AppTheme.TextMuted, AppTheme.SmallFont);
            editAddrLabel.Location = new Point(10, 28);
            editAddrLabel.AutoSize = true;

            _editAddressBox = new TextBox
            {
                Text = "8000",
                Width = 54,
                BackColor = AppTheme.EditorBackground,
                ForeColor = AppTheme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = AppTheme.MonoSmall,
                Location = new Point(54, 25)
            };

            Label editByteLabel = AppTheme.Label("Байт (HEX):", AppTheme.TextMuted, AppTheme.SmallFont);
            editByteLabel.Location = new Point(116, 28);
            editByteLabel.AutoSize = true;

            _editByteBox = new TextBox
            {
                Text = "00",
                Width = 38,
                BackColor = AppTheme.EditorBackground,
                ForeColor = AppTheme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = AppTheme.MonoSmall,
                Location = new Point(190, 25)
            };
            _editByteBox.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Enter)
                {
                    args.SuppressKeyPress = true;
                    CommitWrite();
                }
            };

            var btnWrite = new UiButton
            {
                Text = "Записать (Write)",
                Kind = UiButtonKind.Primary,
                Width = 136,
                Height = 26,
                Location = new Point(236, 23)
            };
            btnWrite.Click += (sender, args) => CommitWrite();

            Label quickLabel = AppTheme.Label("Быстрый ввод:", AppTheme.TextMuted, AppTheme.SmallFont);
            quickLabel.Location = new Point(10, 56);
            quickLabel.AutoSize = true;

            var btn00 = new UiButton { Text = "00H", Kind = UiButtonKind.Secondary, Width = 48, Height = 23, Location = new Point(96, 53) };
            btn00.Click += (sender, args) => QuickWrite(0x00, true);

            var btnFF = new UiButton { Text = "FFH", Kind = UiButtonKind.Secondary, Width = 48, Height = 23, Location = new Point(148, 53) };
            btnFF.Click += (sender, args) => QuickWrite(0xFF, true);

            var btnInc = new UiButton { Text = "+1", Kind = UiButtonKind.Secondary, Width = 42, Height = 23, Location = new Point(200, 53) };
            btnInc.Click += (sender, args) => QuickWrite(1, false);

            var btnDec = new UiButton { Text = "-1", Kind = UiButtonKind.Secondary, Width = 42, Height = 23, Location = new Point(246, 53) };
            btnDec.Click += (sender, args) => QuickWrite(-1, false);

            var btnNop = new UiButton { Text = "NOP (00)", Kind = UiButtonKind.Secondary, Width = 74, Height = 23, Location = new Point(292, 53) };
            btnNop.Click += (sender, args) => QuickWrite(0x00, true);

            _infoLabel = AppTheme.Label("Ячейка [8000H]: Значение 00H (Dec: 0, ASCII: '.')", AppTheme.Cyan, AppTheme.MonoSmall);
            _infoLabel.Location = new Point(10, 82);
            _infoLabel.AutoSize = true;

            var btnClearMem = new UiButton
            {
                Text = "Очистить всю память (Clear 64KB)",
                Kind = UiButtonKind.Danger,
                Width = 222,
                Height = 26,
                Location = new Point(10, 107)
            };
            btnClearMem.Click += (sender, args) =>
            {
                var res = MessageBox.Show(
                    FindForm(),
                    "Очистить все 64 КБ памяти (заполнить нулями 00h)?",
                    "Очистка памяти",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (res == DialogResult.Yes)
                {
                    ClearMemoryRequested?.Invoke();
                }
            };

            var btnGoPc = new UiButton
            {
                Text = "Перейти к адресу PC",
                Kind = UiButtonKind.Subtle,
                Width = 156,
                Height = 26,
                Location = new Point(238, 107)
            };
            btnGoPc.Click += (sender, args) => JumpToRegister("PC");

            bottomBar.Controls.Add(sectionTitle);
            bottomBar.Controls.Add(editAddrLabel);
            bottomBar.Controls.Add(_editAddressBox);
            bottomBar.Controls.Add(editByteLabel);
            bottomBar.Controls.Add(_editByteBox);
            bottomBar.Controls.Add(btnWrite);
            bottomBar.Controls.Add(quickLabel);
            bottomBar.Controls.Add(btn00);
            bottomBar.Controls.Add(btnFF);
            bottomBar.Controls.Add(btnInc);
            bottomBar.Controls.Add(btnDec);
            bottomBar.Controls.Add(btnNop);
            bottomBar.Controls.Add(_infoLabel);
            bottomBar.Controls.Add(btnClearMem);
            bottomBar.Controls.Add(btnGoPc);

            // ---------------- Hex Viewer (Fill) ----------------
            _hex = new HexViewer { Dock = DockStyle.Fill };
            _hex.CellSelected += (addr, val) => UpdateInfo(addr, val);
            _hex.ByteEditRequested += (address, value) =>
            {
                if (TryPromptByte(address, value, out byte result))
                {
                    _hex.SetByteLocal(address, result);
                    UpdateInfo(address, result);
                    ByteWriteRequested?.Invoke(address, result);
                }
            };

            Controls.Add(_hex);
            Controls.Add(bottomBar);
            Controls.Add(searchBar);
            Controls.Add(jumpBar);
            Controls.Add(topBar);
        }

        public void UpdateSnapshot(MachineSnapshot snapshot)
        {
            _snapshot = snapshot;
            _hex.UpdateSnapshot(snapshot);
            ushort sel = _hex.SelectedAddress;
            byte val = _hex.GetByte(sel);
            UpdateInfo(sel, val);
        }

        private void CommitWrite()
        {
            string addrText = (_editAddressBox.Text ?? "").Trim().TrimEnd('h', 'H');
            string byteText = (_editByteBox.Text ?? "").Trim().TrimEnd('h', 'H');
            if (ushort.TryParse(addrText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort address) &&
                byte.TryParse(byteText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte value))
            {
                _hex.SetByteLocal(address, value);
                UpdateInfo(address, value);
                ByteWriteRequested?.Invoke(address, value);
            }
        }

        private void QuickWrite(int deltaOrDirect, bool direct)
        {
            string addrText = (_editAddressBox.Text ?? "").Trim().TrimEnd('h', 'H');
            if (!ushort.TryParse(addrText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort address))
            {
                address = _hex.SelectedAddress;
            }

            byte val;
            if (direct)
            {
                val = (byte)deltaOrDirect;
            }
            else
            {
                byte current = _hex.GetByte(address);
                val = (byte)(current + deltaOrDirect);
            }

            _editAddressBox.Text = address.ToString("X4");
            _editByteBox.Text = val.ToString("X2");
            _hex.SetByteLocal(address, val);
            UpdateInfo(address, val);
            ByteWriteRequested?.Invoke(address, val);
        }

        private void UpdateInfo(ushort address, byte value)
        {
            _editAddressBox.Text = address.ToString("X4");
            _editByteBox.Text = value.ToString("X2");
            char ascii = value >= 32 && value <= 126 ? (char)value : '.';
            _infoLabel.Text = $"Ячейка [{address:X4}H]: Значение {value:X2}H (Dec: {value}, ASCII: '{ascii}')";
        }

        private void JumpToRegister(string name)
        {
            if (_snapshot == null) return;
            ushort address = 0;
            switch (name)
            {
                case "PC": address = _snapshot.PC; break;
                case "HL": address = (ushort)((_snapshot.H << 8) | _snapshot.L); break;
                case "DE": address = (ushort)((_snapshot.D << 8) | _snapshot.E); break;
                case "BC": address = (ushort)((_snapshot.B << 8) | _snapshot.C); break;
                case "SP": address = _snapshot.SP; break;
            }
            SetAddress(address);
        }

        public void SetAddress(ushort address)
        {
            _addressBox.Text = address.ToString("X4");
            _hex.ClearSearchHighlight();
            _hex.GoTo(address);
        }

        public void SetFollowPc(bool follow)
        {
            _followPc.Checked = follow;
        }

        public void FocusSearch()
        {
            _searchBox.Focus();
            _searchBox.SelectAll();
        }

        public void SearchNext() => FindNextSearch();

        private void GoToAddress()
        {
            string text = (_addressBox.Text ?? string.Empty).Trim();
            text = text.TrimEnd('h', 'H');
            if (ushort.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort address))
            {
                _hex.ClearSearchHighlight();
                _hex.GoTo(address);
            }
        }

        private void FindNextSearch()
        {
            if (!MemorySearch.TryParseHexPattern(_searchBox.Text, out byte[] pattern))
            {
                _searchStatus.ForeColor = AppTheme.Red;
                _searchStatus.Text = "Некорректный HEX-шаблон";
                return;
            }

            byte[] memory = _snapshot?.Memory ?? _hex.GetMemorySnapshot();
            if (memory == null)
            {
                _searchStatus.ForeColor = AppTheme.Red;
                _searchStatus.Text = "Память недоступна";
                return;
            }

            int from = _hex.RawSelectedAddress;
            int found = MemorySearch.FindNext(memory, pattern, from);
            if (found < 0)
            {
                _hex.ClearSearchHighlight();
                _searchStatus.ForeColor = AppTheme.Amber;
                _searchStatus.Text = "Не найдено: " + (_searchBox.Text ?? string.Empty).Trim();
                return;
            }

            _hex.SetSearchHighlight(found, pattern.Length);
            _hex.GoTo((ushort)found);
            _searchStatus.ForeColor = AppTheme.Green;
            _searchStatus.Text = "Найдено: " + found.ToString("X4") + "h" +
                (from >= 0 && found <= from ? " (с начала)" : string.Empty);
        }

        private bool TryPromptByte(ushort address, byte current, out byte result)
        {
            result = current;
            using (var dialog = new ByteEditDialog(address, current))
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return false;
                result = dialog.Value;
                return true;
            }
        }
    }

    internal sealed class ByteEditDialog : Form
    {
        private readonly TextBox _box;

        public byte Value { get; private set; }

        public ByteEditDialog(ushort address, byte current)
        {
            Text = "Изменить байт " + address.ToString("X4") + "h";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = AppTheme.Surface;
            ForeColor = AppTheme.Text;
            Font = AppTheme.UiFont;
            ClientSize = new Size(300, 130);

            Label label = AppTheme.Label("Значение (hex, 00–FF):", AppTheme.TextMuted, AppTheme.SmallFont);
            label.Location = new Point(18, 18);

            _box = new TextBox
            {
                Text = current.ToString("X2"),
                Location = new Point(18, 42),
                Width = 120,
                BackColor = AppTheme.EditorBackground,
                ForeColor = AppTheme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = AppTheme.MonoFont
            };
            _box.SelectAll();

            var ok = new UiButton
            {
                Text = "OK",
                Kind = UiButtonKind.Primary,
                Width = 90,
                Height = 30,
                Location = new Point(104, 88),
                DialogResult = DialogResult.None
            };
            var cancel = new UiButton
            {
                Text = "Отмена",
                Kind = UiButtonKind.Secondary,
                Width = 90,
                Height = 30,
                Location = new Point(200, 88),
                DialogResult = DialogResult.Cancel
            };

            ok.Click += (sender, args) =>
            {
                string text = (_box.Text ?? string.Empty).Trim().TrimEnd('h', 'H');
                if (byte.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte value))
                {
                    Value = value;
                    DialogResult = DialogResult.OK;
                    Close();
                }
                else
                {
                    _box.BackColor = Color.FromArgb(76, 36, 42);
                }
            };

            AcceptButton = ok;
            CancelButton = cancel;
            Controls.Add(label);
            Controls.Add(_box);
            Controls.Add(ok);
            Controls.Add(cancel);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.EnableDarkTitleBar(this);
        }
    }
}

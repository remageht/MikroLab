using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MikroLab.Presentation;
using MikroLab.Studio.Controls;

namespace MikroLab.Studio.Dialogs
{
    /// <summary>
    /// Version manager: lists MikroLab releases from the official GitHub
    /// repository and downloads the selected build with progress. Nothing is
    /// selected or installed automatically — the user picks a version, then
    /// presses "Скачать", and only a verified download can be installed.
    /// Row icons: ↓ not downloaded, ↻ downloading, ✓ downloaded and verified,
    /// ★ the currently running version.
    /// </summary>
    internal sealed class VersionManagerDialog : DialogWindow
    {
        private readonly ThemedDropDown _variantBox;
        private readonly StackPanel _rows;
        private readonly ProgressBar _progress;
        private readonly TextBlock _status;
        private readonly UiButton _download;
        private readonly UiButton _install;
        private readonly UiButton _delete;
        private readonly UiButton _checkUpdates;

        private readonly Dictionary<string, Border> _rowBorders = new Dictionary<string, Border>();
        private readonly Dictionary<string, TextBlock> _rowStates = new Dictionary<string, TextBlock>();

        private List<ReleaseInfo> _releases = new List<ReleaseInfo>();
        private ReleaseInfo _selected;
        private CancellationTokenSource _downloadCts;
        private bool _loading;
        private bool _downloading;
        private bool _closeAfterDownload;

        private VersionManagerDialog()
            : base("Версии эмулятора", 680, 560)
        {
            var root = new StackPanel { Margin = new Thickness(18), Spacing = 8 };

            var intro = MakeLabel(
                "Сборки MikroLab загружаются с официального GitHub (remageht/MikroLab). " +
                "Файл проверяется по размеру и SHA-256; установка возможна только после проверки.",
                AppTheme.TextMuted);
            intro.TextWrapping = TextWrapping.Wrap;
            intro.Width = 638;
            root.Children.Add(intro);

            var variantRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var variantLabel = MakeLabel("Сборка эмулятора:", AppTheme.Text);
            variantLabel.VerticalAlignment = VerticalAlignment.Center;
            variantRow.Children.Add(variantLabel);

            _variantBox = new ThemedDropDown
            {
                Width = 370,
                Height = 30,
                VerticalAlignment = VerticalAlignment.Center
            };
            string currentAsset = EmulatorReleaseManager.CurrentPlatformAssetName();
            var variantItems = new List<string>();
            int currentVariant = 0;
            for (int i = 0; i < EmulatorReleaseManager.BuildVariants.Length; i++)
            {
                (string label, string assetName) = EmulatorReleaseManager.BuildVariants[i];
                bool isCurrent = assetName == currentAsset;
                if (isCurrent) currentVariant = i;
                variantItems.Add(label + " — " + assetName + (isCurrent ? "  •  эта платформа" : string.Empty));
            }
            _variantBox.SetItems(variantItems);
            _variantBox.SelectIndex(currentVariant);
            _variantBox.SelectionChanged += _ => { _selected = null; RefreshList(); };
            variantRow.Children.Add(_variantBox);
            root.Children.Add(variantRow);

            _rows = new StackPanel { Spacing = 4 };
            var rowsScroll = new ScrollViewer
            {
                Content = _rows,
                Height = 250,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            };
            root.Children.Add(rowsScroll);

            _progress = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Height = 14,
                IsVisible = false
            };
            root.Children.Add(_progress);

            _status = MakeLabel("Загрузка списка версий…", AppTheme.TextMuted);
            _status.TextWrapping = TextWrapping.Wrap;
            _status.Width = 638;
            _status.MinHeight = 20;
            root.Children.Add(_status);

            var buttons = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("Auto,Auto,Auto,Auto,*"),
                Margin = new Thickness(0, 6, 0, 0)
            };

            _checkUpdates = MakeButton("Проверить обновления", UiButtonKind.Ghost, 150, null);
            _checkUpdates.Click += () => _ = CheckForUpdatesAsync();
            buttons.Children.Add(_checkUpdates);

            _download = MakeButton("Скачать", UiButtonKind.Primary, 92, null);
            _download.Margin = new Thickness(8, 0, 0, 0);
            _download.Click += () => _ = OnDownloadClickedAsync();
            buttons.Children.Add(_download);
            Grid.SetColumn(_download, 1);

            _install = MakeButton("Установить и запустить", UiButtonKind.Secondary, 176, null);
            _install.Margin = new Thickness(8, 0, 0, 0);
            _install.Click += () => _ = OnInstallClickedAsync();
            buttons.Children.Add(_install);
            Grid.SetColumn(_install, 2);

            _delete = MakeButton("Удалить", UiButtonKind.Ghost, 80, null);
            _delete.Margin = new Thickness(8, 0, 0, 0);
            _delete.Click += () => OnDeleteClicked();
            buttons.Children.Add(_delete);
            Grid.SetColumn(_delete, 3);

            var close = MakeButton("Закрыть", UiButtonKind.Secondary, 92, () => Close(null));
            close.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Children.Add(close);
            Grid.SetColumn(close, 4);

            root.Children.Add(buttons);
            Content = root;

            UpdateButtons();
            _ = LoadReleasesAsync();
        }

        public static async Task ShowAsync(Window owner)
        {
            var dialog = new VersionManagerDialog();
            await dialog.ShowDialog<object>(owner);
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            if (_downloading)
            {
                _closeAfterDownload = true;
                _downloadCts?.Cancel();
                e.Cancel = true;
                SetStatus("Загрузка отменена, диалог закроется…", AppTheme.Amber);
                return;
            }
            base.OnClosing(e);
        }

        private string SelectedAssetName =>
            EmulatorReleaseManager.BuildVariants[_variantBox.SelectedIndex].AssetName;

        private static string CurrentTag =>
            "v" + (typeof(VersionManagerDialog).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

        private async Task LoadReleasesAsync()
        {
            _loading = true;
            UpdateButtons();
            try
            {
                _releases = await EmulatorReleaseManager.FetchReleasesAsync();
                RefreshList();
                SetStatus("Выберите версию и нажмите «Скачать».", AppTheme.TextMuted);
            }
            catch (Exception ex)
            {
                _releases = new List<ReleaseInfo>();
                RefreshList();
                SetStatus("Ошибка загрузки списка версий: " + ex.Message, AppTheme.Red);
            }
            finally
            {
                _loading = false;
                UpdateButtons();
            }
        }

        private void RefreshList()
        {
            string assetName = SelectedAssetName;
            _rows.Children.Clear();
            _rowBorders.Clear();
            _rowStates.Clear();

            foreach (ReleaseInfo release in _releases)
            {
                ReleaseAssetInfo asset = release.FindAsset(assetName);
                if (asset == null) continue;

                bool isCurrent = string.Equals(release.TagName, CurrentTag, StringComparison.OrdinalIgnoreCase);
                bool present = EmulatorReleaseManager.IsPresent(asset, release.TagName);
                bool verified = present && EmulatorReleaseManager.IsVerifiedDownloaded(asset, release.TagName);

                string glyph;
                string stateText;
                Avalonia.Media.Color color;
                if (isCurrent && !present)
                {
                    glyph = "★"; stateText = "Текущая версия"; color = AppTheme.Cyan;
                }
                else if (verified)
                {
                    glyph = "✓"; stateText = isCurrent ? "Текущая · загружена и проверена" : "Загружена и проверена"; color = AppTheme.Green;
                }
                else if (present)
                {
                    glyph = "✓"; stateText = "Загружена (размер совпал, хэш не проверен)"; color = AppTheme.Amber;
                }
                else
                {
                    glyph = "↓"; stateText = "Не загружена · " + EmulatorReleaseManager.FormatSize(asset.Size); color = AppTheme.TextMuted;
                }

                var icon = MakeLabel(glyph, color, true);
                icon.Width = 24;
                icon.TextAlignment = TextAlignment.Center;

                var title = MakeLabel(release.TagName +
                    (release.IsPrerelease ? "  ·  предрелиз" : string.Empty) +
                    "  ·  " + (release.PublishedAt?.ToString("dd.MM.yyyy") ?? "—"),
                    AppTheme.Text, true);

                var state = MakeLabel(stateText, color);
                state.TextTrimming = TextTrimming.CharacterEllipsis;

                var texts = new StackPanel { Spacing = 1 };
                texts.Children.Add(title);
                texts.Children.Add(state);

                var rowLayout = new Grid
                {
                    ColumnDefinitions = ColumnDefinitions.Parse("28,*"),
                    Margin = new Thickness(8, 5)
                };
                rowLayout.Children.Add(icon);
                rowLayout.Children.Add(texts);
                Grid.SetColumn(texts, 1);

                var border = new Border
                {
                    Background = AppTheme.Brush(Equals(release, _selected) ? AppTheme.SurfaceRaised : AppTheme.Surface),
                    BorderBrush = AppTheme.Brush(Equals(release, _selected) ? AppTheme.Accent : AppTheme.BorderSoft),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Child = rowLayout,
                    Cursor = new Cursor(StandardCursorType.Hand)
                };
                ReleaseInfo captured = release;
                border.PointerPressed += (sender, args) =>
                {
                    _selected = captured;
                    RefreshSelection();
                    UpdateButtons();
                };

                _rowBorders[release.TagName] = border;
                _rowStates[release.TagName] = state;
                _rows.Children.Add(border);
            }

            UpdateButtons();
        }

        private void RefreshSelection()
        {
            foreach (KeyValuePair<string, Border> pair in _rowBorders)
            {
                bool selected = _selected != null && pair.Key == _selected.TagName;
                pair.Value.Background = AppTheme.Brush(selected ? AppTheme.SurfaceRaised : AppTheme.Surface);
                pair.Value.BorderBrush = AppTheme.Brush(selected ? AppTheme.Accent : AppTheme.BorderSoft);
            }
        }

        private void UpdateButtons()
        {
            ReleaseAssetInfo asset = _selected?.FindAsset(SelectedAssetName);
            bool present = asset != null && _selected != null &&
                           EmulatorReleaseManager.IsPresent(asset, _selected.TagName);

            _checkUpdates.IsEnabled = !_downloading;
            _download.IsEnabled = !_loading && !_downloading && asset != null && !present;
            _download.Text = _downloading ? "Отмена" : "Скачать";
            _install.IsEnabled = !_loading && !_downloading && present;
            _delete.IsEnabled = !_loading && !_downloading && present;
        }

        private async Task CheckForUpdatesAsync()
        {
            if (_loading)
            {
                SetStatus("Список версий ещё загружается…", AppTheme.TextMuted);
                return;
            }

            if (_releases.Count == 0)
                await LoadReleasesAsync();
            if (_loading || _releases.Count == 0) return;

            ReleaseInfo latest = EmulatorReleaseManager.FindLatestStable(_releases);
            if (latest == null)
            {
                SetStatus("Стабильные версии не найдены.", AppTheme.Amber);
                return;
            }

            if (!EmulatorReleaseManager.IsNewerVersion(latest.TagName, CurrentTag))
            {
                SetStatus("Установлена последняя стабильная версия " + CurrentTag + ".", AppTheme.Green);
                return;
            }

            _selected = latest;
            RefreshList();
            SetStatus("Доступна новая версия " + latest.TagName + " — нажмите «Скачать».", AppTheme.Green);
            UpdateButtons();
        }

        private async Task OnDownloadClickedAsync()
        {
            if (_downloading)
            {
                _downloadCts?.Cancel();
                return;
            }

            ReleaseInfo release = _selected;
            ReleaseAssetInfo asset = release?.FindAsset(SelectedAssetName);
            if (release == null || asset == null) return;

            _downloading = true;
            _downloadCts = new CancellationTokenSource();
            _progress.IsVisible = true;
            _progress.Value = 0;
            _download.Text = "Отмена";
            UpdateButtons();

            var progress = new Progress<ReleaseDownloadProgress>(p =>
            {
                _progress.Value = Math.Min(100, p.Percent);
                if (_rowStates.TryGetValue(release.TagName, out TextBlock state))
                {
                    state.Foreground = AppTheme.Brush(AppTheme.Amber);
                    state.Text = $"Скачивается… {p.Percent:0}% ({EmulatorReleaseManager.FormatSize(p.BytesDone)} / {EmulatorReleaseManager.FormatSize(p.TotalBytes)})";
                }
                SetStatus($"Скачивание {release.TagName} ({asset.Name}) — {p.Percent:0}%.", AppTheme.TextMuted);
            });

            try
            {
                string path = await EmulatorReleaseManager.DownloadAsync(
                    release, asset, progress, _downloadCts.Token);
                SetStatus("Загружено и проверено: " + Path.GetFileName(path), AppTheme.Green);
            }
            catch (OperationCanceledException)
            {
                SetStatus("Загрузка отменена.", AppTheme.Amber);
            }
            catch (Exception ex)
            {
                SetStatus("Ошибка загрузки: " + ex.Message, AppTheme.Red);
            }
            finally
            {
                _downloading = false;
                _downloadCts.Dispose();
                _downloadCts = null;
                _progress.IsVisible = false;
                _download.Text = "Скачать";
                RefreshList();
                if (_closeAfterDownload) Close(null);
            }
        }

        private async Task OnInstallClickedAsync()
        {
            ReleaseInfo release = _selected;
            ReleaseAssetInfo asset = release?.FindAsset(SelectedAssetName);
            if (release == null || asset == null) return;

            if (!EmulatorReleaseManager.IsVerifiedDownloaded(asset, release.TagName))
            {
                SetStatus("Файл повреждён или не совпадает по SHA-256 — удалите и скачайте заново.", AppTheme.Red);
                RefreshList();
                return;
            }

            string path = EmulatorReleaseManager.GetAssetPath(release.TagName, asset.Name);
            try
            {
                SetStatus("Установка " + release.TagName + "…", AppTheme.TextMuted);
                string target = path;
                if (asset.Name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
                {
                    string extractPath = EmulatorReleaseManager.GetExtractPath(release.TagName, asset.Name);
                    await Task.Run(() => EmulatorReleaseManager.ExtractTarGz(path, extractPath));
                    target = extractPath;
                }

                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                SetStatus("Установлено: " + release.TagName + " (" + asset.Name + ").", AppTheme.Green);
            }
            catch (Exception ex)
            {
                SetStatus("Ошибка установки: " + ex.Message, AppTheme.Red);
            }
        }

        private void OnDeleteClicked()
        {
            ReleaseInfo release = _selected;
            ReleaseAssetInfo asset = release?.FindAsset(SelectedAssetName);
            if (release == null || asset == null) return;

            try
            {
                string path = EmulatorReleaseManager.GetAssetPath(release.TagName, asset.Name);
                if (File.Exists(path)) File.Delete(path);

                string extractPath = EmulatorReleaseManager.GetExtractPath(release.TagName, asset.Name);
                if (Directory.Exists(extractPath)) Directory.Delete(extractPath, recursive: true);

                SetStatus("Удалено: " + asset.Name + " (" + release.TagName + ").", AppTheme.TextMuted);
            }
            catch (Exception ex)
            {
                SetStatus("Ошибка удаления: " + ex.Message, AppTheme.Red);
            }
            RefreshList();
        }

        private void SetStatus(string text, Avalonia.Media.Color color)
        {
            _status.Foreground = AppTheme.Brush(color);
            _status.Text = text;
        }
    }
}

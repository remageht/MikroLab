using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MikroLab.App.Controls;
using MikroLab.Presentation;

namespace MikroLab.App
{
    /// <summary>
    /// Version manager: lists MikroLab releases from the official GitHub
    /// repository and downloads the selected build with progress. Nothing is
    /// selected or installed automatically — the user picks a version, then
    /// presses "Скачать", and only a verified download can be installed.
    /// Row icons: ↓ not downloaded, ↻ downloading, ✓ downloaded and verified,
    /// ★ the currently running version.
    /// </summary>
    internal sealed class VersionManagerDialog : Form
    {
        private readonly ThemedDropDown _variantBox;
        private readonly ListView _list;
        private readonly ProgressBar _progress;
        private readonly Label _status;
        private readonly UiButton _download;
        private readonly UiButton _install;
        private readonly UiButton _delete;
        private readonly UiButton _checkUpdates;

        private List<ReleaseInfo> _releases = new List<ReleaseInfo>();
        private CancellationTokenSource _downloadCts;
        private bool _loading;
        private bool _downloading;
        private bool _closeAfterDownload;

        public VersionManagerDialog()
        {
            Text = "Версии эмулятора";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = AppTheme.Surface;
            ForeColor = AppTheme.Text;
            Font = AppTheme.UiFont;
            ClientSize = new Size(640, 470);

            Label intro = AppTheme.Label(
                "Сборки MikroLab загружаются с официального GitHub (remageht/MikroLab). " +
                "Файл проверяется по размеру и SHA-256; установка возможна только после проверки.",
                AppTheme.TextMuted, AppTheme.SmallFont);
            intro.AutoSize = false;
            intro.Size = new Size(604, 30);
            intro.Location = new Point(18, 12);
            Controls.Add(intro);

            Label variantLabel = AppTheme.Label("Сборка эмулятора:", AppTheme.Text, AppTheme.SmallFont);
            variantLabel.Location = new Point(18, 55);
            variantLabel.AutoSize = true;
            Controls.Add(variantLabel);

            _variantBox = new ThemedDropDown
            {
                Width = 320,
                Height = 30,
                Font = AppTheme.SmallFont,
                Location = new Point(150, 48)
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
            _variantBox.SelectionChanged += _ => RefreshList();
            Controls.Add(_variantBox);

            _list = new ListView
            {
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                Location = new Point(18, 88),
                Size = new Size(604, 244),
                BackColor = AppTheme.EditorBackground,
                ForeColor = AppTheme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = AppTheme.SmallFont
            };
            _list.Columns.Add(string.Empty, 30);
            _list.Columns.Add("Версия", 150);
            _list.Columns.Add("Дата", 105);
            _list.Columns.Add("Тип", 105);
            _list.Columns.Add("Состояние", 214);
            _list.SelectedIndexChanged += (sender, args) => UpdateButtons();
            Controls.Add(_list);

            _progress = new ProgressBar
            {
                Location = new Point(18, 342),
                Size = new Size(604, 18),
                Visible = false,
                Minimum = 0,
                Maximum = 100
            };
            Controls.Add(_progress);

            _status = AppTheme.Label("Загрузка списка версий…", AppTheme.TextMuted, AppTheme.SmallFont);
            _status.AutoSize = false;
            _status.Size = new Size(604, 20);
            _status.Location = new Point(18, 366);
            Controls.Add(_status);

            _checkUpdates = new UiButton
            {
                Text = "Проверить обновления",
                Kind = UiButtonKind.Ghost,
                Width = 140,
                Height = 32,
                Location = new Point(18, 398)
            };
            _checkUpdates.Click += async (sender, args) => await CheckForUpdatesAsync();
            Controls.Add(_checkUpdates);

            _download = new UiButton
            {
                Text = "Скачать",
                Kind = UiButtonKind.Primary,
                Width = 92,
                Height = 32,
                Location = new Point(166, 398)
            };
            _download.Click += async (sender, args) => await OnDownloadClickedAsync();
            Controls.Add(_download);

            _install = new UiButton
            {
                Text = "Установить и запустить",
                Kind = UiButtonKind.Secondary,
                Width = 168,
                Height = 32,
                Location = new Point(266, 398)
            };
            _install.Click += async (sender, args) => await OnInstallClickedAsync();
            Controls.Add(_install);

            _delete = new UiButton
            {
                Text = "Удалить",
                Kind = UiButtonKind.Ghost,
                Width = 76,
                Height = 32,
                Location = new Point(442, 398)
            };
            _delete.Click += (sender, args) => OnDeleteClicked();
            Controls.Add(_delete);

            var close = new UiButton
            {
                Text = "Закрыть",
                Kind = UiButtonKind.Secondary,
                Width = 84,
                Height = 32,
                Location = new Point(526, 398)
            };
            close.Click += (sender, args) => Close();
            Controls.Add(close);

            UpdateButtons();
            _ = LoadReleasesAsync();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppTheme.EnableDarkTitleBar(this);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_downloading)
            {
                _closeAfterDownload = true;
                _downloadCts?.Cancel();
                e.Cancel = true;
                SetStatus("Загрузка отменена, диалог закроется…", AppTheme.Amber);
                return;
            }
            base.OnFormClosing(e);
        }

        private string SelectedAssetName =>
            EmulatorReleaseManager.BuildVariants[_variantBox.SelectedIndex].AssetName;

        private static string CurrentTag =>
            "v" + (typeof(VersionManagerDialog).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

        private ReleaseInfo SelectedRelease =>
            _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as ReleaseInfo : null;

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
            _list.Items.Clear();

            foreach (ReleaseInfo release in _releases)
            {
                ReleaseAssetInfo asset = release.FindAsset(assetName);
                if (asset == null) continue;

                bool isCurrent = string.Equals(release.TagName, CurrentTag, StringComparison.OrdinalIgnoreCase);
                bool present = EmulatorReleaseManager.IsPresent(asset, release.TagName);
                bool verified = present && EmulatorReleaseManager.IsVerifiedDownloaded(asset, release.TagName);

                string glyph;
                string state;
                Color color;
                if (isCurrent && !present)
                {
                    glyph = "★"; state = "Текущая версия"; color = AppTheme.Cyan;
                }
                else if (verified)
                {
                    glyph = "✓"; state = isCurrent ? "Текущая · загружена и проверена" : "Загружена и проверена"; color = AppTheme.Green;
                }
                else if (present)
                {
                    glyph = "✓"; state = "Загружена (размер совпал, хэш не проверен)"; color = AppTheme.Amber;
                }
                else
                {
                    glyph = "↓"; state = "Не загружена · " + EmulatorReleaseManager.FormatSize(asset.Size); color = AppTheme.TextMuted;
                }

                var item = new ListViewItem(glyph) { Tag = release, ForeColor = color };
                item.SubItems.Add(release.TagName);
                item.SubItems.Add(release.PublishedAt?.ToString("dd.MM.yyyy") ?? "—");
                item.SubItems.Add(release.IsPrerelease ? "предрелиз" : "релиз");
                item.SubItems.Add(state);
                _list.Items.Add(item);
            }

            UpdateButtons();
        }

        private void UpdateButtons()
        {
            ReleaseInfo release = SelectedRelease;
            ReleaseAssetInfo asset = release?.FindAsset(SelectedAssetName);
            bool present = asset != null && EmulatorReleaseManager.IsPresent(asset, release.TagName);

            _checkUpdates.Enabled = !_downloading;
            _download.Enabled = !_loading && !_downloading && release != null && asset != null && !present;
            _download.Text = _downloading ? "Отмена" : "Скачать";
            _install.Enabled = !_loading && !_downloading && present;
            _delete.Enabled = !_loading && !_downloading && present;

            if (_downloading) _install.Text = "Установить и запустить";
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

            foreach (ListViewItem item in _list.Items)
            {
                if (item.Tag is ReleaseInfo release && release.TagName == latest.TagName)
                {
                    item.Selected = true;
                    item.EnsureVisible();
                    break;
                }
            }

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

            ReleaseInfo release = SelectedRelease;
            ReleaseAssetInfo asset = release?.FindAsset(SelectedAssetName);
            if (release == null || asset == null) return;

            _downloading = true;
            _downloadCts = new CancellationTokenSource();
            _progress.Visible = true;
            _progress.Value = 0;
            _download.Text = "Отмена";
            UpdateButtons();

            var progress = new Progress<ReleaseDownloadProgress>(p =>
            {
                _progress.Value = Math.Min(100, (int)p.Percent);
                SetRowDownloading(release.TagName,
                    $"Скачивается… {p.Percent:0}% ({EmulatorReleaseManager.FormatSize(p.BytesDone)} / {EmulatorReleaseManager.FormatSize(p.TotalBytes)})");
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
                _progress.Visible = false;
                _download.Text = "Скачать";
                RefreshList();
                if (_closeAfterDownload) Close();
            }
        }

        private async Task OnInstallClickedAsync()
        {
            ReleaseInfo release = SelectedRelease;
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
            ReleaseInfo release = SelectedRelease;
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

        private void SetRowDownloading(string tag, string stateText)
        {
            foreach (ListViewItem item in _list.Items)
            {
                if (item.Tag is ReleaseInfo release && release.TagName == tag)
                {
                    item.Text = "↻";
                    item.ForeColor = AppTheme.Amber;
                    item.SubItems[4].Text = stateText;
                    return;
                }
            }
        }

        private void SetStatus(string text, Color color)
        {
            _status.ForeColor = color;
            _status.Text = text;
        }
    }
}

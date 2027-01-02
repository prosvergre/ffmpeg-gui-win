using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FfmpegGui.Core;
using Microsoft.Win32;

namespace FfmpegGui.App;

public partial class MainWindow : Window
{
    static readonly string[] CodecNames = { "H.264 (совместимо везде)", "H.265 / HEVC (файл меньше)" };
    static readonly string[] Presets = { "ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow" };
    static readonly string[] SideNames = { "Как в оригинале", "1080 (короткая сторона)", "720", "480", "360" };
    static readonly int[] SideValues = { 0, 1080, 720, 480, 360 };
    static readonly string[] FpsNames = { "Как в оригинале", "не более 60", "не более 30", "не более 24" };
    static readonly int[] FpsValues = { 0, 60, 30, 24 };
    static readonly string[] DenoiseNames = { "Выкл", "Слабое", "Среднее", "Сильное" };
    static readonly string[] VolModeNames =
    {
        "Изменить громкость на заданный процент",
        "Нормализация EBU R128 (loudnorm, два прохода)",
        "Динамическое выравнивание (dynaudnorm)",
    };
    static readonly string[] AudioNames = { "AAC 96 кбит/с", "AAC 128 кбит/с", "AAC 160 кбит/с", "Копировать без изменений", "Убрать звук" };

    readonly ObservableCollection<JobItem> _jobs = new();
    readonly EncodeSettings _s;
    readonly CliOptions _opts;
    readonly bool _primary;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(800) };
    FfmpegPaths? _ff;
    GpuInfo _gpu = GpuInfo.None("не проверялось");
    CancellationTokenSource? _cts;
    const string NoProfile = "— без профиля —";
    List<Profile> _profiles = new();
    bool _profileSuppress;
    bool _running, _restart, _uiReady, _stripBackup, _estimating;
    CancellationTokenSource? _estCts;
    Operation? _forcedOp;
    double _smoothThroughput;
    Operation _prevOp = Operation.Compress;

    public MainWindow(CliOptions opts, bool primary)
    {
        InitializeComponent();
        _opts = opts;
        _s = opts.Settings;
        _primary = primary;
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        Title = $"ffmpeg-gui-win {v?.ToString(3)}";
        JobList.ItemsSource = _jobs;
        RestoreWindowState();

        _timer.Tick += (_, _) => UpdateOverall();
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = RunPendingAsync(); };

        ApplyToUi();
        SetupTips();
        LoadProfiles(null);
        Loaded += async (_, _) =>
        {
            UpdateExifStatus();
            UpdateSensorStatus();
            if (_primary) _ = PipeLoopAsync();
            AddFiles(_opts.Files);
            await InitFfmpegAsync();
            if (_opts.AutoRun) ScheduleRun();
        };
    }

    // ---------- ffmpeg / GPU ----------

    async Task InitFfmpegAsync()
    {
        try
        {
            _ff = FfmpegLocator.Find();
            if (_ff == null)
            {
                FfmpegText.Text = "ffmpeg не найден. Нажмите «Скачать ffmpeg» — он будет сохранён рядом с программой.";
                GpuText.Text = "";
                return;
            }
            var ver = await ProcessUtil.RunAsync(_ff.Ffmpeg, new[] { "-version" }, TimeSpan.FromSeconds(15));
            var first = ver.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "ffmpeg";
            FfmpegText.Text = $"{first}  —  {_ff.Source}";

            GpuText.Text = "GPU: проверка…";
            _gpu = await GpuDetector.DetectAsync(_ff.Ffmpeg);
            GpuText.Text = _gpu.Any
                ? $"GPU ({_gpu.Message}): H.264 {(_gpu.H264 ? "✓" : "✗")}, H.265 {(_gpu.Hevc ? "✓" : "✗")}"
                : $"GPU-кодирование недоступно: {_gpu.Message}" +
                  (_gpu.Details.Contains("nvenc API version", StringComparison.OrdinalIgnoreCase)
                      ? "\nДрайвер NVIDIA старше, чем требует эта сборка ffmpeg. Нажмите «Скачать ffmpeg…»: стабильная сборка лежит рядом с программой и используется вместо ffmpeg из PATH."
                      : "");
            RbGpu.IsEnabled = RbBoth.IsEnabled = _gpu.Any;
            if (!_gpu.Any && !RbCpu.IsChecked.GetValueOrDefault()) RbCpu.IsChecked = true;

            foreach (var j in _jobs.Where(j => j.Info == null).ToList()) _ = ProbeAsync(j);
        }
        catch (Exception ex)
        {
            FfmpegText.Text = "Ошибка инициализации ffmpeg: " + ex.Message;
        }
    }

    void OnCopyDiag(object sender, RoutedEventArgs e)
    {
        var text = $"{FfmpegText.Text}\n{GpuText.Text}\n\n{_gpu.Details}";
        try { Clipboard.SetText(text); MessageBox.Show(this, "Диагностика скопирована в буфер обмена.", Title); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title); }
    }

    async void OnDownloadFfmpeg(object sender, RoutedEventArgs e)
    {
        if (_ff != null)
        {
            var r = MessageBox.Show(this,
                "Скачать стабильную сборку ffmpeg в папку «ffmpeg» рядом с программой?\nОна будет использоваться вместо найденной сейчас:\n" + _ff.Source,
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
        }
        BtnDownload.IsEnabled = false;
        try
        {
            var pr = new Progress<(string Message, double Percent)>(p => FfmpegText.Text = $"{p.Message} {p.Percent:0}%");
            await FfmpegLocator.DownloadAsync(pr, CancellationToken.None);
            await InitFfmpegAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось скачать ffmpeg:\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnDownload.IsEnabled = true;
        }
    }

    // ---------- файлы ----------

    void AddFiles(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                AddFiles(Directory.EnumerateFiles(p).Where(f =>
                    ShellIntegration.VideoExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)));
                continue;
            }
            if (!File.Exists(p)) continue;
            var existing = _jobs.FirstOrDefault(j => string.Equals(j.Path, p, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                if (existing.State != JobState.Running && existing.State != JobState.Pending) Reset(existing);
                continue;
            }
            var job = new JobItem(p);
            _jobs.Add(job);
            if (_ff != null) _ = ProbeAsync(job);
        }
        UpdateOverall();
    }

    async Task ProbeAsync(JobItem job)
    {
        try
        {
            job.Info = await Probe.RunAsync(_ff!.Ffprobe, job.Path);
            if (job.Info == null) job.Status = "Не удалось прочитать";
        }
        catch { }
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files);
    }

    void OnAddFiles(object sender, RoutedEventArgs e)
    {
        var exts = string.Join(";", ShellIntegration.VideoExtensions.Select(x => "*" + x));
        var dlg = new OpenFileDialog { Multiselect = true, Filter = $"Видео|{exts}|Все файлы|*.*" };
        if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
    }

    void OnClear(object sender, RoutedEventArgs e)
    {
        foreach (var j in _jobs.Where(j => j.State != JobState.Running).ToList()) _jobs.Remove(j);
        UpdateOverall();
    }

    void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Папка для результатов" };
        if (!string.IsNullOrWhiteSpace(TbFolder.Text) && Directory.Exists(TbFolder.Text)) dlg.InitialDirectory = TbFolder.Text;
        if (dlg.ShowDialog(this) == true)
        {
            TbFolder.Text = dlg.FolderName;
            ChkBeside.IsChecked = false;
        }
    }

    void OnBesideChanged(object sender, RoutedEventArgs e)
    {
        var beside = ChkBeside.IsChecked == true;
        TbFolder.IsEnabled = !beside;
        BtnBrowse.IsEnabled = !beside;
    }

    // ---------- запуск ----------

    void ScheduleRun()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    static void Reset(JobItem j)
    {
        j.State = JobState.Pending;
        j.Status = "В очереди";
        j.Percent = 0;
        j.EtaText = "";
        j.ResultText = "";
        j.EngineText = "";
    }

    async void OnStart(object sender, RoutedEventArgs e)
    {
        // Всё уже готово — «Сжать» запускает заново выбранные (или все) файлы с новыми настройками.
        if (_jobs.Count > 0 && _jobs.All(j => j.State == JobState.Done))
        {
            var sel = JobList.SelectedItems.OfType<JobItem>().ToList();
            foreach (var j in sel.Count > 0 ? sel : _jobs.ToList()) Reset(j);
        }
        await RunPendingAsync();
    }

    async void OnRerunSelected(object sender, RoutedEventArgs e)
    {
        foreach (var j in JobList.SelectedItems.OfType<JobItem>().Where(j => j.State != JobState.Running).ToList()) Reset(j);
        await RunPendingAsync();
    }

    void OnRemoveSelected(object sender, RoutedEventArgs e)
    {
        foreach (var j in JobList.SelectedItems.OfType<JobItem>().Where(j => j.State != JobState.Running).ToList()) _jobs.Remove(j);
        UpdateOverall();
    }

    void OnShowResult(object sender, RoutedEventArgs e)
    {
        var j = JobList.SelectedItems.OfType<JobItem>().FirstOrDefault(x => x.OutputPath != null && File.Exists(x.OutputPath));
        if (j != null) Process.Start("explorer.exe", $"/select,\"{j.OutputPath}\"");
    }


    void OnCancel(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _estCts?.Cancel();
    }

    async Task RunPendingAsync()
    {
        if (_ff == null)
        {
            MessageBox.Show(this, "ffmpeg не найден. Нажмите «Скачать ffmpeg».", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_running) { _restart = true; return; }
        if (!_jobs.Any(j => j.State != JobState.Done)) return;

        ReadFromUi();
        if (!_s.SaveBesideOriginal && string.IsNullOrWhiteSpace(TbFolder.Text))
        {
            MessageBox.Show(this, "Выберите папку для результатов или включите «Сохранить рядом с оригиналом».", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_s.Operation == Operation.StripOnly && !_s.AnyMetadataAction)
        {
            MessageBox.Show(this, "Отметьте, что удалять, или задайте правки в редакторе метаданных (раздел «Метаданные»).", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            ExpStrip.IsExpanded = true;
            return;
        }
        SettingsStore.Save(_s);
        _running = true;
        _cts = new CancellationTokenSource();
        UpdateButtons();
        _timer.Start();
        try
        {
            await EncodeQueue.RunAsync(_ff, _jobs.ToList(), _s, _gpu, _cts.Token);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _running = false;
            _timer.Stop();
            _cts?.Dispose();
            _cts = null;
            UpdateOverall();
            UpdateButtons();
        }

        if (_restart)
        {
            _restart = false;
            if (_jobs.Any(j => j.State == JobState.Pending)) await RunPendingAsync();
        }
    }

    void UpdateButtons()
    {
        BtnStart.IsEnabled = !_running && !_estimating;
        BtnCancel.IsEnabled = _running || _estimating;
        BtnEstimate.IsEnabled = !_running && !_estimating;
        BtnCutApply.IsEnabled = BtnCutApplyEnc.IsEnabled = !_running && !_estimating;
        SettingsPanel.IsEnabled = !_running;
        BtnAdd.IsEnabled = true;
    }

    void UpdateOverall()
    {
        if (_jobs.Count == 0)
        {
            OverallBar.Value = 0;
            OverallText.Text = "";
            return;
        }
        OverallBar.Value = _jobs.Average(j => j.State == JobState.Done ? 100 : j.Percent);
        var done = _jobs.Count(j => j.State == JobState.Done);
        var failed = _jobs.Count(j => j.State == JobState.Failed);
        var text = $"Готово {done} из {_jobs.Count}" + (failed > 0 ? $", ошибок: {failed}" : "");

        if (_running)
        {
            // оценка остатка: сколько секунд видео осталось обработать / суммарная скорость работающих сейчас задач
            double remaining = 0, throughput = 0;
            foreach (var j in _jobs)
            {
                if (j.State is JobState.Done or JobState.Failed or JobState.Cancelled) continue;
                var dur = _s.Operation is Operation.Cut or Operation.CutEncode ? j.ClipSeconds : j.Info?.DurationSec ?? 0;
                if (dur <= 0) continue;
                remaining += dur * (1 - (j.State == JobState.Running ? j.Percent / 100 : 0));
                if (j.State == JobState.Running && j.Speed > 0) throughput += j.Speed;
            }
            if (throughput > 0)
            {
                _smoothThroughput = _smoothThroughput <= 0 ? throughput : _smoothThroughput * 0.7 + throughput * 0.3;
                text += "  ·  осталось ≈ " + Format.Duration(TimeSpan.FromSeconds(remaining / _smoothThroughput));
            }
        }
        else
        {
            _smoothThroughput = 0;
        }

        var th = ThermalGuard.Status;
        if (!string.IsNullOrEmpty(th)) text += "  ·  " + th;
        OverallText.Text = text;
    }

    // ---------- вкладки и нарезка ----------

    void OnMainTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || !ReferenceEquals(e.OriginalSource, MainTabs)) return;
        var i = MainTabs.SelectedIndex;
        ScrollSettings.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        ScrollCut.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanPlaceholder.Visibility = i >= 2 ? Visibility.Visible : Visibility.Collapsed;
        BtnStart.Visibility = BtnEstimate.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnCutApply.Visibility = BtnCutApplyEnc.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        if (i == 1) UpdateCutSummary();
        if (i == 2)
            TxtPlaceholder.Text = "Склейка (в разработке).\n\nПланируется склейка клипов без перекодирования (когда у роликов одинаковые параметры) и со сжатием с приведением к общему разрешению и формату кадра. Детали обсуждаем.";
        if (i == 3)
            TxtPlaceholder.Text = "Кадрирование (в разработке).\n\nПланируется рамка выделения прямо на видео с сохранением заданного или исходного соотношения сторон.";
    }

    void UpdateCutSummary()
    {
        ReadFromUi();
        var eng = _s.Mode == EncodeMode.Cpu ? "CPU" : _s.Mode == EncodeMode.Gpu ? "GPU" : "CPU + GPU";
        var codec = _s.Codec == VideoCodec.H264 ? "H.264" : "H.265";
        TxtCutCompress.Text = $"Движок: {eng}; кодек: {codec}; качество CPU {_s.Quality}, GPU {_s.GpuQuality}; пресет {_s.CpuPreset}.";
    }

    void OnCutMenu(object sender, RoutedEventArgs e)
    {
        MainTabs.SelectedIndex = 1;
        OnOpenCutEditor(sender, e);
    }

    async void OnOpenCutEditor(object sender, RoutedEventArgs e)
    {
        if (_ff == null)
        {
            MessageBox.Show(this, "ffmpeg не найден. Нажмите «Скачать ffmpeg».", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var job = JobList.SelectedItems.OfType<JobItem>().FirstOrDefault() ?? (_jobs.Count == 1 ? _jobs[0] : null);
        if (job == null)
        {
            MessageBox.Show(this, "Выберите файл в списке.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (job.State == JobState.Running) return;
        if (job.Info == null) await ProbeAsync(job);
        var w = new CutWindow(job, _ff) { Owner = this };
        w.ShowDialog();
    }

    void OnClearClips(object sender, RoutedEventArgs e)
    {
        foreach (var j in JobList.SelectedItems.OfType<JobItem>()) j.SetClips(Array.Empty<ClipRange>());
    }

    async Task ApplyCutAsync(Operation op)
    {
        if (!_jobs.Any(j => j.Clips.Count > 0))
        {
            MessageBox.Show(this, "Сначала задайте клипы: выберите файл и откройте редактор нарезки.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        foreach (var j in _jobs.Where(j => j.Clips.Count > 0 && j.State != JobState.Running && j.State != JobState.Pending)) Reset(j);
        _forcedOp = op;
        try { await RunPendingAsync(); }
        finally { _forcedOp = null; }
    }

    async void OnCutApply(object sender, RoutedEventArgs e) => await ApplyCutAsync(Operation.Cut);

    async void OnCutApplyEnc(object sender, RoutedEventArgs e) => await ApplyCutAsync(Operation.CutEncode);

    // ---------- оценка размера ----------

    async void OnEstimate(object sender, RoutedEventArgs e)
    {
        if (_ff == null || _running || _estimating) return;
        ReadFromUi();
        var targets = _jobs.Where(j => j.State != JobState.Running).ToList();
        if (targets.Count == 0) return;

        _estimating = true;
        _estCts = new CancellationTokenSource();
        var ct = _estCts.Token;
        UpdateButtons();
        var i = 0;
        try
        {
            foreach (var job in targets)
            {
                i++;
                OverallText.Text = $"Оценка размера: файл {i} из {targets.Count}…";
                job.EstimateText = "оценка…";
                job.Info ??= await Probe.RunAsync(_ff.Ffprobe, job.Path, ct);
                job.EstimateText = job.Info == null
                    ? "не удалось прочитать"
                    : await SizeEstimator.TextAsync(_ff, job.Info, _s, _gpu, ct);
            }
            OverallText.Text = "Оценка готова (по пробным фрагментам, точность порядка ±15–25%)";
        }
        catch (OperationCanceledException)
        {
            foreach (var job in targets.Where(j => j.EstimateText == "оценка…")) job.EstimateText = "";
            OverallText.Text = "Оценка отменена";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _estimating = false;
            _estCts?.Dispose();
            _estCts = null;
            UpdateButtons();
        }
    }

    // ---------- охлаждение ----------

    void OnThermalModeChanged(object sender, SelectionChangedEventArgs e) => UpdateThermalPanels();

    void UpdateThermalPanels()
    {
        if (PanThermalAuto == null) return;
        PanThermalAuto.Visibility = CbThermalMode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    async void OnThermalProbe(object sender, RoutedEventArgs e)
    {
        BtnThermalProbe.IsEnabled = false;
        TxtThermalProbe.Text = "Проверка…";
        try { TxtThermalProbe.Text = await Task.Run(TemperatureProbe.Diagnose); }
        catch (Exception ex) { TxtThermalProbe.Text = ex.Message; }
        BtnThermalProbe.IsEnabled = true;
    }

    // ---------- датчик температуры (LibreHardwareMonitor) ----------

    void UpdateSensorStatus()
    {
        TxtSensorTool.Text = !SensorTool.Installed
            ? "LibreHardwareMonitor не скачан (свободная лицензия, портативный, установка не нужна)."
            : SensorTool.IsRunning ? "LibreHardwareMonitor запущен." : "LibreHardwareMonitor скачан, но не запущен.";
        BtnSensorLaunch.IsEnabled = SensorTool.Installed;
    }

    async void OnDownloadSensor(object sender, RoutedEventArgs e)
    {
        BtnSensorDownload.IsEnabled = false;
        try
        {
            var pr = new Progress<(string Message, double Percent)>(p => TxtSensorTool.Text = $"{p.Message} {p.Percent:0}%");
            await SensorTool.DownloadAsync(pr, CancellationToken.None);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось скачать LibreHardwareMonitor:\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnSensorDownload.IsEnabled = true;
            UpdateSensorStatus();
        }
    }

    async void OnLaunchSensor(object sender, RoutedEventArgs e)
    {
        var err = SensorTool.Launch();
        if (err != null)
        {
            TxtSensorTool.Text = err;
            return;
        }
        TxtSensorTool.Text = "Запуск… (при запросе UAC подтвердите)";
        await Task.Delay(5000);
        UpdateSensorStatus();
        OnThermalProbe(this, new RoutedEventArgs());
    }

    // ---------- ExifTool ----------

    async void UpdateExifStatus()
    {
        var path = ExifToolLocator.Find();
        if (path == null)
        {
            TxtExif.Text = "ExifTool не установлен (понадобится для модели камеры и объектива).";
            return;
        }
        try
        {
            var r = await ProcessUtil.RunAsync(path, new[] { "-ver" }, TimeSpan.FromSeconds(15));
            TxtExif.Text = $"ExifTool {r.Stdout.Trim()}: {path}";
        }
        catch
        {
            TxtExif.Text = "ExifTool найден, но не запускается: " + path;
        }
    }

    async void OnDownloadExif(object sender, RoutedEventArgs e)
    {
        BtnExif.IsEnabled = false;
        try
        {
            var pr = new Progress<(string Message, double Percent)>(p => TxtExif.Text = $"{p.Message} {p.Percent:0}%");
            await ExifToolLocator.DownloadAsync(pr, CancellationToken.None);
            UpdateExifStatus();
        }
        catch (Exception ex)
        {
            TxtExif.Text = "Не удалось скачать ExifTool: " + ex.Message;
        }
        finally
        {
            BtnExif.IsEnabled = true;
        }
    }

    // ---------- состояние окна ----------

    void RestoreWindowState()
    {
        var ui = _s.Ui;
        if (ui == null || !ui.Valid || ui.Width < 500 || ui.Height < 350) return;
        var vl = SystemParameters.VirtualScreenLeft;
        var vt = SystemParameters.VirtualScreenTop;
        var vw = SystemParameters.VirtualScreenWidth;
        var vh = SystemParameters.VirtualScreenHeight;
        Width = Math.Min(ui.Width, vw);
        Height = Math.Min(ui.Height, vh);
        var onScreen = ui.Left + 100 > vl && ui.Left < vl + vw - 100 && ui.Top >= vt - 10 && ui.Top < vt + vh - 100;
        if (onScreen)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = ui.Left;
            Top = ui.Top;
        }
        if (ui.Maximized) WindowState = WindowState.Maximized;
    }

    void SaveWindowState()
    {
        var b = RestoreBounds;
        if (b.IsEmpty) return;
        _s.Ui = new UiState
        {
            Valid = true,
            Left = b.Left,
            Top = b.Top,
            Width = b.Width,
            Height = b.Height,
            Maximized = WindowState == WindowState.Maximized,
        };
    }

    // ---------- настройки <-> UI ----------

    void ApplyToUi()
    {
        CbCodec.ItemsSource = CodecNames;
        CbPreset.ItemsSource = Presets;
        CbSide.ItemsSource = SideNames;
        CbFps.ItemsSource = FpsNames;
        CbAudio.ItemsSource = AudioNames;
        CbDenoise.ItemsSource = DenoiseNames;
        CbVolMode.ItemsSource = VolModeNames;

        RbCpu.IsChecked = _s.Mode == EncodeMode.Cpu;
        RbGpu.IsChecked = _s.Mode == EncodeMode.Gpu;
        RbBoth.IsChecked = _s.Mode == EncodeMode.Both;
        CbCodec.SelectedIndex = _s.Codec == VideoCodec.Hevc ? 1 : 0;
        SlQuality.Value = Math.Clamp(_s.Quality, 16, 40);
        SlGpuQuality.Value = Math.Clamp(_s.GpuQuality, 20, 51);
        CbPreset.SelectedItem = Presets.Contains(_s.CpuPreset) ? _s.CpuPreset : "slow";
        CbSide.SelectedIndex = Math.Max(0, Array.IndexOf(SideValues, _s.MaxShortSide));
        CbFps.SelectedIndex = Math.Max(0, Array.IndexOf(FpsValues, _s.MaxFps));
        CbAudio.SelectedIndex = _s.Audio == AudioMode.None ? 4 : _s.Audio == AudioMode.Copy ? 3 : _s.AudioKbps <= 96 ? 0 : _s.AudioKbps >= 160 ? 2 : 1;
        CbDenoise.SelectedIndex = (int)_s.Denoise;
        ChkNameDate.IsChecked = _s.NameDate;
        ChkNameCoords.IsChecked = _s.NameCoords;
        ChkNameGeo.IsChecked = _s.NameGeo;
        ChkNameRes.IsChecked = _s.NameResolution;
        ChkNameCodec.IsChecked = _s.NameCodec;
        ChkNameBitrate.IsChecked = _s.NameBitrate;
        ChkNameParams.IsChecked = _s.NameParams;
        ChkStrip.IsChecked = _s.StripEnabled;
        ChkStripLoc.IsChecked = _s.StripLocation;
        ChkStripDates.IsChecked = _s.StripDates;
        ChkStripDevice.IsChecked = _s.StripDevice;
        ChkStripOther.IsChecked = _s.StripOther;
        ChkStripTracks.IsChecked = _s.StripStreamTags;
        ChkStripChapters.IsChecked = _s.StripChapters;
        ChkBeside.IsChecked = _s.SaveBesideOriginal;
        TbFolder.Text = _s.OutputFolder;
        TbSuffix.Text = _s.Suffix;
        ChkShift.IsChecked = _s.ShiftFileTimes;
        ChkLowPriority.IsChecked = _s.LowPriority;
        ChkCutSnap.IsChecked = _s.CutSnapToKeyframes;
        UpdateMetaSummary();
        var cores = Math.Min(Environment.ProcessorCount, 64);
        SlMaxCores.Maximum = SlMinCores.Maximum = cores;
        CbThermalMode.ItemsSource = new[] { "Постоянный лимит ядер", "Автоматически по температуре" };
        CbThermalSource.ItemsSource = new[]
        {
            "Автоопределение (LibreHardwareMonitor или OpenHardwareMonitor)",
            "LibreHardwareMonitor (веб-сервер)",
            "OpenHardwareMonitor (WMI)",
            "Windows (тепловые зоны, обычно не процессор)",
        };
        ChkThermal.IsChecked = _s.ThermalEnabled;
        CbThermalMode.SelectedIndex = (int)_s.ThermalMode;
        SlMaxCores.Value = _s.ThermalMaxCores > 0 ? Math.Clamp(_s.ThermalMaxCores, 1, cores) : cores;
        SlMinCores.Value = Math.Clamp(_s.ThermalMinCores, 1, cores);
        SlTempLimit.Value = Math.Clamp(_s.ThermalLimitC, 60, 100);
        CbThermalSource.SelectedIndex = (int)_s.ThermalSource;
        UpdateThermalPanels();
        CbVolMode.SelectedIndex = (int)_s.VolumeMode;
        SlVolume.Value = Math.Clamp(_s.VolumePercent, 10, 500);
        RbOpCompress.IsChecked = _s.Operation == Operation.Compress;
        RbOpStrip.IsChecked = _s.Operation == Operation.StripOnly;
        RbOpVolume.IsChecked = _s.Operation == Operation.Volume;
        OnBesideChanged(this, new RoutedEventArgs());
        _prevOp = Operation.Compress;
        ChkStrip.IsEnabled = true;
        _uiReady = true;
        OnOperationChanged(this, new RoutedEventArgs());
        UpdateVolPanel();
    }

    Operation CurrentOperation() =>
        RbOpStrip.IsChecked == true ? Operation.StripOnly : RbOpVolume.IsChecked == true ? Operation.Volume : Operation.Compress;

    void OnOperationChanged(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        var op = CurrentOperation();
        PanCompress.Visibility = op == Operation.Compress ? Visibility.Visible : Visibility.Collapsed;
        PanVolume.Visibility = op == Operation.Volume ? Visibility.Visible : Visibility.Collapsed;
        PanSuffix.Visibility = op == Operation.Compress ? Visibility.Visible : Visibility.Collapsed;

        if (op == Operation.StripOnly && _prevOp != Operation.StripOnly)
        {
            _stripBackup = ChkStrip.IsChecked == true;
            ChkStrip.IsChecked = true;
            ChkStrip.IsEnabled = false;
            ExpStrip.IsExpanded = true;
        }
        else if (op != Operation.StripOnly && _prevOp == Operation.StripOnly)
        {
            ChkStrip.IsChecked = _stripBackup;
            ChkStrip.IsEnabled = true;
        }
        _prevOp = op;
        BtnStart.Content = op == Operation.Compress ? "Сжать" : op == Operation.StripOnly ? "Применить метаданные" : "Изменить звук";
    }

    void OnVolModeChanged(object sender, SelectionChangedEventArgs e) => UpdateVolPanel();

    void UpdateVolPanel()
    {
        if (PanVolGain == null) return;
        PanVolGain.Visibility = CbVolMode.SelectedIndex <= 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- профили ----------

    void LoadProfiles(string? select)
    {
        _profiles = ProfileStore.Load();
        RefreshProfileList(select);
    }

    void RefreshProfileList(string? select)
    {
        _profileSuppress = true;
        var items = new List<string> { NoProfile };
        items.AddRange(_profiles.Select(p => p.Name));
        CbProfile.ItemsSource = items;
        CbProfile.SelectedItem = select != null && items.Contains(select) ? select : NoProfile;
        _profileSuppress = false;
    }

    string? SelectedProfileName => CbProfile.SelectedIndex > 0 ? CbProfile.SelectedItem as string : null;

    void OnProfileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_profileSuppress || SelectedProfileName is not { } name) return;
        var p = _profiles.FirstOrDefault(x => x.Name == name);
        if (p == null) return;
        _s.CopyFrom(p.Settings);
        _s.Operation = p.Operation;
        ApplyToUi();
        OverallText.Text = $"Применён профиль «{name}»";
    }

    void OnProfileSave(object sender, RoutedEventArgs e)
    {
        if (SelectedProfileName is not { } name) { OnProfileSaveAs(sender, e); return; }
        var p = _profiles.FirstOrDefault(x => x.Name == name);
        if (p == null) return;
        ReadFromUi();
        p.Settings = _s.Clone();
        p.Operation = _s.Operation;
        ProfileStore.Save(_profiles);
        OverallText.Text = $"Профиль «{name}» сохранён";
    }

    void OnProfileSaveAs(object sender, RoutedEventArgs e)
    {
        var name = PromptWindow.Ask(this, "Новый профиль", "Имя профиля:", SelectedProfileName ?? "");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (name.Length > 60) name = name[..60];
        ReadFromUi();
        var existing = _profiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            var r = MessageBox.Show(this, $"Профиль «{existing.Name}» уже есть. Перезаписать?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
            existing.Settings = _s.Clone();
            existing.Operation = _s.Operation;
            name = existing.Name;
        }
        else
        {
            _profiles.Add(new Profile { Name = name, Operation = _s.Operation, Settings = _s.Clone() });
        }
        ProfileStore.Save(_profiles);
        RefreshProfileList(name);
        OverallText.Text = $"Профиль «{name}» сохранён";
    }

    void OnProfileRename(object sender, RoutedEventArgs e)
    {
        if (SelectedProfileName is not { } name) return;
        var cur = _profiles.FirstOrDefault(p => p.Name == name);
        if (cur == null) return;
        var nn = PromptWindow.Ask(this, "Переименовать профиль", "Новое имя:", name);
        if (string.IsNullOrWhiteSpace(nn) || nn == name) return;
        if (nn.Length > 60) nn = nn[..60];
        if (_profiles.Any(p => p != cur && p.Name.Equals(nn, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, "Профиль с таким именем уже есть.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        cur.Name = nn;
        ProfileStore.Save(_profiles);
        RefreshProfileList(nn);
    }

    void OnProfileDelete(object sender, RoutedEventArgs e)
    {
        if (SelectedProfileName is not { } name) return;
        var r = MessageBox.Show(this, $"Удалить профиль «{name}»?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        _profiles.RemoveAll(p => p.Name == name);
        ProfileStore.Save(_profiles);
        RefreshProfileList(null);
    }

    // ---------- метаданные ----------

    void UpdateMetaSummary() =>
        TxtMetaSummary.Text = _s.Meta.IsEmpty ? "Правок метаданных нет." : "Будет изменено: " + _s.Meta.Summary();

    void OnOpenMetaEditor(object sender, RoutedEventArgs e)
    {
        var job = JobList.SelectedItems.OfType<JobItem>().FirstOrDefault() ?? _jobs.FirstOrDefault();
        var w = new MetadataWindow(job?.Info, _jobs.ToList(), _s.Meta) { Owner = this };
        if (w.ShowDialog() == true)
        {
            _s.Meta = w.Result;
            UpdateMetaSummary();
        }
    }

    void OnResetMeta(object sender, RoutedEventArgs e)
    {
        _s.Meta = new MetadataEdits();
        UpdateMetaSummary();
    }

    void OnHelp(object sender, RoutedEventArgs e) => new HelpWindow { Owner = this }.Show();

    // ---------- подсказки ----------

    static void Tip(FrameworkElement? el, string text)
    {
        if (el == null) return;
        el.ToolTip = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
        ToolTipService.SetShowDuration(el, 120000);
        ToolTipService.SetInitialShowDelay(el, 300);
    }

    void SetupTips()
    {
        Tip(GbProfile, Tips.Profile);
        Tip(RbOpCompress, Tips.OpCompress);
        Tip(RbOpStrip, Tips.OpStrip);
        Tip(RbOpVolume, Tips.OpVolume);
        Tip(GbEngine, Tips.Engine);
        Tip(RbCpu, Tips.EngineCpu);
        Tip(RbGpu, Tips.EngineGpu);
        Tip(RbBoth, Tips.EngineBoth);
        Tip(LblCodec, Tips.Codec); Tip(CbCodec, Tips.Codec);
        Tip(LblQuality, Tips.QualityCpu); Tip(SlQuality, Tips.QualityCpu);
        Tip(LblGpuQuality, Tips.QualityGpu); Tip(SlGpuQuality, Tips.QualityGpu);
        Tip(LblPreset, Tips.Preset); Tip(CbPreset, Tips.Preset);
        Tip(LblSide, Tips.Side); Tip(CbSide, Tips.Side);
        Tip(LblFps, Tips.Fps); Tip(CbFps, Tips.Fps);
        Tip(LblDenoise, Tips.Denoise); Tip(CbDenoise, Tips.Denoise);
        Tip(LblAudio, Tips.Audio); Tip(CbAudio, Tips.Audio);
        Tip(ChkLowPriority, Tips.LowPriority);
        Tip(ChkBeside, Tips.Beside);
        Tip(ChkShift, Tips.Shift);
        Tip(ChkNameDate, Tips.NameDate);
        Tip(ChkNameCoords, Tips.NameCoords);
        Tip(ChkNameGeo, Tips.NameGeo);
        Tip(ChkNameRes, Tips.NameRes);
        Tip(ChkNameCodec, Tips.NameCodec);
        Tip(ChkNameBitrate, Tips.NameBitrate);
        Tip(ChkNameParams, Tips.NameParams);
        Tip(BtnMetaEditor, Tips.MetaEditor);
        Tip(BtnCutEditor, Tips.CutEditor);
        Tip(ChkCutSnap, Tips.CutSnap);
        Tip(BtnCutApply, Tips.CutApply);
        Tip(BtnCutApplyEnc, Tips.CutApplyEnc);
        Tip(BtnEstimate, Tips.Estimate);
        Tip(BtnExif, Tips.Exif);
        Tip(ChkThermal, Tips.Thermal);
        Tip(LblThermalMode, Tips.ThermalMode); Tip(CbThermalMode, Tips.ThermalMode);
        Tip(LblMaxCores, Tips.ThermalCores); Tip(SlMaxCores, Tips.ThermalCores);
        Tip(LblTempLimit, Tips.ThermalLimit); Tip(SlTempLimit, Tips.ThermalLimit);
        Tip(LblMinCores, Tips.ThermalMin); Tip(SlMinCores, Tips.ThermalMin);
        Tip(LblThermalSource, Tips.ThermalSource); Tip(CbThermalSource, Tips.ThermalSource);
        Tip(BtnSensorDownload, Tips.SensorTool);
        Tip(BtnSensorLaunch, Tips.SensorLaunch);
        Tip(ChkStrip, Tips.StripMaster);
        Tip(ChkStripLoc, Tips.StripLoc);
        Tip(ChkStripDates, Tips.StripDates);
        Tip(ChkStripDevice, Tips.StripDevice);
        Tip(ChkStripOther, Tips.StripOther);
        Tip(ChkStripTracks, Tips.StripTracks);
        Tip(ChkStripChapters, Tips.StripChapters);
        Tip(LblVolMode, Tips.VolMode); Tip(CbVolMode, Tips.VolMode);
        Tip(LblVolume, Tips.VolGain); Tip(SlVolume, Tips.VolGain);
    }

    void ReadFromUi()
    {
        _s.Mode = RbGpu.IsChecked == true ? EncodeMode.Gpu : RbBoth.IsChecked == true ? EncodeMode.Both : EncodeMode.Cpu;
        _s.Codec = CbCodec.SelectedIndex == 1 ? VideoCodec.Hevc : VideoCodec.H264;
        _s.Quality = (int)SlQuality.Value;
        _s.GpuQuality = (int)SlGpuQuality.Value;
        _s.CpuPreset = CbPreset.SelectedItem as string ?? "slow";
        _s.MaxShortSide = SideValues[Math.Max(0, CbSide.SelectedIndex)];
        _s.MaxFps = FpsValues[Math.Max(0, CbFps.SelectedIndex)];
        switch (CbAudio.SelectedIndex)
        {
            case 0: _s.Audio = AudioMode.Aac; _s.AudioKbps = 96; break;
            case 2: _s.Audio = AudioMode.Aac; _s.AudioKbps = 160; break;
            case 3: _s.Audio = AudioMode.Copy; break;
            case 4: _s.Audio = AudioMode.None; break;
            default: _s.Audio = AudioMode.Aac; _s.AudioKbps = 128; break;
        }
        _s.Denoise = (DenoiseLevel)Math.Max(0, CbDenoise.SelectedIndex);
        _s.NameDate = ChkNameDate.IsChecked == true;
        _s.NameCoords = ChkNameCoords.IsChecked == true;
        _s.NameGeo = ChkNameGeo.IsChecked == true;
        _s.NameResolution = ChkNameRes.IsChecked == true;
        _s.NameCodec = ChkNameCodec.IsChecked == true;
        _s.NameBitrate = ChkNameBitrate.IsChecked == true;
        _s.NameParams = ChkNameParams.IsChecked == true;
        _s.Operation = _forcedOp ?? CurrentOperation();
        _s.CutSnapToKeyframes = ChkCutSnap.IsChecked == true;
        _s.StripEnabled = _s.Operation == Operation.StripOnly ? _stripBackup : ChkStrip.IsChecked == true;
        _s.LowPriority = ChkLowPriority.IsChecked == true;
        _s.ThermalEnabled = ChkThermal.IsChecked == true;
        _s.ThermalMode = (ThermalMode)Math.Max(0, CbThermalMode.SelectedIndex);
        _s.ThermalMaxCores = (int)SlMaxCores.Value >= (int)SlMaxCores.Maximum ? 0 : (int)SlMaxCores.Value;
        _s.ThermalMinCores = (int)SlMinCores.Value;
        _s.ThermalLimitC = (int)SlTempLimit.Value;
        _s.ThermalSource = (ThermalSource)Math.Max(0, CbThermalSource.SelectedIndex);
        _s.VolumeMode = (VolumeMode)Math.Max(0, CbVolMode.SelectedIndex);
        _s.VolumePercent = (int)SlVolume.Value;
        _s.StripLocation = ChkStripLoc.IsChecked == true;
        _s.StripDates = ChkStripDates.IsChecked == true;
        _s.StripDevice = ChkStripDevice.IsChecked == true;
        _s.StripOther = ChkStripOther.IsChecked == true;
        _s.StripStreamTags = ChkStripTracks.IsChecked == true;
        _s.StripChapters = ChkStripChapters.IsChecked == true;
        _s.SaveBesideOriginal = ChkBeside.IsChecked == true;
        _s.OutputFolder = TbFolder.Text.Trim();
        _s.Suffix = TbSuffix.Text;
        _s.ShiftFileTimes = ChkShift.IsChecked == true;
    }

    // ---------- интеграция с Windows ----------

    static string ExePath => Environment.ProcessPath ?? "ffmpeg-gui-win.exe";

    void Shell(Action action, string okMessage)
    {
        try
        {
            action();
            MessageBox.Show(this, okMessage, Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void OnRegister(object sender, RoutedEventArgs e) =>
        Shell(() => ShellIntegration.RegisterContextMenu(ExePath),
            "Пункты добавлены в контекстное меню видеофайлов (в Windows 11 — «Показать дополнительные параметры») и в список «Открыть с помощью».\nЕсли переместите программу — зарегистрируйте заново.");

    void OnUnregister(object sender, RoutedEventArgs e) =>
        Shell(ShellIntegration.UnregisterContextMenu, "Пункты контекстного меню удалены.");

    void OnSendToAdd(object sender, RoutedEventArgs e) =>
        Shell(() => ShellIntegration.AddSendTo(ExePath),
            "Ярлык добавлен: «Отправить» → «ffmpeg-gui-win». Выбранные файлы откроются в окне программы: настройте параметры и нажмите кнопку запуска.");

    void OnSendToRemove(object sender, RoutedEventArgs e) =>
        Shell(ShellIntegration.RemoveSendTo, "Ярлык удалён из меню «Отправить».");

    // ---------- один экземпляр ----------

    async Task PipeLoopAsync()
    {
        while (true)
        {
            try
            {
                using var server = new NamedPipeServerStream(SingleInstance.PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync();
                using var reader = new StreamReader(server, Encoding.UTF8);
                var text = await reader.ReadToEndAsync();
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length == 0) continue;
                var run = lines[0] == "RUN";
                AddFiles(lines.Skip(1));
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                if (run) ScheduleRun();
            }
            catch
            {
                await Task.Delay(500);
            }
        }
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_running)
        {
            var r = MessageBox.Show(this, "Идёт сжатие. Остановить и выйти?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
            _cts?.Cancel();
        }
        _estCts?.Cancel();
        SaveWindowState();
        ReadFromUi();
        SettingsStore.Save(_s);
    }
}

using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using FfmpegGui.Core;

namespace FfmpegGui.App;

public partial class CutWindow : Window
{
    sealed class ClipRow
    {
        public int N { get; init; }
        public ClipRange Clip { get; init; } = null!;
        public string StartText => TimeText.Format(Clip.Start);
        public string EndText => TimeText.Format(Clip.End);
        public string DurText => TimeText.Format(Clip.Duration);
        public string SnapText { get; set; } = "";
    }

    readonly JobItem _job;
    readonly FfmpegPaths _ff;
    readonly List<ClipRange> _clips = new();
    readonly ObservableCollection<ClipRow> _rows = new();
    MediaInfo? _info;
    IReadOnlyList<double>? _keys;
    double _dur = 1, _pos;
    double? _pStart, _pEnd;
    CancellationTokenSource? _frameCts, _keyCts;
    bool _busy;

    public CutWindow(JobItem job, FfmpegPaths ff)
    {
        InitializeComponent();
        _job = job;
        _ff = ff;
        Title = $"Нарезка на клипы — {job.Name}";
        _clips.AddRange(job.Clips.Select(c => new ClipRange { Start = c.Start, End = c.End }));
        GridClips.ItemsSource = _rows;
        Timeline.PositionChanged += t => SetPosition(t);
        Loaded += OnLoaded;
        Closed += (_, _) => { _frameCts?.Cancel(); _keyCts?.Cancel(); };
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _info = _job.Info ?? await Probe.RunAsync(_ff.Ffprobe, _job.Path);
        }
        catch { }
        if (_info == null)
        {
            TxtPreviewState.Text = "Не удалось прочитать видео";
            return;
        }
        _job.Info = _info;
        _dur = Math.Max(0.1, _info.DurationSec);
        Timeline.Duration = _dur;
        RefreshRows();
        SetPosition(_clips.Count > 0 ? _clips.Min(c => c.Start) : 0);

        _keyCts = new CancellationTokenSource();
        try
        {
            _keys = await KeyframeIndex.ProbeAsync(_ff.Ffprobe, _job.Path, _keyCts.Token);
        }
        catch (OperationCanceledException) { return; }
        if (_keys is { Count: > 1 })
        {
            var avg = _dur / _keys.Count;
            TxtKeyInfo.Text = $"Ключевых кадров: {_keys.Count} (примерно каждые {avg:0.0} с). Нарезка без перекодирования возможна только по ним; " +
                              "столбец справа показывает, как будут выглядеть границы. Со сжатием границы точные.";
        }
        else
        {
            TxtKeyInfo.Text = "Ключевые кадры не определены: при нарезке без перекодирования начало может быть неточным.";
        }
        RefreshRows();
    }

    // ---------- положение и кадр ----------

    void SetPosition(double t)
    {
        _pos = Math.Clamp(Math.Round(t * 10) / 10, 0, _dur);
        Timeline.Position = _pos;
        TxtTime.Text = $"{TimeText.Format(_pos)} / {TimeText.Format(_dur)}";
        RequestFrame();
    }

    async void RequestFrame()
    {
        _frameCts?.Cancel();
        var cts = new CancellationTokenSource();
        _frameCts = cts;
        var t = Math.Min(_pos, Math.Max(0, _dur - 0.2));
        try
        {
            await Task.Delay(90, cts.Token);
            var bytes = await FrameGrabber.GrabJpegAsync(_ff.Ffmpeg, _job.Path, t, 1280, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (bytes == null) { TxtPreviewState.Text = "Не удалось получить кадр"; return; }
            var bi = new BitmapImage();
            using (var ms = new MemoryStream(bytes))
            {
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = ms;
                bi.EndInit();
            }
            bi.Freeze();
            Preview.Source = bi;
            TxtPreviewState.Text = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { TxtPreviewState.Text = ex.Message; }
    }

    void OnStepM10(object s, RoutedEventArgs e) => SetPosition(_pos - 10);
    void OnStepM1(object s, RoutedEventArgs e) => SetPosition(_pos - 1);
    void OnStepM01(object s, RoutedEventArgs e) => SetPosition(_pos - 0.1);
    void OnStepP01(object s, RoutedEventArgs e) => SetPosition(_pos + 0.1);
    void OnStepP1(object s, RoutedEventArgs e) => SetPosition(_pos + 1);
    void OnStepP10(object s, RoutedEventArgs e) => SetPosition(_pos + 10);

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox tb)
        {
            if (e.Key == Key.Enter)
            {
                tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                e.Handled = true;
            }
            return;
        }
        if (GridClips.IsKeyboardFocusWithin) return;
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 1.0 : Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10.0 : 0.1;
        switch (e.Key)
        {
            case Key.Left: SetPosition(_pos - step); break;
            case Key.Right: SetPosition(_pos + step); break;
            case Key.I: OnMarkStart(this, new RoutedEventArgs()); break;
            case Key.O: OnMarkEnd(this, new RoutedEventArgs()); break;
            case Key.A: OnAdd(this, new RoutedEventArgs()); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---------- отметки ----------

    void UpdatePending()
    {
        _busy = true;
        TbStart.Text = _pStart is { } s ? TimeText.Format(s) : "";
        TbEnd.Text = _pEnd is { } e ? TimeText.Format(e) : "";
        TbDur.Text = _pEnd is { } e2 ? TimeText.Format(e2 - (_pStart ?? 0)) : "";
        _busy = false;
        Timeline.PendingStart = _pStart;
        Timeline.PendingEnd = _pEnd;
    }

    void OnMarkStart(object sender, RoutedEventArgs e)
    {
        TxtStatus.Text = "";
        _pStart = _pos;
        if (_pEnd is { } end && end <= _pos) _pEnd = null;
        UpdatePending();
    }

    void OnMarkEnd(object sender, RoutedEventArgs e)
    {
        TxtStatus.Text = "";
        var s = _pStart ?? 0;
        if (_pos <= s + 0.05)
        {
            TxtStatus.Text = "Конец должен быть позже начала.";
            return;
        }
        _pStart ??= 0;
        _pEnd = _pos;
        UpdatePending();
    }

    void OnAdd(object sender, RoutedEventArgs e)
    {
        TxtStatus.Text = "";
        var s = _pStart ?? 0;
        var en = _pEnd ?? _pos;
        if (en <= s + 0.05)
        {
            TxtStatus.Text = "Задайте начало и конец: конец должен быть позже начала.";
            return;
        }
        _clips.Add(new ClipRange { Start = s, End = Math.Min(en, _dur) });
        _pStart = _pEnd = null;
        UpdatePending();
        RefreshRows();
    }

    void OnStartField(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        TxtStatus.Text = "";
        if (string.IsNullOrWhiteSpace(TbStart.Text)) { _pStart = null; UpdatePending(); return; }
        if (!TimeText.TryParse(TbStart.Text, out var v)) { UpdatePending(); TxtStatus.Text = "Формат времени: 1:23.4 или 83.4"; return; }
        v = Math.Min(v, Math.Max(0, _dur - 0.1));
        _pStart = v;
        if (_pEnd is { } end && end <= v) _pEnd = Math.Min(_dur, v + 0.1);
        UpdatePending();
        SetPosition(v);
    }

    void OnEndField(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        TxtStatus.Text = "";
        if (string.IsNullOrWhiteSpace(TbEnd.Text)) { _pEnd = null; UpdatePending(); return; }
        if (!TimeText.TryParse(TbEnd.Text, out var v)) { UpdatePending(); TxtStatus.Text = "Формат времени: 1:23.4 или 83.4"; return; }
        v = Math.Min(v, _dur);
        if (v <= (_pStart ?? 0) + 0.05)
        {
            UpdatePending();
            TxtStatus.Text = "Конец должен быть позже начала.";
            return;
        }
        _pStart ??= 0;
        _pEnd = v;
        UpdatePending();
        SetPosition(v);
    }

    void OnDurField(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        TxtStatus.Text = "";
        if (string.IsNullOrWhiteSpace(TbDur.Text)) { UpdatePending(); return; }
        if (!TimeText.TryParse(TbDur.Text, out var d) || d < 0.1) { UpdatePending(); TxtStatus.Text = "Длительность: не меньше 0,1 с, формат 1:23.4 или 83.4"; return; }
        var s = _pStart ?? 0;
        var end = Math.Min(_dur, s + d);
        if (end <= s + 0.05) { UpdatePending(); TxtStatus.Text = "Клип выходит за конец видео."; return; }
        _pStart = s;
        _pEnd = end;
        UpdatePending();
        SetPosition(end);
    }

    // ---------- список клипов ----------

    void RefreshRows()
    {
        _rows.Clear();
        var i = 0;
        foreach (var c in _clips.OrderBy(c => c.Start))
        {
            var row = new ClipRow { N = ++i, Clip = c };
            if (_keys is { Count: > 0 })
            {
                var (s, e) = KeyframeIndex.Snap(_keys, c.Start, c.End, _dur);
                row.SnapText = $"{TimeText.Format(s)} – {TimeText.Format(e)} ({TimeText.Format(e - s)})";
            }
            else
            {
                row.SnapText = _keys == null && _info != null ? "…" : "";
            }
            _rows.Add(row);
        }
        Timeline.SetClips(_clips.Select(c => (c.Start, c.End)));
    }

    ClipRow? Selected => GridClips.SelectedItem as ClipRow;

    void OnShowStart(object sender, RoutedEventArgs e)
    {
        if (Selected is { } r) SetPosition(r.Clip.Start);
    }

    void OnToFields(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } r) return;
        _pStart = r.Clip.Start;
        _pEnd = r.Clip.End;
        UpdatePending();
        SetPosition(r.Clip.Start);
    }

    void OnGridDoubleClick(object sender, MouseButtonEventArgs e) => OnToFields(sender, e);

    void OnDeleteClip(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } r) return;
        _clips.Remove(r.Clip);
        RefreshRows();
    }

    void OnOk(object sender, RoutedEventArgs e)
    {
        _job.SetClips(_clips);
        DialogResult = true;
    }
}

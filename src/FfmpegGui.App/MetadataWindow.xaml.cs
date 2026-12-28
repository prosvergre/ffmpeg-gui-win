using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FfmpegGui.Core;

namespace FfmpegGui.App;

public partial class MetadataWindow : Window
{
    sealed class Field
    {
        public string Key = "";
        public TagEdit Edit = null!;
        public TextBox Box = null!;
        public CheckBox Clear = null!;
        public string Original = "";
    }

    sealed class FileRow : INotifyPropertyChanged
    {
        public string Path { get; init; } = "";
        public string Name { get; init; } = "";
        public string Current { get; init; } = "";
        string _text = "";
        public string Text
        {
            get => _text;
            set
            {
                _text = value ?? "";
                Validate();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
            }
        }
        public string StatusText { get; private set; } = "как общие";
        public bool Valid { get; private set; } = true;
        public bool HasOverride { get; private set; }
        public FieldMode Mode { get; private set; } = FieldMode.Keep;
        public double Lat { get; private set; }
        public double Lon { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        void Validate()
        {
            var t = _text.Trim();
            Valid = true;
            HasOverride = false;
            Mode = FieldMode.Keep;
            if (t.Length == 0) { StatusText = "как общие"; return; }
            if (t.Equals("удалить", StringComparison.OrdinalIgnoreCase) || t.Equals("clear", StringComparison.OrdinalIgnoreCase))
            {
                Mode = FieldMode.Clear;
                HasOverride = true;
                StatusText = "удалить координаты";
                return;
            }
            if (GeoParser.TryParse(t, out var la, out var lo, out var err, out var note))
            {
                Mode = FieldMode.Set;
                HasOverride = true;
                Lat = la;
                Lon = lo;
                StatusText = $"ок: {MetadataWindow.Inv(la)}, {MetadataWindow.Inv(lo)}" + (note.Length > 0 ? $" ({note})" : "");
                var norm = $"{MetadataWindow.Inv(la)}, {MetadataWindow.Inv(lo)}";
                if (t != norm) _text = norm; // ссылка заменяется на числа, чтобы было видно, что разобрано
            }
            else
            {
                Valid = false;
                StatusText = "ошибка: " + err;
            }
        }
    }

    readonly ObservableCollection<FileRow> _rows = new();
    readonly MediaInfo? _info;
    MetadataEdits _m;
    readonly List<Field> _fields = new();
    readonly double? _origLat, _origLon;
    bool _suppress;

    /// <summary>Итоговые правки (имеет смысл после DialogResult == true).</summary>
    public MetadataEdits Result => _m;

    public MetadataWindow(MediaInfo? info, IReadOnlyList<JobItem> jobs, MetadataEdits current)
    {
        InitializeComponent();
        _info = info;
        _m = current.Clone();
        _origLat = info?.Latitude;
        _origLon = info?.Longitude;

        TxtHeader.Text = info == null
            ? "Файл не выбран или ещё не прочитан: текущие значения недоступны, но правки можно задать."
            : $"Текущие значения показаны для файла «{Path.GetFileName(info.Path)}». Правки применятся ко всем файлам в очереди.";

        AddField("title", "Название", _m.Title);
        AddField("artist", "Автор / исполнитель", _m.Artist);
        AddField("comment", "Комментарий", _m.Comment);
        AddField("description", "Описание", _m.Description);
        AddField("copyright", "Авторские права", _m.Copyright);
        FillDate();
        FillLocation();
        FillAllTags();
        FillRows(jobs);
    }

    // ---------- координаты по файлам ----------

    void FillRows(IReadOnlyList<JobItem> jobs)
    {
        foreach (var j in jobs)
        {
            var cur = j.Info == null ? "?" : j.Info.Latitude is { } la && j.Info.Longitude is { } lo ? $"{Inv(la)}, {Inv(lo)}" : "нет";
            var row = new FileRow { Path = j.Path, Name = j.Name, Current = cur };
            if (_m.PerFile.TryGetValue(j.Path, out var own))
                row.Text = own.Mode == FieldMode.Clear ? "удалить" : $"{Inv(own.Latitude)}, {Inv(own.Longitude)}";
            _rows.Add(row);
        }
        GridFiles.ItemsSource = _rows;
    }

    void OnRowsPaste(object sender, RoutedEventArgs e)
    {
        var t = "";
        try { if (Clipboard.ContainsText()) t = Clipboard.GetText(); } catch { }
        if (string.IsNullOrWhiteSpace(t)) return;
        foreach (var r in GridFiles.SelectedItems.OfType<FileRow>()) r.Text = t.Trim();
    }

    void OnRowsReset(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.Text = "";
    }

    // ---------- текстовые поля ----------

    string Lookup(string key) =>
        _info?.GlobalTagValues is { } d && d.TryGetValue(key, out var v) ? v : "";

    void AddField(string key, string label, TagEdit edit)
    {
        var f = new Field { Key = key, Edit = edit, Original = Lookup(key) };
        f.Box = new TextBox { Text = edit.Mode == FieldMode.Set ? edit.Value : f.Original, MinHeight = 24, VerticalContentAlignment = VerticalAlignment.Center };
        f.Clear = new CheckBox
        {
            Content = "Очистить",
            IsChecked = edit.Mode == FieldMode.Clear,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        f.Box.IsEnabled = f.Clear.IsChecked != true;
        f.Clear.Checked += (_, _) => f.Box.IsEnabled = false;
        f.Clear.Unchecked += (_, _) => f.Box.IsEnabled = true;

        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(f.Clear, Dock.Right);
        row.Children.Add(f.Clear);
        row.Children.Add(f.Box);
        FieldsPanel.Children.Add(new TextBlock { Text = label });
        FieldsPanel.Children.Add(row);
        _fields.Add(f);
    }

    // ---------- дата ----------

    void FillDate()
    {
        CbDateMode.ItemsSource = new[] { "Не менять", "Задать", "Сдвинуть на…", "Взять из даты изменения файла" };
        var cur = _info?.CreationUtc?.ToLocalTime();
        TxtCurDate.Text = cur != null
            ? $"Сейчас в файле: {cur.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} (по часам вашего компьютера)"
            : "В файле нет даты создания.";
        var shown = _m.DateMode == DateMode.Set
            ? _m.DateLocal
            : cur ?? (_info != null ? File.GetLastWriteTime(_info.Path) : DateTime.Now);
        DpDate.SelectedDate = shown.Date;
        TbTime.Text = shown.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        TbShift.Text = MetadataEdits.FormatShift(_m.ShiftMinutes);
        CbDateMode.SelectedIndex = (int)_m.DateMode;
        UpdateDatePanels();
    }

    void OnDateModeChanged(object sender, SelectionChangedEventArgs e) => UpdateDatePanels();

    void UpdateDatePanels()
    {
        if (PanDateSet == null || PanDateShift == null) return;
        PanDateSet.Visibility = CbDateMode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanDateShift.Visibility = CbDateMode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- место ----------

    internal static string Inv(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);

    void FillLocation()
    {
        TxtCurLoc.Text = _origLat is { } la && _origLon is { } lo
            ? $"Сейчас в файле: {Inv(la)}, {Inv(lo)}"
            : "В файле нет координат.";
        _suppress = true;
        if (_m.LocationMode == FieldMode.Set)
        {
            TbLat.Text = Inv(_m.Latitude);
            TbLon.Text = Inv(_m.Longitude);
        }
        else if (_origLat != null && _origLon != null)
        {
            TbLat.Text = Inv(_origLat.Value);
            TbLon.Text = Inv(_origLon.Value);
        }
        _suppress = false;
        ChkClearLoc.IsChecked = _m.LocationMode == FieldMode.Clear;
        ValidateLatLon();
    }

    bool TryReadLatLon(out double lat, out double lon, out string error)
    {
        lat = lon = 0;
        error = "";
        if (!GeoParser.TryParseNumber(TbLat.Text, out lat) || !GeoParser.TryParseNumber(TbLon.Text, out lon))
        {
            error = "Введите широту и долготу числами, например 40.9954 и 69.3646.";
            return false;
        }
        return GeoParser.Validate(lat, lon, out error);
    }

    void SetStatus(string text, bool ok)
    {
        TxtGeoStatus.Text = text;
        TxtGeoStatus.Foreground = ok ? Brushes.ForestGreen : Brushes.Firebrick;
    }

    void ValidateLatLon()
    {
        if (string.IsNullOrWhiteSpace(TbLat.Text) && string.IsNullOrWhiteSpace(TbLon.Text))
        {
            TxtGeoStatus.Text = "";
            return;
        }
        if (TryReadLatLon(out var la, out var lo, out var err)) SetStatus($"Координаты корректны: {Inv(la)}, {Inv(lo)}", true);
        else SetStatus(err, false);
    }

    void OnLatLonChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppress || TxtGeoStatus == null) return;
        ChkClearLoc.IsChecked = false;
        ValidateLatLon();
    }

    void OnPasteChanged(object sender, TextChangedEventArgs e)
    {
        var t = TbPaste.Text;
        if (string.IsNullOrWhiteSpace(t)) return;
        if (GeoParser.TryParse(t, out var la, out var lo, out var err, out var note))
        {
            _suppress = true;
            TbLat.Text = Inv(la);
            TbLon.Text = Inv(lo);
            _suppress = false;
            ChkClearLoc.IsChecked = false;
            SetStatus($"Распознано: {Inv(la)}, {Inv(lo)} (взято: {note})", true);
        }
        else
        {
            SetStatus(err, false);
        }
    }

    void OnPasteClipboard(object sender, RoutedEventArgs e)
    {
        try { if (Clipboard.ContainsText()) TbPaste.Text = Clipboard.GetText(); } catch { }
    }

    bool CurrentCoords(out double lat, out double lon)
    {
        if (TryReadLatLon(out lat, out lon, out _)) return true;
        if (_origLat is { } a && _origLon is { } b) { lat = a; lon = b; return true; }
        lat = lon = 0;
        return false;
    }

    static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
    }

    void OnOpenOsm(object sender, RoutedEventArgs e)
    {
        if (CurrentCoords(out var la, out var lo))
            OpenUrl($"https://www.openstreetmap.org/?mlat={Inv(la)}&mlon={Inv(lo)}#map=16/{Inv(la)}/{Inv(lo)}");
        else
            OpenUrl("https://www.openstreetmap.org/");
    }

    void OnOpenGoogle(object sender, RoutedEventArgs e)
    {
        if (CurrentCoords(out var la, out var lo)) OpenUrl($"https://www.google.com/maps?q={Inv(la)},{Inv(lo)}");
        else OpenUrl("https://www.google.com/maps");
    }

    // ---------- все теги ----------

    void FillAllTags()
    {
        if (_info == null)
        {
            TbAllTags.Text = "Нет данных: файл не выбран или не прочитан.";
            return;
        }
        var sb = new StringBuilder();
        void Section(string title, IReadOnlyDictionary<string, string>? d)
        {
            sb.AppendLine(title);
            if (d == null || d.Count == 0) { sb.AppendLine("  (нет тегов)"); sb.AppendLine(); return; }
            foreach (var kv in d.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)) sb.AppendLine($"  {kv.Key} = {kv.Value}");
            sb.AppendLine();
        }
        sb.AppendLine(_info.Path);
        sb.AppendLine(_info.Summary);
        sb.AppendLine();
        Section("Контейнер (общие теги):", _info.GlobalTagValues);
        Section("Видеодорожка:", _info.VideoTagValues);
        if (_info.HasAudio) Section("Звуковая дорожка:", _info.AudioTagValues);
        sb.AppendLine("Просмотр только для чтения. Редактируются основные теги на первой вкладке.");
        TbAllTags.Text = sb.ToString();
    }

    // ---------- применить ----------

    void OnResetAll(object sender, RoutedEventArgs e)
    {
        _m = new MetadataEdits();
        DialogResult = true;
    }

    void OnApply(object sender, RoutedEventArgs e)
    {
        // дата
        var mode = (DateMode)Math.Max(0, CbDateMode.SelectedIndex);
        if (mode == DateMode.Set)
        {
            if (DpDate.SelectedDate is not { } d || !TimeSpan.TryParse(TbTime.Text.Trim(), CultureInfo.InvariantCulture, out var ts) || ts < TimeSpan.Zero || ts >= TimeSpan.FromDays(1))
            {
                MessageBox.Show(this, "Укажите дату и время в формате ЧЧ:ММ:СС.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _m.DateLocal = d.Date + ts;
        }
        else if (mode == DateMode.Shift)
        {
            if (!MetadataEdits.TryParseShift(TbShift.Text, out var min))
            {
                MessageBox.Show(this, "Сдвиг указывайте так: +3:00, -0:30, +3h или -90m.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _m.ShiftMinutes = min;
        }

        // координаты
        if (ChkClearLoc.IsChecked == true)
        {
            _m.LocationMode = FieldMode.Clear;
        }
        else if (string.IsNullOrWhiteSpace(TbLat.Text) && string.IsNullOrWhiteSpace(TbLon.Text))
        {
            _m.LocationMode = FieldMode.Keep;
        }
        else if (TryReadLatLon(out var la, out var lo, out var err))
        {
            var same = _origLat is { } oa && _origLon is { } ob && Math.Abs(la - oa) < 1e-6 && Math.Abs(lo - ob) < 1e-6;
            if (same) _m.LocationMode = FieldMode.Keep;
            else { _m.LocationMode = FieldMode.Set; _m.Latitude = la; _m.Longitude = lo; }
        }
        else
        {
            MessageBox.Show(this, "Координаты некорректны: " + err, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _m.DateMode = mode;

        // индивидуальные координаты
        if (_rows.FirstOrDefault(r => !r.Valid) is { } bad)
        {
            Tabs.SelectedIndex = 1;
            MessageBox.Show(this, $"Проверьте координаты файла «{bad.Name}» на вкладке «Файлы и координаты».", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _m.PerFile.Clear();
        foreach (var r in _rows.Where(r => r.HasOverride))
            _m.PerFile[r.Path] = new PerFileLocation { Mode = r.Mode, Latitude = r.Lat, Longitude = r.Lon };

        // текстовые поля
        foreach (var f in _fields)
        {
            var text = f.Box.Text.Trim();
            if (f.Clear.IsChecked == true) { f.Edit.Mode = FieldMode.Clear; f.Edit.Value = ""; }
            else if (text == f.Original.Trim()) { f.Edit.Mode = FieldMode.Keep; f.Edit.Value = ""; }
            else if (text.Length == 0) { f.Edit.Mode = FieldMode.Clear; f.Edit.Value = ""; }
            else { f.Edit.Mode = FieldMode.Set; f.Edit.Value = text; }
        }
        DialogResult = true;
    }
}

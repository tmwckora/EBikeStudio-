using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using EBike.Core;
using Microsoft.Win32;

namespace EBike.App;

public partial class MainWindow : Window
{
    private const double LiveWindowSeconds = 10.0;

    /// <summary>In-memory stand-in for the firmware parameter store until the link is wired up.</summary>
    private readonly Dictionary<ParamId, int> _mockDevice = new();

    private readonly List<ParamRow> _rows = new();
    private readonly ConcurrentQueue<Telemetry> _pending = new();

    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _rateTimer;

    private ITelemetrySource? _source;
    private CsvRecorder? _recorder;
    private string? _recordPath;
    private uint? _firstTick;
    private Telemetry? _lastTelemetry;
    private int _samplesThisSecond;
    private int _ratePerSec;

    public MainWindow()
    {
        InitializeComponent();

        foreach (var def in ParamCatalog.All)
        {
            _rows.Add(new ParamRow(def));
        }
        ParamGrid.ItemsSource = _rows;
        ResetMockDevice();
        RefreshGridFromMock();

        InitCharts();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();

        _rateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _rateTimer.Tick += RateTimer_Tick;
        _rateTimer.Start();

        Closed += (_, _) => Shutdown();
    }

    // ------------------------------------------------------------------ setup

    private void InitCharts()
    {
        RpmChart.Title = "輸出轉速";
        RpmChart.AddSeries("rpm", Color.FromRgb(0x4F, 0xC3, 0xF7), "rpm");

        SpeedChart.Title = "車速";
        SpeedChart.AddSeries("km/h", Color.FromRgb(0x81, 0xC7, 0x84), "km/h");

        LoadChart.Title = "荷重元原始讀值";
        LoadChart.AddSeries("raw", Color.FromRgb(0xFF, 0xB7, 0x4D), "counts");

        AccelChart.Title = "加速度";
        AccelChart.AddSeries("ax", Color.FromRgb(0xEF, 0x53, 0x50), "g");
        AccelChart.AddSeries("ay", Color.FromRgb(0xAB, 0x47, 0xBC), "g");
        AccelChart.AddSeries("az", Color.FromRgb(0x66, 0xBB, 0x6A), "g");
    }

    private void ResetMockDevice()
    {
        _mockDevice.Clear();
        foreach (var def in ParamCatalog.All)
        {
            _mockDevice[def.Id] = def.Default;
        }
    }

    private void RefreshGridFromMock()
    {
        foreach (var row in _rows)
        {
            if (_mockDevice.TryGetValue(row.Def.Id, out int raw))
            {
                row.SetRaw(raw);
            }
        }
    }

    private static bool TryParseRaw(ParamDefinition def, string text, out int raw, out string error)
    {
        raw = 0;
        error = "";

        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double engineering))
        {
            error = $"{def.DisplayName}: 無法解析數值「{text}」";
            return false;
        }

        raw = def.FromEngineering(engineering);
        if (!def.InRange(raw))
        {
            error = $"{def.DisplayName}: 超出範圍（{def.RangeText}）";
            return false;
        }

        if ((def.Id == ParamId.EncoderDirSign || def.Id == ParamId.LoadcellSign) && raw != -1 && raw != 1)
        {
            error = $"{def.DisplayName}: 只允許 -1 或 1";
            return false;
        }

        return true;
    }

    // ------------------------------------------------------------ param panel

    private void ReadParamsBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshGridFromMock();
        ParamStatusText.Text = $"已從模擬裝置讀取 {_rows.Count} 項參數";
    }

    private void ApplyParamsBtn_Click(object sender, RoutedEventArgs e)
    {
        ParamGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        ParamGrid.CommitEdit(DataGridEditingUnit.Row, true);

        int applied = 0;
        var errors = new List<string>();

        foreach (var row in _rows)
        {
            if (!TryParseRaw(row.Def, row.ValueText, out int raw, out string error))
            {
                errors.Add(error);
                continue;
            }

            if (_mockDevice[row.Def.Id] != raw)
            {
                _mockDevice[row.Def.Id] = raw;
                applied++;
            }
            row.SetRaw(raw); // normalise the text (e.g. "1900.0" -> "1900")
        }

        ParamStatusText.Text = errors.Count == 0
            ? $"已套用 {applied} 項變更（模擬裝置，僅存於記憶體）"
            : $"已套用 {applied} 項；{errors.Count} 項有誤：\n" + string.Join("\n", errors);
    }

    private void ResetParamsBtn_Click(object sender, RoutedEventArgs e)
    {
        ResetMockDevice();
        RefreshGridFromMock();
        ParamStatusText.Text = "已回復預設值（模擬裝置，未寫入實體）";
    }

    private void TareBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_lastTelemetry is not { } last || !last.LoadcellValid)
        {
            ParamStatusText.Text = "尚未收到荷重元資料，無法歸零";
            return;
        }

        _mockDevice[ParamId.TareOffset] = last.LoadcellRaw;
        RefreshGridFromMock();
        ParamStatusText.Text = $"已把目前讀值 {last.LoadcellRaw} 設為荷重元零點";
    }

    private void SaveProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Profile (*.json)|*.json",
            FileName = "t8_profile.json",
        };
        if (dlg.ShowDialog(this) != true) return;

        var map = _mockDevice.ToDictionary(kv => ParamCatalog.Find(kv.Key)!.Key, kv => kv.Value);
        try
        {
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
            ParamStatusText.Text = $"已儲存 Profile：{Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ParamStatusText.Text = "儲存 Profile 失敗：" + ex.Message;
        }
    }

    private void LoadProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Profile (*.json)|*.json" };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(dlg.FileName));
            if (map is null) throw new InvalidDataException("檔案內容為空");

            int applied = 0, skipped = 0;
            foreach (var (key, value) in map)
            {
                var def = ParamCatalog.FindByKey(key);
                if (def is null || !def.InRange(value) ||
                    ((def.Id == ParamId.EncoderDirSign || def.Id == ParamId.LoadcellSign) && value != -1 && value != 1))
                {
                    skipped++;
                    continue;
                }
                _mockDevice[def.Id] = value;
                applied++;
            }

            RefreshGridFromMock();
            ParamStatusText.Text = $"已載入 Profile：套用 {applied} 項" + (skipped > 0 ? $"，略過 {skipped} 項" : "");
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            ParamStatusText.Text = "載入 Profile 失敗：" + ex.Message;
        }
    }

    // ------------------------------------------------------------- simulation

    private void StartSimBtn_Click(object sender, RoutedEventArgs e)
    {
        StopSource();

        int periodMs = _mockDevice.TryGetValue(ParamId.StreamPeriodMs, out int p) ? p : 50;
        periodMs = Math.Clamp(periodMs, 10, 2000);

        ClearCharts();
        ResetChartWindows();
        _firstTick = null;
        _lastTelemetry = null;
        _samplesThisSecond = 0;
        _ratePerSec = 0;

        var sim = new SimulatedTelemetrySource(periodMs);
        sim.TelemetryReceived += OnTelemetry;
        _source = sim;
        sim.Start();

        StopSimBtn.IsEnabled = true;
        StatsText.Text = "等待資料…";
        SetStatus($"模擬串流中（每 {periodMs} ms 一筆）");
    }

    private void StopSimBtn_Click(object sender, RoutedEventArgs e)
    {
        StopSource();
        SetStatus("已停止模擬串流");
    }

    private void StopSource()
    {
        if (_source is null) return;
        _source.TelemetryReceived -= OnTelemetry;
        _source.Stop();
        (_source as IDisposable)?.Dispose();
        _source = null;
        StopSimBtn.IsEnabled = false;
    }

    private void OnTelemetry(Telemetry sample) => _pending.Enqueue(sample);

    // ------------------------------------------------------------- rendering

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        bool got = false;

        while (_pending.TryDequeue(out var t))
        {
            got = true;
            if (_firstTick is null) _firstTick = t.TickMs;

            double x = unchecked(t.TickMs - _firstTick.Value) / 1000.0;
            AppendTelemetry(x, t);
            _samplesThisSecond++;
            _lastTelemetry = t;
            _recorder?.Write(new TelemetrySample(x, t));
        }

        if (got)
        {
            InvalidateCharts();
            UpdateStats();
        }
    }

    private void RateTimer_Tick(object? sender, EventArgs e)
    {
        _ratePerSec = _samplesThisSecond;
        _samplesThisSecond = 0;
        if (_source is not null) UpdateStats();
    }

    private void AppendTelemetry(double x, Telemetry t)
    {
        RpmChart.AddPoint(0, x, t.Rpm);
        SpeedChart.AddPoint(0, x, t.SpeedKmh);
        LoadChart.AddPoint(0, x, t.LoadcellRaw);
        AccelChart.AddPoint(0, x, t.AccelXg);
        AccelChart.AddPoint(1, x, t.AccelYg);
        AccelChart.AddPoint(2, x, t.AccelZg);
    }

    private void InvalidateCharts()
    {
        RpmChart.InvalidateVisual();
        SpeedChart.InvalidateVisual();
        LoadChart.InvalidateVisual();
        AccelChart.InvalidateVisual();
    }

    private void ClearCharts()
    {
        RpmChart.Clear();
        SpeedChart.Clear();
        LoadChart.Clear();
        AccelChart.Clear();
    }

    private void ResetChartWindows()
    {
        RpmChart.WindowSeconds = LiveWindowSeconds;
        SpeedChart.WindowSeconds = LiveWindowSeconds;
        LoadChart.WindowSeconds = LiveWindowSeconds;
        AccelChart.WindowSeconds = LiveWindowSeconds;
        InvalidateCharts();
    }

    private void UpdateStats()
    {
        if (_lastTelemetry is not { } t) return;
        StatsText.Text =
            $"rpm {t.Rpm,5}   |   車速 {t.SpeedKmh,5:0.0} km/h   |   count {t.Count}   |   dir {t.Direction}   |   荷重 {t.LoadcellRaw}   |   取樣 {_ratePerSec}/s";
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void ClearBtn_Click(object sender, RoutedEventArgs e)
    {
        ClearCharts();
        ResetChartWindows();
        SetStatus("已清除波形");
    }

    // ------------------------------------------------------- record / replay

    private void RecordBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder is not null)
        {
            StopRecording("已停止錄製");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"t8_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            _recorder = new CsvRecorder(dlg.FileName);
            _recordPath = dlg.FileName;
            RecordBtn.Content = "■ 停止錄製";
            SetStatus($"錄製中 → {_recordPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("無法建立檔案：" + ex.Message);
        }
    }

    private void StopRecording(string message)
    {
        if (_recorder is null) return;
        _recorder.Dispose();
        _recorder = null;
        RecordBtn.Content = "● 開始錄製 CSV";
        SetStatus($"{message} → {_recordPath}");
    }

    private void OpenCsvBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "CSV (*.csv)|*.csv|所有檔案 (*.*)|*.*" };
        if (dlg.ShowDialog(this) != true) return;

        List<TelemetrySample> samples;
        try
        {
            samples = CsvLog.Read(dlg.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("讀取失敗：" + ex.Message);
            return;
        }

        if (samples.Count == 0)
        {
            SetStatus("檔案沒有有效資料");
            return;
        }

        StopSource();
        ClearCharts();

        double duration = 0;
        foreach (var s in samples)
        {
            AppendTelemetry(s.TimeSeconds, s.Telemetry);
            if (s.TimeSeconds > duration) duration = s.TimeSeconds;
        }

        double window = Math.Max(1.0, duration * 1.02);
        RpmChart.WindowSeconds = window;
        SpeedChart.WindowSeconds = window;
        LoadChart.WindowSeconds = window;
        AccelChart.WindowSeconds = window;

        _lastTelemetry = samples[^1].Telemetry;
        _ratePerSec = 0;
        InvalidateCharts();
        UpdateStats();
        SetStatus($"回放 {Path.GetFileName(dlg.FileName)}：{samples.Count} 筆 / {duration:0.0} s");
    }

    // ---------------------------------------------------------------- cleanup

    private void Shutdown()
    {
        StopSource();
        if (_recorder is not null)
        {
            _recorder.Dispose();
            _recorder = null;
        }
        _uiTimer.Stop();
        _rateTimer.Stop();
    }
}

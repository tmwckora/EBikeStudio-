using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using EBike.Core;
using EBike.Core.Device;
using EBike.Core.Protocol;
using Microsoft.Win32;

namespace EBike.App;

public partial class MainWindow : Window
{
    private const double LiveWindowSeconds = 10.0;

    private readonly LinkMode _mode;
    private readonly LinkSelection _selection;

    // ---- simulation state ----
    private readonly Dictionary<ParamId, int> _mockDevice = new();
    private readonly List<ParamRow> _rows = new();
    private readonly ConcurrentQueue<Telemetry> _pending = new();
    private ITelemetrySource? _source;
    private CsvRecorder? _recorder;
    private string? _recordPath;
    private uint? _firstTick;
    private Telemetry? _lastTelemetry;
    private int _samplesThisSecond;
    private int _ratePerSec;

    // ---- hardware state ----
    private readonly ConcurrentQueue<DeviceSample> _devicePending = new();
    private IDeviceLink? _link;
    private DeviceCsvRecorder? _deviceRecorder;
    private string? _deviceRecordPath;
    private long? _deviceFirstTick;
    private DeviceSample? _lastSample;
    private int _deviceSamplesThisSecond;
    private int _deviceRatePerSec;

    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _rateTimer;

    public MainWindow() : this(LinkSelection.Simulation) { }

    public MainWindow(LinkSelection selection)
    {
        InitializeComponent();
        _selection = selection;
        _mode = selection.Mode;

        foreach (var def in ParamCatalog.All) _rows.Add(new ParamRow(def));
        ParamGrid.ItemsSource = _rows;
        ResetMockDevice();
        RefreshGridFromMock();

        InitCharts();
        ApplyMode();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();

        _rateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _rateTimer.Tick += RateTimer_Tick;
        _rateTimer.Start();

        Closed += (_, _) => Shutdown();
    }

    // ------------------------------------------------------------------ setup

    private void ApplyMode()
    {
        bool sim = _mode == LinkMode.Simulation;

        SimPanel.Visibility = sim ? Visibility.Visible : Visibility.Collapsed;
        DevicePanel.Visibility = sim ? Visibility.Collapsed : Visibility.Visible;
        StartSimBtn.Visibility = sim ? Visibility.Visible : Visibility.Collapsed;
        StopSimBtn.Visibility = sim ? Visibility.Visible : Visibility.Collapsed;
        ConnectBtn.Visibility = sim ? Visibility.Collapsed : Visibility.Visible;
        DisconnectBtn.Visibility = sim ? Visibility.Collapsed : Visibility.Visible;
        OpenCsvBtn.Visibility = sim ? Visibility.Visible : Visibility.Collapsed;

        if (sim)
        {
            SourceText.Text = "資料來源：模擬訊號";
            return;
        }

        WheelPanel.Visibility = _mode == LinkMode.Can ? Visibility.Visible : Visibility.Collapsed;
        if (_mode == LinkMode.Uart)
        {
            LinkNameText.Text = $"UART ASPEP（{_selection.PortName}）";
            SourceText.Text = $"資料來源：UART ASPEP @ {_selection.PortName}（921600 8N1）";
        }
        else
        {
            LinkNameText.Text = $"CAN PCAN-USB（通道 0x{_selection.PcanChannel:X2}）";
            SourceText.Text = "資料來源：CAN PCAN-USB @ 500 kbit/s";
        }
    }

    private void InitCharts()
    {
        switch (_mode)
        {
            case LinkMode.Uart:
                RpmChart.Title = "馬達轉速";
                RpmChart.AddSeries("rpm", Color.FromRgb(0x4F, 0xC3, 0xF7), "rpm");
                SpeedChart.Title = "匯流排電壓";
                SpeedChart.AddSeries("V", Color.FromRgb(0x81, 0xC7, 0x84), "V");
                LoadChart.Title = "散熱片溫度";
                LoadChart.AddSeries("°C", Color.FromRgb(0xFF, 0xB7, 0x4D), "°C");
                AccelChart.Title = "編碼器轉速";
                AccelChart.AddSeries("enc", Color.FromRgb(0xAB, 0x47, 0xBC), "rpm");
                break;

            case LinkMode.Can:
                RpmChart.Title = "馬達轉速";
                RpmChart.AddSeries("motor", Color.FromRgb(0x4F, 0xC3, 0xF7), "rpm");
                RpmChart.AddSeries("encoder", Color.FromRgb(0x26, 0xC6, 0xDA), "rpm");
                SpeedChart.Title = "車速";
                SpeedChart.AddSeries("km/h", Color.FromRgb(0x81, 0xC7, 0x84), "km/h");
                LoadChart.Title = "輪速";
                LoadChart.AddSeries("wheel", Color.FromRgb(0xFF, 0xB7, 0x4D), "rpm");
                AccelChart.Title = "累積里程";
                AccelChart.AddSeries("km", Color.FromRgb(0xAB, 0x47, 0xBC), "km");
                break;

            default:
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
                break;
        }
    }

    private void ResetMockDevice()
    {
        _mockDevice.Clear();
        foreach (var def in ParamCatalog.All) _mockDevice[def.Id] = def.Default;
    }

    private void RefreshGridFromMock()
    {
        foreach (var row in _rows)
            if (_mockDevice.TryGetValue(row.Def.Id, out int raw)) row.SetRaw(raw);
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
            row.SetRaw(raw);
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
        var dlg = new SaveFileDialog { Filter = "Profile (*.json)|*.json", FileName = "t8_profile.json" };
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

    // --------------------------------------------------------- hardware link

    private IDeviceLink CreateLink() => _mode switch
    {
        LinkMode.Uart => new UartDeviceLink(_selection.PortName ?? "COM1"),
        LinkMode.Can => new CanDeviceLink(_selection.PcanChannel),
        _ => throw new InvalidOperationException("非硬體模式"),
    };

    private async void ConnectBtn_Click(object sender, RoutedEventArgs e)
    {
        ConnectBtn.IsEnabled = false;
        SetStatus("連線中…");
        DeviceHintText.Text = "連線中…";

        try
        {
            _link = CreateLink();
            _link.SampleReceived += OnDeviceSample;
            _link.Log += OnDeviceLog;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _link.ConnectAsync(cts.Token);

            ClearCharts();
            ResetChartWindows();
            _deviceFirstTick = null;
            _lastSample = null;
            _deviceSamplesThisSecond = 0;
            _deviceRatePerSec = 0;

            DisconnectBtn.IsEnabled = true;
            SetDeviceControlsEnabled(true);
            DeviceHintText.Text = "接收狀態中…";
            SetStatus("已連線：" + _link.Name);
        }
        catch (Exception ex)
        {
            CleanupLink();
            ConnectBtn.IsEnabled = true;
            DeviceHintText.Text = "連線失敗：" + ex.Message;
            SetStatus("連線失敗：" + ex.Message);
        }
    }

    private void DisconnectBtn_Click(object sender, RoutedEventArgs e)
    {
        CleanupLink();
        SetDeviceControlsEnabled(false);
        DisconnectBtn.IsEnabled = false;
        ConnectBtn.IsEnabled = true;
        DeviceStateText.Text = "尚未連線";
        DeviceFaultText.Text = "";
        DeviceHintText.Text = "按「連線」開始接收狀態";
        SetStatus("已中斷連線");
    }

    private void CleanupLink()
    {
        if (_link is null) return;
        _link.SampleReceived -= OnDeviceSample;
        _link.Log -= OnDeviceLog;
        try { _link.Dispose(); } catch { /* ignore */ }
        _link = null;
    }

    private void SetDeviceControlsEnabled(bool on)
    {
        StartMotorBtn.IsEnabled = on;
        StopMotorBtn.IsEnabled = on;
        AckFaultBtn.IsEnabled = on;
        ApplySpeedBtn.IsEnabled = on;
        ApplyDiaBtn.IsEnabled = on;
        ApplyCircBtn.IsEnabled = on;
    }

    private void OnDeviceSample(DeviceSample sample) => _devicePending.Enqueue(sample);

    private void OnDeviceLog(string message) => Dispatcher.BeginInvoke(() => SetStatus(message));

    private async void StartMotorBtn_Click(object sender, RoutedEventArgs e)
        => await RunDeviceOp(l => l.StartAsync(), "啟動");

    private async void StopMotorBtn_Click(object sender, RoutedEventArgs e)
        => await RunDeviceOp(l => l.StopAsync(), "停止");

    private async void AckFaultBtn_Click(object sender, RoutedEventArgs e)
        => await RunDeviceOp(l => l.AckFaultAsync(), "故障確認");

    private async void ApplySpeedBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(SpeedTargetBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int rpm))
        {
            SetStatus("目標轉速必須是整數");
            return;
        }
        if (!ushort.TryParse(RampMsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort ramp))
        {
            SetStatus("斜坡時間必須是 0..65535 的整數");
            return;
        }
        rpm = Math.Clamp(rpm, 0, CanProtocol.MaxSpeedRpm);
        await RunDeviceOp(l => l.SetSpeedAsync(rpm, ramp), $"調速 {rpm} rpm");
    }

    private async void ApplyDiaBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_link is not CanDeviceLink can) { SetStatus("此模式不支援輪徑設定"); return; }
        if (!ushort.TryParse(WheelDiaBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort mm))
        {
            SetStatus("輪徑必須是整數");
            return;
        }
        mm = Math.Clamp(mm, CanProtocol.MinWheelDiaMm, CanProtocol.MaxWheelDiaMm);
        try { await can.SetWheelDiameterAsync(mm); SetStatus($"已送出輪徑 {mm} mm"); }
        catch (Exception ex) { SetStatus("輪徑設定失敗：" + ex.Message); }
    }

    private async void ApplyCircBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_link is not CanDeviceLink can) { SetStatus("此模式不支援輪周設定"); return; }
        if (!ushort.TryParse(WheelCircBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort mm))
        {
            SetStatus("輪周必須是整數");
            return;
        }
        mm = Math.Clamp(mm, CanProtocol.MinWheelCircMm, CanProtocol.MaxWheelCircMm);
        try { await can.SetWheelCircumferenceAsync(mm); SetStatus($"已送出輪周 {mm} mm"); }
        catch (Exception ex) { SetStatus("輪周設定失敗：" + ex.Message); }
    }

    private async Task RunDeviceOp(Func<IDeviceLink, Task> op, string name)
    {
        if (_link is null || !_link.IsConnected) { SetStatus("尚未連線"); return; }
        try
        {
            await op(_link);
            SetStatus(name + " 命令已送出");
        }
        catch (Exception ex)
        {
            SetStatus(name + " 失敗：" + ex.Message);
        }
    }

    // ------------------------------------------------------------- rendering

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        if (_mode == LinkMode.Simulation)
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
            if (got) { InvalidateCharts(); UpdateStats(); }
        }
        else
        {
            bool got = false;
            while (_devicePending.TryDequeue(out var s))
            {
                got = true;
                if (_deviceFirstTick is null) _deviceFirstTick = s.TickMs;
                double x = (s.TickMs - _deviceFirstTick.Value) / 1000.0;
                AppendDevice(x, s);
                _deviceSamplesThisSecond++;
                _lastSample = s;
                _deviceRecorder?.Write(x, s);
            }
            if (got) { InvalidateCharts(); UpdateDeviceStats(); UpdateDeviceState(); }
        }
    }

    private void RateTimer_Tick(object? sender, EventArgs e)
    {
        _ratePerSec = _samplesThisSecond;
        _samplesThisSecond = 0;
        _deviceRatePerSec = _deviceSamplesThisSecond;
        _deviceSamplesThisSecond = 0;

        if (_mode == LinkMode.Simulation) { if (_source is not null) UpdateStats(); }
        else if (_lastSample is not null) UpdateDeviceStats();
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

    private void AppendDevice(double x, DeviceSample s)
    {
        if (_mode == LinkMode.Uart)
        {
            AddIf(RpmChart, 0, x, s.MotorRpm);
            AddIf(SpeedChart, 0, x, s.BusVoltageV);
            AddIf(LoadChart, 0, x, s.TempC);
            AddIf(AccelChart, 0, x, s.EncoderRpm);
        }
        else
        {
            AddIf(RpmChart, 0, x, s.MotorRpm);
            AddIf(RpmChart, 1, x, s.EncoderRpm);
            AddIf(SpeedChart, 0, x, s.SpeedKmh);
            AddIf(LoadChart, 0, x, s.WheelRpm);
            AddIf(AccelChart, 0, x, s.DistanceM.HasValue ? s.DistanceM.Value / 1000.0 : null);
        }
    }

    private static void AddIf(ScopeChart chart, int series, double x, double? v)
    {
        if (v.HasValue) chart.AddPoint(series, x, v.Value);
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

    private void UpdateDeviceStats()
    {
        if (_lastSample is not { } s) return;
        string rpm = s.MotorRpm?.ToString("0", CultureInfo.InvariantCulture) ?? "—";
        string state = McStates.StateName(s.State);

        StatsText.Text = _mode == LinkMode.Uart
            ? $"rpm {rpm}   |   電壓 {s.BusVoltageV:0} V   |   溫度 {s.TempC:0} °C   |   狀態 {state}   |   取樣 {_deviceRatePerSec}/s"
            : $"rpm {rpm}   |   車速 {s.SpeedKmh:0.0} km/h   |   里程 {(s.DistanceM ?? 0) / 1000.0:0.000} km   |   狀態 {state}   |   取樣 {_deviceRatePerSec}/s";
    }

    private void UpdateDeviceState()
    {
        if (_lastSample is not { } s) return;
        DeviceStateText.Text = $"狀態：{McStates.StateName(s.State)}" + (s.Running ? "（運轉中）" : "");
        DeviceFaultText.Text = "故障：" + McStates.FaultText(s.Faults);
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
        if (_mode != LinkMode.Simulation)
        {
            RecordDevice();
            return;
        }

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

    private void RecordDevice()
    {
        if (_deviceRecorder is not null)
        {
            _deviceRecorder.Dispose();
            _deviceRecorder = null;
            RecordBtn.Content = "● 開始錄製 CSV";
            SetStatus($"已停止錄製 → {_deviceRecordPath}");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"ebike_{_mode}_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            _deviceRecorder = new DeviceCsvRecorder(dlg.FileName);
            _deviceRecordPath = dlg.FileName;
            RecordBtn.Content = "■ 停止錄製";
            SetStatus($"錄製中 → {_deviceRecordPath}");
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
        CleanupLink();
        if (_recorder is not null) { _recorder.Dispose(); _recorder = null; }
        if (_deviceRecorder is not null) { _deviceRecorder.Dispose(); _deviceRecorder = null; }
        _uiTimer.Stop();
        _rateTimer.Stop();
    }
}
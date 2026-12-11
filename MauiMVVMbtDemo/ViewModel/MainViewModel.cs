using System;
using System.Collections.Generic;
using System.Text;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Plugin.BLE;
using Plugin.BLE.Abstractions.Contracts;
using MauiMVVMbtDemo.Helpers;
using MauiMVVMbtDemo.Utilities;
using Plugin.BLE.Abstractions;
using Plugin.BLE.Abstractions.EventArgs;
using System.Collections.ObjectModel;
using MauiMVVMbtDemo.Model;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace MauiMVVMbtDemo.ViewModel;

public partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    string bluStatus = "Not Connected";

    // ---------- [DATA] ----------
    public SolarData SolarData { get; } = new SolarData();
    [ObservableProperty] int goodPackets;
    [ObservableProperty] int badPackets;
    [ObservableProperty] int skippedPackets; // packet numbers that never arrived
    [ObservableProperty] int duplicatePackets; // the same packet twice in a row
    [ObservableProperty] double packetsPerSecond;
    int lastPacketNumber = -1;
    int packetsThisSecond;
    readonly Stopwatch rateTimer = new();

    // ---------- [GRAPHICS] six live lines ----------
    readonly ObservableCollection<double>[] channelData = new ObservableCollection<double>[6];
    readonly SKColor[] channelColors =
    { SKColors.Red, SKColors.Green, SKColors.Blue, SKColors.Orange, SKColors.Gold, SKColors.Purple };
    [ObservableProperty]
    int numberOfPoints = 1000; // 100 s of data at 10 points a second
    public ISeries[] SeriesCollection { get; private set; } = Array.Empty<ISeries>();
    // [GRAPHICS] legend names: what each analog input measures on the V6 board
    readonly string[] channelNames =
    {
        "A0 Panel +", "A1 Supercap +", "A2 Supercap − (shunt)", "A3 LED2 anode", "A4 LED1 anode", "A5 Current amp"
    };
    // Y axis in millivolts, X axis counts packets (10 a second)
    public Axis[] SolarYAxes { get; } = { new Axis { Name = "Voltage (mV)" } };
    public Axis[] SolarXAxes { get; } = { new Axis { Name = "Samples (10 per second)" } };
    void SetupGraphView()
    {
        var series = new ISeries[6];
        for (int i = 0; i < 6; i++)
        {
            channelData[i] = new ObservableCollection<double>();
            series[i] = new LineSeries<double>
            {
                Name = channelNames[i],
                Values = channelData[i],
                Stroke = new SolidColorPaint(channelColors[i]) { StrokeThickness = 3 },
                GeometryFill = null, // no dot at each point
                GeometryStroke = null,
                Fill = null // no shading under the line
            };
        }
        SeriesCollection = series;
    }
    void UpdateGraph()
    {
        for (int i = 0; i < 6; i++)
        {
            channelData[i].Add(SolarData.analogVoltage[i]);
            while (channelData[i].Count > NumberOfPoints)
                channelData[i].RemoveAt(0);
        }
    }

    // ---------- [BLUETOOTH] ----------
    readonly IBluetoothLE bluetoothLE = CrossBluetoothLE.Current;
    readonly IAdapter adapter = CrossBluetoothLE.Current.Adapter;
    readonly List<IDevice> devices = new(); // devices found by the last scan
    public ObservableCollection<string> DeviceNames { get; } = new();

    [ObservableProperty]
    int selectedDeviceIndex = -1;
    [ObservableProperty]
    bool isScanning;
    public MainViewModel()
    {
        SetupGraphView();
        // [SOLAR] [CALIBRATION] the R7 fitted and the zero measured for it, saved on this device
        SelectedR7Index = Math.Clamp(Microsoft.Maui.Storage.Preferences.Default.Get(R7ChoiceKey, SolarBoard.DefaultR7Choice),
                                     0, SolarBoard.R7Choices.Length - 1);
        ApplyR7Choice();
        BluStatus = $"Bluetooth: {bluetoothLE.State}";
        bluetoothLE.StateChanged += (s, e) =>
        MainThread.BeginInvokeOnMainThread(() => BluStatus = $"Bluetooth: {e.NewState}");

        adapter.ScanTimeout = BluConstants.SCAN_TIMEOUT_MS;
        adapter.ScanMode = ScanMode.LowLatency;
        adapter.DeviceDiscovered += Adapter_DeviceDiscovered;
        adapter.DeviceDisconnected += Adapter_DeviceDisconnected;
        adapter.DeviceConnectionLost += Adapter_DeviceConnectionLost;
        InitMqtt();
    }

    // ---------- [BLUETOOTH] scan ----------
    [RelayCommand]
    async Task ScanAsync()
    {
        if (IsScanning || IsConnected)
            return;
        if (!await MyBluetoothPermission.RequestAsync())
        {
            BluStatus = "Bluetooth permission was not granted";
            return;
        }
        if (!bluetoothLE.IsOn)
        {
            BluStatus = "Bluetooth is off";
            return;
        }
        devices.Clear();
        DeviceNames.Clear();
        SelectedDeviceIndex = -1;
        IsScanning = true;
        BluStatus = "Scanning...";

        try
        {
            // returns after ScanTimeout, or when StopScanningForDevicesAsync is called
            await adapter.StartScanningForDevicesAsync();
        }
        catch (Exception ex)
        {
            BluStatus = $"Scan failed: {ex.Message}";
            return;
        }
        finally
        {
            IsScanning = false;
        }
        BluStatus = SelectedDeviceIndex >= 0
        ? $"Found {DeviceNames[SelectedDeviceIndex]} - press Connect"
        : $"Found {devices.Count} device(s)";
    }
    void Adapter_DeviceDiscovered(object? sender, DeviceEventArgs e)
    {
        IDevice device = e.Device;
        if (string.IsNullOrEmpty(device.Name))
            return;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (devices.Any(d => d.Id == device.Id))
                return;
            devices.Add(device);
            DeviceNames.Add(device.Name);
            // stop as soon as a Meadow shows up, and select it
            if (SelectedDeviceIndex < 0 && device.Name.Contains(BluConstants.DEVICE_NAME_FILTER))
            {
                SelectedDeviceIndex = devices.Count - 1;
                await adapter.StopScanningForDevicesAsync();
            }
        });
    }
    // ---------- [BLUETOOTH] connect / disconnect ----------
    IDevice? connectedDevice;
    ICharacteristic? packetCharacteristic; // "newBTpacket" on the Meadow
    [ObservableProperty]
    bool isConnected;
    [ObservableProperty]
    string connectText = "Connect";
    [RelayCommand]
    async Task ConnectDisconnectAsync()
    {
        // the button is a toggle: when already connected, this press means "Disconnect"
        if (IsConnected)
        {
            await DisconnectAsync("Disconnected");
            return;
        }
        // no device picked yet (the picker's index is -1): there is nothing to connect to
        IDevice? device = devices.ElementAtOrDefault(SelectedDeviceIndex);
        if (device == null)
        {
            BluStatus = "Scan and pick a device first";
            return;
        }
        try
        {
            // a scan may still be running: stop it, because Android can't scan and connect reliably at once
            if (adapter.IsScanning)
                await adapter.StopScanningForDevicesAsync();
            await Task.Delay(BluConstants.CONNECT_DELAY_MS); // Android: connecting right after a scan often fails
            await ConnectWithRetryAsync(device);
            connectedDevice = device;
            // a notification carries at most MTU - 3 bytes; Android starts at 23, so ask for more
            // (Windows negotiates the MTU by itself)
            await device.RequestMtuAsync(BluConstants.REQUESTED_MTU);
            // connected, but this isn't a Meadow running meadowBTport: give up cleanly
            packetCharacteristic = await FindPacketCharacteristicAsync(device);
            if (packetCharacteristic == null)
            {
                await DisconnectAsync("Packet characteristic not found");
                return;
            }
            if (!packetCharacteristic.CanUpdate)
            {
                await DisconnectAsync("No Notify on the Meadow - deploy the latest meadowBTport");
                return;
            }
            IsConnected = true;
            ConnectText = "Disconnect";
            BluStatus = $"Connected to {device.Name}";
            ResetCounters();
            await StartNotificationsAsync();
        }
        catch (Exception ex)
        {
            await DisconnectAsync($"Connect failed: {ex.Message}");
        }
    }
    async Task ConnectWithRetryAsync(IDevice device)
    {
        // forceBleTransport: never try classic Bluetooth (Android error 133)
        var parameters = new ConnectParameters(autoConnect: false, forceBleTransport: true);
        for (int attempt = 1; attempt <= BluConstants.CONNECT_ATTEMPTS; attempt++)
        {
            try
            {
                BluStatus = $"Connecting to {device.Name} (try {attempt} of {BluConstants.CONNECT_ATTEMPTS})...";
                await adapter.ConnectToDeviceAsync(device, parameters);
                return; // connected
            }
            catch (Exception)
            {
                // out of tries: pass the error up, so ConnectDisconnectAsync shows "Connect failed"
                if (attempt == BluConstants.CONNECT_ATTEMPTS)
                    throw;
                await Task.Delay(BluConstants.CONNECT_RETRY_DELAY_MS); // Android error 133 is often a one-off
            }
        }
    }
    // find service 125, then the packet characteristic inside it
    async Task<ICharacteristic?> FindPacketCharacteristicAsync(IDevice device)
    {
        Guid packetId = Guid.Parse(BluConstants.PACKET_CHARACTERISTIC);
        foreach (IService service in await device.GetServicesAsync())
        {
            // "0000007d-0000-1000-8000-00805f9b34fb" -> 0x007d = 125
            int shortId = int.Parse(service.Id.ToString().Substring(4, 4), System.Globalization.NumberStyles.HexNumber);
            // skip the standard services every BLE device has, until we reach the Meadow's service 125
            if (shortId == BluConstants.SERVICE_ID)
                return await service.GetCharacteristicAsync(packetId);
        }
        return null;
    }
    async Task DisconnectAsync(string status)
    {
        await StopNotificationsAsync();
        IDevice? device = connectedDevice;
        ClearConnection(status);
        // the connect never got that far (for example, all tries failed): there is no link to close
        if (device == null)
            return;
        try
        {
            await adapter.DisconnectDeviceAsync(device);
        }
        catch (Exception) { } // the link may already be gone
    }
    void ClearConnection(string status)
    {
        DetachNotifications();
        connectedDevice = null;
        packetCharacteristic = null;
        IsConnected = false;
        ConnectText = "Connect";
        BluStatus = status;
    }
    void Adapter_DeviceDisconnected(object? sender, DeviceEventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            // the adapter reports any device that disconnects: react only when it's ours
            if (e.Device.Id == connectedDevice?.Id)
                ClearConnection("Disconnected by device");
        });
    }
    void Adapter_DeviceConnectionLost(object? sender, DeviceErrorEventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() => ClearConnection($"Connection lost: {e.ErrorMessage}"));
    }


    // ---------- [BLUETOOTH] notifications: the Meadow pushes each packet ----------
    bool notificationsOn;
    [ObservableProperty]
    string rawPacket = "";
    [ObservableProperty]
    int packetCount;

    [ObservableProperty]
    string sendText = "###1111196"; // [SEND] bound to the Entry on the Raw Data page
    [ObservableProperty]
    string sendStatus = ""; // [SEND] shown under the Send button

    async Task StartNotificationsAsync()
    {
        ICharacteristic? characteristic = packetCharacteristic;
        if (characteristic == null)
            return;
        characteristic.ValueUpdated += PacketCharacteristic_ValueUpdated;
        await characteristic.StartUpdatesAsync(); // subscribe: writes the Meadow's CCCD
        notificationsOn = true;
    }
    // unsubscribe while still connected
    async Task StopNotificationsAsync()
    {
        if (packetCharacteristic != null && notificationsOn)
        {
            try { await packetCharacteristic.StopUpdatesAsync(); }
            catch (Exception ex) { Debug.WriteLine($"StopUpdates failed: {ex.Message}"); }
        }
    }
    // unhook the event (also used when the link is already gone)
    void DetachNotifications()
    {
        if (packetCharacteristic != null)
            packetCharacteristic.ValueUpdated -= PacketCharacteristic_ValueUpdated;
        notificationsOn = false;
    }

    // runs on a Bluetooth thread for every notification, 10 times a second
    void PacketCharacteristic_ValueUpdated(object? sender, CharacteristicUpdatedEventArgs e)
    {
        byte[] data = e.Characteristic.Value;
        if (data == null || data.Length == 0)
            return;
        // turn it into a string now: Value changes again with the next notification
        string newPacket = Encoding.UTF8.GetString(data);
        MainThread.BeginInvokeOnMainThread(() => ProcessPacket(newPacket));
    }

    // ---------- [BLUETOOTH] [SEND] send a control packet to the Meadow ----------
    // bound to the Send button on the Raw Data page; sends the text in the Entry (SendText)
    [RelayCommand]
    async Task SendAsync() => await SendPacketAsync(SendText);

    // [SEND] send any packet; true only if the write reached the Meadow (the LED pictures rely on this)
    public async Task<bool> SendPacketAsync(string messageOut)
    {       
        // [SEND] 1. check there is a connection and something to send
        ICharacteristic? characteristic = packetCharacteristic;
        if (characteristic == null)
        {
            SendStatus = "Not connected - connect first";
            return false;
        }
        if (string.IsNullOrWhiteSpace(messageOut))
        {
            SendStatus = "Nothing to send";
            return false;
        }
        // [SEND] 2. add \r\n like the USB version and convert to ASCII bytes
        messageOut = messageOut.Trim() + "\r\n";
        byte[] messageBytes = Encoding.ASCII.GetBytes(messageOut);
        if (messageBytes.Length > BluConstants.MAX_WRITE_LENGTH)
        {
            SendStatus = $"Too long - the Meadow accepts up to {BluConstants.MAX_WRITE_LENGTH} characters";
            return false;
        }
        // [SEND] 3. write it - the Meadow runs BluetoothMessage_Received on every write
        try
        {
            await characteristic.WriteAsync(messageBytes);
            SendStatus = $"Sent {messageOut.TrimEnd()}";
            return true;
        }
        catch (Exception ex)
        {
            SendStatus = $"Send failed: {ex.Message}";
            return false;
        }
    }

    // ---------- [SOLAR] [SEND] LED picture buttons ----------
    // One control packet sets both LEDs, so the app remembers each LED's state.
    // Both LEDs are off after the Meadow powers up.
    bool led1IsOn;
    bool led2IsOn;

    // file name of the picture each ImageButton shows
    [ObservableProperty]
    string led1Image = "ledoff.png";

    [ObservableProperty]
    string led2Image = "ledoff.png";

    // [RelayCommand] makes ToggleLed1Command and ToggleLed2Command (it drops "Async")
    [RelayCommand]
    Task ToggleLed1Async() => SetLedsAsync(!led1IsOn, led2IsOn);

    [RelayCommand]
    Task ToggleLed2Async() => SetLedsAsync(led1IsOn, !led2IsOn);

    // send the packet for both LEDs; change the state and pictures only if it was sent
    async Task SetLedsAsync(bool led1On, bool led2On)
    {
        if (await SendPacketAsync(SolarBoard.ControlPacket(led1On, led2On)))
        {
            led1IsOn = led1On;
            led2IsOn = led2On;
            Led1Image = led1IsOn ? "ledon.png" : "ledoff.png";
            Led2Image = led2IsOn ? "ledon.png" : "ledoff.png";
        }
    }

    // ---------- [TRIM] [CALIBRATION] Vref (R6), the zero, the scale and the R7 gain (Raw Data page) ----------
    // With no current flowing (panel covered, both LEDs off), A05 = U1C gain x Vref.
    //   R6:        turn the trimmer until U1 reads 1000 mV (A05 = 1500 mV with R7 = 20k)
    //   Set zero:  saves A05 now as the zero
    //   Set scale: panel covered, LEDs on: scale (mV per mA) = (zero - A05) / LED current
    const string R7ChoiceKey = "V6R7Choice";

    [ObservableProperty] string trimSupplyText = "Supercap ---- mV";
    [ObservableProperty] string trimA5Text = "A05 ---- mV";
    [ObservableProperty] string trimU1Text = "U1 ---- mV";
    [ObservableProperty] string zeroText = "";
    [ObservableProperty] string scaleText = "";
    [ObservableProperty] string rangeText = "";
    [ObservableProperty] string r6TargetText = "";

    // [SOLAR] the R7 choices for the picker on the Raw Data page
    public R7Choice[] R7Choices => SolarBoard.R7Choices;

    [ObservableProperty] int selectedR7Index = SolarBoard.DefaultR7Choice;

    // a new R7 was picked: save the choice and use it
    partial void OnSelectedR7IndexChanged(int value)
    {
        if (value < 0 || value >= SolarBoard.R7Choices.Length)
            return;
        Microsoft.Maui.Storage.Preferences.Default.Set(R7ChoiceKey, value);
        ApplyR7Choice();
    }

    // use the chosen R7: new gain, and the zero and scale saved for it
    void ApplyR7Choice()
    {
        int index = Math.Clamp(SelectedR7Index, 0, SolarBoard.R7Choices.Length - 1);
        SolarBoard.R7Ohms = SolarBoard.R7Choices[index].Ohms;
        CurrentCalibration.Load();
        R6TargetText = $"R6 target: U1 = {SolarBoard.VrefMilliVolts:0} mV (A05 = {SolarBoard.NominalZeroMilliVolts:0} mV) with no current";
        UpdateCalibrationText();
    }

    // show the zero, the scale and the range they give
    void UpdateCalibrationText()
    {
        string zeroSource = CurrentCalibration.ZeroIsMeasured ? "measured" : "design value: press Set zero";
        ZeroText = $"Zero: A05 {CurrentCalibration.ZeroMilliVolts:0.0} mV ({zeroSource})";
        string scaleSource = CurrentCalibration.ScaleIsSetOnDevice ? "set on this device" : "design value: press Set scale";
        ScaleText = $"Scale: {CurrentCalibration.MilliVoltsPerMilliAmp:0.00} mV per mA, shunt path {CurrentCalibration.ShuntOhms * 1000:0.0} mohm ({scaleSource})";
        RangeText = $"Range: {CurrentCalibration.MinMilliAmps:0} to +{CurrentCalibration.MaxMilliAmps:0} mA";
    }

    // live readings for trimming R6 (called from ProcessPacket)
    void UpdateTrimDisplay()
    {
        double supply = SolarData.GetSupercapMilliVolts();
        double a5 = SolarData.analogVoltage[SolarBoard.CurrentIndex];
        TrimSupplyText = $"Supercap {supply:0} mV";
        TrimA5Text = $"A05 {a5:0.0} mV";
        TrimU1Text = $"U1 {a5 / SolarBoard.BufferGain:0.0} mV";    // A05 = U1C gain x U1
    }

    // [CALIBRATION] save A05 now as the zero; only allowed while no current flows
    [RelayCommand]
    void SetZero()
    {
        double[] mv = SolarData.analogVoltage;
        if (GoodPackets == 0)
        {
            ZeroText = "Set zero: connect to the board first";
            return;
        }
        if (!SolarBoard.IsZeroCurrent(mv[SolarBoard.PanelIndex], mv[SolarBoard.SupercapPlusIndex], led1IsOn, led2IsOn))
        {
            ZeroText = "Set zero: turn both LEDs off and cover the panel first";
            return;
        }
        CurrentCalibration.SetZero(mv[SolarBoard.CurrentIndex]);
        UpdateCalibrationText();
    }

    [RelayCommand]
    void ResetZero()
    {
        CurrentCalibration.ResetZero();
        UpdateCalibrationText();
    }

    // [CALIBRATION] set the scale from the LED current: panel covered, one or both LEDs on
    [RelayCommand]
    void SetScale()
    {
        double[] mv = SolarData.analogVoltage;
        if (GoodPackets == 0)
        {
            ScaleText = "Set scale: connect to the board first";
            return;
        }
        if (!led1IsOn && !led2IsOn)
        {
            ScaleText = "Set scale: turn one or both LEDs on first (panel covered)";
            return;
        }
        if (mv[SolarBoard.PanelIndex] - mv[SolarBoard.SupercapPlusIndex] >= SolarBoard.DiodeOffMilliVolts)
        {
            ScaleText = "Set scale: cover the panel first";
            return;
        }
        double ledMilliAmps = (led1IsOn ? SolarData.GetLedCurrent(SolarBoard.Led1AnodeIndex) : 0) +
                              (led2IsOn ? SolarData.GetLedCurrent(SolarBoard.Led2AnodeIndex) : 0);
        string? problem = CurrentCalibration.SetScale(mv[SolarBoard.CurrentIndex], ledMilliAmps);
        ScaleText = problem != null ? "Set scale: " + problem : ScaleText;
        if (problem == null)
            UpdateCalibrationText();
    }

    [RelayCommand]
    void ResetScale()
    {
        CurrentCalibration.ResetScale();
        UpdateCalibrationText();
    }

    // [DATA] check, count, parse and display a packet (runs on the UI thread)
    void ProcessPacket(string newPacket)
    {
        PacketCount++;
        RawPacket = newPacket.TrimEnd('\r', '\n', '\0');
        if (!SolarData.IsValidPacket(newPacket) ||
        !int.TryParse(newPacket.Substring(3, 3), out int packetNumber))
        {
            BadPackets++;
            return;
        }
        // packet numbers count 000-999, then wrap back to 000
        if (packetNumber == lastPacketNumber)
        {
            DuplicatePackets++; // already shown
            return;
        }
        if (lastPacketNumber >= 0)
            SkippedPackets += (packetNumber - lastPacketNumber + 1000) % 1000 - 1;
        lastPacketNumber = packetNumber;
        GoodPackets++;
        UpdatePacketRate();
        SolarData.ValidPacket = RawPacket;
        SolarData.ParseSolarData(newPacket);
        SolarData.SolarVoltage = SolarData.GetVoltage(SolarData.analogVoltage[0]);
        SolarData.BatteryVoltage = SolarData.GetVoltage(SolarData.GetSupercapMilliVolts());   // [SOLAR] A01 - A02
        // [SOLAR] show the size of the current, and say which way it flows (+ = charging)
        double batteryMilliAmps = SolarData.GetBatteryCurrent();
        string direction = Math.Abs(batteryMilliAmps) < 0.05 ? "" : batteryMilliAmps > 0 ? " charging" : " discharging";
        SolarData.BatteryCurrent = $"{Math.Abs(batteryMilliAmps):0.0} mA{direction}";
        SolarData.Led1Current = $"{SolarData.GetLedCurrent(SolarBoard.Led1AnodeIndex):0.0} mA";
        SolarData.Led2Current = $"{SolarData.GetLedCurrent(SolarBoard.Led2AnodeIndex):0.0} mA";
        UpdateGraph();
        UpdateTrimDisplay();                 // [TRIM] live readings on the Raw Data page
    }
    // [DATA] good packets per second, published once a second
    void UpdatePacketRate()
    {
        if (!rateTimer.IsRunning)
            rateTimer.Start();
        packetsThisSecond++;
        if (rateTimer.ElapsedMilliseconds >= 1000)
        {
            PacketsPerSecond = Math.Round(packetsThisSecond * 1000.0 / rateTimer.ElapsedMilliseconds, 1);
            packetsThisSecond = 0;
            rateTimer.Restart();
        }
    }
    void ResetCounters()
    {
        PacketCount = 0;
        GoodPackets = 0;
        BadPackets = 0;
        SkippedPackets = 0;
        DuplicatePackets = 0;
        PacketsPerSecond = 0;
        lastPacketNumber = -1;
        packetsThisSecond = 0;
        rateTimer.Reset();
        SolarData.ResetAverage();            // [DATA] new sliding window for each connection
    }

}

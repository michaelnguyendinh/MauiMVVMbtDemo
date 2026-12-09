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

    // ---------- [GRAPHICS] ----------
    public ISeries[] SeriesCollection { get; private set; } = new ISeries[]
    {
        new LineSeries<double> { Values = new double[] { 2, 5, 3, 6, 4 } }
    };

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
        BluStatus = $"Bluetooth: {bluetoothLE.State}";
        bluetoothLE.StateChanged += (s, e) =>
        MainThread.BeginInvokeOnMainThread(() => BluStatus = $"Bluetooth: {e.NewState}");

        adapter.ScanTimeout = BluConstants.SCAN_TIMEOUT_MS;
        adapter.ScanMode = ScanMode.LowLatency;
        adapter.DeviceDiscovered += Adapter_DeviceDiscovered;
        adapter.DeviceDisconnected += Adapter_DeviceDisconnected;
        adapter.DeviceConnectionLost += Adapter_DeviceConnectionLost;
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
    async Task SendAsync()
    {
        // [SEND] 1. check there is a connection and something to send
        ICharacteristic? characteristic = packetCharacteristic;
        if (characteristic == null)
        {
            SendStatus = "Not connected - connect first";
            return;
        }
        if (string.IsNullOrWhiteSpace(SendText))
        {
            SendStatus = "Nothing to send";
            return;
        }
        // [SEND] 2. add \r\n like the USB version and convert to ASCII bytes
        string messageOut = SendText.Trim() + "\r\n";
        byte[] messageBytes = Encoding.ASCII.GetBytes(messageOut);
        if (messageBytes.Length > BluConstants.MAX_WRITE_LENGTH)
        {
            SendStatus = $"Too long - the Meadow accepts up to {BluConstants.MAX_WRITE_LENGTH} characters";
            return;
        }
        // [SEND] 3. write it - the Meadow runs BluetoothMessage_Received on every write
        try
        {
            await characteristic.WriteAsync(messageBytes);
            SendStatus = $"Sent {messageOut.TrimEnd()}";
        }
        catch (Exception ex)
        {
            SendStatus = $"Send failed: {ex.Message}";
        }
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
    }

}

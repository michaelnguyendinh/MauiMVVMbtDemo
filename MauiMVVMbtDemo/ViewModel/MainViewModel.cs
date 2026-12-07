using System;
using System.Collections.Generic;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Plugin.BLE;
using Plugin.BLE.Abstractions.Contracts;
using MauiMVVMbtDemo.Helpers;
using MauiMVVMbtDemo.Utilities;
using Plugin.BLE.Abstractions;
using Plugin.BLE.Abstractions.EventArgs;
using System.Collections.ObjectModel;
namespace MauiMVVMbtDemo.ViewModel;

public partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    string bluStatus = "Not Connected";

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
    }

    // ---------- [BLUETOOTH] scan ----------
    [RelayCommand]
    async Task ScanAsync()
    {
        if (IsScanning)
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
        selectedDeviceIndex = -1;
        isScanning = true;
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
            isScanning = false;
        }
        BluStatus = selectedDeviceIndex >= 0
        ? $"Found {DeviceNames[selectedDeviceIndex]} - press Connect"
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
            if (selectedDeviceIndex < 0 && device.Name.Contains(BluConstants.DEVICE_NAME_FILTER))
            {
                selectedDeviceIndex = devices.Count - 1;
                await adapter.StopScanningForDevicesAsync();
            }
        });
    }
}

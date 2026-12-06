using System;
using System.Collections.Generic;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Plugin.BLE;
using Plugin.BLE.Abstractions.Contracts;

namespace MauiMVVMbtDemo.ViewModel;

public partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    string bluStatus = "Not Connected";

    // ---------- [BLUETOOTH] ----------
    readonly IBluetoothLE bluetoothLE = CrossBluetoothLE.Current;
    public MainViewModel()
    {
        BluStatus = $"Bluetooth: {bluetoothLE.State}";
        bluetoothLE.StateChanged += (s, e) =>
        MainThread.BeginInvokeOnMainThread(() => BluStatus = $"Bluetooth: {e.NewState}");
    }
}

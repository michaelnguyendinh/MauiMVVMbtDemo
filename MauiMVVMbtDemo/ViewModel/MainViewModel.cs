using System;
using System.Collections.Generic;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MauiMVVMbtDemo.ViewModel;

public partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    string bluStatus = "Not Connected";

    int clickCount = 0;

    [RelayCommand]
    void Test()
    {
        clickCount++;
        BluStatus = $"Clicked {clickCount} times";
    }
}

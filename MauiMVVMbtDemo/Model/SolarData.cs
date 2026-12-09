using CommunityToolkit.Mvvm.ComponentModel;

namespace MauiMVVMbtDemo.Model;
// [DATA] one solar data packet: checksum test, parsing and display text
public partial class SolarData : ObservableObject
{
    [ObservableProperty]
    string validPacket = "";
    [ObservableProperty]
    string solarVoltage = "";
    public double[] analogVoltage = new double[6]; // A00-A05 in millivolts
                                                   // checksum = sum of characters 3 to 33, mod 1000, sent as characters 34-36
    public bool IsValidPacket(string packet)
    {
        if (packet.Length < 37 || !packet.StartsWith("###"))
            return false;
        int calChkSum = 0;
        for (int i = 3; i < 34; i++)
            calChkSum += (byte)packet[i];
        calChkSum %= 1000;
        return int.TryParse(packet.Substring(34, 3), out int recChkSum) && recChkSum == calChkSum;
    }
    public void ParseSolarData(string packet)
    {
        for (int i = 0; i < 6; i++)
            analogVoltage[i] = double.Parse(packet.Substring(6 + i * 4, 4));
    }
    public string GetVoltage(double milliVolts) => (milliVolts / 1000.0).ToString("0.00 V");

    // [SOLAR] supercap voltage in mV: A01 (+ terminal) minus A02 (- terminal, top of the shunt)
    public double GetSupercapMilliVolts() =>
        SolarBoard.SupercapMilliVolts(analogVoltage[SolarBoard.SupercapPlusIndex], analogVoltage[SolarBoard.ShuntTopIndex]);

    // [SOLAR] [CALIBRATION] supercap current in mA, using the saved zero and scale
    public double GetBatteryCurrent() => CurrentCalibration.BatteryMilliAmps(analogVoltage);

    // [SOLAR] LED current in mA from the voltage across its 100 ohm resistor.
    // anodeIndex is SolarBoard.Led1AnodeIndex (A04) or SolarBoard.Led2AnodeIndex (A03).
    public double GetLedCurrent(int anodeIndex)
    {
        double milliAmps = SolarBoard.LedMilliAmps(analogVoltage[SolarBoard.SupercapPlusIndex], analogVoltage[anodeIndex]);
        return Math.Max(0, milliAmps);      // an LED can't conduct backwards
    }
}
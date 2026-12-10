using CommunityToolkit.Mvvm.ComponentModel;

namespace MauiMVVMbtDemo.Model;
// [DATA] one solar data packet: checksum test, parsing and display text
public partial class SolarData : ObservableObject
{
    [ObservableProperty]
    string validPacket = "";
    [ObservableProperty]
    string solarVoltage = "";
    [ObservableProperty]
    string batteryVoltage = "";                       // [SOLAR] supercap voltage text, A01 - A02
    [ObservableProperty]
    string batteryCurrent = "";                       // [SOLAR] supercap current text: + charging, - discharging
    [ObservableProperty]
    string led1Current = "";                          // [SOLAR] LED1 current text (R9, A04)
    [ObservableProperty]
    string led2Current = "";                          // [SOLAR] LED2 current text (R10, A03)
    public double[] analogVoltage = new double[6];    // A00-A05 in millivolts, sliding window averages

    // ---------- [DATA] sliding window average ----------
    // Each analog input keeps its last NumberOfSamples readings in its row of
    // slidingWindowVoltage. currentIndex points at the oldest reading, which the next
    // packet overwrites, so the window slides along one packet at a time.
    //     average = (sum of the last N readings) / N
    // At 10 packets a second, a window of N readings covers N / 10 seconds.
    public const int MaxSamples = 100;                // largest window the array can hold
    double[,] slidingWindowVoltage = new double[6, MaxSamples];
    int currentIndex = 0;
    readonly double[] newReading = new double[6];     // this packet's readings before averaging
    bool windowStarted = false;

    [ObservableProperty]
    int numberOfSamples = 10;                         // readings in the window: set on the main page

    // keep the window size between 1 and MaxSamples, then refill the window so the
    // average doesn't dip while the new slots fill
    partial void OnNumberOfSamplesChanged(int value)
    {
        if (value < 1)
            NumberOfSamples = 1;
        else if (value > MaxSamples)
            NumberOfSamples = MaxSamples;
        else if (windowStarted)
            FillWindow();
    }

    // add one reading to an input's window and return the window's average
    public double averageVoltage(double voltageToAverage, int indexOfAnalog)
    {
        double sum;
        if (currentIndex >= NumberOfSamples)
        {
            currentIndex = 0;                         // wrap around to the start of the window
        }
        slidingWindowVoltage[indexOfAnalog, currentIndex] = voltageToAverage;   // replace the oldest
        sum = 0;
        for (int i = 0; i < NumberOfSamples; i++)
        {
            sum += slidingWindowVoltage[indexOfAnalog, i];
        }
        if (indexOfAnalog == 5)
        {
            currentIndex++;                           // all six inputs done: move to the next slot
        }

        return sum / NumberOfSamples;
    }

    // fill every slot with the latest readings, so a new or resized window starts full
    void FillWindow()
    {
        for (int a = 0; a < 6; a++)
            for (int i = 0; i < MaxSamples; i++)
                slidingWindowVoltage[a, i] = newReading[a];
        currentIndex = 0;
    }

    // start a fresh window (called for each new connection)
    public void ResetAverage() => windowStarted = false;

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
        // A00-A05: four digits each, starting at index 6
        for (int i = 0; i < 6; i++)
            newReading[i] = double.Parse(packet.Substring(6 + i * 4, 4));

        // first packet of a connection: fill the window with it instead of zeros
        if (!windowStarted)
        {
            FillWindow();
            windowStarted = true;
        }

        // [DATA] every reading the app uses (labels, current, graph) is the sliding window average
        for (int i = 0; i < 6; i++)
            analogVoltage[i] = averageVoltage(newReading[i], i);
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
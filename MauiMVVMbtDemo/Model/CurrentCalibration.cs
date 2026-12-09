

namespace MauiMVVMbtDemo.Model;   // change to your namespace if it is different

// [SOLAR] [CALIBRATION] Battery (supercap) current for the V6 low-side board.
//   I (mA) = (A05 - Zero) / Scale        Scale = shunt path ohms x 100 x U1C gain
// Default: I = (A05 - 1500) / 15
public static class CurrentCalibration
{
    const string ZeroKey = "V6ZeroMilliVolts";
    const string ZeroGainKey = "V6ZeroBufferGain";   // U1C gain the zero was measured at
    const string ShuntKey = "V6ShuntPathOhms";

    // design shunt path resistance (0.100 ohm) until Set scale measures this board
    public const double DefaultShuntOhms = SolarBoard.ShuntOhms;

    // smallest LED current Set scale accepts
    public const double MinScaleMilliAmps = 1.0;

    public static double ZeroMilliVolts { get; private set; } = SolarBoard.NominalZeroMilliVolts;
    public static bool ZeroIsMeasured { get; private set; }
    public static double ShuntOhms { get; private set; } = DefaultShuntOhms;
    public static bool ScaleIsSetOnDevice { get; private set; }

    // A05 mV per mA of supercap current (15 by design)
    public static double MilliVoltsPerMilliAmp => ShuntOhms * SolarBoard.DifferenceGain * SolarBoard.BufferGain;

    // readable range: U1A reaches 0 V at the discharge end, A05 reaches 3300 mV at the charge end
    public static double MinMilliAmps => -SolarBoard.VrefMilliVolts / (ShuntOhms * SolarBoard.DifferenceGain);
    public static double MaxMilliAmps =>
        (SolarBoard.AdcMaxMilliVolts / SolarBoard.BufferGain - SolarBoard.VrefMilliVolts) / (ShuntOhms * SolarBoard.DifferenceGain);

    // [CALIBRATION] read the saved zero and scale
    public static void Load()
    {
        var store = Microsoft.Maui.Storage.Preferences.Default;
        double savedGain = store.Get(ZeroGainKey, 0.0);
        ZeroIsMeasured = store.ContainsKey(ZeroKey) && Math.Abs(savedGain - SolarBoard.BufferGain) < 0.001;
        ZeroMilliVolts = ZeroIsMeasured ? store.Get(ZeroKey, SolarBoard.NominalZeroMilliVolts)
                                        : SolarBoard.NominalZeroMilliVolts;

        ScaleIsSetOnDevice = store.ContainsKey(ShuntKey);
        ShuntOhms = ScaleIsSetOnDevice ? store.Get(ShuntKey, DefaultShuntOhms) : DefaultShuntOhms;
    }

    // [CALIBRATION] save this A05 reading as the zero (only with no current flowing)
    public static void SetZero(double a5MilliVolts)
    {
        ZeroMilliVolts = a5MilliVolts;
        ZeroIsMeasured = true;
        var store = Microsoft.Maui.Storage.Preferences.Default;
        store.Set(ZeroKey, a5MilliVolts);
        store.Set(ZeroGainKey, SolarBoard.BufferGain);
    }

    public static void ResetZero()
    {
        var store = Microsoft.Maui.Storage.Preferences.Default;
        store.Remove(ZeroKey);
        store.Remove(ZeroGainKey);
        ZeroMilliVolts = SolarBoard.NominalZeroMilliVolts;
        ZeroIsMeasured = false;
    }

    // [CALIBRATION] scale from a known discharge current: panel covered, LEDs on.
    // Returns null when saved, or a message saying why not.
    public static string? SetScale(double a5MilliVolts, double ledMilliAmps)
    {
        if (!ZeroIsMeasured)
            return "press Set zero first (panel covered, LEDs off)";
        if (ledMilliAmps < MinScaleMilliAmps)
            return $"LED current is only {ledMilliAmps:0.00} mA: charge the supercap above about 2 V";

        double scale = (ZeroMilliVolts - a5MilliVolts) / ledMilliAmps;              // mV per mA
        double ohms = scale / (SolarBoard.DifferenceGain * SolarBoard.BufferGain);
        if (ohms < 0.05 || ohms > 0.3)
            return $"{scale:0.0} mV per mA ({ohms * 1000:0} mohm) is out of range: check the LEDs are on and the panel is covered";

        ShuntOhms = ohms;
        ScaleIsSetOnDevice = true;
        Microsoft.Maui.Storage.Preferences.Default.Set(ShuntKey, ohms);
        return null;
    }

    public static void ResetScale()
    {
        Microsoft.Maui.Storage.Preferences.Default.Remove(ShuntKey);
        ShuntOhms = DefaultShuntOhms;
        ScaleIsSetOnDevice = false;
    }

    // [CALIBRATION] battery current in mA: positive = charging, negative = discharging
    public static double BatteryMilliAmps(double[] milliVolts) =>
        (milliVolts[SolarBoard.CurrentIndex] - ZeroMilliVolts) / MilliVoltsPerMilliAmp;
}
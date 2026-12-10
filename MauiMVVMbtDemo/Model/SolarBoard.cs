
using CommunityToolkit.Mvvm.ComponentModel;

namespace MauiMVVMbtDemo.Model;   // change to your namespace if it is different

// [SOLAR] Meadow Solar Monitor V6: low-side current sensing.
//   A1 = supercap +, A2 = supercap - (top of the shunt), supercap voltage = A1 - A2
public static class SolarBoard
{

    // [SOLAR] index into SolarData.analogVoltage (values are in millivolts)
    public const int PanelIndex = 0;          // A0: solar panel + (before D1)
    public const int SupercapPlusIndex = 1;   // A1: supercap +, D1 cathode, LED supply
    public const int ShuntTopIndex = 2;       // A2: supercap -, top of the shunt
    public const int Led2AnodeIndex = 3;      // A3: LED2 anode
    public const int Led1AnodeIndex = 4;      // A4: LED1 anode
    public const int CurrentIndex = 5;        // A5: current amplifier output

    // [SOLAR] board values
    public const double ShuntOhms = 0.1;            // Rshunt1
    public const double DifferenceGain = 100;       // U1A: R2 / R1 = 20k / 200
    public const double R8Ohms = 10_000;            // U1C feedback resistor
    public const double VrefMilliVolts = 1000;      // set with the R6 trimmer (default 1000 mV)
    public const double LedOhms = 100;              // R9, R10
    public const double DiodeOffMilliVolts = 300;   // A0 - A1 below this: D1 is not conducting
    public const double AdcMaxMilliVolts = 3300;    // the Meadow's ADC full scale

    // [SOLAR] U1C gain = 1 + R8 / R7. R7 sits in a socket so other gains can be tried.
    public static readonly R7Choice[] R7Choices =
    {
        new("Open (no R7)", double.PositiveInfinity),
        new("39 k",         39_000),
        new("20 k",         20_000),   // default build
        new("10 k",         10_000),
        new("4.99 k",       4_990),    // gain 3: use with Vref 0.5 V only
    };
    public const int DefaultR7Choice = 2;

    // R7 now fitted (set from the Raw Data page; MainViewModel saves the choice)
    public static double R7Ohms { get; set; } = 20_000;

    public static double BufferGain => double.IsInfinity(R7Ohms) ? 1.0 : 1 + R8Ohms / R7Ohms;   // 1.5 with 20k

    // design A5 mV per mA: 0.1 ohm x 100 x 1.5 = 15 with R7 = 20k
    public static double MilliVoltsPerMilliAmp => ShuntOhms * DifferenceGain * BufferGain;

    // A5 with no current: Vref x U1C gain = 1500 mV with R7 = 20k
    public static double NominalZeroMilliVolts => VrefMilliVolts * BufferGain;

    // [SOLAR] supercap voltage in mV: its + terminal (A1) minus its - terminal (A2)
    public static double SupercapMilliVolts(double a1MilliVolts, double a2MilliVolts) =>
        a1MilliVolts - a2MilliVolts;

    // [SOLAR] current in mA from the design values: positive = charging, negative = discharging
    // default: mA = (A5 - 1500) / 15
    public static double CurrentMilliAmps(double a5MilliVolts, double zeroMilliVolts) =>
        (a5MilliVolts - zeroMilliVolts) / MilliVoltsPerMilliAmp;

    public static double CurrentMilliAmps(double a5MilliVolts) =>
        CurrentMilliAmps(a5MilliVolts, NominalZeroMilliVolts);

    // [SOLAR] LED current in mA (mV / ohm = mA); only meaningful while that LED is on
    public static double LedMilliAmps(double a1MilliVolts, double anodeMilliVolts) =>
        (a1MilliVolts - anodeMilliVolts) / LedOhms;

    // [SOLAR] true when no current flows through the shunt: panel not conducting and both LEDs off
    public static bool IsZeroCurrent(double a0MilliVolts, double a1MilliVolts, bool led1On, bool led2On) =>
        !led1On && !led2On && (a0MilliVolts - a1MilliVolts) < DiodeOffMilliVolts;

    // [SOLAR] [SEND] build "###bbbb" + checksum for D06-D09. The LEDs are active low: '0' turns an LED on.
    // ControlPacket(true, true) returns "###0011194" (both LEDs on).
    public static string ControlPacket(bool led1On, bool led2On, bool d08High = true, bool d09High = true)
    {
        string bits = $"{(led1On ? '0' : '1')}{(led2On ? '0' : '1')}{(d08High ? '1' : '0')}{(d09High ? '1' : '0')}";
        int checksum = 0;
        foreach (char c in bits)
            checksum += c;
        return $"###{bits}{checksum % 1000:D3}";
    }
}

// [SOLAR] one R7 option for the Raw Data page picker
public record R7Choice(string Name, double Ohms)
{
    public double Gain => double.IsInfinity(Ohms) ? 1.0 : 1 + SolarBoard.R8Ohms / Ohms;
    public override string ToString() => $"R7 {Name}: gain {Gain:0.00}";
}
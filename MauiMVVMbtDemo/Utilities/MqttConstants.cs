using System;
using System.Collections.Generic;
using System.Text;

namespace MauiMVVMbtDemo.Utilities;

// [MQTT] broker and topic in one place, like BleConstants for Bluetooth
public static class MqttConstants
{
    public const string BROKER = "broker.hivemq.com";                 // HiveMQ public broker
    public const int PORT = 1883;                                       // plain TCP
    // topics from the Heltec WiFi LoRa 32 V3 sketch: must match it exactly
    public const string TOPIC_TEMP = "ecet260/MichaelNguyen/temperature";   // Heltec publishes
    public const string TOPIC_HUM = "ecet260/MichaelNguyen/humidity";       // Heltec publishes
    public const string TOPIC_STATUS = "ecet260/MichaelNguyen/status";      // Heltec publishes
    public const string TOPIC_FORECAST = "ecet260/MichaelNguyen/forecast";  // Heltec publishes
    public const string TOPIC_LED = "ecet260/MichaelNguyen/led";            // app publishes, Heltec subscribes

    // what the Heltec's callback compares the LED message against
    public const string LED_ON = "ON";  //LED on message
    public const string LED_OFF = "OFF"; //LED off message
}

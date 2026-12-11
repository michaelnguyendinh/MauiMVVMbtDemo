
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MauiMVVMbtDemo.Utilities;

using MQTTnet;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;


//This is coded using the help of Wayne's MQTT file, and help from Claude.

namespace MauiMVVMbtDemo.ViewModel;

// [MQTT] the MQTT half of MainViewModel; the Bluetooth half stays in MainViewModel.cs
public partial class MainViewModel
{
    readonly IMqttClient mqttClient = new MqttClientFactory().CreateMqttClient();
    readonly string mqttClientId = $"ecet230_{Guid.NewGuid():N}";   // unique, so two apps never knock each other off

    [ObservableProperty] string mqttStatus = "MQTT: not connected";
    [ObservableProperty] string mqttConnectText = "Connect MQTT";
    [ObservableProperty] bool isMqttConnected;
    [ObservableProperty] string mqttTemperature = "--";
    [ObservableProperty] string mqttRawMessage = "";
    [ObservableProperty] string mqttLastReceived = "";
    [ObservableProperty] int mqttMessageCount;
    [ObservableProperty] string mqttHumidity = "--";
    [ObservableProperty] string mqttDeviceStatus = "--";             // the Heltec's own status message
    [ObservableProperty] string mqttForecast = "--";                 // the Heltec's forecast message
    [ObservableProperty] string mqttLedImage = "ledoff.png";        // picture for the Heltec LED button
    bool mqttLedIsOn;

    // ---------- [MQTT] [GRAPHICS] temperature and humidity line graph ----------
    // one point per message; two separate charts: temperature (°C) and humidity (%)
    readonly ObservableCollection<double> mqttTempData = new();
    readonly ObservableCollection<double> mqttHumData = new();
    [ObservableProperty]
    int mqttNumberOfPoints = 200;                     // points kept on each MQTT graph
    public ISeries[] MqttTempSeries { get; private set; } = Array.Empty<ISeries>();
    public ISeries[] MqttHumSeries { get; private set; } = Array.Empty<ISeries>();
    public Axis[] MqttTempYAxes { get; private set; } = Array.Empty<Axis>();
    public Axis[] MqttHumYAxes { get; private set; } = Array.Empty<Axis>();
    // one point per message; each chart needs its own axis object
    public Axis[] MqttTempXAxes { get; } = { new Axis { Name = "Messages" } };
    public Axis[] MqttHumXAxes { get; } = { new Axis { Name = "Messages" } };

    void SetupMqttGraph()
    {
        MqttTempSeries = new ISeries[] { MakeMqttLine("Temperature (°C)", mqttTempData, SKColors.Red) };
        MqttHumSeries = new ISeries[] { MakeMqttLine("Humidity (%)", mqttHumData, SKColors.DodgerBlue) };
        MqttTempYAxes = new Axis[] { new Axis { Name = "°C", NamePaint = new SolidColorPaint(SKColors.Red) } };
        MqttHumYAxes = new Axis[] { new Axis { Name = "%", NamePaint = new SolidColorPaint(SKColors.DodgerBlue) } };
    }

    static LineSeries<double> MakeMqttLine(string name, ObservableCollection<double> data, SKColor color) => new()
    {
        Name = name,
        Values = data,
        Stroke = new SolidColorPaint(color) { StrokeThickness = 3 },
        GeometryFill = null,                          // no dot at each point
        GeometryStroke = null,
        Fill = null                                   // no shading under the line
    };

    // add a point and drop the oldest once the graph is full
    void AddMqttPoint(ObservableCollection<double> data, double value)
    {
        data.Add(value);
        while (data.Count > MqttNumberOfPoints)
            data.RemoveAt(0);
    }

    // called once, from the end of the constructor in MainViewModel.cs
    void InitMqtt()
    {
        SetupMqttGraph();
        mqttClient.ConnectedAsync += MqttClient_ConnectedAsync;
        mqttClient.DisconnectedAsync += MqttClient_DisconnectedAsync;
        mqttClient.ApplicationMessageReceivedAsync += MqttClient_ApplicationMessageReceivedAsync;
    }

    // the footer button: connect, or disconnect if already connected
    [RelayCommand]
    async Task MqttConnectDisconnectAsync()
    {
        try
        {
            if (IsMqttConnected)
            {
                await mqttClient.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build());
                return;
            }
            MqttStatus = $"MQTT: connecting to {MqttConstants.BROKER}...";
            var options = new MqttClientOptionsBuilder()
                .WithTcpServer(MqttConstants.BROKER, MqttConstants.PORT)
                .WithClientId(mqttClientId)
                .WithCleanSession()
                .WithTimeout(TimeSpan.FromSeconds(10))
                .Build();
            await mqttClient.ConnectAsync(options);
        }
        catch (Exception ex)
        {
            MqttStatus = $"MQTT error: {ex.Message}";
        }
    }

    // MQTTnet thread: subscribe every time the broker accepts the connection
    async Task MqttClient_ConnectedAsync(MqttClientConnectedEventArgs e)
    {
        string status;
        try
        {
            // the three topics the Heltec publishes
            var options = new MqttClientSubscribeOptionsBuilder()
                .WithTopicFilter(MqttConstants.TOPIC_TEMP, MQTTnet.Protocol.MqttQualityOfServiceLevel.AtMostOnce)
                .WithTopicFilter(MqttConstants.TOPIC_HUM, MQTTnet.Protocol.MqttQualityOfServiceLevel.AtMostOnce)
                .WithTopicFilter(MqttConstants.TOPIC_STATUS, MQTTnet.Protocol.MqttQualityOfServiceLevel.AtMostOnce)
                .WithTopicFilter(MqttConstants.TOPIC_FORECAST, MQTTnet.Protocol.MqttQualityOfServiceLevel.AtMostOnce)
                .Build();
            await mqttClient.SubscribeAsync(options);
            status = "MQTT: subscribed to temperature, humidity, status and forecast";
        }
        catch (Exception ex)
        {
            status = $"MQTT subscribe failed: {ex.Message}";
        }
        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsMqttConnected = true;
            MqttConnectText = "Disconnect MQTT";
            MqttStatus = status;
        });
    }

    // MQTTnet thread: the connection closed or a connect attempt failed
    Task MqttClient_DisconnectedAsync(MqttClientDisconnectedEventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsMqttConnected = false;
            MqttConnectText = "Connect MQTT";
            if (e.ClientWasConnected)
                MqttStatus = $"MQTT: disconnected ({e.Reason})";
        });
        return Task.CompletedTask;
    }

    // MQTTnet thread: one call per message; copy the text, then move to the UI thread
    Task MqttClient_ApplicationMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        string topic = e.ApplicationMessage.Topic;
        string payload = e.ApplicationMessage.ConvertPayloadToString();
        MainThread.BeginInvokeOnMainThread(() => ProcessMqttMessage(topic, payload));
        return Task.CompletedTask;
    }

    // [MQTT] [DATA] UI thread: update the bound properties for the topic the message came on
    void ProcessMqttMessage(string topic, string payload)
    {
        MqttMessageCount++;
        MqttRawMessage = $"{topic}: {payload.Trim()}";
        MqttLastReceived = DateTime.Now.ToString("HH:mm:ss");
        string text = payload.Trim();
        if (topic == MqttConstants.TOPIC_TEMP && TryReadTemperature(text, out double celsius))
        {
            MqttTemperature = $"{celsius:0.0} °C";
            AddMqttPoint(mqttTempData, celsius);
        }
        else if (topic == MqttConstants.TOPIC_HUM &&
                 double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double humidity))
        {
            MqttHumidity = $"{humidity:0} %";
            AddMqttPoint(mqttHumData, humidity);
        }
        else if (topic == MqttConstants.TOPIC_STATUS)
            MqttDeviceStatus = text;
        else if (topic == MqttConstants.TOPIC_FORECAST)
            MqttForecast = text;
    }

    // [MQTT] [SEND] switch the Heltec's white LED by publishing to its led topic
    [RelayCommand]
    async Task ToggleMqttLedAsync()
    {
        if (!IsMqttConnected)
        {
            MqttStatus = "MQTT: connect first";
            return;
        }
        bool turnOn = !mqttLedIsOn;
        try
        {
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(MqttConstants.TOPIC_LED)
                .WithPayload(turnOn ? MqttConstants.LED_ON : MqttConstants.LED_OFF)
                .Build();
            await mqttClient.PublishAsync(message);
            mqttLedIsOn = turnOn;
            MqttLedImage = mqttLedIsOn ? "ledon.png" : "ledoff.png";
            MqttStatus = $"MQTT: sent {(turnOn ? MqttConstants.LED_ON : MqttConstants.LED_OFF)} to {MqttConstants.TOPIC_LED}";
        }
        catch (Exception ex)
        {
            MqttStatus = $"MQTT publish failed: {ex.Message}";
        }
    }

    // accepts "23.5" or {"temperature":23.5, ...}
    static bool TryReadTemperature(string text, out double celsius)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out celsius))
            return true;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("temperature", out JsonElement value))
            {
                celsius = value.GetDouble();
                return true;
            }
        }
        catch (Exception) { }   // not JSON, or not a number: leave the display as it was
        return false;
    }
}
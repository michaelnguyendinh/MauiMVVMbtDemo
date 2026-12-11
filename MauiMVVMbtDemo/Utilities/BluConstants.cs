using System;
using System.Collections.Generic;
using System.Text;

namespace MauiMVVMbtDemo.Utilities
{
     public static class BluConstants
    {
        public const string DEVICE_NAME_FILTER = "MichaelNgMeadowSolar"; // Meadow advertises "MeadowSolar"
        public const ushort SERVICE_ID = 125; // the Meadow's service number
        public const string PACKET_CHARACTERISTIC = "5a5a5a56-69ab-4a49-a2f2-de5b292458f3"; // Read | Write | Notify
        public const int SCAN_TIMEOUT_MS = 5000;
        public const int CONNECT_DELAY_MS = 500; // Android: pause after the scan stops
        public const int CONNECT_ATTEMPTS = 3; // Android: retries for error 133
        public const int CONNECT_RETRY_DELAY_MS = 1000;
        public const int REQUESTED_MTU = 100; // room for the 39-byte packet in one notification
        public const int MAX_WRITE_LENGTH = 40; // [SEND] maxLength of the characteristic in meadowBTport

    }
}

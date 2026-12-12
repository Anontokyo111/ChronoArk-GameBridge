using Newtonsoft.Json;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Serializes and deserializes plain DTOs using the game's bundled Newtonsoft.Json.
    /// Safe to invoke on background threads as long as the objects contain only managed DTOs.
    /// </summary>
    internal static class StateSerializer
    {
        private static readonly JsonSerializerSettings PrettySettings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Include
        };

        private static readonly JsonSerializerSettings CompactSettings = new JsonSerializerSettings
        {
            Formatting = Formatting.None,
            NullValueHandling = NullValueHandling.Include
        };

        internal static string Serialize(GameStateSnapshot snapshot)
        {
            return JsonConvert.SerializeObject(snapshot, PrettySettings);
        }

        internal static string SerializeObject(object value, bool indented = false)
        {
            return JsonConvert.SerializeObject(value, indented ? PrettySettings : CompactSettings);
        }

        internal static T DeserializeObject<T>(string json)
        {
            return JsonConvert.DeserializeObject<T>(json);
        }
    }
}

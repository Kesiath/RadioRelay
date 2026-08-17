using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using RadioRelay.Client.Radio;

namespace RadioRelay.Client.Api
{
    /// <summary>
    /// Reads a command's <c>params</c> object, turning every malformed or missing
    /// value into an <see cref="ControlApiException"/> that names the field.
    /// Property lookup ignores case so callers are not tripped by casing.
    /// </summary>
    public readonly struct ControlApiParameters
    {
        private readonly JsonElement _element;
        private readonly bool _present;

        public ControlApiParameters(JsonElement? element)
        {
            _present = element.HasValue && element.Value.ValueKind == JsonValueKind.Object;
            _element = _present ? element!.Value : default;
        }

        public bool Has(string name) => TryGet(name, out var value) && value.ValueKind != JsonValueKind.Null;

        public bool TryGet(string name, out JsonElement value)
        {
            value = default;
            if (!_present) return false;

            foreach (var property in _element.EnumerateObject())
            {
                if (!property.NameEquals(name) &&
                    !string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                value = property.Value;
                return true;
            }

            return false;
        }

        public JsonElement Require(string name)
        {
            if (!TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null)
                throw ControlApiException.InvalidParams($"Missing required parameter '{name}'.");
            return value;
        }

        public string RequireString(string name) => ReadString(name, Require(name));

        public string? OptionalString(string name) =>
            TryGet(name, out var value) && value.ValueKind != JsonValueKind.Null ? ReadString(name, value) : null;

        public int RequireInt(string name) => ReadInt(name, Require(name));

        public int? OptionalInt(string name) =>
            TryGet(name, out var value) && value.ValueKind != JsonValueKind.Null ? ReadInt(name, value) : null;

        public float RequireFloat(string name) => ReadFloat(name, Require(name));

        public float? OptionalFloat(string name) =>
            TryGet(name, out var value) && value.ValueKind != JsonValueKind.Null ? ReadFloat(name, value) : null;

        public bool RequireBool(string name) => ReadBool(name, Require(name));

        public bool? OptionalBool(string name) =>
            TryGet(name, out var value) && value.ValueKind != JsonValueKind.Null ? ReadBool(name, value) : null;

        /// <summary>Accepts either a single string or an array of them.</summary>
        public string[] RequireStringList(string name)
        {
            var value = Require(name);
            if (value.ValueKind == JsonValueKind.String)
                return new[] { value.GetString() ?? "" };

            if (value.ValueKind != JsonValueKind.Array)
                throw ControlApiException.InvalidParams($"Parameter '{name}' must be a string or an array of strings.");

            var items = new List<string>();
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    throw ControlApiException.InvalidParams($"Parameter '{name}' must contain only strings.");
                items.Add(item.GetString() ?? "");
            }
            return items.ToArray();
        }

        private static string ReadString(string name, JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.String)
                throw ControlApiException.InvalidParams($"Parameter '{name}' must be a string.");
            return value.GetString() ?? "";
        }

        private static int ReadInt(string name, JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var rounded))
                return (int)Math.Round(rounded);
            if (value.ValueKind == JsonValueKind.String &&
                int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
            throw ControlApiException.InvalidParams($"Parameter '{name}' must be a whole number.");
        }

        private static float ReadFloat(string name, JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return (float)number;
            if (value.ValueKind == JsonValueKind.String &&
                float.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
            throw ControlApiException.InvalidParams($"Parameter '{name}' must be a number.");
        }

        private static bool ReadBool(string name, JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when value.TryGetDouble(out var number) => Math.Abs(number) > double.Epsilon,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
            _ => throw ControlApiException.InvalidParams($"Parameter '{name}' must be true or false.")
        };

        /// <summary>
        /// Reads an ear routing name, accepting the spellings an operator would type.
        /// </summary>
        public static RadioEar ParseEar(string value) => value.Trim().ToLowerInvariant() switch
        {
            "left" or "l" => RadioEar.Left,
            "right" or "r" => RadioEar.Right,
            "both" or "centre" or "center" or "stereo" => RadioEar.Both,
            _ => throw ControlApiException.InvalidParams($"Unknown ear '{value}'; expected left, right, or both.")
        };

        public static string FormatEar(RadioEar ear) => ear switch
        {
            RadioEar.Left => "left",
            RadioEar.Right => "right",
            _ => "both"
        };

        /// <summary>
        /// Reads "#RRGGBB", "#AARRGGBB", or the same without the leading hash.
        /// </summary>
        public static int ParseHudColorArgb(string value)
        {
            var text = value.Trim().TrimStart('#');
            if ((text.Length != 6 && text.Length != 8) ||
                !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed))
            {
                throw ControlApiException.InvalidParams($"Colour '{value}' must be hex #RRGGBB or #AARRGGBB.");
            }

            // Six-digit colours are opaque.
            return text.Length == 6 ? unchecked((int)(0xFF000000u | parsed)) : unchecked((int)parsed);
        }

        public static string FormatHudColor(int argb) => $"#{argb & 0x00FFFFFF:X6}";
    }
}

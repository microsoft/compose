////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      json_utils.cs
//
//  Abstract:
//      JSON utilities for Compose.
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Compose.Utils
{
    /// <summary>
    /// Utility class providing JSON operations for Compose.
    /// </summary>
    internal static class JsonUtils
    {
        /// <summary>
        /// Shared options for case-insensitive property name deserialization.
        /// </summary>
        internal static readonly JsonSerializerOptions CaseInsensitiveOptions =
            new() { PropertyNameCaseInsensitive = true };

        /// <summary>
        /// Parses JSON into an independently owned element.
        /// </summary>
        internal static JsonElement ParseElement(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }

        /// <summary>
        /// Reads a positive integer property by supported JSON names.
        /// </summary>
        internal static int? ReadPositiveInt(JsonElement root, string snakeCaseName, string camelCaseName)
        {
            if (!TryGetProperty(root, snakeCaseName, camelCaseName, out var value)) {
                return null;
            }
            if (value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out var number)
                && number > 0) {
                return number;
            }
            if (value.ValueKind == JsonValueKind.String
                && int.TryParse(value.GetString(), out number)
                && number > 0) {
                return number;
            }
            return null;
        }

        /// <summary>
        /// Finds a property by supported JSON names.
        /// </summary>
        internal static bool TryGetProperty(
            JsonElement root,
            string snakeCaseName,
            string camelCaseName,
            out JsonElement value)
        {
            if (root.TryGetProperty(snakeCaseName, out value)) {
                return true;
            }
            if (root.TryGetProperty(camelCaseName, out value)) {
                return true;
            }
            value = default;
            return false;
        }

        /// <summary>
        /// Converts an arbitrary payload into a JSON object view when possible.
        /// </summary>
        internal static JsonElement? TryGetObjectElement(object payload)
        {
            if (payload is null) {
                return null;
            }
            try {
                if (payload is JsonElement element) {
                    if (element.ValueKind is JsonValueKind.String) {
                        using var doc = JsonDocument.Parse(element.GetString() ?? string.Empty);
                        return doc.RootElement.Clone();
                    }
                    return element;
                }
                if (payload is string text) {
                    using var doc = JsonDocument.Parse(text);
                    return doc.RootElement.Clone();
                }
                return JsonSerializer.SerializeToElement(payload);
            }
            catch {
                return null;
            }
        }

        /// <summary>
        /// Reads a string property by supported JSON names.
        /// </summary>
        internal static string TryGetString(JsonElement? element, params string[] names)
        {
            if (element is null || element.Value.ValueKind is not JsonValueKind.Object) {
                return null;
            }
            foreach (var name in names) {
                if (element.Value.TryGetProperty(name, out var property)) {
                    return property.ValueKind is JsonValueKind.String
                        ? property.GetString().TrimToNull()
                        : property.ToString().TrimToNull();
                }
            }
            return null;
        }

        /// <summary>
        /// Reads a non-empty JSON string property by supported names.
        /// </summary>
        internal static string TryGetStringValue(JsonElement? element, params string[] names)
        {
            if (element is null || element.Value.ValueKind is not JsonValueKind.Object) {
                return null;
            }
            foreach (var name in names) {
                if (element.Value.TryGetProperty(name, out var property)
                    && property.ValueKind is JsonValueKind.String) {
                    return property.GetString().TrimToNull();
                }
            }
            return null;
        }

        /// <summary>
        /// Reads a 32-bit integer property by supported JSON names.
        /// </summary>
        internal static int? TryGetInt32(JsonElement? element, params string[] names)
        {
            var value = TryGetInt64(element, names);
            return value is >= int.MinValue and <= int.MaxValue
                ? (int)value.Value
                : null;
        }

        /// <summary>
        /// Reads an integer property by supported JSON names.
        /// </summary>
        internal static long? TryGetInt64(JsonElement? element, params string[] names)
        {
            if (element is null || element.Value.ValueKind is not JsonValueKind.Object) {
                return null;
            }
            foreach (var name in names) {
                if (!element.Value.TryGetProperty(name, out var property)) {
                    continue;
                }
                if (property.ValueKind is JsonValueKind.Number) {
                    if (property.TryGetInt64(out var longValue)) {
                        return longValue;
                    }
                    if (property.TryGetDouble(out var doubleValue)) {
                        return (long)Math.Round(doubleValue);
                    }
                }
                if (property.ValueKind is JsonValueKind.String
                    && long.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var stringValue)) {
                    return stringValue;
                }
            }
            return null;
        }

        /// <summary>
        /// Reads a finite floating-point property by supported JSON names.
        /// </summary>
        internal static double? TryGetDouble(JsonElement? element, params string[] names)
        {
            if (element is null || element.Value.ValueKind is not JsonValueKind.Object) {
                return null;
            }
            foreach (var name in names) {
                if (!element.Value.TryGetProperty(name, out var property)) {
                    continue;
                }
                if (property.ValueKind is JsonValueKind.Number
                    && property.TryGetDouble(out var number)
                    && double.IsFinite(number)) {
                    return number;
                }
                if (property.ValueKind is JsonValueKind.String
                    && double.TryParse(
                        property.GetString(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out number)
                    && double.IsFinite(number)) {
                    return number;
                }
            }
            return null;
        }

        /// <summary>
        /// Reads the serialized length of a property by supported JSON names.
        /// </summary>
        internal static int? TryGetSerializedLength(JsonElement? element, params string[] names)
        {
            if (element is null || element.Value.ValueKind is not JsonValueKind.Object) {
                return null;
            }
            foreach (var name in names) {
                if (element.Value.TryGetProperty(name, out var property)) {
                    return property.ToString().Length;
                }
            }
            return null;
        }

        /// <summary>
        /// Reads a JSONL file into a list of values.
        /// </summary>
        /// <remarks>
        /// Each line in the file is expected to be a separate JSON object that can be deserialized into type T.
        /// </remarks>
        internal static List<T> ReadJsonLines<T>(
            string filePath,
            JsonSerializerOptions options = null,
            bool throwOnError = true)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            if (!File.Exists(filePath)) {
                throw new FileNotFoundException("JSONL file not found.", filePath);
            }
            var values = new List<T>();
            foreach (var line in File.ReadLines(filePath)) {
                if (string.IsNullOrWhiteSpace(line)) {
                    continue;
                }
                try {
                    var value = JsonSerializer.Deserialize<T>(line, options);
                    if (value is not null) {
                        values.Add(value);
                    }
                    else if (throwOnError) {
                        throw new JsonException($"Failed to deserialize JSONL entry from `{filePath}`.");
                    }
                }
                catch (JsonException) when (!throwOnError) {
                    // Skip corrupted lines.
                }
            }
            return values;
        }

        /// <summary>
        /// Writes a list of values to a JSONL file, overwriting any existing content.
        /// </summary>
        /// <remarks>
        /// Each value is serialized as a separate JSON line. The parent directory is
        /// created if needed.
        /// </remarks>
        internal static void WriteJsonLines<T>(string filePath, IEnumerable<T> values, JsonSerializerOptions options = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(values, nameof(values));
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir)) {
                Directory.CreateDirectory(dir);
            }
            using var writer = new StreamWriter(filePath);
            foreach (var value in values) {
                writer.WriteLine(JsonSerializer.Serialize(value, options));
            }
        }

        /// <summary>
        /// Writes a list of values to a JSONL file atomically.
        /// </summary>
        /// <remarks>
        /// Uses a sibling temp file and atomic rename to ensure that the
        /// file is either fully written or not modified at all.
        /// </remarks>
        internal static void WriteJsonLinesAtomic<T>(string filePath, IEnumerable<T> values, JsonSerializerOptions options = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(values, nameof(values));
            var content = new StringBuilder();
            foreach (var value in values) {
                content.AppendLine(JsonSerializer.Serialize(value, options));
            }
            FileUtils.WriteFileAtomic(filePath, content.ToString());
        }

        /// <summary>
        /// Appends the specified value to a JSONL file.
        /// </summary>
        /// <remarks>
        /// The value is serialized as a JSON object and appended as a new line to the file.
        /// If the file does not exist, it will be created.
        /// </remarks>
        internal static void AppendJsonLine<T>(string filePath, T value, JsonSerializerOptions options = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(value, nameof(value));
            FileUtils.AppendFile(filePath, JsonSerializer.Serialize(value, options) + "\n");
        }

        /// <summary>
        /// Converts a JSON string to an enum of type T, allowing for case-insensitive
        /// matching of enum values.
        /// </summary>
        internal class CaseInsensitiveEnumConverter<T> : JsonConverter<T> where T : struct, Enum
        {
            private readonly Dictionary<string, T> map;

            /// <summary>
            /// Initializes a new instance of the <see cref="CaseInsensitiveEnumConverter{T}"/> class.
            /// </summary>
            internal CaseInsensitiveEnumConverter()
            {
                map = Enum.GetValues<T>().Cast<T>().ToDictionary(
                    v => v.ToString().ToLowerInvariant(),
                    v => v
                );
            }

            /// <summary>
            /// Reads a JSON string and converts it to an object of type T,
            /// allowing for case-insensitive matching of enum values.
            /// </summary>
            public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                var raw = reader.GetString();
                if (raw is not null && map.TryGetValue(raw.ToLowerInvariant(), out var match)) {
                    return match;
                }
                throw new JsonException($"Invalid value `{raw}` for enum `{typeof(T).Name}`.");
            }

            /// <summary>
            /// Writes an object of type T to a JSON string.
            /// </summary>
            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            {
                writer.WriteStringValue(value.ToString().ToLowerInvariant());
            }
        }

        /// <summary>
        /// Converts a JSON string to an object of type T, allowing for flexible property names.
        /// </summary>
        internal class FlexiblePropertyNameConverter<T> : JsonConverter<T> where T : new()
        {
            /// <summary>
            /// Reads a JSON string and converts it to an object of type T,
            /// allowing for flexible property names.
            /// </summary>
            public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ref reader, options);
                var obj = new T();
                var props = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance);
                foreach (var prop in props) {
                    var pascalName = prop.Name;
                    var camelName = char.ToLowerInvariant(pascalName[0]) + pascalName[1..];
                    var snakeName = string.Concat(pascalName.Select((c, i) =>
                        i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) :
                        char.ToLowerInvariant(c).ToString()));
                    if (dict.TryGetValue(pascalName, out var val)
                        || dict.TryGetValue(camelName, out val)
                        || dict.TryGetValue(snakeName, out val)) {
                        var typedVal = val.Deserialize(prop.PropertyType, options);
                        prop.SetValue(obj, typedVal);
                    }
                }
                return obj;
            }

            /// <summary>
            /// Writes an object of type T to a JSON string.
            /// </summary>
            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            {
                JsonSerializer.Serialize(writer, value, options);
            }
        }

    }
}

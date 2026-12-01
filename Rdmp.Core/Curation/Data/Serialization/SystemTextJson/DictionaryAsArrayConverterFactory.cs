// Copyright (c) The University of Dundee 2018-2025
// This file is part of the Research Data Management Platform (RDMP).
// RDMP is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.
// RDMP is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
// You should have received a copy of the GNU General Public License along with RDMP. If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rdmp.Core.Curation.Data.Serialization.SystemTextJson;

/// <summary>
/// System.Text.Json converter factory that serializes dictionaries as an array of entries, so that the keys can be objects
/// (a JSON object can only have string keys).
/// Format: [{"Key":key1,"Value":value1},{"Key":key2,"Value":value2}, ...]
/// </summary>
/// <remarks>
/// This is the format that RDMP wrote with Newtonsoft.Json up to version 9.0.1 (a contract resolver made Newtonsoft treat every
/// dictionary as an array of its KeyValuePairs).  Share definition files (.sd) and ANO plans are written in it, so it has to
/// stay as it is: see <see cref="DictionaryAsArrayConverter{TKey,TValue}"/> for exactly what is written and what is read.
/// </remarks>
public class DictionaryAsArrayConverterFactory : JsonConverterFactory
{
    /// <summary>
    /// Determines if the type is a dictionary type that needs array-based serialization
    /// </summary>
    public override bool CanConvert(Type typeToConvert)
    {
        if (!typeToConvert.IsGenericType)
            return false;

        var genericDef = typeToConvert.GetGenericTypeDefinition();
        return genericDef == typeof(Dictionary<,>);
    }

    /// <summary>
    /// Creates the appropriate converter for the dictionary type
    /// </summary>
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var keyType = typeToConvert.GetGenericArguments()[0];
        var valueType = typeToConvert.GetGenericArguments()[1];

        var converterType = typeof(DictionaryAsArrayConverter<,>).MakeGenericType(keyType, valueType);
        return (JsonConverter)Activator.CreateInstance(converterType);
    }
}

/// <summary>
/// Generic dictionary converter that serializes a dictionary as an array of its entries.
///
/// <para>Writes each entry as an object with the two properties Key and Value, in that order:
/// [{"Key":key1,"Value":value1}, ...].  This is what Newtonsoft.Json wrote in RDMP 9.0.1 and earlier, and those versions can
/// read it.</para>
///
/// <para>Reads an array in which each entry is either such an object or a two element array [key, value] (which development
/// builds of RDMP wrote between December 2025 and the 9.0.2 release).  The two forms can be mixed in one array.  In an entry
/// that is an object:</para>
/// <list type="bullet">
/// <item>Key and Value can come in either order and their names are matched without regard to case, as Newtonsoft matched them</item>
/// <item>any other property is skipped, as Newtonsoft skipped it</item>
/// <item>a missing Key, a missing Value, a Key or Value that appears twice, and a Key that is null are all errors
/// (<see cref="JsonException"/>): no entry is ever given a default key or value</item>
/// </list>
/// <para>In both forms, an entry whose key is already in the dictionary replaces the earlier entry.</para>
/// </summary>
public class DictionaryAsArrayConverter<TKey, TValue> : JsonConverter<Dictionary<TKey, TValue>>
{
    private const string KeyPropertyName = "Key";
    private const string ValuePropertyName = "Value";

    public override Dictionary<TKey, TValue> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException($"Expected StartArray token, got {reader.TokenType}");

        var result = new Dictionary<TKey, TValue>();

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
                return result;

            TKey key;
            TValue value;

            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    ReadEntryObject(ref reader, options, out key, out value);
                    break;
                case JsonTokenType.StartArray:
                    ReadEntryPair(ref reader, options, out key, out value);
                    break;
                default:
                    throw new JsonException(
                        $"Expected each dictionary entry to be an object with the properties {KeyPropertyName} and {ValuePropertyName}, or an array of the key and the value, got {reader.TokenType}");
            }

            if (key is null)
                throw new JsonException("Dictionary entry has a null key");

            result[key] = value;
        }

        throw new JsonException("Unexpected end of JSON while reading dictionary");
    }

    /// <summary>
    /// Reads an entry of the form {"Key":key,"Value":value}.  The reader is on the StartObject and is left on the EndObject
    /// </summary>
    private static void ReadEntryObject(ref Utf8JsonReader reader, JsonSerializerOptions options, out TKey key,
        out TValue value)
    {
        key = default;
        value = default;
        var foundKey = false;
        var foundValue = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                if (!foundKey)
                    throw new JsonException($"Dictionary entry has no {KeyPropertyName} property");

                if (!foundValue)
                    throw new JsonException($"Dictionary entry has no {ValuePropertyName} property");

                return;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException($"Expected PropertyName token in dictionary entry, got {reader.TokenType}");

            var propertyName = reader.GetString();

            if (!reader.Read())
                break;

            if (string.Equals(propertyName, KeyPropertyName, StringComparison.OrdinalIgnoreCase))
            {
                if (foundKey)
                    throw new JsonException($"Dictionary entry has more than one {KeyPropertyName} property");

                key = JsonSerializer.Deserialize<TKey>(ref reader, options);
                foundKey = true;
            }
            else if (string.Equals(propertyName, ValuePropertyName, StringComparison.OrdinalIgnoreCase))
            {
                if (foundValue)
                    throw new JsonException($"Dictionary entry has more than one {ValuePropertyName} property");

                value = JsonSerializer.Deserialize<TValue>(ref reader, options);
                foundValue = true;
            }
            else
            {
                reader.Skip();
            }
        }

        throw new JsonException("Unexpected end of JSON while reading dictionary entry");
    }

    /// <summary>
    /// Reads an entry of the form [key, value].  The reader is on the StartArray and is left on the EndArray
    /// </summary>
    private static void ReadEntryPair(ref Utf8JsonReader reader, JsonSerializerOptions options, out TKey key,
        out TValue value)
    {
        if (!reader.Read())
            throw new JsonException("Unexpected end of JSON while reading dictionary key");

        if (reader.TokenType == JsonTokenType.EndArray)
            throw new JsonException("Dictionary entry is an empty array, expected the key and the value");

        key = JsonSerializer.Deserialize<TKey>(ref reader, options);

        if (!reader.Read())
            throw new JsonException("Unexpected end of JSON while reading dictionary value");

        if (reader.TokenType == JsonTokenType.EndArray)
            throw new JsonException("Dictionary entry is an array of the key only, expected the key and the value");

        value = JsonSerializer.Deserialize<TValue>(ref reader, options);

        if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray)
            throw new JsonException("Dictionary entry is an array of more than two elements, expected the key and the value");
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<TKey, TValue> value, JsonSerializerOptions options)
    {
        if (value == null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartArray();

        foreach (var kvp in value)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(KeyPropertyName);
            JsonSerializer.Serialize(writer, kvp.Key, options);
            writer.WritePropertyName(ValuePropertyName);
            JsonSerializer.Serialize(writer, kvp.Value, options);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ChillWithYouESLatam;

internal static class FlatJson
{
    public static Dictionary<string, string> Parse(string json)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        int i = 0;
        SkipWhitespace(json, ref i);
        if (i < json.Length && json[i] == '﻿')
            i++;
        SkipWhitespace(json, ref i);
        Expect(json, ref i, '{');
        SkipWhitespace(json, ref i);
        if (Peek(json, i) == '}')
            return result;

        while (true)
        {
            SkipWhitespace(json, ref i);
            string key = ReadString(json, ref i);
            SkipWhitespace(json, ref i);
            Expect(json, ref i, ':');
            SkipWhitespace(json, ref i);
            string value = ReadString(json, ref i);
            result[key] = value;
            SkipWhitespace(json, ref i);
            char next = Peek(json, i);
            i++;
            if (next == '}')
                break;
            if (next != ',')
                throw new FormatException($"Se esperaba ',' o '}}' en la posición {i - 1}.");
        }
        return result;
    }

    private static string ReadString(string json, ref int i)
    {
        Expect(json, ref i, '"');
        var builder = new StringBuilder();
        while (true)
        {
            if (i >= json.Length)
                throw new FormatException("Texto sin cerrar en el JSON.");
            char c = json[i++];
            if (c == '"')
                return builder.ToString();
            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }
            char escape = Peek(json, i);
            i++;
            switch (escape)
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u':
                    if (i + 4 > json.Length)
                        throw new FormatException("Secuencia \\u incompleta.");
                    builder.Append((char)int.Parse(json.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default:
                    throw new FormatException($"Escape no válido '\\{escape}' en la posición {i - 1}.");
            }
        }
    }

    private static char Peek(string json, int i) =>
        i < json.Length ? json[i] : throw new FormatException("El JSON terminó antes de tiempo.");

    private static void Expect(string json, ref int i, char expected)
    {
        if (Peek(json, i) != expected)
            throw new FormatException($"Se esperaba '{expected}' en la posición {i}.");
        i++;
    }

    private static void SkipWhitespace(string json, ref int i)
    {
        while (i < json.Length && char.IsWhiteSpace(json[i]))
            i++;
    }
}

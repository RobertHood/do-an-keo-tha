using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

/// <summary>
/// Minimal JSON reader for the web page's commands, where fields may be left out (JsonUtility can't tell a missing
/// number from 0). Objects become Dictionary&lt;string, object&gt;, arrays List&lt;object&gt;, numbers double,
/// plus string, bool and null. Parse returns null for invalid JSON.
/// </summary>
public static class JsonReader
{
    public static object Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        int i = 0;
        try
        {
            object value = ReadValue(json, ref i);
            SkipSpace(json, ref i);
            return i == json.Length ? value : null;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ reading values out of parsed objects

    public static bool TryGetNumber(Dictionary<string, object> obj, string key, out float value)
    {
        value = 0f;
        if (obj == null || !obj.TryGetValue(key, out object raw) || raw == null) return false;
        if (raw is double d) { value = (float)d; return true; }
        if (raw is string s) return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        return false;
    }

    public static float? Number(Dictionary<string, object> obj, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (TryGetNumber(obj, key, out float value)) return value;
        }
        return null;
    }

    public static bool? Bool(Dictionary<string, object> obj, string key)
    {
        if (obj == null || !obj.TryGetValue(key, out object raw)) return null;
        if (raw is bool b) return b;
        if (raw is double d) return d != 0;
        return null;
    }

    public static string Text(Dictionary<string, object> obj, string key)
    {
        if (obj == null || !obj.TryGetValue(key, out object raw) || raw == null) return null;
        if (raw is string s) return s;
        if (raw is double d) return d.ToString(CultureInfo.InvariantCulture);
        return null;
    }

    // ------------------------------------------------------------------ parser

    private static object ReadValue(string s, ref int i)
    {
        SkipSpace(s, ref i);
        char c = s[i];
        switch (c)
        {
            case '{': return ReadObject(s, ref i);
            case '[': return ReadArray(s, ref i);
            case '"': return ReadString(s, ref i);
            case 't': Expect(s, ref i, "true"); return true;
            case 'f': Expect(s, ref i, "false"); return false;
            case 'n': Expect(s, ref i, "null"); return null;
            default: return ReadNumber(s, ref i);
        }
    }

    private static Dictionary<string, object> ReadObject(string s, ref int i)
    {
        Dictionary<string, object> obj = new Dictionary<string, object>();
        i++; // {
        SkipSpace(s, ref i);
        if (s[i] == '}') { i++; return obj; }
        while (true)
        {
            SkipSpace(s, ref i);
            if (s[i] != '"') throw new FormatException();
            string key = ReadString(s, ref i);
            SkipSpace(s, ref i);
            if (s[i] != ':') throw new FormatException();
            i++;
            obj[key] = ReadValue(s, ref i);
            SkipSpace(s, ref i);
            if (s[i] == ',') { i++; continue; }
            if (s[i] == '}') { i++; return obj; }
            throw new FormatException();
        }
    }

    private static List<object> ReadArray(string s, ref int i)
    {
        List<object> list = new List<object>();
        i++; // [
        SkipSpace(s, ref i);
        if (s[i] == ']') { i++; return list; }
        while (true)
        {
            list.Add(ReadValue(s, ref i));
            SkipSpace(s, ref i);
            if (s[i] == ',') { i++; continue; }
            if (s[i] == ']') { i++; return list; }
            throw new FormatException();
        }
    }

    private static string ReadString(string s, ref int i)
    {
        StringBuilder sb = new StringBuilder();
        i++; // opening quote
        while (true)
        {
            char c = s[i++];
            if (c == '"') return sb.ToString();
            if (c != '\\') { sb.Append(c); continue; }
            char e = s[i++];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'u':
                    sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default: sb.Append(e); break; // \" \\ \/
            }
        }
    }

    private static double ReadNumber(string s, ref int i)
    {
        int start = i;
        while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
        if (i == start) throw new FormatException();
        return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static void Expect(string s, ref int i, string word)
    {
        if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) throw new FormatException();
        i += word.Length;
    }

    private static void SkipSpace(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }
}

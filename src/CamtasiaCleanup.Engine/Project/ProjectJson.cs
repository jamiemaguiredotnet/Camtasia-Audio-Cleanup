using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CamtasiaCleanup.Engine.Project;

/// <summary>Small helpers around <see cref="JsonNode"/>. The project is never deserialised into typed models.</summary>
public static class ProjectJson
{
    public static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        // Keep non-ASCII (and characters like '&', '<') literal; Camtasia writes them unescaped.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Reads a whole number whether the node came from parsed text or was built in memory as an int, long or double
    /// (the System.Text.Json typed-value rules would otherwise reject, say, an int read as a long).
    /// </summary>
    public static bool TryGetWhole(JsonNode? node, out long value)
    {
        value = 0;
        if (node is not JsonValue v) return false;
        if (v.TryGetValue(out long l)) { value = l; return true; }
        if (v.TryGetValue(out int i)) { value = i; return true; }
        if (v.TryGetValue(out double d) && d == Math.Floor(d) && Math.Abs(d) < 9e15) { value = (long)d; return true; }
        return false;
    }

    /// <summary>Reads an integer-valued number (also accepts 5.0). Throws a clear error otherwise.</summary>
    public static long AsLong(JsonNode? node, string what) =>
        TryGetWhole(node, out long l) ? l : throw new ProjectFormatException($"Expected a whole number for '{what}' in the project file.");

    public static int AsInt(JsonNode? node, string what) => checked((int)AsLong(node, what));

    /// <summary>Reads any numeric node (int, long, double or parsed text) as a double.</summary>
    public static bool TryGetNumber(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue v) return false;
        if (v.TryGetValue(out double d)) { value = d; return true; }
        if (TryGetWhole(node, out long l)) { value = l; return true; }
        return false;
    }

    /// <summary>A whole number, or <paramref name="fallback"/> if the node is missing or not a number.</summary>
    public static int IntOr(JsonNode? node, int fallback) => TryGetWhole(node, out long l) ? (int)l : fallback;

    public static double AsDouble(JsonNode? node, string what)
    {
        if (TryGetNumber(node, out double d)) return d;
        throw new ProjectFormatException($"Expected a number for '{what}' in the project file.");
    }

    public static int GetInt(JsonObject obj, string key) => AsInt(obj[key], key);

    public static JsonObject Obj(JsonNode? node, string what) =>
        node as JsonObject ?? throw new ProjectFormatException($"Missing or malformed '{what}' in the project file.");

    public static JsonArray Arr(JsonNode? node, string what) =>
        node as JsonArray ?? throw new ProjectFormatException($"Missing or malformed '{what}' in the project file.");

    /// <summary>A JSON integer (written without a decimal point).</summary>
    public static JsonNode Int(long value) => JsonValue.Create(value);

    /// <summary>A JSON double. Whole values keep a ".0" so they stay doubles (Camtasia expects 1.0, not 1).</summary>
    public static JsonNode Double(double value) => JsonNode.Parse(FormatDouble(value))!;

    public static string FormatDouble(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentOutOfRangeException(nameof(value));
        string s = value.ToString("R", CultureInfo.InvariantCulture);
        return s.Contains('.') || s.Contains('E') || s.Contains('e') ? s : s + ".0";
    }

    /// <summary>Largest integer found in any object property called "id", anywhere in the tree (0 if none).</summary>
    public static long MaxId(JsonNode? root)
    {
        long max = 0;
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var (k, v) in o)
                    {
                        if (k == "id" && TryGetWhole(v, out long id)) max = Math.Max(max, id);
                        else Walk(v);
                    }
                    break;
                case JsonArray a:
                    foreach (var v in a) Walk(v);
                    break;
            }
        }
        Walk(root);
        return max;
    }

    /// <summary>All integers stored under an "id" property in the tree (for uniqueness checks).</summary>
    public static List<long> AllIds(JsonNode? root)
    {
        var ids = new List<long>();
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var (k, v) in o)
                    {
                        if (k == "id" && TryGetWhole(v, out long id)) ids.Add(id);
                        else Walk(v);
                    }
                    break;
                case JsonArray a:
                    foreach (var v in a) Walk(v);
                    break;
            }
        }
        Walk(root);
        return ids;
    }

    /// <summary>Gives every "id" inside <paramref name="node"/> a fresh value from <paramref name="allocate"/>.</summary>
    public static void ReassignIds(JsonNode? node, Func<long> allocate)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    var v = o[key];
                    if (key == "id" && TryGetWhole(v, out _)) o[key] = Int(allocate());
                    else ReassignIds(v, allocate);
                }
                break;
            case JsonArray a:
                foreach (var v in a) ReassignIds(v, allocate);
                break;
        }
    }

    /// <summary>
    /// True when two JSON texts hold the same content: same structure, same property order, same unescaped strings and
    /// the same number tokens (compared as written, so 1.0 and 1 differ). Whitespace is ignored.
    /// </summary>
    public static bool SameContent(string a, string b, out string? firstDifference)
    {
        var ra = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(a));
        var rb = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(b));
        string path = "$";
        while (true)
        {
            bool ma = ra.Read(), mb = rb.Read();
            if (ma != mb) { firstDifference = $"one document ends early near {path}"; return false; }
            if (!ma) { firstDifference = null; return true; }
            if (ra.TokenType != rb.TokenType) { firstDifference = $"token type {ra.TokenType} vs {rb.TokenType} near {path}"; return false; }
            switch (ra.TokenType)
            {
                case JsonTokenType.PropertyName:
                    path = ra.GetString() ?? "";
                    if (ra.GetString() != rb.GetString()) { firstDifference = $"property '{ra.GetString()}' vs '{rb.GetString()}'"; return false; }
                    break;
                case JsonTokenType.String:
                    if (ra.GetString() != rb.GetString()) { firstDifference = $"string at {path}"; return false; }
                    break;
                case JsonTokenType.Number:
                    if (!ra.ValueSpan.SequenceEqual(rb.ValueSpan))
                    {
                        firstDifference = $"number at {path}: {System.Text.Encoding.UTF8.GetString(ra.ValueSpan)} vs {System.Text.Encoding.UTF8.GetString(rb.ValueSpan)}";
                        return false;
                    }
                    break;
            }
        }
    }
}

/// <summary>The file is not a Camtasia project we can read.</summary>
public class ProjectFormatException(string message) : Exception(message);

/// <summary>A valid project that uses features this tool deliberately does not handle.</summary>
public class UnsupportedProjectException(string message) : Exception(message);

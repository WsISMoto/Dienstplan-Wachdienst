using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DienstplanWachdienst.Core.Daten;

/// <summary>
/// Hilfen für das JSON-Format der Plandaten. Die Daten bleiben als <see cref="JsonObject"/> erhalten, damit
/// Felder, die dieses Programm (noch) nicht kennt – z. B. aus einer neueren Version –, beim
/// Speichern nicht verloren gehen. Werte werden nachsichtig gelesen (alles als Text).
/// </summary>
public static class Json
{
    /// <summary>Umlaute bleiben lesbar.</summary>
    public static readonly JsonSerializerOptions Kompakt = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static readonly JsonSerializerOptions Eingerueckt = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        IndentSize = 1,
    };

    public static readonly JsonDocumentOptions Lesen = new() { AllowTrailingCommas = true };

    public static JsonObject? Objekt(byte[] utf8)
    {
        var text = System.Text.Encoding.UTF8.GetString(utf8).TrimStart('﻿');
        return JsonNode.Parse(text, documentOptions: Lesen) as JsonObject;
    }

    public static JsonObject? Objekt(string text) => JsonNode.Parse(text.TrimStart('﻿'), documentOptions: Lesen) as JsonObject;

    public static byte[] Bytes(JsonNode node, bool eingerueckt = false) =>
        JsonSerializer.SerializeToUtf8Bytes(node, eingerueckt ? Eingerueckt : Kompakt);

    public static T Kopie<T>(T node) where T : JsonNode => (T)node.DeepClone();

    /// <summary>Wert als Text bzw. "" für fehlend/null.</summary>
    public static string Text(this JsonObject o, string schluessel, string standard = "")
    {
        if (!o.TryGetPropertyValue(schluessel, out var n) || n is null) return standard;
        return n switch
        {
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            JsonValue v when v.TryGetValue<bool>(out var b) => b ? "True" : "False",
            JsonValue v => v.ToJsonString(),
            _ => n.ToJsonString(),
        };
    }

    /// <summary>Wahrheitswert: nicht leerer Text, Zahl ≠ 0, true.</summary>
    public static bool Wahr(this JsonObject o, string schluessel)
    {
        if (!o.TryGetPropertyValue(schluessel, out var n) || n is null) return false;
        if (n is JsonValue v)
        {
            if (v.TryGetValue<bool>(out var b)) return b;
            if (v.TryGetValue<string>(out var s)) return s.Length > 0;
            if (v.TryGetValue<double>(out var d)) return d != 0;
        }
        return n is JsonArray a ? a.Count > 0 : n is JsonObject oo && oo.Count > 0;
    }

    public static bool Hat(this JsonObject o, string schluessel) => o.ContainsKey(schluessel);

    /// <summary>Wie dict.setdefault: nur setzen, wenn der Schlüssel fehlt.</summary>
    public static void Vorgabe(this JsonObject o, string schluessel, JsonNode? wert)
    {
        if (!o.ContainsKey(schluessel)) o[schluessel] = wert;
    }

    public static JsonObject Unterobjekt(this JsonObject o, string schluessel)
    {
        if (o[schluessel] is JsonObject u) return u;
        u = new JsonObject();
        o[schluessel] = u;
        return u;
    }

    public static JsonArray Liste(this JsonObject o, string schluessel)
    {
        if (o[schluessel] is JsonArray a) return a;
        a = new JsonArray();
        o[schluessel] = a;
        return a;
    }

    public static IEnumerable<JsonObject> Objekte(this JsonArray a) => a.OfType<JsonObject>();
}

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace DienstplanWachdienst.Common.Nextcloud;

/// <summary>Zugang zur Nextcloud (Adresse, Benutzer, App-Passwort im Klartext – nur im Speicher halten).</summary>
public sealed record NextcloudZugang(string Url, string Benutzer, string Passwort)
{
    public bool Vollstaendig => !string.IsNullOrWhiteSpace(Url) && !string.IsNullOrWhiteSpace(Benutzer)
                                && !string.IsNullOrEmpty(Passwort);
}

/// <summary>Antwort eines GET: Status, Inhalt (nur bei 200) und ETag.</summary>
public sealed record DavDatei(int Status, byte[]? Inhalt, string? ETag)
{
    public bool Gefunden => Status == 200 && Inhalt is not null;
}

/// <summary>Eintrag eines Ordners (PROPFIND, Tiefe 1).</summary>
public sealed record DavEintrag(string Name, bool IstOrdner, long Groesse, DateTimeOffset? Geaendert, string? ETag);

/// <summary>
/// Schlanker WebDAV-Client für die Nextcloud (Dateien des angemeldeten Benutzers). Pfade relativ zu dessen Dateien,
/// z. B. „Dienstplan-Wachdienst/daten.json“. Statuscodes werden zurückgegeben, nicht als Ausnahme geworfen;
/// Netzwerkfehler werfen <see cref="HttpRequestException"/> bzw. <see cref="TaskCanceledException"/> (Zeitüberschreitung).
/// Alle Aufrufe verwenden ConfigureAwait(false) – blockierendes Warten aus der Oberfläche ist daher unkritisch.
/// </summary>
public sealed class WebDav : IDisposable
{
    private static readonly XNamespace D = "DAV:";
    private readonly HttpClient _http;
    private readonly string _basis;

    public WebDav(NextcloudZugang zugang, HttpMessageHandler? handler = null, TimeSpan? zeitlimit = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);
        _http.Timeout = zeitlimit ?? TimeSpan.FromSeconds(30);
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{zugang.Benutzer}:{zugang.Passwort}"));
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Dienstplan-Wachdienst/1.0");
        _basis = $"{zugang.Url.TrimEnd('/')}/remote.php/dav/files/{Uri.EscapeDataString(zugang.Benutzer)}/";
    }

    /// <summary>Teile eines Pfads („a/b/c“) ohne leere Stücke.</summary>
    public static string[] Teile(string pfad) => pfad.Split('/', StringSplitOptions.RemoveEmptyEntries);

    public string DateiUrl(string pfad) => _basis + string.Join("/", Teile(pfad).Select(Uri.EscapeDataString));

    private async Task<HttpResponseMessage> Senden(string methode, string url, HttpContent? inhalt = null,
        Action<HttpRequestMessage>? anpassen = null, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(new HttpMethod(methode), url) { Content = inhalt };
        anpassen?.Invoke(req);
        return await _http.SendAsync(req, ct).ConfigureAwait(false);
    }

    public async Task<DavDatei> LesenAsync(string pfad, string? nurWennAndersAls = null, CancellationToken ct = default)
    {
        using var r = await Senden("GET", DateiUrl(pfad), null, req =>
        {
            if (nurWennAndersAls is not null) req.Headers.TryAddWithoutValidation("If-None-Match", nurWennAndersAls);
        }, ct).ConfigureAwait(false);
        var etag = r.Headers.ETag?.ToString();
        if (r.StatusCode != HttpStatusCode.OK) return new DavDatei((int)r.StatusCode, null, etag);
        return new DavDatei(200, await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), etag);
    }

    /// <summary>
    /// Schreibt eine Datei. <paramref name="nurWennNeu"/>: nur anlegen, wenn es sie noch nicht gibt (If-None-Match: *),
    /// <paramref name="nurWennETag"/>: nur überschreiben, wenn sie seitdem niemand geändert hat (If-Match).
    /// 412 = Bedingung nicht erfüllt.
    /// </summary>
    public async Task<int> SchreibenAsync(string pfad, byte[] inhalt, string typ = "application/octet-stream",
        bool nurWennNeu = false, string? nurWennETag = null, CancellationToken ct = default)
    {
        var c = new ByteArrayContent(inhalt);
        c.Headers.ContentType = MediaTypeHeaderValue.Parse(typ);
        using var r = await Senden("PUT", DateiUrl(pfad), c, req =>
        {
            if (nurWennNeu) req.Headers.TryAddWithoutValidation("If-None-Match", "*");
            if (nurWennETag is not null) req.Headers.TryAddWithoutValidation("If-Match", nurWennETag);
        }, ct).ConfigureAwait(false);
        return (int)r.StatusCode;
    }

    public async Task<int> LoeschenAsync(string pfad, CancellationToken ct = default)
    {
        using var r = await Senden("DELETE", DateiUrl(pfad), ct: ct).ConfigureAwait(false);
        return (int)r.StatusCode;
    }

    /// <summary>Legt den Ordner samt fehlender Elternordner an (405 = gibt es schon, gilt als Erfolg).</summary>
    public async Task OrdnerAnlegenAsync(string pfad, CancellationToken ct = default)
    {
        var teile = Teile(pfad);
        for (var i = 1; i <= teile.Length; i++)
        {
            var teil = string.Join("/", teile.Take(i));
            using var r = await Senden("MKCOL", DateiUrl(teil), ct: ct).ConfigureAwait(false);
            var s = (int)r.StatusCode;
            if (s is not (200 or 201 or 301 or 405))
                throw new HttpRequestException($"Ordner {teil} anlegen: HTTP {s}", null, r.StatusCode);
        }
    }

    /// <summary>Gibt es die Datei bzw. den Ordner? (PROPFIND Tiefe 0) – null, wenn der Zugang abgelehnt wird.</summary>
    public async Task<bool?> GibtEsAsync(string pfad, CancellationToken ct = default)
    {
        using var r = await Senden("PROPFIND", DateiUrl(pfad), null, req => req.Headers.Add("Depth", "0"), ct)
            .ConfigureAwait(false);
        var s = (int)r.StatusCode;
        if (s is 401 or 403) return null;
        return s is 200 or 207;
    }

    /// <summary>Inhalt eines Ordners (ohne den Ordner selbst). Leere Liste, wenn es ihn nicht gibt.</summary>
    public async Task<List<DavEintrag>> ListeAsync(string ordner, CancellationToken ct = default)
    {
        const string body = """<?xml version="1.0"?><d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/><d:getetag/></d:prop></d:propfind>""";
        using var r = await Senden("PROPFIND", DateiUrl(ordner).TrimEnd('/') + "/",
            new StringContent(body, Encoding.UTF8, "application/xml"), req => req.Headers.Add("Depth", "1"), ct)
            .ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.NotFound) return [];
        if ((int)r.StatusCode is not (200 or 207))
            throw new HttpRequestException($"Ordner {ordner} lesen: HTTP {(int)r.StatusCode}", null, r.StatusCode);
        return ListeAuswerten(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    internal static List<DavEintrag> ListeAuswerten(string xml)
    {
        var liste = new List<DavEintrag>();
        var erstes = true;
        foreach (var resp in XDocument.Parse(xml).Descendants(D + "response"))
        {
            if (erstes) { erstes = false; continue; } // der Ordner selbst
            var href = (string?)resp.Element(D + "href") ?? "";
            var prop = resp.Descendants(D + "prop").FirstOrDefault();
            var name = Uri.UnescapeDataString(href.TrimEnd('/').Split('/').Last());
            var istOrdner = prop?.Element(D + "resourcetype")?.Element(D + "collection") is not null;
            long.TryParse((string?)prop?.Element(D + "getcontentlength"), out var groesse);
            DateTimeOffset? geaendert = DateTimeOffset.TryParse((string?)prop?.Element(D + "getlastmodified"),
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var g) ? g : null;
            liste.Add(new DavEintrag(name, istOrdner, groesse, geaendert, (string?)prop?.Element(D + "getetag")));
        }
        return liste;
    }

    public void Dispose() => _http.Dispose();
}

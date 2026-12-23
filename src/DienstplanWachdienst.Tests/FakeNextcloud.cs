using System.Net;
using System.Text;

namespace DienstplanWachdienst.Tests;

/// <summary>Nextcloud im Speicher: GET, PUT (If-None-Match/If-Match), DELETE, MKCOL, PROPFIND (Tiefe 0/1).</summary>
public sealed class FakeNextcloud : HttpMessageHandler
{
    private const string Basis = "/remote.php/dav/files/test/";
    public Dictionary<string, byte[]> Dateien { get; } = new();
    public HashSet<string> Ordner { get; } = [""];
    public List<string> Protokoll { get; } = [];
    public HttpStatusCode? Immer { get; set; }
    /// <summary>Wird vor jeder Anfrage aufgerufen.</summary>
    public Action<string, string>? VorAnfrage { get; set; }

    public static readonly DienstplanWachdienst.Common.Nextcloud.NextcloudZugang Zugang = new("https://cloud.test", "test", "pw");

    public string Text(string pfad) => Encoding.UTF8.GetString(Dateien[pfad]);
    public void Setzen(string pfad, string inhalt) => Dateien[pfad] = Encoding.UTF8.GetBytes(inhalt);

    private static string ETag(byte[] b) => "\"" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(b))[..12] + "\"";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
    {
        var pfad = Uri.UnescapeDataString(r.RequestUri!.AbsolutePath);
        if (!pfad.StartsWith(Basis)) return new HttpResponseMessage(HttpStatusCode.NotFound);
        pfad = pfad[Basis.Length..].TrimEnd('/');
        var m = r.Method.Method;
        Protokoll.Add($"{m} {pfad}");
        VorAnfrage?.Invoke(m, pfad);
        if (Immer is { } s) return new HttpResponseMessage(s);
        var eltern = pfad.Contains('/') ? pfad[..pfad.LastIndexOf('/')] : "";
        switch (m)
        {
            case "GET":
                if (!Dateien.TryGetValue(pfad, out var inhalt)) return new HttpResponseMessage(HttpStatusCode.NotFound);
                var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(inhalt) };
                ok.Headers.TryAddWithoutValidation("ETag", ETag(inhalt));
                return ok;
            case "PUT":
                if (!Ordner.Contains(eltern)) return new HttpResponseMessage(HttpStatusCode.Conflict);
                if (r.Headers.TryGetValues("If-None-Match", out var inm) && inm.Contains("*") && Dateien.ContainsKey(pfad))
                    return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
                if (r.Headers.TryGetValues("If-Match", out var im)
                    && (!Dateien.TryGetValue(pfad, out var vorher) || ETag(vorher) != im.Single()))
                    return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
                var neu = !Dateien.ContainsKey(pfad);
                Dateien[pfad] = await r.Content!.ReadAsByteArrayAsync(ct);
                return new HttpResponseMessage(neu ? HttpStatusCode.Created : HttpStatusCode.NoContent);
            case "DELETE":
                return new HttpResponseMessage(Dateien.Remove(pfad) ? HttpStatusCode.NoContent : HttpStatusCode.NotFound);
            case "MKCOL":
                if (Ordner.Contains(pfad)) return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
                if (!Ordner.Contains(eltern)) return new HttpResponseMessage(HttpStatusCode.Conflict);
                Ordner.Add(pfad);
                return new HttpResponseMessage(HttpStatusCode.Created);
            case "PROPFIND":
                var tiefe = r.Headers.TryGetValues("Depth", out var dd) ? dd.Single() : "1";
                if (!Dateien.ContainsKey(pfad) && !Ordner.Contains(pfad)) return new HttpResponseMessage(HttpStatusCode.NotFound);
                var sb = new StringBuilder("<?xml version=\"1.0\"?><d:multistatus xmlns:d=\"DAV:\">");
                void Eintrag(string p, bool ordner) => sb.Append(
                    $"<d:response><d:href>{Basis}{Uri.EscapeDataString(p).Replace("%2F", "/")}{(ordner ? "/" : "")}</d:href><d:propstat><d:prop>" +
                    (ordner ? "<d:resourcetype><d:collection/></d:resourcetype>" : "<d:resourcetype/>") + "</d:prop></d:propstat></d:response>");
                Eintrag(pfad, Ordner.Contains(pfad));
                if (tiefe == "1" && Ordner.Contains(pfad))
                {
                    var praefix = pfad.Length == 0 ? "" : pfad + "/";
                    foreach (var o in Ordner.Where(o => o.StartsWith(praefix) && o.Length > praefix.Length && !o[praefix.Length..].Contains('/')))
                        Eintrag(o, true);
                    foreach (var d in Dateien.Keys.Where(d => d.StartsWith(praefix) && !d[praefix.Length..].Contains('/')))
                        Eintrag(d, false);
                }
                return new HttpResponseMessage((HttpStatusCode)207) { Content = new StringContent(sb + "</d:multistatus>") };
        }
        return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed class LocalConnection(HttpMessageHandler? handler = null) : IDisposable
{
    private readonly HttpClient http = new(handler ?? new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 16384
    };

    private sealed record Booking(string Database, string Username, string Password, string Host, int Port);

    public async Task Handle(HttpContext ctx, Target db, Ticket ticket, string action)
    {
        var ct = ctx.RequestAborted;
        var response = ctx.Response;
        response.Headers.CacheControl = "private, no-store";
        response.Headers.Pragma = "no-cache";
        Task Error(int status, string error)
        {
            response.StatusCode = status;
            return response.WriteAsJsonAsync(new { error }, ct);
        }

        if (action == "ca")
        {
            if (db.Cluster is not ("dev" or "prod" or "demo"))
            {
                await Error(404, "Denne database bruger ikke et separat CA-certifikat.");
                return;
            }
            var demo = db.Cluster == "demo";
            string pem;
            try
            {
                var path = demo ? "/etc/ml/demo-ca.crt" : "/etc/ml/ca.crt";
                using var cert = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(path, ct));
                pem = cert.ExportCertificatePem();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                await Error(503, "CA-certifikatet er ikke tilgængeligt lige nu.");
                return;
            }
            response.ContentType = "application/x-pem-file";
            response.Headers.ContentDisposition = demo
                ? "attachment; filename=pg-demo-ca.crt"
                : "attachment; filename=mercanlink-ca.crt";
            await response.WriteAsync(pem, ct);
            return;
        }

        if (action != "lab-login" || db.Cluster != "lab" || db.Host != "pg-lab.mercantec.tech" ||
            db.Port != 20434 || !Regex.IsMatch(db.Database, @"\A[a-z][a-z0-9_]{1,62}\z"))
        {
            await Error(404, "Lab-login er ikke tilgængeligt for denne database.");
            return;
        }

        // Lab checks ownership against the caller's token, including for administrators.
        Booking? booking;
        try
        {
            var url = $"https://postgres-lab.mercantec.tech/api/bookings/{Uri.EscapeDataString(db.Database)}/connection";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket.Token);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true, NoCache = true };
            using var result = await http.SendAsync(request, ct);
            if (result.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                await Error(403, "Kun ejeren af denne Lab-database kan hente loginoplysninger.");
                return;
            }
            if (result.StatusCode == HttpStatusCode.Unauthorized)
            {
                await Error(403, "Log ind igen for at hente dit Lab-login.");
                return;
            }
            if (result.StatusCode == HttpStatusCode.Conflict)
            {
                await Error(409, "Databasen skifter ejer. Prøv igen om lidt.");
                return;
            }
            booking = result.StatusCode == HttpStatusCode.OK
                ? await result.Content.ReadFromJsonAsync<Booking>(ct) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException
            or FormatException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            booking = null;
        }

        if (booking == null || booking.Database != db.Database || booking.Username != db.Database ||
            booking.Host != db.Host || booking.Port != db.Port || string.IsNullOrWhiteSpace(booking.Password))
        {
            await Error(502, "Kunne ikke hente et gyldigt login fra Postgres Lab.");
            return;
        }
        await response.WriteAsJsonAsync(new { username = booking.Username, password = booking.Password }, ct);
    }

    public void Dispose() => http.Dispose();
}

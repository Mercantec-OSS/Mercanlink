using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

record ProjectLink(Guid Id, int Version, string Kind, string Name, string Url);
record LinkChange(Guid? Id, [property:JsonRequired] int Version, string Kind, string? Name, string Url);
sealed class LinkProblem(string message, int status = 400) : Exception(message)
{
    public int Status => status;
}

sealed partial class Grants
{
    // Store destinations only. The gateway never requests a URL, follows
    // redirects or sends a portal credential to an external project.
    private static (string Url,string Label) Destination(string kind, string input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 2048 || input.Contains('\\') ||
            input.Any(char.IsControl) || input.Any(c => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069'))
            throw new LinkProblem("Angiv en gyldig adresse på højst 2048 tegn.");
        var value = input.Trim();
        if (kind == "github")
        {
            var repo = Regex.Match(value,
                @"\A(?:(?:https?://)?(?:www\.)?github\.com/)?([a-z0-9][a-z0-9-]{0,38})/([a-z0-9._-]{1,104})/?\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
            var owner = repo.Groups[1].Value;
            var project = repo.Groups[2].Value;
            if (project.EndsWith(".git",StringComparison.OrdinalIgnoreCase)) project = project[..^4];
            if (!repo.Success || owner.EndsWith('-') || project.Length is 0 or > 100 || project is "." or "..")
                throw new LinkProblem("Angiv ejer/repo eller et direkte link til et GitHub-repo.");
            return ($"https://github.com/{owner}/{project}", $"{owner}/{project}");
        }

        if (kind is not ("frontend" or "api")) throw new LinkProblem("Ukendt linktype.");
        if (value.Any(char.IsWhiteSpace) || !Uri.TryCreate(value,UriKind.Absolute,out var uri) || uri.Scheme is not ("https" or "http")
            || uri.HostNameType is UriHostNameType.Unknown or UriHostNameType.Basic || uri.UserInfo.Length != 0
            || !value.StartsWith(uri.Scheme + "://", StringComparison.OrdinalIgnoreCase))
            throw new LinkProblem("Brug en HTTP- eller HTTPS-adresse uden indlejret login.");

        // Avoid common credential-bearing query and fragment parameters.
        var parameters = Uri.UnescapeDataString(uri.Query + uri.Fragment);
        if (Regex.IsMatch(parameters,
            @"[?#&;](?:[^?#&;=]*token|password|passwd|secret|client_secret|api[_-]?key|key|signature|sig|code|authorization|x-amz-signature)\s*=",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))
            throw new LinkProblem("Fjern adgangskoder, nøgler og tokens fra adressen.");

        Uri normalized;
        try { normalized = new UriBuilder(uri) { Host = uri.IdnHost }.Uri; }
        catch (UriFormatException) { throw new LinkProblem("Angiv en gyldig adresse."); }
        if (normalized.AbsoluteUri.Length > 2048) throw new LinkProblem("Adressen er for lang.");
        return (normalized.AbsoluteUri, normalized.Authority);
    }

    private static ProjectLink ValidateLink(LinkChange change, ProjectLink? existing)
    {
        if (change == null || change.Id == Guid.Empty || (!change.Id.HasValue && change.Version != 0))
            throw new LinkProblem("Ugyldigt projektlink.");
        if (change.Id != existing?.Id || (existing != null && existing.Version != change.Version))
            throw new LinkProblem("Linket er ændret eller tilhører et andet projekt. Hent projektet igen.",409);
        var (url,label) = Destination(change.Kind,change.Url);
        var name = change.Name?.Trim();
        if (string.IsNullOrEmpty(name)) name = label.Length > 80 ? label[..79] + "…" : label;
        if (name.Length > 80 || name.Any(char.IsControl))
            throw new LinkProblem("Brug et navn på højst 80 tegn.");
        if (existing != null && existing.Kind == change.Kind && existing.Name == name && existing.Url == url)
            return existing;
        return new ProjectLink(change.Id ?? Guid.NewGuid(), change.Version+1, change.Kind, name, url);
    }
}

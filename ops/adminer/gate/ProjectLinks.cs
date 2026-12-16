using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

record ProjectLink(Guid Id, int Version, string Kind, string Name, string Url);
record LinkChange(Guid? Id, [property:JsonRequired] int Version, string Kind, string? Name, string Url);
record LinkRemoval(Guid Id, [property:JsonRequired] int Version);
sealed class LinkProblem(string message, int status = 400) : Exception(message)
{
    public int Status => status;
}

sealed partial class Grants
{
    private const string LinkSchema = """
        CREATE TABLE IF NOT EXISTS project_links(
            id TEXT PRIMARY KEY, db_id TEXT NOT NULL, version INTEGER NOT NULL CHECK(version>0),
            kind TEXT NOT NULL CHECK(kind IN ('frontend','api','github')),
            name TEXT NOT NULL, url TEXT NOT NULL, url_key TEXT NOT NULL,
            actor TEXT NOT NULL, at_utc TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
            UNIQUE(db_id,kind,url_key)
        );
        """;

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

    private Dictionary<string,List<ProjectLink>> ReadLinks(IEnumerable<string> databaseIds)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT db_id,id,version,kind,name,url FROM project_links
            WHERE db_id IN (SELECT value FROM json_each($ids))
            ORDER BY db_id,CASE kind WHEN 'frontend' THEN 0 WHEN 'api' THEN 1 ELSE 2 END,name COLLATE NOCASE,url
            """;
        cmd.Parameters.AddWithValue("$ids",JsonSerializer.Serialize(databaseIds));
        using var r = cmd.ExecuteReader();
        var results = new Dictionary<string,List<ProjectLink>>();
        while (r.Read())
        {
            var dbId = r.GetString(0);
            if (!results.TryGetValue(dbId,out var links)) results[dbId] = links = [];
            links.Add(new(Guid.Parse(r.GetString(1)),r.GetInt32(2),r.GetString(3),r.GetString(4),r.GetString(5)));
        }
        return results;
    }

    public List<ProjectLink> Links(string databaseId) => ReadLinks([databaseId]).GetValueOrDefault(databaseId) ?? [];

    public Target[] WithLinks(IEnumerable<Target> authorized)
    {
        var list = authorized.ToArray();
        if (list.Length == 0) return list;
        var links = ReadLinks(list.Select(t => t.Id));
        return list.Select(t => t with { Links = links.GetValueOrDefault(t.Id) ?? [] }).ToArray();
    }

    private static void CheckLinkVersion(SqliteCommand cmd, int version)
    {
        cmd.CommandText = "SELECT version FROM project_links WHERE id=$id AND db_id=$db";
        if (cmd.ExecuteScalar() is not long stored)
            throw new LinkProblem("Linket findes ikke længere på denne database.",404);
        if (stored != version)
            throw new LinkProblem("Linket er ændret af en anden. Hent linkene igen.",409);
    }

    public ProjectLink SaveLink(string databaseId, LinkChange change, Guid actor)
    {
        if (change.Id == Guid.Empty || actor == Guid.Empty || (change.Id == null && change.Version != 0))
            throw new LinkProblem("Ugyldigt projektlink.");
        var (url,label) = Destination(change.Kind,change.Url);
        var name = change.Name?.Trim();
        if (string.IsNullOrEmpty(name)) name = label.Length > 80 ? label[..79] + "…" : label;
        if (name.Length > 80 || name.Any(char.IsControl))
            throw new LinkProblem("Brug et navn på højst 80 tegn.");
        var link = new ProjectLink(change.Id ?? Guid.NewGuid(), change.Version+1, change.Kind, name, url);
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$db",databaseId);
        cmd.Parameters.AddWithValue("$id",link.Id.ToString());
        if (change.Id.HasValue) CheckLinkVersion(cmd,change.Version);
        cmd.Parameters.AddWithValue("$kind",link.Kind);
        cmd.Parameters.AddWithValue("$key",link.Kind == "github" ? url.ToLowerInvariant() : url);
        cmd.Parameters.AddWithValue("$name",link.Name);
        cmd.Parameters.AddWithValue("$url",url);
        cmd.Parameters.AddWithValue("$actor",actor.ToString());
        cmd.CommandText = change.Id.HasValue
            ? """
              UPDATE project_links SET name=$name,kind=$kind,url=$url,url_key=$key,actor=$actor,
                  version=version+1,at_utc=CURRENT_TIMESTAMP WHERE id=$id AND db_id=$db
              """
            : """
              INSERT INTO project_links(id,db_id,version,kind,name,url,url_key,actor)
                  VALUES($id,$db,1,$kind,$name,$url,$key,$actor)
              """;
        try { cmd.ExecuteNonQuery(); }
        catch (SqliteException e) when (e.SqliteExtendedErrorCode == 2067)
        {
            throw new LinkProblem("Den adresse er allerede tilknyttet med samme type.");
        }
        tx.Commit();
        return link;
    }

    public void RemoveLink(string databaseId, Guid id, int version, Guid actor)
    {
        if (actor == Guid.Empty || id == Guid.Empty) throw new LinkProblem("Ugyldigt projektlink.");
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$db",databaseId);
        cmd.Parameters.AddWithValue("$id",id.ToString());
        CheckLinkVersion(cmd,version);
        cmd.CommandText = "DELETE FROM project_links WHERE id=$id AND db_id=$db";
        cmd.ExecuteNonQuery();
        tx.Commit();
    }
}

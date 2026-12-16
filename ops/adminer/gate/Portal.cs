using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Npgsql;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Gate.Tests")]

record Target(string Id, string Name, string Host, int Port, string Database,
    [property:JsonIgnore] string Cluster, bool CanEdit = false)
{
    public bool SupportsEdit => Cluster is "dev" or "prod" or "demo" or "lab";
    public bool CanDdl => CanEdit && Cluster == "dev";
    public string Access => CanDdl ? "Fuld adgang" : CanEdit ? "Redigering" : "Kun læsning";

    [JsonIgnore]
    public string Credential => (Cluster, CanEdit) switch
    {
        ("dev", false) => "dev_read",
        ("prod" or "demo" or "lab", true) => Cluster + "_edit",
        _ => Cluster
    };

    public Target? Authorize(bool admin, string? level)
    {
        if (!admin && level is not ("read" or "edit")) return null;
        return this with { CanEdit = SupportsEdit && (level == "edit" || (admin && Cluster == "dev")) };
    }
}
record DirectoryUser(Guid Id, string DisplayName, string? Email, [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsDisabled);
record Actor(Guid Sub, string Name, string[] Role);
record Ticket(Guid Sub, string Token, bool Admin);
record Change(string DatabaseId, Guid UserId, [property:JsonRequired] bool Grant, string? AccessLevel = null)
{
    public bool ValidFor(Target? target, Guid actor) =>
        target != null && target.Id == DatabaseId && UserId != Guid.Empty &&
        (UserId != actor || target.Cluster != "dev" && (!Grant || AccessLevel == "edit")) &&
        (Grant ? AccessLevel == "read" || (AccessLevel == "edit" && target.SupportsEdit) : AccessLevel is null);
}

sealed class DirectoryClient(string issuer) : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(12) };

    private async Task<T> Get<T>(string path, Ticket ticket, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, issuer + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket.Token);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new HttpRequestException();
    }

    public Task<Actor> Who(Ticket ticket, CancellationToken ct) => Get<Actor>("/userinfo",ticket,ct);
    public async Task<DirectoryUser[]> Users(Ticket ticket, CancellationToken ct) =>
        (await Get<DirectoryUser[]>("/api/admin/users-directory", ticket, ct))
            .Where(x => !x.IsDisabled).ToArray();
    public void Dispose() => http.Dispose();
}

sealed class Catalog(string publicHost, ILogger logger)
{
    // Only the active lab inventory view is readable by this role.
    private readonly NpgsqlDataSource data = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder
    {
        Host = "pg-lab.mercantec.tech", Port = 25432, Database = "postgres",
        Username = "ml_web_catalog", Password = File.ReadAllText("/run/ml/catalog.password").Trim(),
        SslMode = SslMode.VerifyFull, Timeout = 4, CommandTimeout = 5, MaxPoolSize = 8
    }.ConnectionString);

    public async Task<List<Target>> Get(CancellationToken ct)
    {
        List<Target> targets = [
            new("dev","Mercanlink DEV",publicHost,20543,"appdb","dev"),
            new("prod","Mercanlink PROD",publicHost,20544,"appdb","prod"),
            new("demo","PostgreSQL Demo","pg-demo.mercantec.tech",20432,"pg_demo","demo")
        ];
        try
        {
            await using var q = data.CreateCommand("SELECT db_oid, db_name, label FROM ml_portal.inventory ORDER BY db_name");
            await using var reader = await q.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(1);
                if (!Regex.IsMatch(name, @"\A[a-z][a-z0-9_]{1,62}\z")) continue;
                var label = reader.IsDBNull(2) ? name : reader.GetString(2);
                targets.Add(new($"lab-{reader.GetInt64(0)}", $"Postgres Lab · {label}",
                    "pg-lab.mercantec.tech",20434,name,"lab"));
            }
        }
        catch (NpgsqlException error)
        {
            logger.LogError("Lab-katalog utilgængeligt ({ErrorType}).", error.GetType().Name);
            targets.RemoveAll(t=>t.Cluster=="lab");
        }
        return targets;
    }
}

// One durable event per change. No access tokens or account details on disk.
sealed partial class Grants
{
    private readonly string connection;
    public Grants(string path)
    {
        connection = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString();
        using var db = Open();
        using var migration = db.BeginTransaction();
        using var q = db.CreateCommand();
        q.Transaction = migration;
        q.CommandText = """
            CREATE TABLE IF NOT EXISTS changes(
                seq INTEGER PRIMARY KEY, actor TEXT NOT NULL, user_id TEXT NOT NULL,
                db_id TEXT NOT NULL, granted INTEGER NOT NULL, at_utc TEXT DEFAULT CURRENT_TIMESTAMP
            );
            CREATE INDEX IF NOT EXISTS access_idx ON changes(user_id,db_id,seq);
            """;
        q.ExecuteNonQuery();
        // Only the old DEV invitations carried write privileges. Never run this
        // backfill on restart, or a new DEV reader would be promoted.
        q.CommandText = "SELECT count(*) FROM pragma_table_info('changes') WHERE name='access_level'";
        if ((long)q.ExecuteScalar()! == 0)
        {
            q.CommandText = """
                ALTER TABLE changes ADD COLUMN access_level TEXT NOT NULL DEFAULT 'read'
                    CHECK (access_level IN ('read','edit'));
                UPDATE changes SET access_level='edit' WHERE db_id='dev' AND granted=1;
                DROP VIEW IF EXISTS active;
                CREATE VIEW active AS
                    SELECT user_id,db_id,access_level,actor FROM changes WHERE granted=1
                    AND seq IN (SELECT MAX(seq) FROM changes GROUP BY user_id,db_id);
                """;
            q.ExecuteNonQuery();
        }
        q.CommandText = TeamSchema;
        q.ExecuteNonQuery();
        q.CommandText = ProjectSchema;
        q.ExecuteNonQuery();
        q.CommandText = MembershipSchema;
        q.ExecuteNonQuery();
        q.CommandText = JoinSchema;
        q.ExecuteNonQuery();
        MigrateProjectLinks(db,migration);
        q.CommandText = PersonalSchema;
        q.ExecuteNonQuery();
        migration.Commit();
    }
    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }
    public void Update(Change change, Guid actor)
    {
        using var db = Open();
        using var q = db.CreateCommand();
        q.CommandText = "INSERT INTO changes(actor,user_id,db_id,granted,access_level) VALUES($a,$u,$d,$g,$l)";
        q.Parameters.AddWithValue("$a",actor.ToString());
        q.Parameters.AddWithValue("$u",change.UserId.ToString());
        q.Parameters.AddWithValue("$d",change.DatabaseId);
        q.Parameters.AddWithValue("$g",change.Grant);
        q.Parameters.AddWithValue("$l",change.Grant ? change.AccessLevel ?? throw new ArgumentException() : "read");
        q.ExecuteNonQuery();
    }
    public Dictionary<(Guid User,string Id),string> List(Guid? user = null, bool admin = false)
    {
        using var db = Open();
        using var q = db.CreateCommand();
        q.CommandText = "SELECT user_id,db_id,access_level FROM active";
        if (user.HasValue) {
            q.CommandText += " WHERE user_id=$u";
            // A self-assigned admin override must not outlive the Auth role.
            if (!admin) q.CommandText += " AND actor<>user_id";
            q.Parameters.AddWithValue("$u",user.Value.ToString());
        }
        using var rows = q.ExecuteReader();
        var result = new Dictionary<(Guid,string),string>();
        while (rows.Read()) result.Add((Guid.Parse(rows.GetString(0)),rows.GetString(1)),rows.GetString(2));
        return result;
    }
}

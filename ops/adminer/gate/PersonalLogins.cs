using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;

// A null nonce means "must disable". Keep the row until PostgreSQL confirms
// revocation, including if the gateway stops between the two database commits.
sealed record PersonalLease(string Login, Guid Subject, string TargetId, string Database,
    string Cluster, bool Edit, bool Admin, DateTimeOffset ExpiresAt, byte[]? Nonce);

sealed partial class Grants
{
    private const string PersonalSchema = """
        CREATE TABLE IF NOT EXISTS personal_logins(
            login TEXT PRIMARY KEY, user_id TEXT NOT NULL, db_id TEXT NOT NULL,
            db_name TEXT NOT NULL, cluster TEXT NOT NULL, can_edit INTEGER NOT NULL,
            was_admin INTEGER NOT NULL, expires_at INTEGER NOT NULL, nonce BLOB
        );
        CREATE INDEX IF NOT EXISTS personal_by_user ON personal_logins(user_id,db_id);
        """;

    public List<PersonalLease> Personal(Guid? subject = null, string[]? batch = null)
    {
        using var db = Open();
        using var q = db.CreateCommand();
        q.CommandText = """
            SELECT login,user_id,db_id,db_name,cluster,can_edit,was_admin,expires_at,nonce
            FROM personal_logins
            """;
        if (subject.HasValue)
        {
            q.CommandText += " WHERE user_id=$user";
            q.Parameters.AddWithValue("$user",subject.Value.ToString());
        }
        else if (batch != null)
        {
            q.CommandText += " WHERE login IN (SELECT value FROM json_each($logins))";
            q.Parameters.AddWithValue("$logins",JsonSerializer.Serialize(batch));
        }
        using var rows = q.ExecuteReader();
        var result = new List<PersonalLease>();
        while (rows.Read())
            result.Add(new(rows.GetString(0),Guid.Parse(rows.GetString(1)),rows.GetString(2),
                rows.GetString(3),rows.GetString(4),rows.GetBoolean(5),rows.GetBoolean(6),
                DateTimeOffset.FromUnixTimeSeconds(rows.GetInt64(7)),rows.IsDBNull(8) ? null : (byte[])rows[8]));
        return result;
    }

    public void SavePersonal(PersonalLease lease)
    {
        using var db = Open();
        using var q = db.CreateCommand();
        q.CommandText = """
            INSERT INTO personal_logins(login,user_id,db_id,db_name,cluster,can_edit,was_admin,expires_at,nonce)
            VALUES($login,$user,$target,$name,$cluster,$edit,$admin,$expires,$nonce)
            ON CONFLICT(login) DO UPDATE SET was_admin=excluded.was_admin,
                expires_at=excluded.expires_at,nonce=excluded.nonce
            """;
        q.Parameters.AddWithValue("$login",lease.Login);
        q.Parameters.AddWithValue("$user",lease.Subject.ToString());
        q.Parameters.AddWithValue("$target",lease.TargetId);
        q.Parameters.AddWithValue("$name",lease.Database);
        q.Parameters.AddWithValue("$cluster",lease.Cluster);
        q.Parameters.AddWithValue("$edit",lease.Edit);
        q.Parameters.AddWithValue("$admin",lease.Admin);
        q.Parameters.AddWithValue("$expires",lease.ExpiresAt.ToUnixTimeSeconds());
        q.Parameters.AddWithValue("$nonce",(object?)lease.Nonce ?? DBNull.Value);
        q.ExecuteNonQuery();
    }

    public void ForgetPersonal(string login)
    {
        using var db = Open();
        using var q = db.CreateCommand();
        q.CommandText = "DELETE FROM personal_logins WHERE login=$login AND nonce IS NULL";
        q.Parameters.AddWithValue("$login",login);
        q.ExecuteNonQuery();
    }
}

interface IPersonalIssuer
{
    Task Issue(PersonalLease lease, string verifier, DateTimeOffset until, CancellationToken ct);
    Task Renew(PersonalLease lease, DateTimeOffset until, CancellationToken ct);
    Task Disable(PersonalLease lease, CancellationToken ct);
}

sealed class PostgresIssuer : IPersonalIssuer
{
    const string DisableSql = "SELECT studio.disable($1)";
    public Task Issue(PersonalLease lease, string verifier, DateTimeOffset until, CancellationToken ct) =>
        Execute(lease.Cluster, "SELECT studio.issue($1,$2,$3,$4,$5,$6)",ct,
            lease.Login,lease.Database,lease.TargetId,lease.Edit,verifier,until);
    public Task Renew(PersonalLease lease, DateTimeOffset until, CancellationToken ct) =>
        Execute(lease.Cluster, "SELECT studio.renew($1,$2)",ct,lease.Login,until);
    public Task Disable(PersonalLease lease, CancellationToken ct) =>
        Execute(lease.Cluster,DisableSql,ct,lease.Login);

    static async Task Execute(string cluster, string sql, CancellationToken ct, params object[] args)
    {
        var (host, port, cert) = cluster switch
        {
            "dev" => ("ml-dev", 5432, "/etc/ml/ca.crt"),
            "prod" => ("ml-prod", 5432, "/etc/ml/ca.crt"),
            "demo" => ("pg-demo.mercantec.tech", 15432, "/etc/ml/demo-ca.crt"),
            "lab" => ("pg-lab.mercantec.tech", 25432, (string?)null),
            _ => throw new InvalidOperationException("Ukendt database.")
        };
        var config = new NpgsqlConnectionStringBuilder
        {
            Host = host, Port = port, Database = "postgres", Username = "ml_studio_issuer",
            Password = (await File.ReadAllTextAsync($"/run/ml/credentials/{cluster}_issuer.password",ct)).Trim(),
            SslMode = SslMode.VerifyFull, RootCertificate = cert, Pooling = false,
            Timeout = 4, CommandTimeout = 5, ApplicationName = "Mercantec Data Studio issuer"
        };
        await using var connection = new NpgsqlConnection(config.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql,connection);
        foreach (var value in args) command.Parameters.AddWithValue(value);
        await command.ExecuteNonQueryAsync(ct);
        if (sql == DisableSql)
        {
            // NOLOGIN has now committed. Keep a pending revocation if any
            // backend survived the termination timeout or connected concurrently.
            command.CommandText = "SELECT EXISTS(SELECT FROM pg_stat_activity WHERE usename=$1)";
            if (await command.ExecuteScalarAsync(ct) is true)
                throw new InvalidOperationException("Forbindelsen afventer lukning.");
        }
    }
}

// A single Data Studio replica owns the SQLite file. The same lock protects
// issuance, permission changes and the short PostgreSQL lease renewals.
sealed class PersonalLogins(Grants grants, Func<CancellationToken,Task<List<Target>>> catalog, ILogger logger,
    IPersonalIssuer? backend = null, TimeProvider? clock = null, Func<byte[]>? readKey = null) : IDisposable
{
    readonly IPersonalIssuer issuer = backend ?? new PostgresIssuer();
    readonly SemaphoreSlim gate = new(1,1);
    readonly TimeProvider time = clock ?? TimeProvider.System;
    const int BatchSize = 4;
    static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);
    static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    public void Dispose() => gate.Dispose();

    static string Login(Guid subject, Target target)
    {
        var input = Encoding.UTF8.GetBytes($"{subject:N}|{target.Cluster}|{target.Id}|{target.Database}|{target.CanEdit}");
        return "ds_" + Convert.ToHexStringLower(SHA256.HashData(input).AsSpan(0,16));
    }

    string Password(PersonalLease lease)
    {
        var key = readKey?.Invoke() ?? Convert.FromBase64String(File.ReadAllText("/run/ml/credentials/personal.key"));
        try
        {
            if (key.Length < 32 || lease.Nonce is not {Length:32}) throw new CryptographicException();
            var input = Encoding.UTF8.GetBytes($"studio-v1|{lease.Subject:N}|{lease.TargetId}|{lease.Login}|{Convert.ToHexString(lease.Nonce)}");
            var digest = HMACSHA256.HashData(key,input);
            return Convert.ToBase64String(digest).TrimEnd('=').Replace('+','-').Replace('/','_');
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    // PostgreSQL SCRAM-SHA-256. A fresh salt is independent of the lease nonce.
    static string Verifier(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var salted = Rfc2898DeriveBytes.Pbkdf2(password,salt,4096,HashAlgorithmName.SHA256,32);
        var client = HMACSHA256.HashData(salted,"Client Key"u8);
        try
        {
            var stored = SHA256.HashData(client);
            var server = HMACSHA256.HashData(salted,"Server Key"u8);
            return $"SCRAM-SHA-256$4096:{Convert.ToBase64String(salt)}${Convert.ToBase64String(stored)}:{Convert.ToBase64String(server)}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(client);
            CryptographicOperations.ZeroMemory(salted);
        }
    }

    DateTimeOffset Until(PersonalLease lease)
    {
        var limit = time.GetUtcNow() + Window;
        return lease.ExpiresAt < limit ? lease.ExpiresAt : limit;
    }

    void Warning(Exception error) =>
        logger.LogWarning("Personligt PostgreSQL-login kunne ikke opdateres ({Failure}).",error.GetType().Name);

    async Task Disable(PersonalLease lease, CancellationToken ct)
    {
        if (lease.Nonce != null) grants.SavePersonal(lease with { Nonce = null });
        await issuer.Disable(lease,ct);
        grants.ForgetPersonal(lease.Login);
    }

    public async Task Handle(HttpContext ctx, Target target, Guid sub, bool admin)
    {
        var response = ctx.Response;
        var ct = ctx.RequestAborted;
        response.Headers.CacheControl = "private, no-store";
        response.Headers.Pragma = "no-cache";
        async Task Error(int status, string error)
        {
            response.StatusCode = status;
            await response.WriteAsJsonAsync(new {error},ct);
        }
        if (sub == Guid.Empty || !HttpMethods.IsPost(ctx.Request.Method) || !ctx.Request.HasJsonContentType())
        {
            await Error(400,"Ugyldig anmodning om login.");
            return;
        }
        try
        {
            await gate.WaitAsync(ct);
            PersonalLease lease;
            string password;
            try
            {
                var current = (await catalog(ct)).SingleOrDefault(t => t.Id == target.Id &&
                    t.Cluster == target.Cluster && t.Database == target.Database);
                var level = grants.Effective(sub,admin).GetValueOrDefault(target.Id);
                var db = current?.Authorize(admin,level);
                if (db == null)
                {
                    await Error(403,"Du har ikke adgang til databasen.");
                    return;
                }
                var login = Login(sub,db);
                var previous = grants.Personal(sub).SingleOrDefault(p => p.Login == login);
                if (previous != null && (previous.Nonce == null || previous.ExpiresAt <= time.GetUtcNow() ||
                    previous.Admin && !admin))
                {
                    await Disable(previous,ct);
                    previous = null;
                }
                // Repeated retrieval never extends the original 24 hours.
                lease = previous is not null ? previous with {Admin = admin} :
                    new(login,sub,db.Id,db.Database,db.Cluster,db.CanEdit,admin,
                        DateTimeOffset.FromUnixTimeSeconds(time.GetUtcNow().ToUnixTimeSeconds()).AddHours(24),
                        RandomNumberGenerator.GetBytes(32));
                password = Password(lease);
                var verifier = Verifier(password);
                if (previous == null) grants.SavePersonal(lease with {Nonce = null});
                try
                {
                    await issuer.Issue(lease,verifier,Until(lease),ct);
                }
                catch (PostgresException e) when (e.SqlState == "28000")
                {
                    await Disable(lease,ct);
                    await Error(403,"Login til denne database er ikke længere tilgængeligt.");
                    return;
                }
                grants.SavePersonal(lease);
            }
            finally { gate.Release(); }
            await response.WriteAsJsonAsync(new { username=lease.Login,password,lease.ExpiresAt,canEdit=lease.Edit },ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && !response.HasStarted)
        {
            Warning(ex);
            await Error(503,"Dit PostgreSQL-login er midlertidigt utilgængeligt. Prøv igen.");
        }
    }

    // Queue every invalid credential in SQLite before contacting any cluster.
    // If a server is offline the next sweep retries, never reviving the nonce.
    async Task Reconcile(List<PersonalLease> leases, bool renew, CancellationToken ct, bool lostAdmin = false)
    {
        var work = new List<PersonalLease>();
        foreach (var group in leases.GroupBy(p => (p.Subject,p.Admin)))
        {
            var levels = grants.Effective(group.Key.Subject,group.Key.Admin);
            foreach (var lease in group)
            {
                var target = new Target(lease.TargetId,lease.TargetId,"",0,lease.Database,lease.Cluster);
                var db = target.Authorize(lease.Admin,levels.GetValueOrDefault(lease.TargetId));
                if (lease.Nonce == null)
                {
                    if (renew) work.Add(lease);
                }
                else if (lostAdmin || lease.ExpiresAt <= time.GetUtcNow() || db == null || lease.Edit && !db.CanEdit)
                {
                    var revoked = lease with {Nonce = null};
                    grants.SavePersonal(revoked);
                    work.Add(revoked);
                }
                else if (renew) work.Add(lease);
            }
        }
        await Parallel.ForEachAsync(work,new ParallelOptions { MaxDegreeOfParallelism=BatchSize, CancellationToken=ct },
            async (lease,token) =>
            {
                try
                {
                    if (lease.Nonce == null || lease.ExpiresAt <= time.GetUtcNow())
                        await Disable(lease,token);
                    else
                    {
                        try { await issuer.Renew(lease,Until(lease),token); }
                        catch (PostgresException e) when (e.SqlState == "28000") { await Disable(lease,token); }
                    }
                }
                catch (Exception ex) { Warning(ex); }
            });
    }

    async Task Invalidate(Guid? formerAdmin = null)
    {
        try
        {
            // Permission changes are already committed. Keep them independent
            // of the request's lifetime and bound the wait for offline clusters.
            var rows = grants.Personal(formerAdmin);
            if (formerAdmin != null) rows.RemoveAll(p => !p.Admin || p.Nonce == null);
            if (rows.Count == 0) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await Reconcile(rows,false,timeout.Token,formerAdmin != null);
        }
        catch (Exception ex) { Warning(ex); }
    }

    public async Task Observe(Guid sub, bool admin, CancellationToken ct)
    {
        if (admin) return;
        await gate.WaitAsync(ct);
        try { await Invalidate(sub); }
        finally { gate.Release(); }
    }

    public async Task Mutate(Action mutation, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            mutation();
            await Invalidate();
        }
        finally { gate.Release(); }
    }

    internal async Task Refresh(CancellationToken ct)
    {
        // Keep only identifiers across awaits. Do not block a revocation on
        // every cluster timeout, or renew from a stale snapshot after yielding.
        var logins = grants.Personal().Select(p => p.Login);
        foreach (var batch in logins.Chunk(BatchSize))
        {
            await gate.WaitAsync(ct);
            try { await Reconcile(grants.Personal(batch:batch),true,ct); }
            finally { gate.Release(); }
        }
    }

    public async Task Run(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval,time);
        try
        {
            do
            {
                try { await Refresh(ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested) { Warning(ex); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}

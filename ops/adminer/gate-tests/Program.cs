// dotnet run --project ops/adminer/gate-tests
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;

int passed = 0;
void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? assertion = null)
{
    if (!ok) throw new InvalidOperationException($"Failed: {assertion}");
    passed++;
}

var admin = Guid.NewGuid();
var alice = Guid.NewGuid();
var bob = Guid.NewGuid();
var folder = Directory.CreateTempSubdirectory("gate-tests-");
try
{
    var file = Path.Combine(folder.FullName, "access.db");
    // The old two-column view must be upgraded without reviving revoked access.
    using (var old = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file }.ToString()))
    {
        old.Open();
        using var seed = old.CreateCommand();
        seed.CommandText = """
            CREATE TABLE changes(seq INTEGER PRIMARY KEY, actor TEXT NOT NULL, user_id TEXT NOT NULL,
                db_id TEXT NOT NULL, granted INTEGER NOT NULL, at_utc TEXT DEFAULT CURRENT_TIMESTAMP);
            CREATE VIEW active AS SELECT user_id,db_id FROM changes WHERE granted = 1
                AND seq IN (SELECT MAX(seq) FROM changes GROUP BY user_id,db_id);
            INSERT INTO changes(actor,user_id,db_id,granted) VALUES
                ($admin,$alice,'dev',1), ($admin,$alice,'prod',1), ($admin,$bob,'dev',1),
                ($admin,$bob,'dev',0), ($admin,$bob,'lab-1',1);
            """;
        seed.Parameters.AddWithValue("$admin", admin.ToString());
        seed.Parameters.AddWithValue("$alice", alice.ToString());
        seed.Parameters.AddWithValue("$bob", bob.ToString());
        seed.ExecuteNonQuery();
    }

    var grants = new Grants(file);
    var legacy = grants.List();
    Check(legacy.Count == 3 && !legacy.ContainsKey((bob,"dev")));
    Check(legacy[(alice,"dev")] == "edit" && legacy[(alice,"prod")] == "read");
    Check(legacy[(bob,"lab-1")] == "read");
    Check(grants.Teams().Count == 0 && grants.Effective(alice)["dev"] == "edit");
    Check(!grants.Effective(bob).ContainsKey("dev"));
    Check(grants.Projects(admin, true, []).Count == 0);
    grants.Update(new("dev", bob, true, "read"), admin);
    grants.Update(new("lab-2", bob, true, "edit"), admin);
    grants.Update(new("dev", alice, true, "read"), admin);
    grants.Update(new("prod", alice, true, "edit"), admin);
    grants = new Grants(file);
    var mine = grants.List(bob);
    Check(mine.Count == 3 && mine[(bob,"dev")] == "read");
    Check(mine[(bob,"lab-1")] == "read" && mine[(bob,"lab-2")] == "edit");
    Check(grants.List(alice)[(alice,"dev")] == "read" && grants.List(alice)[(alice,"prod")] == "edit");
    grants.Update(new("dev", bob, false), admin);
    Check(!new Grants(file).List(bob).ContainsKey((bob,"dev")));
    Check(grants.List(alice)[(alice,"dev")] == "read");

    // A personal admin override expires with the Auth role. Independent invitations remain.
    var clean = new Grants(Path.Combine(folder.FullName, "new.db"));
    Check(clean.List().Count == 0);
    clean.Update(new("prod", admin, true, "edit"), admin);
    clean.Update(new("demo", admin, true, "read"), alice);
    Check(clean.List(admin, true)[(admin,"prod")] == "edit");
    var former = clean.List(admin, false);
    Check(!former.ContainsKey((admin,"prod")) && former[(admin,"demo")] == "read");
    Check(clean.Effective(admin, true)["prod"] == "edit");
    Check(!clean.Effective(admin).ContainsKey("prod") && clean.Effective(admin)["demo"] == "read");
    clean.Update(new("prod", admin, false), admin);
    Check(!clean.List(admin, true).ContainsKey((admin,"prod")));

    passed += TeamChecks.Run(Path.Combine(folder.FullName, "teams.db"));
    passed += JoinChecks.Run(Path.Combine(folder.FullName, "joins.db"));
    passed += MembershipChecks.Run(Path.Combine(folder.FullName, "people.db"));
    passed += LinkChecks.Run(Path.Combine(folder.FullName, "links.db"));
    passed += ProjectChecks.Run(folder.FullName);
    passed += await PersonalChecks.Run(Path.Combine(folder.FullName, "personal.db"));
}
finally
{
    SqliteConnection.ClearAllPools();
    folder.Delete(recursive: true);
}

void DeniedSql(Target db, string sql)
{
    try { _ = Database.Statements(sql, db.CanEdit, db.CanDdl).ToArray(); }
    catch (Database.Problem ex) when (ex.Status == 403) { passed++; return; }
    throw new InvalidOperationException($"Expected SQL denial for {db.Id} / {db.Access}: {sql}");
}

foreach (var (cluster, readLogin, editLogin) in new[]
{
    ("dev", "dev_read", "dev"), ("prod", "prod", "prod_edit"),
    ("lab", "lab", "lab_edit"), ("demo", "demo", "demo_edit")
})
{
    var id = cluster == "lab" ? "lab-1" : cluster;
    var db = new Target(id, id, "test.invalid", 5432, "appdb", cluster);
    Check(new Change(id, alice, true, "read").ValidFor(db, admin));
    Check(new Change(id, alice, true, "edit").ValidFor(db, admin));
    Check(!new Change(id, alice, true).ValidFor(db, admin));
    Check(!new Change(id, alice, true, "owner").ValidFor(db, admin));
    Check(!new Change(id, alice, false, "edit").ValidFor(db, admin));
    Check(!new Change(id, alice, true, "edit").ValidFor(db with { Id = "other" }, admin));
    Check(new Change(id, admin, true, "edit").ValidFor(db, admin) == (cluster != "dev"));
    Check(db.Authorize(false, null) == null && db.Authorize(false, "owner") == null);
    Check(db.Authorize(true, null)!.CanEdit == (cluster == "dev"));
    var read = db.Authorize(false, "read")!;
    var edit = db.Authorize(false, "edit")!;
    Check(!read.CanEdit && !read.CanDdl && read.Credential == readLogin);
    Check(edit.CanEdit && edit.CanDdl == (cluster == "dev") && edit.Credential == editLogin);
    Check(!JsonSerializer.SerializeToElement(edit).TryGetProperty("Credential", out _));
    Check(Database.Statements("SELECT 'A;B'; SELECT 2", read.CanEdit, read.CanDdl).Count() == 2);
    const string dml = "INSERT INTO t VALUES (1); UPDATE t SET i=2; DELETE FROM t";
    Check(Database.Statements(dml, edit.CanEdit, edit.CanDdl).Count() == 3);
    foreach (var statement in dml.Split(';')) DeniedSql(read, statement);
    foreach (var ddl in new[] { "CREATE TABLE t(i int)", "ALTER TABLE t ADD j int", "TRUNCATE t", "DROP TABLE t" })
    {
        DeniedSql(read, ddl);
        if (cluster == "dev") Check(Database.Statements(ddl, edit.CanEdit, edit.CanDdl).Single() == ddl);
        else DeniedSql(edit, ddl);
    }

    // Readers are rejected before PostgreSQL or the multipart parser is needed.
    foreach (var action in new[] { "insert", "update", "delete", "import" })
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "POST";
        ctx.Request.ContentType = action == "import" ? "multipart/form-data" : "application/json";
        ctx.Request.Body = new MemoryStream("{}"u8.ToArray());
        if (action == "import") await Transfer.Handle(ctx, read, action);
        else await Database.Handle(ctx, read, action);
        Check(ctx.Response.StatusCode == 403);
    }
}

Console.WriteLine($"{passed} invitation checks passed.");

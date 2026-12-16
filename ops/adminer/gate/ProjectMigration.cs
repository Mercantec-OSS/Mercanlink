using Microsoft.Data.Sqlite;
using System.Text.Json;

sealed partial class Grants
{
    // Run inside the same transaction as the schema upgrade. The archived table
    // retains the original authors, times and any duplicate links across stages.
    private static void MigrateProjectLinks(SqliteConnection db, SqliteTransaction tx)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='project_links'";
        if (q.ExecuteScalar() == null) return;

        q.CommandText = "SELECT DISTINCT db_id FROM project_links ORDER BY db_id";
        var ids = new List<string>();
        using (var rows=q.ExecuteReader())
            while (rows.Read()) ids.Add(rows.GetString(0));

        // DEV and PROD belong to Mercanlink. Other servers and Lab bookings
        // are independent, even when two of their URLs happen to match.
        foreach (var group in ids.GroupBy(id=>id is "dev" or "prod" ? "dev" : id))
        {
            var ml = group.Key == "dev";
            var name = ml ? "Mercanlink" : group.Key == "demo" ? "PostgreSQL Demo" : "Postgres Lab · " + group.Key;
            var databases = ml ? new[] { "dev", "prod" } : group.ToArray();
            q.Parameters.Clear();
            q.Parameters.AddWithValue("$id",Guid.NewGuid().ToString());
            q.Parameters.AddWithValue("$name",name);
            q.Parameters.AddWithValue("$key",name.Normalize().ToUpperInvariant());
            q.Parameters.AddWithValue("$ids",JsonSerializer.Serialize(databases));
            q.CommandText = """
                INSERT INTO projects(id,name,name_key,version,description) VALUES($id,$name,$key,1,'');
                INSERT INTO project_databases(project_id,db_id) SELECT $id,value FROM json_each($ids);
                INSERT INTO project_urls(id,project_id,version,kind,name,url,url_key)
                    SELECT id,$id,version,kind,name,url,url_key FROM project_links
                    WHERE db_id IN (SELECT value FROM json_each($ids)) ORDER BY db_id,id
                    ON CONFLICT(project_id,kind,url_key) DO NOTHING;
                """;
            q.ExecuteNonQuery();
            if (!ml) continue;

            // Move the existing Mercanlink team's exact grants. Never give other
            // teams or new members access based on a shared URL or database name.
            q.CommandText = """
                SELECT t.id FROM teams t JOIN team_databases d ON d.team_id=t.id
                  WHERE t.name_key=$key AND d.db_id IN ('dev','prod') LIMIT 1
                """;
            if (q.ExecuteScalar() is not string team) continue;
            q.Parameters.AddWithValue("$team",team);
            q.CommandText = """
                INSERT INTO project_teams(project_id,team_id) VALUES($id,$team);
                INSERT INTO project_access(project_id,team_id,db_id,access_level)
                   SELECT $id,team_id,db_id,access_level FROM team_databases
                   WHERE team_id=$team AND db_id IN ('dev','prod');
                DELETE FROM team_databases WHERE team_id=$team AND db_id IN ('dev','prod');
                UPDATE teams SET version=version+1 WHERE id=$team;
                """;
            q.ExecuteNonQuery();
            var updated = ReadTeams(db,tx,Guid.Parse(team)).Single();
            q.Parameters.AddWithValue("$version",updated.Version);
            q.Parameters.AddWithValue("$snapshot",JsonSerializer.Serialize(updated));
            q.Parameters.AddWithValue("$actor",Guid.Empty.ToString());
            q.CommandText = "INSERT INTO team_events(team_id,version,actor,snapshot) VALUES($team,$version,$actor,$snapshot)";
            q.ExecuteNonQuery();
        }
        q.CommandText = "ALTER TABLE project_links RENAME TO legacy_project_links";
        q.ExecuteNonQuery();
    }
}

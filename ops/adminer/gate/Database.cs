using System.Data;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

// Targets come from the gateway's authorized catalogue, never from connection
// details provided by the caller. Use a fresh PostgreSQL session per request.
static class Database
{
    const int MaxBody = 2 * 1024 * 1024, MaxBytes = 4 * 1024 * 1024, MaxRows = 1000;
    internal sealed class Problem(string message, int status = 400) : Exception(message)
    {
        public int Status => status;
    }

    public static async Task<NpgsqlConnection> Open(Target db, CancellationToken ct)
    {
        var (host, port, cert) = db.Cluster switch
        {
            "dev" => ("ml-dev", 5432, "/etc/ml/ca.crt"),
            "prod" => ("ml-prod", 5432, "/etc/ml/ca.crt"),
            "demo" => ("pg-demo.mercantec.tech", 15432, "/etc/ml/demo-ca.crt"),
            "lab" => ("pg-lab.mercantec.tech", 25432, (string?)null),
            _ => throw new InvalidOperationException("Ukendt database.")
        };
        var config = new NpgsqlConnectionStringBuilder
        {
            Host = host, Port = port, Database = db.Database, Username = $"ml_web_{db.Credential}",
            Password = (await File.ReadAllTextAsync($"/run/ml/credentials/{db.Credential}.password", ct)).Trim(),
            SslMode = SslMode.VerifyFull, RootCertificate = cert, Pooling = false,
            Timeout = 6, CommandTimeout = 20, ApplicationName = "Mercantec Data Studio",
            Options = "-c statement_timeout=18000 -c lock_timeout=3000 -c idle_in_transaction_session_timeout=20000" +
                " -c standard_conforming_strings=on" + (db.CanEdit ? "" : " -c default_transaction_read_only=on")
        };
        var connection = new NpgsqlConnection(config.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using var q = new NpgsqlCommand("""
                SELECT d.oid::bigint FROM pg_catalog.pg_database d
                WHERE d.datname=current_database() AND NOT EXISTS (
                    SELECT FROM pg_catalog.pg_roles r
                    WHERE (r.rolname=current_user OR pg_catalog.pg_has_role(session_user,r.oid,'MEMBER'))
                    AND (r.rolsuper OR r.rolcreaterole OR r.rolcreatedb OR r.rolreplication OR r.rolbypassrls
                        OR r.rolname IN ('pg_read_server_files','pg_write_server_files','pg_execute_server_program'))
                )
                """, connection);
            if (await q.ExecuteScalarAsync(ct) is not long oid || (db.Cluster == "lab" && db.Id != $"lab-{oid}"))
                throw new InvalidOperationException("Database eller rolle er ændret.");
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public static async Task Handle(HttpContext ctx, Target db, string action)
    {
        var response = ctx.Response;
        async Task Fail(int status, string error, string? code = null, int? position = null)
        {
            if (ctx.RequestAborted.IsCancellationRequested) return;
            response.StatusCode = status;
            await response.WriteAsJsonAsync(new {error, code, position}, ctx.RequestAborted);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        bool ready = false;
        try
        {
            if (!HttpMethods.IsPost(ctx.Request.Method) || !ctx.Request.HasJsonContentType())
                throw new Problem("Forventede POST med JSON.");
            if (ctx.Request.ContentLength > MaxBody) throw new Problem("Forespørgslen er for stor.",413);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int n;
            while ((n = await ctx.Request.Body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + n > MaxBody) throw new Problem("Forespørgslen er for stor.",413);
                buffer.Write(chunk,0,n);
            }
            buffer.Position = 0;
            using var json = await JsonDocument.ParseAsync(buffer, cancellationToken:ct);
            var input = json.RootElement;
            if (input.ValueKind != JsonValueKind.Object) throw new Problem("Forventede et JSON-objekt.");
            var write = db.CanEdit;
            if (!write && action is "insert" or "update" or "delete")
                throw new Problem("Denne database har kun læseadgang.",403);
            await using var conn = await Open(db,ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            if (!write)
            {
                await using var read = new NpgsqlCommand("SET TRANSACTION READ ONLY",conn);
                await read.ExecuteNonQueryAsync(ct);
            }
            ready = true;
            object result = action switch
            {
                "tree" => await Tree(conn,db,ct),
                "sql" => await Sql(conn,Text(input,"sql"),db,ct),
                "structure" or "rows" or "insert" or "update" or "delete" =>
                    await Relation(conn,input,action,write,ct),
                _ => throw new Problem("Ukendt handling.",404)
            };
            await tx.CommitAsync(ct);
            await response.WriteAsJsonAsync(result, ctx.RequestAborted);
        }
        catch (Problem e) { await Fail(e.Status, e.Message); }
        catch (JsonException) { await Fail(400, "Ugyldigt JSON-format."); }
        catch (PostgresException e) when (ready)
        {
            // Never send Detail, internal query, connection string or stack traces to the client.
            await Fail(e.SqlState is "42501" or "25006" ? 403 : 400, e.MessageText[..Math.Min(800,e.MessageText.Length)],
                e.SqlState, e.Position == 0 ? null : e.Position);
        }
        catch (OperationCanceledException) { await Fail(408, "Tidsgrænsen er overskredet."); }
        catch (Exception ex) when (ex is NpgsqlException or IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
        {
            await Fail(503,"Databasen kunne ikke besvare forespørgslen. Prøv igen.");
        }
    }

    static string Text(JsonElement obj,string key,string? fallback=null) =>
        obj.TryGetProperty(key,out var v) && v.ValueKind == JsonValueKind.String
        ? v.GetString()! : fallback ?? throw new Problem($"Feltet {key} mangler.");

    static int Number(JsonElement obj,string key,int fallback,int min,int max) =>
        obj.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.Number && v.TryGetInt32(out int n)
        ? Math.Clamp(n,min,max) : fallback;

    static string Quote(string name)
    {
        if (name.Length == 0 || Encoding.UTF8.GetByteCount(name) > 63 || name.Contains('\0'))
            throw new Problem("Ugyldigt navn.");
        return "\"" + name.Replace("\"","\"\"") + "\"";
    }

    static async Task<object> Tree(NpgsqlConnection conn,Target db,CancellationToken ct)
    {
        await using var query = new NpgsqlCommand("""
            WITH namespaces AS (
              SELECT oid, nspname FROM pg_namespace
              WHERE nspname !~ '^pg_' AND nspname <> 'information_schema' AND has_schema_privilege(oid,'USAGE')
            ), objects AS (
              SELECT relnamespace AS n, relname AS name,
                CASE relkind WHEN 'v' THEN 'view' WHEN 'm' THEN 'materialized' WHEN 'S' THEN 'sequence' ELSE 'table' END AS kind,
                CASE WHEN relkind IN ('r','m','p') THEN nullif(reltuples::bigint,-1) END AS rows,
                CASE WHEN relkind IN ('r','m','S') THEN pg_total_relation_size(oid) END AS size,
                left(obj_description(oid,'pg_class'),1024) AS comment, NULL::text AS args
              FROM pg_class WHERE relkind IN ('r','p','m','v','S') AND
                CASE WHEN relkind='S' THEN has_sequence_privilege(oid,'USAGE,SELECT') ELSE has_table_privilege(oid,'SELECT') END
              UNION ALL
              SELECT pronamespace, proname, CASE WHEN prokind='p' THEN 'procedure' ELSE 'function' END,
                NULL,NULL,left(obj_description(oid,'pg_proc'),1024), left(pg_catalog.oidvectortypes(proargtypes),1024)
              FROM pg_proc WHERE prokind IN ('f','p') AND has_function_privilege(oid,'EXECUTE')
            )
            SELECT s.nspname,o.name,o.kind,o.rows,o.size,o.comment,o.args
            FROM namespaces s LEFT JOIN objects o ON o.n=s.oid ORDER BY s.nspname,o.kind,o.name LIMIT 10001
            """,conn);
        var schemas = new Dictionary<string,List<object>>();
        var count = 0;
        await using (var reader = await query.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                if (++count > 10000) throw new Problem("Der er for mange objekter til at vise hele databasen.",413);
                var name = reader.GetString(0);
                if (!schemas.TryGetValue(name,out var items)) schemas[name] = items = [];
                if (reader.IsDBNull(1)) continue;
                object? Get(int i) => reader.IsDBNull(i) ? null : reader.GetValue(i);
                items.Add(new {name=Get(1),kind=Get(2),rows=Get(3),size=Get(4),comment=Get(5),args=Get(6)});
            }
        }
        await using var info = new NpgsqlCommand("SELECT current_user, current_setting('server_version'), pg_database_size(current_database())",conn);
        await using var row = await info.ExecuteReaderAsync(ct);
        await row.ReadAsync(ct);
        return new { database=conn.Database, version=row.GetString(1), user=row.GetString(0), size=row.GetInt64(2),
            canWrite=db.CanEdit, canDdl=db.CanDdl, schemas=schemas.Select(x=>new {name=x.Key,objects=x.Value}) };
    }

    record Column(string Name,string Type,bool Nullable,string? Default,bool Pk,bool Identity,bool Generated,string? Comment);
    static async Task<object> Relation(NpgsqlConnection conn,JsonElement input,string action,bool write,CancellationToken ct)
    {
        var schema=Text(input,"schema");
        var table=Text(input,"table");
        var relation=Quote(schema)+"."+Quote(table);
        await using var meta = new NpgsqlCommand("""
            SELECT c.oid::bigint,c.relkind::text,has_table_privilege(c.oid,'INSERT,UPDATE,DELETE'),
              a.attname,format_type(a.atttypid,a.atttypmod),NOT a.attnotnull,pg_get_expr(d.adbin,d.adrelid),
              EXISTS (SELECT FROM pg_index i WHERE i.indrelid=c.oid AND i.indisprimary
                AND a.attnum=ANY((i.indkey::smallint[])[0:i.indnkeyatts-1])),
              a.attidentity<>'',a.attgenerated<>'',col_description(c.oid,a.attnum)
            FROM pg_namespace n JOIN pg_class c ON n.oid=c.relnamespace
            JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped
            LEFT JOIN pg_attrdef d ON d.adrelid=c.oid AND d.adnum=a.attnum
            WHERE n.nspname=$1 AND c.relname=$2 AND n.nspname !~ '^pg_' AND n.nspname<>'information_schema'
              AND c.relkind IN ('r','p','v','m','S') AND has_schema_privilege(n.oid,'USAGE')
              AND CASE WHEN c.relkind='S' THEN has_sequence_privilege(c.oid,'SELECT') ELSE has_table_privilege(c.oid,'SELECT') END
            ORDER BY a.attnum
            """,conn);
        meta.Parameters.AddWithValue(schema);
        meta.Parameters.AddWithValue(table);
        var fields = new List<Column>();
        long oid=0;
        bool canWrite=false;
        await using (var r = await meta.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                oid=r.GetInt64(0);
                canWrite=write && (r.GetString(1) is "r" or "p") && r.GetBoolean(2);
                fields.Add(new(r.GetString(3),r.GetString(4),r.GetBoolean(5),r.IsDBNull(6)?null:r.GetString(6),
                    r.GetBoolean(7),r.GetBoolean(8),r.GetBoolean(9),r.IsDBNull(10)?null:r.GetString(10)));
            }
        }
        if (fields.Count==0) throw new Problem("Objektet findes ikke, eller du mangler adgang.",404);
        var pk=fields.Where(f=>f.Pk).Select(f=>f.Name).ToArray();
        if (action=="structure")
        {
            await using var detail=new NpgsqlCommand("""
                SELECT 'index',i.relname,pg_get_indexdef(idx.indexrelid)
                FROM pg_index idx JOIN pg_class i ON i.oid=idx.indexrelid WHERE idx.indrelid=$1::oid
                UNION ALL SELECT CASE contype WHEN 'p' THEN 'primary' WHEN 'u' THEN 'unique'
                    WHEN 'f' THEN 'foreign' WHEN 'c' THEN 'check' ELSE contype::text END,conname,pg_get_constraintdef(oid)
                    FROM pg_constraint WHERE conrelid=$1::oid
                UNION ALL SELECT 'trigger',tgname,pg_get_triggerdef(oid) FROM pg_trigger WHERE tgrelid=$1::oid AND NOT tgisinternal
                UNION ALL SELECT 'view',relname,pg_get_viewdef(oid) FROM pg_class WHERE oid=$1::oid AND relkind IN ('v','m')
                ORDER BY 1,2
                """,conn);
            detail.Parameters.AddWithValue(oid);
            await using var r=await detail.ExecuteReaderAsync(ct);
            List<object> indexes=[],constraints=[],foreignKeys=[],triggers=[];
            string? definition=null;
            while(await r.ReadAsync(ct))
            {
                var obj=new {kind=r.GetString(0),name=r.GetString(1),definition=r.GetString(2)};
                switch(obj.kind)
                {
                    case "index": indexes.Add(obj);break;
                    case "trigger": triggers.Add(obj);break;
                    case "view": definition=obj.definition;break;
                    default: constraints.Add(obj); if(obj.kind=="foreign") foreignKeys.Add(obj);break;
                }
            }
            return new {columns=fields,primaryKey=pk,indexes,constraints,foreignKeys,triggers,definition,canWrite};
        }
        var names=fields.Select(f=>f.Name).ToArray();
        if (action=="rows") return await Rows(conn,input,relation,names,pk,canWrite,ct);
        if (!canWrite) throw new Problem("Du må ikke redigere dette objekt.",403);
        return await Mutate(conn,input,relation,fields,pk,action,ct);
    }

    static string Bind(NpgsqlCommand query,string? value)
    {
        // Let PostgreSQL infer the parameter type from the destination column.
        query.Parameters.Add(new NpgsqlParameter {NpgsqlDbType=NpgsqlDbType.Unknown,Value=(object?)value??DBNull.Value});
        return "$"+query.Parameters.Count;
    }

    static async Task<object> Rows(NpgsqlConnection conn,JsonElement input,string relation,string[] names,string[] pk,bool write,CancellationToken ct)
    {
        var limit=Number(input,"limit",100,1,500);
        var offset=Number(input,"offset",0,0,int.MaxValue-limit);
        var column=Text(input,"column","");
        var filter=Text(input,"filter","");
        var op=Text(input,"operator","contains");
        var sort=Text(input,"sort","");
        if ((column!="" && !names.Contains(column)) || (sort!="" && !names.Contains(sort))) throw new Problem("Ukendt kolonne.");
        await using var q=new NpgsqlCommand {Connection=conn,AllResultTypesAreUnknown=true};
        var editable=write && pk.Length>0;
        var sql="SELECT t.*"+(editable?",t.xmin::text":"")+$" FROM {relation} AS t";
        if (filter!="" || op is "null" or "notnull")
        {
            if (column=="")
            {
                if (op is "null" or "notnull") throw new Problem("Vælg en kolonne.");
                var p=Bind(q,filter);
                sql+=" WHERE "+string.Join(" OR ",names.Select(c=>$"strpos(lower(t.{Quote(c)}::text),lower({p}::text))>0"));
            }
            else
            {
                var col="t."+Quote(column);
                var p=op is "null" or "notnull" ? "" : Bind(q,filter);
                sql+=" WHERE "+(op switch
                {
                    "contains" => $"strpos(lower({col}::text),lower({p}::text))>0",
                    "starts" => $"starts_with(lower({col}::text),lower({p}::text))",
                    "eq" => $"{col} = {p}", "ne" => $"{col} <> {p}", "gt" => $"{col} > {p}",
                    "gte" => $"{col} >= {p}", "lt" => $"{col} < {p}", "lte" => $"{col} <= {p}",
                    "null" => $"{col} IS NULL", "notnull" => $"{col} IS NOT NULL",
                    _ => throw new Problem("Ugyldig operator.")
                });
            }
        }
        var order=new List<string>();
        if(sort!="") order.Add("t."+Quote(sort)+(input.TryGetProperty("desc",out var desc) && desc.ValueKind==JsonValueKind.True?" DESC":" ASC"));
        order.AddRange(pk.Where(key=>key!=sort).Select(key=>"t."+Quote(key)));
        if (order.Count>0) sql+=" ORDER BY "+string.Join(",",order);
        q.CommandText=sql+$" LIMIT {limit+1} OFFSET {offset}";
        await using var reader=await q.ExecuteReaderAsync(CommandBehavior.SequentialAccess,ct);
        List<string?[]> rows=[];
        List<string?> versions=[];
        bool hasMore=false;
        var budget=new Budget();
        while(await reader.ReadAsync(ct))
        {
            if(rows.Count==limit){hasMore=true;break;}
            rows.Add(await budget.Row(reader,names.Length,ct));
            versions.Add(editable?reader.GetString(names.Length):null);
        }
        return new {columns=names,rows,versions,primaryKey=pk,hasMore,limit,offset,canWrite=write};
    }

    static async Task<object> Mutate(NpgsqlConnection conn,JsonElement input,string relation,List<Column> columns,string[] pk,string action,CancellationToken ct)
    {
        await using var q=new NpgsqlCommand {Connection=conn};
        Dictionary<string,string> Args(string field)
        {
            var args=new Dictionary<string,string>();
            if(!input.TryGetProperty(field,out var obj) || obj.ValueKind!=JsonValueKind.Object)
                throw new Problem($"Feltet {field} mangler.");
            foreach(var pair in obj.EnumerateObject())
            {
                var col=columns.Find(c=>c.Name==pair.Name);
                if(col==null || args.ContainsKey(pair.Name) || (field=="values" && col.Generated))
                    throw new Problem("Ukendt, gentaget eller beregnet kolonne.");
                args.Add(pair.Name,Bind(q,pair.Value.ValueKind switch
                {
                    JsonValueKind.Null=>null, JsonValueKind.String=>pair.Value.GetString(),
                    JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False=>pair.Value.GetRawText(),
                    _=>throw new Problem("Send feltværdier som tekst eller null.")
                }));
            }
            return args;
        }
        var values=action=="delete" ? [] : Args("values");
        if(action=="insert")
        {
            q.CommandText=$"INSERT INTO {relation} "+(values.Count==0?"DEFAULT VALUES":
                $"({string.Join(",",values.Keys.Select(Quote))}) VALUES ({string.Join(",",values.Values)})");
        }
        else
        {
            var key=Args("key");
            if(pk.Length==0 || !key.Keys.ToHashSet().SetEquals(pk)) throw new Problem("Alle primærnøglefelter kræves.");
            if(action=="update" && values.Count==0) throw new Problem("Ingen ændringer.");
            var version=Text(input,"version");
            var where=string.Join(" AND ",pk.Select(k=>$"{Quote(k)}={key[k]}"))+$" AND xmin::text={Bind(q,version)}";
            var assignments=string.Join(",",values.Select(x=>$"{Quote(x.Key)}={x.Value}"));
            q.CommandText=(action=="delete"?$"DELETE FROM {relation}":$"UPDATE {relation} SET {assignments}")+" WHERE "+where;
        }
        var affected=await q.ExecuteNonQueryAsync(ct);
        if(affected!=1) throw new Problem("Rækken er ændret eller slettet. Hent data igen.",409);
        return new {affected};
    }

    // Text format preserves bigint, decimal, timestamps and extension types
    // without converting them through JavaScript numbers or guessing an OID.
    sealed class Budget
    {
        int remaining = MaxBytes;
        readonly char[] block = new char[4096];
        public void Take(int bytes)
        {
            remaining -= bytes;
            if (remaining < 0) throw new Problem("Resultatet er for stort. Begræns antal rækker eller kolonner.",413);
        }
        public async Task<string?[]> Row(NpgsqlDataReader reader,int width,CancellationToken ct)
        {
            Take(width*8);
            var row=new string?[width];
            for(int i=0;i<width;i++)
            {
                if (await reader.IsDBNullAsync(i,ct)) continue;
                using var stream=reader.GetTextReader(i);
                var cell=new StringBuilder();
                int n;
                while((n=await stream.ReadAsync(block.AsMemory(),ct))>0)
                {
                    Take(Encoding.UTF8.GetByteCount(block,0,n));
                    cell.Append(block,0,n);
                }
                row[i]=cell.ToString();
            }
            return row;
        }
    }

    static async Task<object> Sql(NpgsqlConnection conn,string sql,Target db,CancellationToken ct)
    {
        var clock=Stopwatch.StartNew();
        var budget=new Budget();
        var results=new List<object>();
        int remaining=MaxRows;
        // Each item is a separate extended-protocol statement, never a
        // multi-command string. The transaction belongs to this request.
        int count=0;
        long affected=0;
        foreach (var statement in Statements(sql,db.CanEdit,db.CanDdl))
        {
            if(++count>5000) throw new Problem("Højst 5000 sætninger pr. kørsel.",413);
            await using var cmd=new NpgsqlCommand(statement,conn){AllResultTypesAreUnknown=true};
            // A semicolon inside a quoted value is data. Before executing,
            // require Npgsql and the server to agree it is only one command.
            if (statement.Contains(';'))
            {
                await cmd.PrepareAsync(ct);
#pragma warning disable CS0618
                if (cmd.Statements.Count!=1) throw new Problem("Ugyldig sætningsgrænse.",403);
#pragma warning restore CS0618
            }
            await using var r=await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess,ct);
            do
            {
                if (r.FieldCount==0) continue;
                var columns=Enumerable.Range(0,r.FieldCount).Select(r.GetName).ToArray();
                var types=Enumerable.Range(0,r.FieldCount).Select(r.GetDataTypeName).ToArray();
                budget.Take(columns.Sum(Encoding.UTF8.GetByteCount)+types.Sum(Encoding.UTF8.GetByteCount)+columns.Length*8);
                List<string?[]> rows=[];
                bool truncated=false;
                while(await r.ReadAsync(ct))
                {
                    if (remaining==0) {truncated=true;break;}
                    rows.Add(await budget.Row(r,columns.Length,ct));
                    remaining--;
                }
                results.Add(new {columns, types, rows, affected=rows.Count, truncated});
            } while(await r.NextResultAsync(ct));
            if(r.RecordsAffected>0) affected+=r.RecordsAffected;
        }
        if(count==0) throw new Problem("Skriv en SQL-forespørgsel.");
        // Non-row-returning statements do not appear in NextResult().
        if(results.Count==0) results.Add(new {columns=Array.Empty<string>(),types=Array.Empty<string>(),
            rows=Array.Empty<string[]>(),affected,truncated=false});
        return new {results, affected, elapsedMs=clock.ElapsedMilliseconds};
    }

    // Lex a deliberately small PostgreSQL dialect. Quoted values and identifiers
    // are opaque; comments become spaces. No procedures, grants, role management,
    // COPY, extension installation or session/transaction control from the editor.
    internal static IEnumerable<string> Statements(string sql,bool write,bool canDdl)
    {
        if(sql.Contains('\0')) throw new Problem("SQL må ikke indeholde nulbyte.");
        var body=new StringBuilder();
        var tokens=new List<string>();
        int i=0;
        while(i<=sql.Length)
        {
            if(i==sql.Length || sql[i]==';')
            {
                i++;
                if(tokens.Count==0) {body.Clear();continue;}
                var stmt=body.ToString().Trim();
                string first=tokens[0], second=tokens.ElementAtOrDefault(1)??"";
                // Our export wraps DDL in these directives. The transaction
                // itself is opened and committed by Handle, never by client SQL.
                bool wrapper=tokens.Count==1 && first is "BEGIN" or "COMMIT";
                bool settings=Regex.IsMatch(stmt,@"\ASET\s+LOCAL\s+(standard_conforming_strings\s*=\s*on|search_path\s*=\s*pg_catalog)\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
                bool query=first is "SELECT" or "VALUES" or "WITH" or "TABLE" or "EXPLAIN";
                bool dml=first is "INSERT" or "UPDATE" or "DELETE" or "MERGE";
                bool ddl=first is "CREATE" or "ALTER" or "DROP" &&
                    (second is "TABLE" or "INDEX" or "SEQUENCE" or "VIEW" or "SCHEMA" ||
                     second=="MATERIALIZED" && tokens.ElementAtOrDefault(2)=="VIEW" ||
                     first=="CREATE" && second=="UNIQUE" && tokens.ElementAtOrDefault(2)=="INDEX" ||
                     first=="CREATE" && second=="OR" && tokens.ElementAtOrDefault(2)=="REPLACE" && tokens.ElementAtOrDefault(3)=="VIEW");
                // CREATE SCHEMA can otherwise enclose GRANT and other commands.
                if(first=="CREATE" && second=="SCHEMA" && !Regex.IsMatch(stmt,
                    """\ACREATE\s+SCHEMA\s+(?:IF\s+NOT\s+EXISTS\s+)?(?:"(?:[^"]|"")+"|[\p{L}_][\p{L}_0-9]*)\z""",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking)) ddl=false;
                if(!wrapper)
                {
                    if(!query && !(write && (dml || canDdl && (settings || ddl || first=="TRUNCATE"))))
                        throw new Problem(write?"Denne SQL-kommando er ikke tilladt i webklienten.":"Denne database er skrivebeskyttet.",403);
                    yield return stmt;
                }
                tokens.Clear();body.Clear();
                continue;
            }
            char ch=sql[i];
            char next=i+1<sql.Length?sql[i+1]:'\0';
            if(ch=='-' && next=='-')
            {
                while(i<sql.Length && sql[i] is not ('\n' or '\r')) i++;
                body.Append(' ');
            }
            else if(ch=='/' && next=='*')
            {
                i+=2;
                int depth=1;
                while(depth>0 && i<sql.Length)
                {
                    if(i+1<sql.Length && sql[i]=='/' && sql[i+1]=='*') {depth++;i+=2;}
                    else if(i+1<sql.Length && sql[i]=='*' && sql[i+1]=='/') {depth--;i+=2;}
                    else i++;
                }
                if(depth!=0) throw new Problem("En SQL-kommentar mangler afslutning.");
                body.Append(' ');
            }
            else if(ch is '\'' or '"')
            {
                int start=i++;
                bool escaped=ch=='\'' && start>0 && sql[start-1] is 'E' or 'e';
                bool closed=false;
                while(i<sql.Length)
                {
                    if(escaped && sql[i]=='\\' && i+1<sql.Length) { i+=2;continue; }
                    if(sql[i++]!=ch) continue;
                    if(i<sql.Length && sql[i]==ch) {i++;continue;}
                    closed=true;break;
                }
                if(!closed) throw new Problem("En citeret SQL-værdi mangler afslutning.");
                body.Append(sql,start,i-start);
                if(tokens.Count<4) tokens.Add("literal");
            }
            else if(char.IsAsciiLetter(ch) || ch=='_')
            {
                int start=i++;
                while(i<sql.Length && (char.IsAsciiLetterOrDigit(sql[i]) || sql[i]=='_')) i++;
                body.Append(sql,start,i-start);
                if(tokens.Count<4) tokens.Add(sql[start..i].ToUpperInvariant());
            }
            else
            {
                if(ch=='$') throw new Problem("Dollar-citering understøttes ikke i webklienten.");
                if(tokens.Count<4 && !char.IsWhiteSpace(ch)) tokens.Add("symbol");
                body.Append(ch);i++;
            }
        }
    }
}

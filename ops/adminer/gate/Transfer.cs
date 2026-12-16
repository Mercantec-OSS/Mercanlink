using System.Data;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using Npgsql;

static class Transfer
{
    private sealed record Options(string? Schema, string? Table, string? Format, bool Structure = true, bool Data = true);
    private sealed record Table(uint Id, string Name, string Qualified);
    private sealed record Column(string Name, string Definition, bool Generated, string? IdentitySequence,
                                 string? SerialSequence, string? SequenceOptions, long Start, long Increment);
    private sealed class InvalidTransfer(string message) : Exception(message);

    public static async Task Handle(HttpContext ctx, Target db, string action)
    {
        var ct = ctx.RequestAborted;
        try
        {
            if (ctx.Request.Method != "POST") { ctx.Response.StatusCode = 405; return; }
            if (action == "import" && !db.CanEdit)
            {
                ctx.Response.StatusCode = 403;
                await ctx.Response.WriteAsJsonAsync(new { error = "Import kræver redigering på denne database." }, ct);
                return;
            }
            if (action == "export" && ctx.Request.HasJsonContentType())
                await Export(ctx, db, await ctx.Request.ReadFromJsonAsync<Options>(ct) ?? throw new JsonException(), ct);
            else if (action == "import" && ctx.Request.HasFormContentType)
                await Import(ctx, db, await ctx.Request.ReadFormAsync(ct), ct);
            else throw new InvalidTransfer("Ugyldig forespørgsel.");
        }
        catch (Exception ex) when (ex is InvalidTransfer or JsonException or IOException or NpgsqlException
            or InvalidOperationException or DecoderFallbackException or MalformedLineException or InvalidDataException)
        {
            if (ctx.Response.HasStarted) { ctx.Abort(); return; }
            ctx.Response.Clear();
            ctx.Response.StatusCode = ex is NpgsqlException and not PostgresException or IOException ? 503 : 400;
            var error = ex switch
            {
                InvalidTransfer e => e.Message,
                PostgresException { SqlState: "23505" } => "Der er en dublet af en unik værdi.",
                PostgresException { SqlState: "23503" } => "En fremmednøgle henviser til en manglende række.",
                PostgresException { SqlState: "42501" } => "Rettighederne er utilstrækkelige.",
                PostgresException e => $"PostgreSQL afviste overførslen ({e.SqlState}).",
                DecoderFallbackException or MalformedLineException => "Kontrollér CSV-filen og UTF-8-kodningen.",
                _ => "Overførslen mislykkedes."
            };
            await ctx.Response.WriteAsJsonAsync(new { error }, ct);
        }
    }

    private static string Id(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";
    private static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
    private static string FilePart(string value) =>
        string.Concat(value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    private static async Task<List<Table>> Tables(NpgsqlConnection cn, string schema, string? table, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(schema) || schema.StartsWith("pg_", StringComparison.Ordinal)
            || schema is "information_schema" or "lab_admin" or "ml_portal")
            throw new InvalidTransfer("Vælg et tilgængeligt skema.");
        await using var q = new NpgsqlCommand("""
            SELECT c.oid, c.relname::text
            FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname::text=@schema AND (@table='' OR c.relname::text=@table)
              AND c.relkind IN ('r','p') AND (NOT c.relispartition OR @table<>'')
              AND has_schema_privilege(n.oid,'USAGE') AND has_table_privilege(c.oid,'SELECT')
            ORDER BY c.relname
            """, cn);
        q.Parameters.AddWithValue("schema", schema);
        q.Parameters.AddWithValue("table", table ?? "");
        var tables = new List<Table>();
        await using var r = await q.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            tables.Add(new(r.GetFieldValue<uint>(0), r.GetString(1), $"{Id(schema)}.{Id(r.GetString(1))}"));
        if (tables.Count == 0) throw new InvalidTransfer("Ingen tilgængelige tabeller fundet.");
        return tables;
    }

    private static async Task<List<Column>> Columns(NpgsqlConnection cn, Table table, CancellationToken ct)
    {
        await using var q = new NpgsqlCommand("""
            SELECT a.attname::text, format_type(a.atttypid,a.atttypmod),
                   pg_get_expr(d.adbin,d.adrelid), a.attnotnull, a.attidentity::text, a.attgenerated::text,
                   s.seqrelid::regclass::text, s.seqstart, s.seqincrement,
                   format('AS %s START WITH %s INCREMENT BY %s MINVALUE %s MAXVALUE %s CACHE %s %s',
                     format_type(s.seqtypid,NULL),s.seqstart,s.seqincrement,s.seqmin,s.seqmax,s.seqcache,
                     CASE WHEN s.seqcycle THEN 'CYCLE' ELSE 'NO CYCLE' END)
            FROM pg_attribute a
            LEFT JOIN pg_attrdef d ON d.adrelid=a.attrelid AND d.adnum=a.attnum
            LEFT JOIN pg_sequence s ON s.seqrelid=pg_get_serial_sequence(a.attrelid::regclass::text,a.attname)::regclass
            WHERE a.attrelid=@id AND a.attnum>0 AND NOT a.attisdropped ORDER BY a.attnum
            """, cn);
        q.Parameters.AddWithValue("id", NpgsqlTypes.NpgsqlDbType.Oid, table.Id);
        var columns = new List<Column>();
        await using var r = await q.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var name = r.GetString(0);
            var expr = r.IsDBNull(2) ? null : r.GetString(2);
            var identity = r.GetString(4);
            var generated = r.GetString(5);
            var seq = r.IsDBNull(6) ? null : r.GetString(6);
            var options = r.GetString(9);
            var definition = $"{Id(name)} {r.GetString(1)}";
            if (identity != "")
                definition += $" GENERATED {(identity == "a" ? "ALWAYS" : "BY DEFAULT")} AS IDENTITY (SEQUENCE NAME {seq} {options[(options.IndexOf("START WITH", StringComparison.Ordinal))..]})";
            else if (generated != "")
                definition += $" GENERATED ALWAYS AS ({expr}) {(generated == "s" ? "STORED" : "VIRTUAL")}";
            else if (expr != null) definition += $" DEFAULT {expr}";
            if (r.GetBoolean(3)) definition += " NOT NULL";
            columns.Add(new(name, definition, generated != "", identity == "" ? null : seq,
                identity == "" ? seq : null, options, seq == null ? 0 : r.GetInt64(7), seq == null ? 0 : r.GetInt64(8)));
        }
        return columns;
    }

    private static async Task Import(HttpContext ctx, Target db, IFormCollection form, CancellationToken ct)
    {
        var file = form.Files.GetFile("file");
        if (file == null || file.Length == 0 || string.IsNullOrEmpty(form["table"]))
            throw new InvalidTransfer("Vælg en tabel og en CSV-fil med kolonneoverskrifter.");
        var delimiter = form["delimiter"].ToString() switch
        {
            "" or "," => ",", ";" => ";", "\t" or "\\t" or "tab" => "\t", "|" => "|",
            _ => throw new InvalidTransfer("Vælg komma, semikolon, tabulator eller lodret streg.")
        };
        var utf8 = new UTF8Encoding(false, true);
        string[] fields;
        using (var parser = new TextFieldParser(file.OpenReadStream(), utf8, true) { TrimWhiteSpace = false })
        {
            parser.SetDelimiters(delimiter);
            fields = parser.ReadFields() ?? [];
        }
        await using var cn = await Database.Open(db, ct);
        await using var tx = await cn.BeginTransactionAsync(ct);
        await using (var init = new NpgsqlCommand("SET LOCAL search_path=pg_catalog,pg_temp", cn))
            await init.ExecuteNonQueryAsync(ct);
        var table = (await Tables(cn, form["schema"].ToString(), form["table"].ToString(), ct)).Single();
        var columns = (await Columns(cn, table, ct)).ToDictionary(c => c.Name);
        if (fields.Length == 0 || fields.Distinct().Count() != fields.Length || fields.Any(f => !columns.ContainsKey(f)))
            throw new InvalidTransfer("Første række skal indeholde entydige kolonnenavne fra tabellen.");
        var all = string.Join(", ", fields.Select(Id));
        var writable = string.Join(", ", fields.Where(f => !columns[f].Generated).Select(Id));
        if (writable.Length == 0) throw new InvalidTransfer("Ingen skrivbare kolonner valgt.");
        // Type-check every row before touching the destination. HEADER MATCH also
        // verifies that PostgreSQL parsed the header exactly like the form parser.
        await using (var stage = new NpgsqlCommand($"CREATE TEMP TABLE ml_csv ON COMMIT DROP AS SELECT {all} FROM {table.Qualified} WITH NO DATA", cn))
            await stage.ExecuteNonQueryAsync(ct);
        using (var source = new StreamReader(file.OpenReadStream(), utf8, true))
        await using (var copy = await cn.BeginTextImportAsync(
            $"COPY pg_temp.ml_csv FROM STDIN (FORMAT csv, HEADER MATCH, DELIMITER '{delimiter}')", ct))
        {
            var buffer = new char[16384];
            int n;
            while ((n = await source.ReadAsync(buffer, ct)) != 0)
                await copy.WriteAsync(buffer.AsMemory(0,n), ct);
        }
        await using var insert = new NpgsqlCommand(
            $"INSERT INTO {table.Qualified} ({writable}) OVERRIDING SYSTEM VALUE SELECT {writable} FROM pg_temp.ml_csv", cn);
        var rows = await insert.ExecuteNonQueryAsync(ct);
        var preview = form["preview"] == "true";
        if (preview) await tx.RollbackAsync(ct);
        else await tx.CommitAsync(ct);
        await ctx.Response.WriteAsJsonAsync(new { rows, preview }, ct);
    }

    private static async Task Export(HttpContext ctx, Target db, Options opt, CancellationToken ct)
    {
        var whole = string.IsNullOrEmpty(opt.Table);
        var format = opt.Format?.ToLowerInvariant();
        var (type, extension) = format switch
        {
            "csv" when whole => ("application/zip", "zip"),
            "csv" => ("text/csv; charset=utf-8", "csv"),
            "json" => ("application/json", "json"),
            "sql" when opt.Structure || opt.Data => ("application/sql", "sql"),
            _ => throw new InvalidTransfer("Vælg et format og indhold.")
        };
        await using var cn = await Database.Open(db, ct);
        await using var tx = await cn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await using (var init = new NpgsqlCommand("""
            SET TRANSACTION READ ONLY; SET LOCAL search_path=pg_catalog,pg_temp;
            SET LOCAL standard_conforming_strings=on; SET LOCAL datestyle='ISO, YMD'; SET LOCAL timezone='UTC'
            """, cn)) await init.ExecuteNonQueryAsync(ct);
        var schema = opt.Schema ?? "public";
        var tables = await Tables(cn, schema, opt.Table, ct);
        var res = ctx.Response;
        var name = FilePart(whole ? schema : $"{schema}_{opt.Table}");
        res.ContentType = type;
        res.Headers.ContentDisposition = $"attachment; filename*=UTF-8''{Uri.EscapeDataString(name)}.{extension}";
        res.Headers.CacheControl = "private, no-store";
        if (format == "csv" && whole)
        {
            await using var archive = await ZipArchive.CreateAsync(res.Body, ZipArchiveMode.Create, true, null, ct);
            foreach (var t in tables)
            {
                var entry = archive.CreateEntry($"{t.Id}_{FilePart(t.Name)}.csv", CompressionLevel.Fastest);
                await using var stream = await entry.OpenAsync(ct);
                await Csv(cn, t, stream, ct);
            }
        }
        else if (format == "csv") await Csv(cn, tables[0], res.Body, ct);
        else
        {
            await using var output = new StreamWriter(res.Body, new UTF8Encoding(false), 65536, true);
            if (format == "sql") await Sql(cn, tables, schema, opt, output, ct);
            else
            {
                if (whole) await output.WriteAsync("{");
                foreach (var t in tables)
                {
                    if (whole) await output.WriteAsync((t != tables[0] ? "," : "") + JsonSerializer.Serialize(t.Name) + ":");
                    await output.WriteAsync("[");
                    await Lines(cn, $"SELECT row_to_json(t)::text FROM {t.Qualified} AS t", output, ct, json:true);
                    await output.WriteAsync("]");
                }
                if (whole) await output.WriteAsync("}");
            }
        }
        await tx.CommitAsync(ct);
    }

    private static async Task Csv(NpgsqlConnection cn, Table table, Stream stream, CancellationToken ct)
    {
        using var copy = await cn.BeginTextExportAsync($"COPY (SELECT * FROM {table.Qualified}) TO STDOUT (FORMAT CSV, HEADER TRUE)", ct);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 65536, true);
        var buffer = new char[16384];
        int n;
        while ((n = await copy.ReadAsync(buffer, ct)) != 0)
            await writer.WriteAsync(buffer.AsMemory(0,n), ct);
    }

    private static async Task Lines(NpgsqlConnection cn, string sql, TextWriter output, CancellationToken ct, bool json=false)
    {
        await using var command = new NpgsqlCommand(sql, cn);
        await using var r = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
        var first = true;
        while (await r.ReadAsync(ct))
        {
            if (json && !first) await output.WriteAsync(",");
            await output.WriteLineAsync(r.GetString(0));
            first = false;
        }
    }

    private static async Task Sql(NpgsqlConnection cn, List<Table> tables, string schema, Options opt,
        TextWriter output, CancellationToken ct)
    {
        await output.WriteLineAsync("BEGIN;\nSET LOCAL standard_conforming_strings=on;\nSET LOCAL search_path=pg_catalog;");
        if (opt.Structure) await output.WriteLineAsync($"CREATE SCHEMA IF NOT EXISTS {Id(schema)};");
        foreach (var t in tables)
        {
            var columns = await Columns(cn, t, ct);
            if (opt.Structure)
            {
                foreach (var c in columns.Where(c => c.SerialSequence != null))
                    await output.WriteLineAsync($"CREATE SEQUENCE {c.SerialSequence} {c.SequenceOptions};");
                await output.WriteLineAsync($"CREATE TABLE {t.Qualified} (\n  {string.Join(",\n  ", columns.Select(c => c.Definition))}\n);");
                foreach (var c in columns.Where(c => c.SerialSequence != null))
                    await output.WriteLineAsync($"ALTER SEQUENCE {c.SerialSequence} OWNED BY {t.Qualified}.{Id(c.Name)};");
            }
            if (!opt.Data) continue;
            var fields = columns.Where(c => !c.Generated).Select(c => Id(c.Name)).ToList();
            var prefix = $"INSERT INTO {t.Qualified}";
            var sql = fields.Count == 0 ? $"SELECT {Literal(prefix + " DEFAULT VALUES;")} FROM {t.Qualified}"
                : $"SELECT {Literal(prefix + " (" + string.Join(", ",fields) + ") OVERRIDING SYSTEM VALUE VALUES (")}" +
                  $" || array_to_string(ARRAY[{string.Join(",",fields.Select(f => $"quote_nullable({f})"))}],', ') || ');' FROM {t.Qualified}";
            await Lines(cn, sql, output, ct);
            foreach (var c in columns.Where(c => c.IdentitySequence != null || c.SerialSequence != null))
            {
                var seq = Literal((c.IdentitySequence ?? c.SerialSequence)!);
                var max = c.Increment > 0 ? "max" : "min";
                await output.WriteLineAsync($"SELECT setval({seq}, COALESCE({max}({Id(c.Name)}), {c.Start}), count(*) > 0) FROM {t.Qualified};");
            }
        }
        if (opt.Structure)
        {
            // Restore cross-table references only after all data and unique indexes exist.
            var ids = string.Join(",", tables.Select(t => t.Id));
            await Lines(cn, $"""
                SELECT definition FROM (
                  SELECT CASE WHEN contype='f' THEN 3 ELSE 1 END AS phase,
                    format('ALTER TABLE %s ADD CONSTRAINT %I %s;', conrelid::regclass, conname, pg_get_constraintdef(oid)) AS definition
                  FROM pg_constraint WHERE conrelid IN ({ids}) AND contype IN ('p','u','x','c','f')
                  UNION ALL
                  SELECT 2, pg_get_indexdef(i.indexrelid)||';' FROM pg_index i
                  WHERE i.indrelid IN ({ids}) AND NOT EXISTS (
                    SELECT FROM pg_constraint WHERE conindid=i.indexrelid AND contype IN ('p','u','x'))
                ) definitions ORDER BY phase, definition
                """, output, ct);
        }
        await output.WriteLineAsync("COMMIT;");
    }
}

using Microsoft.Data.Sqlite;

namespace FragClips.Infrastructure;

public sealed record LibraryEntry(
    string Id, string Path, string Name, double Duration, int Width, int Height,
    string Codec, long Bytes, bool Favorite, string? Thumbnail, bool Missing = false)
{
    public string FavoriteLabel => Favorite ? "★ Favorito" : "";
    public string Summary => $"{Duration:0.#} s · {Width}×{Height} · {Codec}" + (Missing ? " · ARCHIVO AUSENTE" : "");
}

public sealed class LibraryStore
{
    private readonly string connection;

    public LibraryStore(string database)
    {
        var fullPath = Path.GetFullPath(database);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        connection = new SqliteConnectionStringBuilder { DataSource = fullPath, Pooling = false }.ToString();
        using var db = Open();
        using (var wal = db.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            wal.ExecuteNonQuery();
        }
        using var version = db.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        var schema = Convert.ToInt32(version.ExecuteScalar());
        if (schema > 3) throw new InvalidDataException("Biblioteca creada con una versión más reciente.");
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
        CREATE TABLE IF NOT EXISTS clips(
            id TEXT PRIMARY KEY,
            pathkey TEXT NOT NULL UNIQUE,
            path TEXT NOT NULL,
            name TEXT NOT NULL,
            duration REAL NOT NULL,
            width INTEGER NOT NULL,
            height INTEGER NOT NULL,
            codec TEXT NOT NULL,
            bytes INTEGER NOT NULL,
            favorite INTEGER NOT NULL DEFAULT 0,
            thumbnail TEXT,
            added TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS clips_name ON clips(name);
        CREATE INDEX IF NOT EXISTS clips_added ON clips(added DESC);
        CREATE INDEX IF NOT EXISTS clips_favorite_added ON clips(favorite, added DESC);
        CREATE TABLE IF NOT EXISTS ignored_sources(pathkey TEXT PRIMARY KEY);
        PRAGMA user_version=3;
        """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        using var c = db.CreateCommand();
        c.CommandText = "PRAGMA busy_timeout=5000;";
        c.ExecuteNonQuery();
        return db;
    }

    public bool ContainsPath(string path)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM clips WHERE pathkey=$path LIMIT 1";
        cmd.Parameters.AddWithValue("$path", Path.GetFullPath(path).ToUpperInvariant());
        return cmd.ExecuteScalar() is not null;
    }

    public void Upsert(LibraryEntry entry)
    {
        var pathKey = Path.GetFullPath(entry.Path).ToUpperInvariant();
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
        INSERT INTO clips(id,pathkey,path,name,duration,width,height,codec,bytes,favorite,thumbnail,added)
        VALUES($id,$key,$path,$name,$duration,$width,$height,$codec,$bytes,$favorite,$thumbnail,$added)
        ON CONFLICT(pathkey) DO UPDATE SET
            path=excluded.path,
            duration=excluded.duration,
            width=excluded.width,
            height=excluded.height,
            codec=excluded.codec,
            bytes=excluded.bytes,
            thumbnail=COALESCE(excluded.thumbnail,clips.thumbnail);
        """;
        cmd.Parameters.AddWithValue("$id", entry.Id);
        cmd.Parameters.AddWithValue("$key", pathKey);
        cmd.Parameters.AddWithValue("$path", entry.Path);
        cmd.Parameters.AddWithValue("$name", entry.Name);
        cmd.Parameters.AddWithValue("$duration", entry.Duration);
        cmd.Parameters.AddWithValue("$width", entry.Width);
        cmd.Parameters.AddWithValue("$height", entry.Height);
        cmd.Parameters.AddWithValue("$codec", entry.Codec);
        cmd.Parameters.AddWithValue("$bytes", entry.Bytes);
        cmd.Parameters.AddWithValue("$favorite", entry.Favorite ? 1 : 0);
        cmd.Parameters.AddWithValue("$thumbnail", (object?)entry.Thumbnail ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$added", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();

        using var unignore = db.CreateCommand();
        unignore.Transaction = tx;
        unignore.CommandText = "DELETE FROM ignored_sources WHERE pathkey=$key";
        unignore.Parameters.AddWithValue("$key", pathKey);
        unignore.ExecuteNonQuery();
        tx.Commit();
    }

    public IReadOnlyList<LibraryEntry> Search(
        string query = "", bool favorites = false, string sort = "recent",
        bool checkMissing = true, int limit = 1000, int offset = 0)
    {
        var orderBy = sort switch
        {
            "duration" => "duration DESC, added DESC",
            "size" => "bytes DESC, added DESC",
            "name" => "name COLLATE NOCASE ASC, added DESC",
            _ => "added DESC"
        };
        var boundedLimit = Math.Clamp(limit, 1, 5000);
        var boundedOffset = Math.Max(0, offset);

        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"""
        SELECT id,path,name,duration,width,height,codec,bytes,favorite,thumbnail
        FROM clips
        WHERE name LIKE $query ESCAPE '!' AND ($favorites=0 OR favorite=1)
        ORDER BY {orderBy}
        LIMIT $limit OFFSET $offset
        """;
        cmd.Parameters.AddWithValue("$query", "%" + query.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%");
        cmd.Parameters.AddWithValue("$favorites", favorites ? 1 : 0);
        cmd.Parameters.AddWithValue("$limit", boundedLimit);
        cmd.Parameters.AddWithValue("$offset", boundedOffset);

        using var r = cmd.ExecuteReader();
        var result = new List<LibraryEntry>();
        while (r.Read())
        {
            var clipPath = r.GetString(1);
            result.Add(new LibraryEntry(
                r.GetString(0),
                clipPath,
                r.GetString(2),
                r.GetDouble(3),
                r.GetInt32(4),
                r.GetInt32(5),
                r.GetString(6),
                r.GetInt64(7),
                r.GetInt32(8) != 0,
                r.IsDBNull(9) ? null : r.GetString(9),
                checkMissing && !File.Exists(clipPath)));
        }
        return result;
    }

    public void SetFavorite(string id, bool value) =>
        Update("UPDATE clips SET favorite=$value WHERE id=$id", id, value ? 1 : 0);

    public void Rename(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
            throw new ArgumentException("Nombre vacío o muy largo.");
        Update("UPDATE clips SET name=$value WHERE id=$id", id, name.Trim());
    }

    public bool IsIgnored(string path)
    {
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT count(*) FROM ignored_sources WHERE pathkey=$key";
        c.Parameters.AddWithValue("$key", Path.GetFullPath(path).ToUpperInvariant());
        return Convert.ToInt32(c.ExecuteScalar()) > 0;
    }

    public void Remove(string id)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "INSERT OR IGNORE INTO ignored_sources(pathkey) SELECT pathkey FROM clips WHERE id=$id; DELETE FROM clips WHERE id=$id;";
        c.Parameters.AddWithValue("$id", id);
        c.ExecuteNonQuery();
        tx.Commit();
    }

    private void Update(string sql, string id, object value)
    {
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = sql;
        c.Parameters.AddWithValue("$id", id);
        c.Parameters.AddWithValue("$value", value);
        c.ExecuteNonQuery();
    }
}

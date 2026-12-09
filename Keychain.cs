using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LiteBrowser;

// ---------------------------------------------------------------------------------------------
// White Tide's password keychain is the browser engine's own password manager (the same one Edge
// uses): it offers to save passwords as you sign in and fills them in next time. It is stored in
// White Tide's profile, encrypted with a key that only your Windows account can unlock.
//
// The engine has no "import passwords" function, so importing works like this:
//   1. passwords / form entries are read from the other browser (or a CSV export),
//   2. they are kept in a file encrypted to your Windows account (pending-import.bin),
//   3. White Tide restarts, and before the engine starts they are written into its password
//      database, encrypted exactly the way the engine encrypts its own.
// Passwords never go to the start page: listing shows sites and user names only, and "copy
// password" goes straight to the clipboard from here.
// ---------------------------------------------------------------------------------------------

public sealed class StagedLogin
{
    public string OriginUrl { get; set; } = "";
    public string ActionUrl { get; set; } = "";
    public string SignonRealm { get; set; } = "";
    public string UsernameElement { get; set; } = "";
    public string UsernameValue { get; set; } = "";
    public string PasswordElement { get; set; } = "";
    public string Password { get; set; } = "";
    public long DateCreated { get; set; }
    public long DateLastUsed { get; set; }
    public long DatePasswordModified { get; set; }
    public long TimesUsed { get; set; }
}

public sealed class StagedAutofill
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public long DateCreated { get; set; }
    public long DateLastUsed { get; set; }
    public long Count { get; set; } = 1;
}

public sealed class StagedImport
{
    public List<StagedLogin> Logins { get; set; } = new();
    public List<StagedAutofill> Autofill { get; set; } = new();
}

public sealed class LoginReadResult
{
    public List<StagedLogin> Logins { get; } = new();
    /// <summary>Passwords the other browser keeps locked so only it can open them.</summary>
    public int Locked { get; set; }
}

public sealed record SavedLogin(long Id, string Site, string Username);

public static class Keychain
{
    private const int MaxAutofill = 5000;

    // ================= White Tide's own profile =================

    private static string EngineRoot => Path.Combine(DataStore.DataRoot, "WebView2Profile", "EBWebView");
    private static string OwnLoginData => Path.Combine(EngineRoot, "Default", "Login Data");
    private static string OwnWebData => Path.Combine(EngineRoot, "Default", "Web Data");
    private static string PendingFile => Path.Combine(DataStore.DataRoot, "data", "pending-import.bin");

    public static bool HasPending => File.Exists(PendingFile);

    /// <summary>Message about the last apply at startup, shown to the user once the window is up.</summary>
    public static string? StartupMessage { get; private set; }

    // ================= reading other browsers =================

    /// <summary>Saved passwords from a Chromium browser profile (Chrome, Edge, Brave, Opera, Vivaldi...).</summary>
    public static LoginReadResult ReadChromiumLogins(string profileDir)
    {
        var result = new LoginReadResult();
        var file = Path.Combine(profileDir, "Login Data");
        if (!File.Exists(file)) return result;
        var key = ChromiumKey(LocalStateFor(profileDir));

        SqliteCopy.Read(file, db =>
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT * FROM logins";
            using var r = cmd.ExecuteReader();
            var col = Columns(r);
            while (r.Read())
            {
                if (Long(r, col, "blacklisted_by_user") != 0) continue; // "never save on this site" entries
                var blob = col.TryGetValue("password_value", out var pi) && !r.IsDBNull(pi) ? (byte[])r.GetValue(pi) : Array.Empty<byte>();
                if (blob.Length == 0) continue;
                var password = DecryptChromium(blob, key, out bool locked);
                if (locked) { result.Locked++; continue; }
                if (password == null) continue;
                var login = new StagedLogin
                {
                    OriginUrl = Str(r, col, "origin_url"),
                    ActionUrl = Str(r, col, "action_url"),
                    SignonRealm = Str(r, col, "signon_realm"),
                    UsernameElement = Str(r, col, "username_element"),
                    UsernameValue = Str(r, col, "username_value"),
                    PasswordElement = Str(r, col, "password_element"),
                    Password = password,
                    DateCreated = Long(r, col, "date_created"),
                    DateLastUsed = Long(r, col, "date_last_used"),
                    DatePasswordModified = Long(r, col, "date_password_modified"),
                    TimesUsed = Long(r, col, "times_used"),
                };
                if (IsWebLogin(login)) result.Logins.Add(login);
            }
        });
        return result;
    }

    /// <summary>Saved form entries (what you typed into fields before) from a Chromium profile.</summary>
    public static List<StagedAutofill> ReadChromiumAutofill(string profileDir)
    {
        var list = new List<StagedAutofill>();
        var file = Path.Combine(profileDir, "Web Data");
        if (!File.Exists(file)) return list;
        SqliteCopy.Read(file, db =>
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT * FROM autofill ORDER BY date_last_used DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$n", MaxAutofill);
            using var r = cmd.ExecuteReader();
            var col = Columns(r);
            while (r.Read())
            {
                var a = new StagedAutofill
                {
                    Name = Str(r, col, "name"),
                    Value = Str(r, col, "value"),
                    DateCreated = Long(r, col, "date_created"),
                    DateLastUsed = Long(r, col, "date_last_used"),
                    Count = Math.Max(1, Long(r, col, "count")),
                };
                if (a.Name.Length > 0 && a.Value.Length > 0) list.Add(a);
            }
        });
        return list;
    }

    /// <summary>Firefox's saved form entries.</summary>
    public static List<StagedAutofill> ReadFirefoxAutofill(string profileDir)
    {
        var list = new List<StagedAutofill>();
        var file = Path.Combine(profileDir, "formhistory.sqlite");
        if (!File.Exists(file)) return list;
        SqliteCopy.Read(file, db =>
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT fieldname, value, timesUsed, firstUsed, lastUsed FROM moz_formhistory ORDER BY lastUsed DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$n", MaxAutofill);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var a = new StagedAutofill
                {
                    Name = r.IsDBNull(0) ? "" : r.GetString(0),
                    Value = r.IsDBNull(1) ? "" : r.GetString(1),
                    Count = Math.Max(1, r.IsDBNull(2) ? 1 : r.GetInt64(2)),
                    // Firefox: microseconds since 1970; the engine's form entries use seconds since 1970
                    DateCreated = r.IsDBNull(3) ? 0 : r.GetInt64(3) / 1_000_000,
                    DateLastUsed = r.IsDBNull(4) ? 0 : r.GetInt64(4) / 1_000_000,
                };
                if (a.Name.Length > 0 && a.Value.Length > 0) list.Add(a);
            }
        });
        return list;
    }

    /// <summary>
    /// A password export file (CSV) from any browser or password manager: Chrome, Edge, Brave,
    /// Firefox, Safari, Bitwarden, 1Password, ... The columns are matched by name.
    /// </summary>
    public static List<StagedLogin> ReadPasswordCsv(string path)
    {
        var rows = Csv.Parse(File.ReadAllText(path));
        if (rows.Count < 2) throw new InvalidDataException("the file has no saved passwords in it.");
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Find(params string[] names) { foreach (var n in names) { int i = header.IndexOf(n); if (i >= 0) return i; } return -1; }
        int iUrl = Find("url", "login_uri", "website", "origin", "web site", "login url");
        int iUser = Find("username", "login_username", "user name", "login", "email");
        int iPass = Find("password", "login_password");
        if (iUrl < 0 || iPass < 0)
            throw new InvalidDataException("this doesn't look like a password export (it needs a URL and a password column).");

        var now = ChromiumNow();
        var list = new List<StagedLogin>();
        foreach (var row in rows.Skip(1))
        {
            string Get(int i) => i >= 0 && i < row.Count ? row[i].Trim() : "";
            var url = Get(iUrl);
            var pass = iPass < row.Count ? row[iPass] : "";
            if (pass.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) continue;
            var realm = $"{u.Scheme}://{u.Authority}/";
            list.Add(new StagedLogin
            {
                OriginUrl = url,
                SignonRealm = realm,
                UsernameValue = Get(iUser),
                Password = pass,
                DateCreated = now,
                DatePasswordModified = now,
            });
        }
        return list;
    }

    // ================= staging (until restart) =================

    /// <summary>Adds to the pending import, kept encrypted to this Windows account until White Tide restarts.</summary>
    public static void Stage(StagedImport add)
    {
        var all = LoadPending() ?? new StagedImport();
        all.Logins.AddRange(add.Logins);
        all.Autofill.AddRange(add.Autofill);
        SavePending(all);
    }

    private static StagedImport? LoadPending()
    {
        try
        {
            if (!File.Exists(PendingFile)) return null;
            var json = Dpapi.Unprotect(File.ReadAllBytes(PendingFile));
            return JsonSerializer.Deserialize<StagedImport>(json);
        }
        catch { return null; }
    }

    private static void SavePending(StagedImport? data)
    {
        if (data == null || (data.Logins.Count == 0 && data.Autofill.Count == 0))
        {
            try { File.Delete(PendingFile); } catch { }
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(PendingFile)!);
        var bytes = Dpapi.Protect(JsonSerializer.SerializeToUtf8Bytes(data));
        File.WriteAllBytes(PendingFile + ".tmp", bytes);
        File.Move(PendingFile + ".tmp", PendingFile, overwrite: true);
    }

    // ================= writing into White Tide's keychain =================

    /// <summary>
    /// Called at startup, before the browser engine starts (it keeps these files locked while it
    /// runs). Writes any pending passwords and form entries into White Tide's own profile.
    /// </summary>
    public static void ApplyPendingAtStartup()
    {
        var pending = LoadPending();
        if (pending == null) { if (File.Exists(PendingFile)) SavePending(null); return; }
        var notes = new List<string>();
        try
        {
            if (pending.Logins.Count > 0)
            {
                if (!File.Exists(OwnLoginData))
                    notes.Add("Passwords will be added the next time White Tide starts.");
                else
                {
                    var key = ChromiumKey(Path.Combine(EngineRoot, "Local State"))
                              ?? throw new InvalidOperationException("couldn't open White Tide's password store");
                    var (added, dupes) = WithEngineDb(OwnLoginData, db => InsertLogins(db, pending.Logins, key));
                    notes.Add($"Added {added} password{(added == 1 ? "" : "s")} to your keychain" + (dupes > 0 ? $" ({dupes} you already had)." : "."));
                    pending.Logins.Clear();
                }
            }
            if (pending.Autofill.Count > 0)
            {
                if (!File.Exists(OwnWebData))
                    notes.Add("Form entries will be added the next time White Tide starts.");
                else
                {
                    var (added, _) = WithEngineDb(OwnWebData, db => InsertAutofill(db, pending.Autofill));
                    notes.Add($"Added {added} form entr{(added == 1 ? "y" : "ies")} for autofill.");
                    pending.Autofill.Clear();
                }
            }
        }
        catch (Exception ex)
        {
            notes.Add("Couldn't finish importing passwords yet (" + ex.Message + "). White Tide will try again next time it starts.");
        }
        SavePending(pending);
        StartupMessage = string.Join(" ", notes);
    }

    /// <summary>
    /// Opens one of the engine's databases for writing, waiting for the engine of a White Tide
    /// that is just closing to let go of it, and keeps a backup copy from before the import.
    /// </summary>
    private static (int, int) WithEngineDb(string file, Func<SqliteConnection, (int, int)> write)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Copy(file, file + ".before-import", overwrite: true);
                using var db = new SqliteConnection($"Data Source={file};Mode=ReadWrite;Pooling=False;Default Timeout=5");
                db.Open();
                using var tx = db.BeginTransaction();
                var result = write(db);
                tx.Commit();
                return result;
            }
            catch (Exception ex) when (attempt < 15 && (ex is IOException || ex is SqliteException { SqliteErrorCode: 5 or 6 }))
            {
                Thread.Sleep(1000); // the engine from before the restart is still closing
            }
        }
    }

    private static (int added, int dupes) InsertLogins(SqliteConnection db, List<StagedLogin> logins, byte[] key)
    {
        var cols = TableColumns(db, "logins");
        var now = ChromiumNow();
        int added = 0, dupes = 0;
        foreach (var l in logins)
        {
            using (var check = db.CreateCommand())
            {
                check.CommandText = "SELECT COUNT(*) FROM logins WHERE signon_realm = $r AND username_value = $u";
                check.Parameters.AddWithValue("$r", l.SignonRealm);
                check.Parameters.AddWithValue("$u", l.UsernameValue);
                if ((long)check.ExecuteScalar()! > 0) { dupes++; continue; }
            }
            var values = new Dictionary<string, object>
            {
                ["origin_url"] = l.OriginUrl, ["action_url"] = l.ActionUrl, ["signon_realm"] = l.SignonRealm,
                ["username_element"] = l.UsernameElement, ["username_value"] = l.UsernameValue,
                ["password_element"] = l.PasswordElement, ["password_value"] = EncryptChromium(l.Password, key),
                ["date_created"] = l.DateCreated > 0 ? l.DateCreated : now,
                ["date_last_used"] = l.DateLastUsed, ["date_password_modified"] = l.DatePasswordModified > 0 ? l.DatePasswordModified : now,
                ["times_used"] = l.TimesUsed, ["blacklisted_by_user"] = 0L, ["scheme"] = 0L, ["password_type"] = 0L,
            };
            if (InsertRow(db, "logins", cols, values, ignoreConflicts: true)) added++; else dupes++;
        }
        return (added, dupes);
    }

    private static (int added, int dupes) InsertAutofill(SqliteConnection db, List<StagedAutofill> entries)
    {
        var cols = TableColumns(db, "autofill");
        int added = 0, dupes = 0;
        foreach (var a in entries)
        {
            var values = new Dictionary<string, object>
            {
                ["name"] = a.Name, ["value"] = a.Value, ["value_lower"] = a.Value.ToLowerInvariant(),
                ["date_created"] = a.DateCreated, ["date_last_used"] = a.DateLastUsed, ["count"] = a.Count,
            };
            if (InsertRow(db, "autofill", cols, values, ignoreConflicts: true)) added++; else dupes++;
        }
        return (added, dupes);
    }

    private sealed record ColumnInfo(string Name, string Type, bool NotNull, bool HasDefault, bool IsKey);

    private static List<ColumnInfo> TableColumns(SqliteConnection db, string table)
    {
        var list = new List<ColumnInfo>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table})";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new ColumnInfo(r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2).ToUpperInvariant(),
                r.GetInt64(3) != 0, !r.IsDBNull(4), r.GetInt64(5) != 0));
        if (list.Count == 0) throw new InvalidOperationException($"White Tide's {table} table wasn't found");
        return list;
    }

    /// <summary>
    /// Inserts a row using only the columns this version of the engine has, filling any other
    /// required column with an empty value of its type.
    /// </summary>
    private static bool InsertRow(SqliteConnection db, string table, List<ColumnInfo> cols, Dictionary<string, object> values, bool ignoreConflicts)
    {
        var names = new List<string>();
        using var cmd = db.CreateCommand();
        foreach (var c in cols)
        {
            if (c.IsKey && c.Type.Contains("INT") && table == "logins") continue; // auto-numbered id
            object? v = values.TryGetValue(c.Name, out var given) ? given : null;
            if (v == null)
            {
                if (!c.NotNull || c.HasDefault) continue;
                v = c.Type.Contains("INT") ? 0L : c.Type.Contains("BLOB") ? Array.Empty<byte>() : "";
            }
            names.Add(c.Name);
            cmd.Parameters.AddWithValue("$p" + names.Count, v);
        }
        cmd.CommandText = $"INSERT {(ignoreConflicts ? "OR IGNORE " : "")}INTO {table} ({string.Join(", ", names.Select(n => "\"" + n + "\""))}) " +
                          $"VALUES ({string.Join(", ", names.Select((_, i) => "$p" + (i + 1)))})";
        return cmd.ExecuteNonQuery() > 0;
    }

    // ================= viewing White Tide's saved passwords =================

    public static List<SavedLogin> ListSaved()
    {
        var list = new List<SavedLogin>();
        if (!File.Exists(OwnLoginData)) return list;
        SqliteCopy.Read(OwnLoginData, db =>
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id, signon_realm, origin_url, username_value FROM logins WHERE blacklisted_by_user = 0";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var realm = r.IsDBNull(1) ? "" : r.GetString(1);
                var origin = r.IsDBNull(2) ? "" : r.GetString(2);
                var site = Uri.TryCreate(realm.Length > 0 ? realm : origin, UriKind.Absolute, out var u) ? u.Host : realm;
                if (site.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) site = site[4..];
                list.Add(new SavedLogin(r.GetInt64(0), site, r.IsDBNull(3) ? "" : r.GetString(3)));
            }
        });
        return list.OrderBy(x => x.Site, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Username).ToList();
    }

    public static string? GetSavedPassword(long id)
    {
        if (!File.Exists(OwnLoginData)) return null;
        var key = ChromiumKey(Path.Combine(EngineRoot, "Local State"));
        string? result = null;
        SqliteCopy.Read(OwnLoginData, db =>
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT password_value FROM logins WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            if (cmd.ExecuteScalar() is byte[] blob) result = DecryptChromium(blob, key, out _);
        });
        return result;
    }

    // ================= engine encryption =================

    private static string LocalStateFor(string profileDir) =>
        File.Exists(Path.Combine(profileDir, "Local State")) ? Path.Combine(profileDir, "Local State") // Opera: one profile in the root
            : Path.Combine(Path.GetDirectoryName(profileDir.TrimEnd('\\', '/'))!, "Local State");

    /// <summary>The profile's password key, which is protected by Windows for this user account.</summary>
    private static byte[]? ChromiumKey(string localState)
    {
        try
        {
            if (!File.Exists(localState)) return null;
            using var fs = new FileStream(localState, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(fs);
            var b64 = doc.RootElement.GetProperty("os_crypt").GetProperty("encrypted_key").GetString();
            var raw = Convert.FromBase64String(b64!);
            if (raw.Length < 5 || Encoding.ASCII.GetString(raw, 0, 5) != "DPAPI") return null;
            return Dpapi.Unprotect(raw[5..]);
        }
        catch { return null; }
    }

    /// <summary>
    /// Decrypts a password the way the engine stores it. Passwords marked "v20" use the newer
    /// protection that only the browser that saved them may open; those are reported as locked.
    /// </summary>
    private static string? DecryptChromium(byte[] blob, byte[]? key, out bool locked)
    {
        locked = false;
        try
        {
            if (blob.Length > 3 && blob[0] == 'v' && blob[1] == '2' && blob[2] == '0') { locked = true; return null; }
            if (blob.Length > 3 + 12 + 16 && blob[0] == 'v' && blob[1] == '1' && (blob[2] == '0' || blob[2] == '1'))
            {
                if (key == null) { locked = true; return null; }
                var nonce = blob.AsSpan(3, 12);
                var cipher = blob.AsSpan(15, blob.Length - 15 - 16);
                var tag = blob.AsSpan(blob.Length - 16);
                var plain = new byte[cipher.Length];
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, plain);
                return Encoding.UTF8.GetString(plain);
            }
            return Encoding.UTF8.GetString(Dpapi.Unprotect(blob)); // very old format
        }
        catch { return null; }
    }

    private static byte[] EncryptChromium(string password, byte[] key)
    {
        var plain = Encoding.UTF8.GetBytes(password);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
        var blob = new byte[3 + 12 + cipher.Length + 16];
        Encoding.ASCII.GetBytes("v10").CopyTo(blob, 0);
        nonce.CopyTo(blob, 3);
        cipher.CopyTo(blob, 15);
        tag.CopyTo(blob, 15 + cipher.Length);
        return blob;
    }

    // ================= helpers =================

    private static bool IsWebLogin(StagedLogin l) =>
        l.SignonRealm.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        l.SignonRealm.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static long ChromiumNow() => (DateTime.UtcNow - new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks / 10;

    private static Dictionary<string, int> Columns(SqliteDataReader r)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < r.FieldCount; i++) map[r.GetName(i)] = i;
        return map;
    }

    private static string Str(SqliteDataReader r, Dictionary<string, int> col, string name) =>
        col.TryGetValue(name, out var i) && !r.IsDBNull(i) ? Convert.ToString(r.GetValue(i)) ?? "" : "";

    private static long Long(SqliteDataReader r, Dictionary<string, int> col, string name) =>
        col.TryGetValue(name, out var i) && !r.IsDBNull(i) && r.GetValue(i) is long v ? v : 0;
}

/// <summary>Reads a copy of a database another program has open (with its journal), then deletes the copy.</summary>
internal static class SqliteCopy
{
    public static void Read(string dbFile, Action<SqliteConnection> read)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "whitetide-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var copy = Path.Combine(tmp, "data.sqlite");
            Copy(dbFile, copy);
            foreach (var ext in new[] { "-wal", "-journal" })
                if (File.Exists(dbFile + ext)) Copy(dbFile + ext, copy + ext);
            using var db = new SqliteConnection($"Data Source={copy};Pooling=False");
            db.Open();
            read(db);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            throw new IOException("the browser has it locked. Close that browser and try again.");
        }
        finally
        {
            try { Directory.Delete(tmp, recursive: true); } catch { }
        }
    }

    private static void Copy(string src, string dest)
    {
        try
        {
            using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = File.Create(dest);
            input.CopyTo(output);
        }
        catch (IOException)
        {
            throw new IOException("the browser has it locked. Close that browser and try again.");
        }
    }
}

/// <summary>Windows data protection: data only this Windows user account can decrypt.</summary>
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptProtectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    private const int NoUi = 0x1;

    public static byte[] Protect(byte[] data) => Run(data, protect: true);
    public static byte[] Unprotect(byte[] data) => Run(data, protect: false);

    private static byte[] Run(byte[] data, bool protect)
    {
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var input = new Blob { Size = data.Length, Data = handle.AddrOfPinnedObject() };
        var output = new Blob();
        try
        {
            bool ok = protect
                ? CryptProtectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NoUi, ref output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NoUi, ref output);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            handle.Free();
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
        }
    }
}

/// <summary>Minimal CSV reader (quoted fields, doubled quotes, line breaks inside quotes).</summary>
internal static class Csv
{
    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                row = new List<string>();
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}

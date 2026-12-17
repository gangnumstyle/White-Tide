using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LiteBrowser;

/// <summary>
/// Installs extensions straight from the Microsoft Edge Add-ons and Chrome Web Store pages.
/// The stores' own "Get" buttons only work in Edge and Chrome themselves, so White Tide downloads
/// the extension package (.crx) from the store's official download server, unpacks it into its
/// data folder and loads it like an unpacked extension.
/// </summary>
public static class ExtensionStore
{
    public enum Store { Edge, Chrome }

    private static readonly Regex IdPattern = new("^[a-p]{32}$", RegexOptions.Compiled);

    /// <summary>The store and extension id for an extension's store page, or null if the address isn't one.</summary>
    public static (Store store, string id)? ParseStorePage(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return null;
        var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? id = null;
        Store store;
        string host = u.Host.ToLowerInvariant();
        if (host == "microsoftedge.microsoft.com" && parts.Length >= 3 && parts[0] == "addons" && parts[1] == "detail")
        { store = Store.Edge; id = parts[^1]; }
        else if (host == "chromewebstore.google.com" && parts.Length >= 2 && parts[0] == "detail")
        { store = Store.Chrome; id = parts[^1]; }
        else if (host == "chrome.google.com" && parts.Length >= 3 && parts[0] == "webstore" && parts[1] == "detail")
        { store = Store.Chrome; id = parts[^1]; }
        else return null;
        id = id.ToLowerInvariant();
        return IdPattern.IsMatch(id) ? (store, id) : null;
    }

    public static bool IsStoreHost(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        u.Host.ToLowerInvariant() is "microsoftedge.microsoft.com" or "chromewebstore.google.com" or "chrome.google.com";

    public static string StoreName(Store s) => s == Store.Edge ? "Microsoft Edge Add-ons" : "Chrome Web Store";

    /// <summary>Folder that holds extensions installed from the stores, one subfolder per extension id.</summary>
    public static string ExtensionsRoot => Path.Combine(DataStore.DataRoot, "extensions");

    public sealed record Downloaded(string Id, string Folder, string Name, string Version, bool AllSites, List<string> Sites);

    // Redirects are followed by hand: the Edge store sends downloads to Microsoft's plain-http file
    // servers, which the automatic redirect handling (rightly) refuses. That's safe here only because
    // every package's signature is checked before anything is unpacked (VerifyCrx3).
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    private static bool IsAllowedDownloadHost(Uri u)
    {
        string h = u.Host.ToLowerInvariant();
        bool microsoft = h == "edge.microsoft.com" || h.EndsWith(".delivery.mp.microsoft.com");
        bool google = h == "clients2.google.com" || h.EndsWith(".googleusercontent.com") || h.EndsWith(".gvt1.com");
        if (u.Scheme == Uri.UriSchemeHttps) return microsoft || google;
        return u.Scheme == Uri.UriSchemeHttp && (h.EndsWith(".delivery.mp.microsoft.com") || h.EndsWith(".gvt1.com"));
    }

    /// <summary>
    /// Downloads and unpacks the extension into a new staging folder (not yet the live one).
    /// <paramref name="chromiumVersion"/> is the engine version, which the Chrome store needs to pick a compatible build.
    /// </summary>
    public static async Task<Downloaded> DownloadAsync(Store store, string id, string chromiumVersion, CancellationToken ct = default)
    {
        string x = Uri.EscapeDataString($"id={id}&installsource=ondemand&uc");
        string url = store == Store.Edge
            ? $"https://edge.microsoft.com/extensionwebstorebase/v1/crx?response=redirect&prod=chromiumcrx&prodchannel=&x={x}"
            : $"https://clients2.google.com/service/update2/crx?response=redirect&prodversion={Uri.EscapeDataString(chromiumVersion)}&acceptformat=crx2,crx3&x={x}";

        var target = new Uri(url);
        byte[] crx;
        for (int hops = 0; ; hops++)
        {
            if (hops > 6) throw new InvalidOperationException("The store's download kept redirecting.");
            if (!IsAllowedDownloadHost(target)) throw new InvalidOperationException("The store sent the download to an unexpected server: " + target.Host);
            using var req = new HttpRequestMessage(HttpMethod.Get, target);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/" +
                                           chromiumVersion + " Safari/537.36");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            int code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location is { } loc)
            {
                target = loc.IsAbsoluteUri ? loc : new Uri(target, loc);
                continue;
            }
            if (code == 204 || code == 404)
                throw new InvalidOperationException("The store has no download for this extension (it may not be available for this browser or region).");
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength > 200L * 1024 * 1024) throw new InvalidOperationException("The extension package is too large.");
            crx = await resp.Content.ReadAsByteArrayAsync(ct);
            break;
        }
        if (crx.Length > 200 * 1024 * 1024) throw new InvalidOperationException("The extension package is too large.");

        var (zipStart, publicKey) = ReadCrxHeader(crx, id);

        Directory.CreateDirectory(ExtensionsRoot);
        string staging = Path.Combine(ExtensionsRoot, $".new-{id}-{Guid.NewGuid():N}");
        try
        {
            using (var ms = new MemoryStream(crx, zipStart, crx.Length - zipStart, writable: false))
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
                zip.ExtractToDirectory(staging, overwriteFiles: true); // refuses entries that point outside the folder

            string manifestPath = Path.Combine(staging, "manifest.json");
            if (!File.Exists(manifestPath)) throw new InvalidOperationException("The download has no manifest.json.");
            var opts = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            var manifest = JsonNode.Parse(File.ReadAllText(manifestPath), documentOptions: opts)?.AsObject()
                           ?? throw new InvalidOperationException("The extension's manifest.json is unreadable.");

            // Store packages leave the signing key out of manifest.json. Putting it back gives the
            // extension the same id it has in the store, which some extensions rely on.
            if (publicKey != null && manifest["key"] == null)
            {
                manifest["key"] = Convert.ToBase64String(publicKey);
                File.WriteAllText(manifestPath, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }

            string name = Localize(staging, manifest, manifest["name"]?.GetValue<string>() ?? id);
            string version = manifest["version"]?.GetValue<string>() ?? "";
            var sites = SitePatterns(manifest);
            bool all = sites.Any(IsAllSites);
            return new Downloaded(id, staging, name, version, all, sites.Where(s => !IsAllSites(s)).Distinct().ToList());
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
    }

    /// <summary>Moves a staged download into the extension's live folder, replacing an older copy.</summary>
    public static string Commit(Downloaded d)
    {
        string live = Path.Combine(ExtensionsRoot, d.Id);
        if (Directory.Exists(live))
        {
            string old = Path.Combine(ExtensionsRoot, $".old-{d.Id}-{Guid.NewGuid():N}");
            Directory.Move(live, old);
            TryDelete(old);
        }
        Directory.Move(d.Folder, live);
        return live;
    }

    public static void Discard(Downloaded d) => TryDelete(d.Folder);

    /// <summary>Deletes a store-installed extension's files after it was removed.</summary>
    public static void DeleteInstalled(string id)
    {
        if (IdPattern.IsMatch(id)) TryDelete(Path.Combine(ExtensionsRoot, id));
    }

    /// <summary>Leftover staging folders from an install that was interrupted.</summary>
    public static void CleanUpLeftovers()
    {
        try
        {
            if (!Directory.Exists(ExtensionsRoot)) return;
            foreach (var dir in Directory.GetDirectories(ExtensionsRoot, ".*")) TryDelete(dir);
        }
        catch { }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }

    // ---- .crx package format (CRX3, what both stores serve) ----
    // "Cr24", uint32 version = 3, uint32 header length, a protobuf CrxFileHeader, then the zip.
    // CrxFileHeader: field 2 = RSA proofs, field 3 = ECDSA proofs (each: 1 = public key, 2 = signature),
    // field 10000 = signed header data (field 1 = the 16-byte extension id).

    private static readonly byte[] Crx3SignedPrefix = "CRX3 SignedData\0"u8.ToArray();

    /// <summary>Checks the package is signed by the key this extension id belongs to; returns where the zip starts and that key.</summary>
    private static (int zipStart, byte[] publicKey) ReadCrxHeader(byte[] b, string id)
    {
        if (b.Length < 12 || b[0] != 'C' || b[1] != 'r' || b[2] != '2' || b[3] != '4')
            throw new InvalidOperationException("The download isn't an extension package.");
        uint version = BitConverter.ToUInt32(b, 4);
        if (version != 3) throw new InvalidOperationException($"Unsupported extension package version {version}.");
        int headerLen = (int)BitConverter.ToUInt32(b, 8);
        int start = 12 + headerLen;
        if (headerLen <= 0 || start > b.Length) throw new InvalidOperationException("The extension package is damaged.");
        var key = VerifyCrx3(b.AsSpan(12, headerLen), b.AsSpan(start), id)
                  ?? throw new InvalidOperationException("The extension package's signature doesn't check out, so it wasn't installed.");
        return (start, key);
    }

    /// <summary>The verified public key for <paramref name="id"/>, or null if no valid signature by it.</summary>
    private static byte[]? VerifyCrx3(ReadOnlySpan<byte> header, ReadOnlySpan<byte> archive, string id)
    {
        try
        {
            var fields = ReadLengthFields(header);
            var signedHeader = fields.FirstOrDefault(f => f.field == 10000).data;
            if (signedHeader == null) return null;
            var crxId = ReadLengthFields(signedHeader).FirstOrDefault(f => f.field == 1).data;
            if (crxId == null || crxId.Length != 16 || IdFromBytes(crxId) != id) return null;

            // The signed message: prefix, signed header length (little-endian), signed header, the zip.
            var message = new byte[Crx3SignedPrefix.Length + 4 + signedHeader.Length + archive.Length];
            int o = 0;
            Crx3SignedPrefix.CopyTo(message, o); o += Crx3SignedPrefix.Length;
            BitConverter.GetBytes((uint)signedHeader.Length).CopyTo(message, o); o += 4;
            signedHeader.CopyTo(message, o); o += signedHeader.Length;
            archive.CopyTo(message.AsSpan(o));

            foreach (var (field, proof) in fields)
            {
                if (field != 2 && field != 3) continue;
                var parts = ReadLengthFields(proof);
                var key = parts.FirstOrDefault(p => p.field == 1).data;
                var sig = parts.FirstOrDefault(p => p.field == 2).data;
                if (key == null || sig == null || IdFromKey(key) != id) continue;
                bool ok;
                if (field == 2)
                {
                    using var rsa = RSA.Create();
                    rsa.ImportSubjectPublicKeyInfo(key, out _);
                    ok = rsa.VerifyData(message, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
                else
                {
                    using var ec = ECDsa.Create();
                    ec.ImportSubjectPublicKeyInfo(key, out _);
                    ok = ec.VerifyData(message, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
                }
                if (ok) return key;
            }
        }
        catch { }
        return null;
    }

    private static List<(int field, byte[] data)> ReadLengthFields(ReadOnlySpan<byte> s)
    {
        var list = new List<(int, byte[])>();
        int i = 0;
        while (i < s.Length)
        {
            ulong tag = ReadVarint(s, ref i);
            int field = (int)(tag >> 3), wire = (int)(tag & 7);
            switch (wire)
            {
                case 0: ReadVarint(s, ref i); break;
                case 1: i += 8; break;
                case 5: i += 4; break;
                case 2:
                    int len = (int)ReadVarint(s, ref i);
                    if (len < 0 || i + len > s.Length) throw new FormatException();
                    list.Add((field, s.Slice(i, len).ToArray()));
                    i += len;
                    break;
                default: throw new FormatException();
            }
        }
        return list;
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> s, ref int i)
    {
        ulong v = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (i >= s.Length) throw new FormatException();
            byte b = s[i++];
            v |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return v;
        }
        throw new FormatException();
    }

    /// <summary>Extension id = first 16 bytes of SHA-256(public key), each nibble written as a letter a..p.</summary>
    public static string IdFromKey(byte[] key) => IdFromBytes(SHA256.HashData(key));

    private static string IdFromBytes(byte[] hash)
    {
        var chars = new char[32];
        for (int i = 0; i < 16; i++)
        {
            chars[i * 2] = (char)('a' + (hash[i] >> 4));
            chars[i * 2 + 1] = (char)('a' + (hash[i] & 0xF));
        }
        return new string(chars);
    }

    // ---- manifest details for the confirmation ----

    /// <summary>Resolves "__MSG_name__" from the extension's _locales folder.</summary>
    private static string Localize(string folder, JsonObject manifest, string value)
    {
        var m = Regex.Match(value, "^__MSG_(.+)__$");
        if (!m.Success) return value;
        string key = m.Groups[1].Value;
        var locales = new List<string>();
        var ui = System.Globalization.CultureInfo.CurrentUICulture;
        locales.Add(ui.Name.Replace('-', '_'));
        locales.Add(ui.TwoLetterISOLanguageName);
        if (manifest["default_locale"]?.GetValue<string>() is { } def) locales.Add(def);
        locales.Add("en");
        foreach (var loc in locales.Distinct())
        {
            try
            {
                string p = Path.Combine(folder, "_locales", loc, "messages.json");
                if (!File.Exists(p)) continue;
                var opts = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
                var msgs = JsonNode.Parse(File.ReadAllText(p), documentOptions: opts)?.AsObject();
                if (msgs == null) continue;
                foreach (var kv in msgs)
                    if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) &&
                        kv.Value?["message"]?.GetValue<string>() is { Length: > 0 } text)
                        return text;
            }
            catch { }
        }
        return key;
    }

    /// <summary>Sites the extension asks to read and change (host permissions and content script matches).</summary>
    private static List<string> SitePatterns(JsonObject manifest)
    {
        var list = new List<string>();
        void Add(JsonNode? arr)
        {
            if (arr is not JsonArray a) return;
            foreach (var n in a)
                if (n is JsonValue v && v.TryGetValue<string>(out var s) && (s.Contains("://") || s == "<all_urls>"))
                    list.Add(s);
        }
        Add(manifest["host_permissions"]);
        Add(manifest["permissions"]); // Manifest V2 lists sites here
        if (manifest["content_scripts"] is JsonArray cs)
            foreach (var c in cs) Add(c?["matches"]);
        return list;
    }

    private static bool IsAllSites(string p) =>
        p == "<all_urls>" || Regex.IsMatch(p, @"^(\*|https?|wss?)://\*/");
}

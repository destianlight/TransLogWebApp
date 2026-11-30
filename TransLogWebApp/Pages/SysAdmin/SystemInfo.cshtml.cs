using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.SqlClient;

namespace TransLogWebApp.Pages.SysAdmin;

// System info for TransLog staff. TEMPORARY GATE: until SysAdmin login exists, the page is only
// reachable with ?key=<SysAdmin:TempKey>. If the key is not set in settings, the page returns 404.
public class SystemInfoModel : PageModel
{
    public record Row(string Label, string Value, string? Note = null);
    public record Section(string Title, List<Row> Rows);

    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;
    private readonly IHttpClientFactory _http;

    public SystemInfoModel(IConfiguration config, IWebHostEnvironment env, IHttpClientFactory http)
    {
        _config = config;
        _env = env;
        _http = http;
    }

    public string Key { get; private set; } = "";
    public List<Section> Info { get; private set; } = new();
    public List<Section>? Tests { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? key)
    {
        if (!KeyOk(key)) return NotFound();
        Key = key!;
        Info = await BuildInfoAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostRunTestsAsync(string? key)
    {
        if (!KeyOk(key)) return NotFound();
        Key = key!;
        Info = await BuildInfoAsync();
        Tests = await RunTestsAsync();
        return Page();
    }

    private bool KeyOk(string? given)
    {
        var key = _config["SysAdmin:TempKey"];
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrEmpty(given)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(given));
    }

    // South Africa has no daylight saving: always UTC+2.
    private static string Sa(DateTime utc) =>
        utc.ToUniversalTime().AddHours(2).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " (SA time)";

    private static string Gb(long bytes) => (bytes / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
    private static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    // ---------- Information (cheap, shown on every load) ----------

    private async Task<List<Section>> BuildInfoAsync()
    {
        var list = new List<Section>();
        var proc = Process.GetCurrentProcess();
        var tz = TimeZoneInfo.Local;

        // Server
        var server = new List<Row>
        {
            new("Machine name", Environment.MachineName),
            new("Operating system", RuntimeInformation.OSDescription),
            new("OS architecture", RuntimeInformation.OSArchitecture.ToString()),
            new("Processor", ProcessorName()),
            new("Logical processors", Environment.ProcessorCount.ToString()),
            new("Memory the app may use", Gb(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)),
            new("Server up since", Sa(DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64))),
            new("Time zone", $"{tz.StandardName} ({tz.DisplayName})"),
            new("Server clock", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} local · {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC"),
            new("Runs as user", $"{Environment.UserDomainName}\\{Environment.UserName}"),
        };
        list.Add(new("Server", server));

        // .NET and process
        var dotnet = new List<Row>
        {
            new(".NET", RuntimeInformation.FrameworkDescription),
            new("Runtime", $"{RuntimeInformation.RuntimeIdentifier} · {RuntimeInformation.ProcessArchitecture}"),
            new("Garbage collector", GCSettings.IsServerGC ? "Server GC" : "Workstation GC"),
            new("App memory now", $"{Mb(proc.WorkingSet64)} working set · {Mb(GC.GetTotalMemory(false))} managed"),
            new("App process up since", Sa(proc.StartTime.ToUniversalTime())),
            new("Web server", Environment.GetEnvironmentVariable("APP_POOL_ID") is { Length: > 0 } pool
                ? $"IIS, app pool {pool}"
                : "Kestrel (not behind IIS)"),
            new("Threads", proc.Threads.Count.ToString()),
        };
        list.Add(new(".NET and process", dotnet));

        // TransLog
        var asm = typeof(SystemInfoModel).Assembly;
        var version = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        var built = System.IO.File.GetLastWriteTimeUtc(asm.Location);
        var app = new List<Row>
        {
            new("TransLog version", version),
            new("Built", Sa(built)),
            new("Started (this copy)", Sa(proc.StartTime.ToUniversalTime())),
            new("Environment", _env.EnvironmentName),
            new("App folder", _env.ContentRootPath),
            new("Culture", CultureInfo.CurrentCulture.Name),
        };
        list.Add(new("TransLog", app));

        // Disk
        var disk = new List<Row>();
        try
        {
            var root = Path.GetPathRoot(_env.ContentRootPath) ?? "/";
            var d = new DriveInfo(root);
            disk.Add(new("Drive", $"{d.Name} {d.DriveFormat} · {Gb(d.AvailableFreeSpace)} free of {Gb(d.TotalSize)}"));
        }
        catch (Exception ex)
        {
            disk.Add(new("Drive", "Could not read: " + ex.Message));
        }
        list.Add(new("Disk", disk));

        list.Add(await SqlSectionAsync());
        return list;
    }

    [SupportedOSPlatform("windows")]
    private static string? ProcessorFromRegistry()
    {
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return k?.GetValue("ProcessorNameString") as string;
    }

    private static string ProcessorName()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var n = ProcessorFromRegistry();
                if (!string.IsNullOrWhiteSpace(n)) return n.Trim();
            }
            else if (System.IO.File.Exists("/proc/cpuinfo"))
            {
                var line = System.IO.File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name"));
                if (line != null) return line.Split(':', 2)[1].Trim();
            }
        }
        catch { /* fall through */ }
        return "Unknown";
    }

    private async Task<Section> SqlSectionAsync()
    {
        var rows = new List<Row>();
        var cs = _config.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(cs))
        {
            rows.Add(new("Database", "Not configured (ConnectionStrings:Default is empty)"));
            return new("SQL Server", rows);
        }

        try
        {
            await using var con = new SqlConnection(cs);
            await con.OpenAsync();
            await using var cmd = con.CreateCommand();
            cmd.CommandText = @"
SELECT @@SERVERNAME,
       DB_NAME(),
       CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(50)),
       CAST(SERVERPROPERTY('ProductLevel') AS nvarchar(50)),
       CAST(SERVERPROPERTY('Edition') AS nvarchar(100)),
       (SELECT compatibility_level FROM sys.databases WHERE database_id = DB_ID()),
       (SELECT SUM(CAST(size AS bigint)) * 8 / 1024.0 FROM sys.master_files WHERE database_id = DB_ID() AND type = 0),
       (SELECT SUM(CAST(size AS bigint)) * 8 / 1024.0 FROM sys.master_files WHERE database_id = DB_ID() AND type = 1),
       CAST(SERVERPROPERTY('ProductMajorVersion') AS nvarchar(10))";
            await using var r = await cmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                var edition = r.GetString(4);
                var dataMb = r.IsDBNull(6) ? 0 : Convert.ToDouble(r.GetValue(6), CultureInfo.InvariantCulture);
                var logMb = r.IsDBNull(7) ? 0 : Convert.ToDouble(r.GetValue(7), CultureInfo.InvariantCulture);
                rows.Add(new("Server", r.GetString(0)));
                rows.Add(new("Database", r.GetString(1)));
                rows.Add(new("Version", $"{r.GetString(2)} ({r.GetString(3)}), major version {(r.IsDBNull(8) ? "?" : r.GetString(8))}"));
                rows.Add(new("Edition", edition, edition.Contains("Express", StringComparison.OrdinalIgnoreCase)
                    ? "Express: a database may hold at most 10 GB" : null));
                rows.Add(new("Compatibility level", Convert.ToInt32(r.GetValue(5)).ToString()));
                rows.Add(new("Database size", $"{dataMb.ToString("0.0", CultureInfo.InvariantCulture)} MB data · {logMb.ToString("0.0", CultureInfo.InvariantCulture)} MB log"));
            }
        }
        catch (Exception ex)
        {
            rows.Add(new("Database", "Could not connect: " + ex.Message));
        }
        return new("SQL Server", rows);
    }

    // ---------- Tests (only when "Run tests" is pressed) ----------

    private async Task<List<Section>> RunTestsAsync()
    {
        var speed = new List<Row>
        {
            await DbTestAsync(),
            DiskTest(),
            CpuTest(),
            await DeepSeekTestAsync(),
        };
        return new List<Section>
        {
            new("Speed", speed),
            await LocationAsync(),
        };
    }

    private async Task<Row> DbTestAsync()
    {
        const string label = "Database round trip";
        var cs = _config.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(cs)) return new(label, "Not configured");
        try
        {
            var times = new List<double>();
            for (var i = 0; i < 5; i++)
            {
                var sw = Stopwatch.StartNew();
                await using var con = new SqlConnection(cs);
                await con.OpenAsync();
                await using var cmd = new SqlCommand("SELECT 1", con);
                await cmd.ExecuteScalarAsync();
                sw.Stop();
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            return new(label,
                $"{times.Min().ToString("0.00", CultureInfo.InvariantCulture)} ms best · {times.Average().ToString("0.00", CultureInfo.InvariantCulture)} ms average",
                "5 runs; the first may include opening the connection");
        }
        catch (Exception ex)
        {
            return new(label, "Failed: " + ex.Message);
        }
    }

    private static Row DiskTest()
    {
        const string label = "Disk write and read (5 MB)";
        var path = Path.Combine(Path.GetTempPath(), "translog-disktest-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var data = new byte[5 * 1024 * 1024];
            RandomNumberGenerator.Fill(data);

            var sw = Stopwatch.StartNew();
            System.IO.File.WriteAllBytes(path, data);
            sw.Stop();
            var write = 5.0 / Math.Max(sw.Elapsed.TotalSeconds, 0.0001);

            sw.Restart();
            var back = System.IO.File.ReadAllBytes(path);
            sw.Stop();
            var read = 5.0 / Math.Max(sw.Elapsed.TotalSeconds, 0.0001);

            return new(label,
                $"write {write.ToString("0", CultureInfo.InvariantCulture)} MB/s · read {read.ToString("0", CultureInfo.InvariantCulture)} MB/s",
                "read may come from the disk cache");
        }
        catch (Exception ex)
        {
            return new(label, "Failed: " + ex.Message);
        }
        finally
        {
            try { System.IO.File.Delete(path); } catch { /* ignore */ }
        }
    }

    private static Row CpuTest()
    {
        const string label = "CPU job (SHA-256 of 64 MB, one core)";
        var buf = new byte[1024 * 1024];
        RandomNumberGenerator.Fill(buf);
        var sw = Stopwatch.StartNew();
        using (var sha = SHA256.Create())
        {
            for (var i = 0; i < 64; i++) sha.ComputeHash(buf);
        }
        sw.Stop();
        var ms = sw.Elapsed.TotalMilliseconds;
        return new(label, $"{ms.ToString("0", CultureInfo.InvariantCulture)} ms ({(64.0 / (ms / 1000.0)).ToString("0", CultureInfo.InvariantCulture)} MB/s)");
    }

    private async Task<Row> DeepSeekTestAsync()
    {
        const string label = "Internet to DeepSeek";
        try
        {
            var client = _http.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            var sw = Stopwatch.StartNew();
            using var resp = await client.GetAsync("https://api.deepseek.com/models");
            sw.Stop();
            return new(label,
                $"{sw.Elapsed.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms (answered {(int)resp.StatusCode})",
                "no API key sent, no tokens used");
        }
        catch (Exception ex)
        {
            return new(label, "Failed: " + ex.Message);
        }
    }

    private async Task<Section> LocationAsync()
    {
        var rows = new List<Row>();
        try
        {
            var client = _http.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.Add("Accept", "application/json");
            var json = await client.GetStringAsync("https://ipinfo.io/json");
            using var doc = JsonDocument.Parse(json);
            string Get(string name) =>
                doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

            rows.Add(new("Public address", Get("ip")));
            rows.Add(new("Host name", Get("hostname")));
            rows.Add(new("Place", string.Join(", ", new[] { Get("city"), Get("region"), Get("country") }.Where(s => s != ""))));
            rows.Add(new("Coordinates", Get("loc")));
            rows.Add(new("Network", Get("org")));
            rows.Add(new("Time zone there", Get("timezone")));
            rows.Add(new("Found by", "ipinfo.io (from the server's public address)"));
        }
        catch (Exception ex)
        {
            rows.Add(new("Location", "Failed: " + ex.Message));
        }
        return new("Location", rows);
    }
}

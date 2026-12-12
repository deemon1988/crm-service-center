using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;

foreach (var envPath in new[] { Path.Combine(Directory.GetCurrentDirectory(), ".env"), Path.Combine(Directory.GetCurrentDirectory(), "..", ".env") })
{
    if (!File.Exists(envPath)) continue;
    foreach (var rawLine in File.ReadAllLines(envPath))
    {
        var line = rawLine.Trim();
        if (line.Length == 0 || line.StartsWith('#')) continue;
        int eq = line.IndexOf('=');
        if (eq <= 0) continue;
        string key = line[..eq].Trim();
        string val = line[(eq + 1)..].Trim().Trim('\'', '"');
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
            Environment.SetEnvironmentVariable(key, val);
    }
    break;
}

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
var demo = builder.Configuration["CRM_DEMO"] == "1";
var connection = builder.Configuration["CRM_DB"] ?? builder.Configuration["DATABASE_URL"] ?? throw new InvalidOperationException("Set CRM_DB or DATABASE_URL");
if (Uri.TryCreate(connection, UriKind.Absolute, out var databaseUri) &&
    (databaseUri.Scheme == "postgres" || databaseUri.Scheme == "postgresql"))
{
    var credentials = databaseUri.UserInfo.Split(':', 2);
    if (credentials.Length != 2 || string.IsNullOrEmpty(databaseUri.AbsolutePath.Trim('/')))
        throw new InvalidOperationException("DATABASE_URL is not a valid PostgreSQL URL.");
    connection = new NpgsqlConnectionStringBuilder
    {
        Host = databaseUri.Host,
        Port = databaseUri.IsDefaultPort ? 5432 : databaseUri.Port,
        Database = Uri.UnescapeDataString(databaseUri.AbsolutePath.Trim('/')),
        Username = Uri.UnescapeDataString(credentials[0]),
        Password = Uri.UnescapeDataString(credentials[1]),
        SslMode = SslMode.Require
    }.ConnectionString;
}
builder.Services.AddSingleton(NpgsqlDataSource.Create(connection));
builder.Services.AddHostedService<NotificationWorker>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 12, Window = TimeSpan.FromMinutes(1) }));
});
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 27 * 1024 * 1024);
var app = builder.Build();
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    if (ctx.Request.Path.StartsWithSegments("/api"))
        ctx.Response.Headers.CacheControl = "no-store";
    try
    {
        if (ctx.Request.Path.StartsWithSegments("/api") &&
            ctx.Request.Method is not ("GET" or "HEAD" or "OPTIONS") &&
            ctx.Request.Headers["X-CRM-Request"] != "1")
            throw new CrmError(403, "Требуется заголовок запроса CRM.");
        await next();
    }
    catch (CrmError e) { await Results.Json(new { error = e.Message, current = e.Current }, statusCode: e.Status).ExecuteAsync(ctx); }
    catch (JsonException) { await Results.Json(new { error = "Некорректный JSON." }, statusCode: 400).ExecuteAsync(ctx); }
    catch (PostgresException e) when (e.SqlState.StartsWith("23") || e.SqlState.StartsWith("22"))
    { await Results.Json(new { error = "Данные нарушают ограничения. Проверьте поля и связанные записи." }, statusCode: 409).ExecuteAsync(ctx); }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();

var api = app.MapGroup("/api");
api.MapGet("/health", async (NpgsqlDataSource db) =>
{
    await using var q = await Sql.Open(db);
    return new { status = "ok", migration = await q.Value<int>("SELECT max(version) FROM schema_migrations") };
});
api.MapPost("/login", async (JsonElement body, NpgsqlDataSource db, HttpContext ctx) =>
{
    string login = Input.Text(body, "login", 80, true).ToLowerInvariant();
    string password = Input.Text(body, "password", 256, true, trim: false);
    await using var q = await Sql.Open(db);
    var row = await q.One("SELECT id,login,name,role,password,totp_enabled,totp_secret FROM staff WHERE login=$1 AND active", login);
    if (Security.Hasher.VerifyHashedPassword(login, row?.Get<string>("password") ?? Security.DummyHash, password) == PasswordVerificationResult.Failed || row is null)
        throw new CrmError(401, "Неверный логин или пароль.");
    if (row.Get<bool>("totp_enabled"))
    {
        string code = Input.Text(body, "code", 16, false);
        if (string.IsNullOrWhiteSpace(code))
            return Results.Ok(new { requiresTwoFactor = true, login });
        if (!TwoFactor.VerifyCode(row.Get<string?>("totp_secret"), code))
            throw new CrmError(401, "Неверный код двухфакторной аутентификации.");
    }
    string token = Security.Token();
    await q.Run("DELETE FROM sessions WHERE expires<=now()");
    await q.Run("INSERT INTO sessions VALUES($1,$2,now()+interval '8 hours')", Security.Hash(token), row.Get<int>("id"));
    ctx.Response.Cookies.Append("crm_session", token, new CookieOptions
    {
        HttpOnly = true, Secure = !demo, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromHours(8), Path = "/"
    });
    row.Remove("password");
    row.Remove("totp_secret");
    return Results.Ok(row);
}).RequireRateLimiting("login");
api.MapPost("/logout", async (NpgsqlDataSource db, HttpContext ctx) =>
{
    await using var q = await Sql.Open(db);
    await q.Run("DELETE FROM sessions WHERE token=$1", Security.Hash(ctx.Request.Cookies["crm_session"] ?? ""));
    ctx.Response.Cookies.Delete("crm_session", new CookieOptions { Secure = !demo, Path = "/", SameSite = SameSiteMode.Strict, HttpOnly = true });
    return Results.NoContent();
});
api.MapGet("/public/{token}", async (string token, NpgsqlDataSource db) =>
{
    if (token.Length != 64) throw new CrmError(404, "Ссылка недействительна.");
    await using var q = await Sql.Open(db);
    return await q.One("""
        SELECT id,state,deadline,updated_at,coalesce((SELECT value FROM settings WHERE key='service_contact'),'') AS service_contact
        FROM orders WHERE public_hash=$1
        """, Security.Hash(token)) ?? throw new CrmError(404, "Ссылка недействительна.");
});

var privateApi = api.MapGroup("");
privateApi.AddEndpointFilter(async (invocation, next) =>
{
    var ctx = invocation.HttpContext;
    var db = ctx.RequestServices.GetRequiredService<NpgsqlDataSource>();
    await using var q = await Sql.Open(db);
    var row = await q.One("""
        SELECT s.id,s.login,s.name,s.role,s.stock_access,s.price_access,s.totp_enabled FROM sessions a JOIN staff s ON s.id=a.staff_id
        WHERE a.token=$1 AND a.expires>now() AND s.active
        """, Security.Hash(ctx.Request.Cookies["crm_session"] ?? ""));
    if (row is null) throw new CrmError(401, "Войдите в CRM.");
    ctx.Items["actor"] = new Actor(row.Get<int>("id"), row.Get<string>("name"), row.Get<string>("role"), row.Get<string>("login"), row.Get<bool>("stock_access"), row.Get<bool>("price_access"), row.Get<bool>("totp_enabled"));
    return await next(invocation);
});
privateApi.MapGet("/me", (HttpContext ctx) => Actor.From(ctx));
privateApi.MapGet("/address-suggest", async (string? q) =>
{
    if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 3)
        return Array.Empty<string>();
    string query = q.Trim();
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    string? yaKey = Environment.GetEnvironmentVariable("CRM_YANDEX_SUGGEST_KEY");
    if (!string.IsNullOrWhiteSpace(yaKey))
    {
        try
        {
            string yaUrl = $"https://suggest-maps.yandex.ru/v1/suggest?apikey={Uri.EscapeDataString(yaKey)}&text={Uri.EscapeDataString(query)}&lang=ru&results=5";
            var doc = await http.GetFromJsonAsync<JsonElement>(yaUrl);
            if (doc.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var item in results.EnumerateArray())
                {
                    string title = item.TryGetProperty("title", out var t) && t.TryGetProperty("text", out var tt) ? tt.GetString() ?? "" : "";
                    string sub = item.TryGetProperty("subtitle", out var s) && s.TryGetProperty("text", out var st) ? st.GetString() ?? "" : "";
                    string full = string.IsNullOrWhiteSpace(sub) ? title : $"{sub}, {title}";
                    if (!string.IsNullOrWhiteSpace(full)) list.Add(full);
                }
                if (list.Count > 0) return list.ToArray();
            }
        }
        catch { }
    }
    http.DefaultRequestHeaders.UserAgent.ParseAdd("CRM-Service-Center/1.0");
    string url = $"https://nominatim.openstreetmap.org/search?format=jsonv2&countrycodes=ru&accept-language=ru&limit=5&q={Uri.EscapeDataString(query)}";
    try
    {
        var rows = await http.GetFromJsonAsync<List<JsonElement>>(url);
        return rows?.Select(r => r.TryGetProperty("display_name", out var d) ? d.GetString() ?? "" : "").Where(s => s != "").ToArray() ?? Array.Empty<string>();
    }
    catch { return Array.Empty<string>(); }
});
privateApi.MapPost("/2fa/setup", async (NpgsqlDataSource db, HttpContext ctx) =>
{
    var actor = Actor.From(ctx);
    string secret = TwoFactor.GenerateSecret();
    await using var q = await Sql.Open(db);
    await q.Run("UPDATE staff SET totp_secret=$1, totp_enabled=false WHERE id=$2", secret, actor.Id);
    return new { secret, otpauthUrl = TwoFactor.BuildOtpAuthUri(actor.Login, secret) };
});
privateApi.MapPost("/2fa/enable", async (JsonElement body, NpgsqlDataSource db, HttpContext ctx) =>
{
    var actor = Actor.From(ctx);
    string code = Input.Text(body, "code", 16, true);
    await using var q = await Sql.Open(db);
    var secret = await q.Value<string?>("SELECT totp_secret FROM staff WHERE id=$1", actor.Id);
    if (!TwoFactor.VerifyCode(secret, code))
        throw new CrmError(400, "Неверный код подтверждения.");
    await q.Run("UPDATE staff SET totp_enabled=true WHERE id=$1", actor.Id);
    return new { totpEnabled = true };
});
privateApi.MapPost("/2fa/disable", async (JsonElement body, NpgsqlDataSource db, HttpContext ctx) =>
{
    var actor = Actor.From(ctx);
    string password = Input.Text(body, "password", 256, true, trim: false);
    string code = Input.Text(body, "code", 16, true);
    await using var q = await Sql.Open(db);
    var row = await q.One("SELECT password, totp_secret, totp_enabled FROM staff WHERE id=$1", actor.Id)
        ?? throw new CrmError(404, "Пользователь не найден.");
    if (Security.Hasher.VerifyHashedPassword(actor.Login, row.Get<string>("password"), password) == PasswordVerificationResult.Failed)
        throw new CrmError(401, "Неверный пароль.");
    if (row.Get<bool>("totp_enabled") && !TwoFactor.VerifyCode(row.Get<string?>("totp_secret"), code))
        throw new CrmError(400, "Неверный код двухфакторной аутентификации.");
    await q.Run("UPDATE staff SET totp_enabled=false, totp_secret=NULL WHERE id=$1", actor.Id);
    return new { totpEnabled = false };
});
Orders.Map(privateApi);
Catalog.Map(privateApi, demo);
app.Map("/api/{**path}", () => Results.NotFound(new { error = "Действие не найдено." }));
app.MapFallbackToFile("index.html");

if (demo)
{
    await using var q = await Sql.Open(app.Services.GetRequiredService<NpgsqlDataSource>());
    var password = builder.Configuration["CRM_DEMO_PASSWORD"];
    if (!string.IsNullOrWhiteSpace(password))
    {
        foreach (var user in new[] {
            ("admin","Анна Волкова","admin",""), ("manager","Мария Орлова","manager",""),
            ("manager2","Иван Беляев","manager",""), ("tech","Дмитрий Соколов","tech","Ноутбук"),
            ("tech2","Олег Серов","tech","Ноутбук") })
        {
            await q.Run("INSERT INTO staff(login,name,role,specialty,password,stock_access) VALUES($1,$2,$3,$4,$5,$3='manager') ON CONFLICT(login) DO NOTHING",
                user.Item1,user.Item2,user.Item3,user.Item4,Security.Hasher.HashPassword(user.Item1,password));
        }
        await q.Run("INSERT INTO services(code,name,category,unit,price) VALUES('DEMO-01','Диагностика (учебная)','Диагностика','шт',3000),('DEMO-02','Гарантийная работа (учебная)','Ремонт','шт',0) ON CONFLICT(code) DO NOTHING");
        await q.Run("INSERT INTO products(sku,name,unit,retail,purchase) VALUES('DEMO-P1','Модуль питания (учебный)','шт',500,250) ON CONFLICT(sku) DO NOTHING");
        await q.Run("INSERT INTO settings VALUES('service_name','Учебный сервисный центр'),('service_terms','Демонстрационная квитанция. Условия ремонта утверждает сервисный центр.'),('service_contact','Учебный сервис'),('demo_seeded','1') ON CONFLICT(key) DO NOTHING");
    }
}
else
{
    await using var q = await Sql.Open(app.Services.GetRequiredService<NpgsqlDataSource>());
    if (await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM settings WHERE key='demo_seeded')"))
        throw new InvalidOperationException("The demonstration database cannot be used with production settings.");
    var password = builder.Configuration["CRM_BOOTSTRAP_PASSWORD"];
    if (!string.IsNullOrEmpty(password))
    {
        if (password.Length < 14) throw new InvalidOperationException("CRM_BOOTSTRAP_PASSWORD must contain at least 14 characters.");
        await q.Run("INSERT INTO staff(login,name,role,password) SELECT 'admin','Руководитель','admin',$1 WHERE NOT EXISTS(SELECT 1 FROM staff) ON CONFLICT DO NOTHING", Security.Hasher.HashPassword("admin",password));
    }
}
app.Run();

record Actor(int Id, string Name, string Role, string Login, bool StockAccess, bool PriceAccess, bool TotpEnabled = false)
{
    public static Actor From(HttpContext context) => (Actor)context.Items["actor"]!;
    public void Stock() { if (Role!="admin" && !(Role=="manager" && StockAccess)) throw new CrmError(403,"??? ?????????? ?? ????????? ????????."); }
    public void Prices() { if (Role!="admin" && !(Role=="manager" && PriceAccess)) throw new CrmError(403,"??? ?????????? ?? ????????? ??????."); }
    public void Allow(params string[] roles)
    {
        if (!roles.Contains(Role)) throw new CrmError(403, "Недостаточно прав для действия.");
    }
}
class CrmError(int status, string message, object? current = null) : Exception(message)
{
    public int Status { get; } = status;
    public object? Current { get; } = current;
}
static class Security
{
    public static readonly PasswordHasher<string> Hasher = new(Microsoft.Extensions.Options.Options.Create(
        new PasswordHasherOptions { IterationCount = 210_000 }));
    public static readonly string DummyHash = Hasher.HashPassword("", Token());
    public static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    public static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
}
sealed class Row : Dictionary<string, object?>
{
    public T Get<T>(string name) => this[name] is T value ? value : default!;
}
sealed class Sql(NpgsqlConnection connection) : IAsyncDisposable
{
    private NpgsqlTransaction? transaction;
    public static async Task<Sql> Open(NpgsqlDataSource db) => new(await db.OpenConnectionAsync());
    public async Task Begin() => transaction = await connection.BeginTransactionAsync();
    public async Task Commit() => await transaction!.CommitAsync();
    private NpgsqlCommand Command(string statement, object?[] parameters)
    {
        var cmd = new NpgsqlCommand(statement, connection, transaction);
        foreach (var p in parameters) cmd.Parameters.Add(new NpgsqlParameter { Value = p ?? DBNull.Value });
        return cmd;
    }
    public async Task<int> Run(string statement, params object?[] parameters)
    {
        await using var cmd = Command(statement,parameters);
        return await cmd.ExecuteNonQueryAsync();
    }
    public async Task<T> Value<T>(string statement, params object?[] parameters)
    {
        await using var cmd = Command(statement,parameters);
        return await cmd.ExecuteScalarAsync() is T value ? value : default!;
    }
    public async Task<List<Row>> Rows(string statement, params object?[] parameters)
    {
        await using var cmd = Command(statement,parameters);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<Row>();
        while (await reader.ReadAsync())
        {
            var row = new Row();
            for (int i=0; i<reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }
    public async Task<Row?> One(string statement, params object?[] parameters) => (await Rows(statement, parameters)).FirstOrDefault();
    public async ValueTask DisposeAsync()
    {
        if (transaction is not null) await transaction.DisposeAsync();
        await connection.DisposeAsync();
    }
}
static class Input
{
    public static JsonElement Field(JsonElement data, string key) => data.ValueKind == JsonValueKind.Object && data.TryGetProperty(key, out var value) ? value : default;
    public static string Text(JsonElement data, string key, int max=1000, bool required=false, bool trim=true)
    {
        var field = Field(data,key);
        if (field.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String))
            throw new CrmError(400,$"Поле «{key}» должно содержать текст.");
        string value = field.ValueKind == JsonValueKind.String ? field.GetString()! : "";
        if(trim) value = value.Trim();
        if ((required && string.IsNullOrWhiteSpace(value)) || value.Length>max || value.Contains('\0'))
            throw new CrmError(400,$"Проверьте поле «{key}» (до {max} символов).");
        return value;
    }
    public static string Choice(JsonElement data,string key,params string[] choices)
    {
        var value=Text(data,key,80,true);
        if(!choices.Contains(value)) throw new CrmError(400,$"Недопустимое значение «{key}».");
        return value;
    }
    public static bool Flag(JsonElement data,string key) => Field(data,key).ValueKind == JsonValueKind.True;
    public static int? Id(JsonElement data,string key,bool required=false)
    {
        var value=Field(data,key);
        if(value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null && !required) return null;
        if(value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int id) && id>0) return id;
        throw new CrmError(400,$"Укажите корректное значение «{key}».");
    }
    public static decimal Number(JsonElement data,string key,decimal min=0,decimal max=99999999,int scale=2)
    {
        var value=Field(data,key);
        if(value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal d) &&
            d>=min && d<=max && decimal.Round(d,scale)==d) return d;
        throw new CrmError(400,$"Некорректное число «{key}».");
    }
    public static DateTime? Date(JsonElement data,string key,bool required=false)
    {
        var value=Text(data,key,40,required);
        if(value=="") return null;
        if(DateTimeOffset.TryParse(value,System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var dt)) return dt.UtcDateTime;
        throw new CrmError(400,$"Некорректная дата «{key}».");
    }
    public static Guid GuidField(JsonElement data,string key) =>
        Guid.TryParse(Text(data,key,40,true),out var id) ? id : throw new CrmError(400,$"Некорректный идентификатор «{key}».");
    public static string Phone(string raw)
    {
        var digits = new string(raw.Where(c => c is >= '0' and <= '9').ToArray());
        if (raw.Any(c => !(char.IsAsciiDigit(c) || "+ ()-".Contains(c))) || raw.Count(c=>c=='+')>1 || (raw.Contains('+') && !raw.StartsWith('+')))
            throw new CrmError(400,"???????????? ?????? ????????.");
        if (digits.Length==11 && digits[0]=='8' && !raw.StartsWith('+')) return "+7"+digits[1..];
        if (digits.Length==11 && digits[0]=='7') return "+"+digits;
        if (!raw.StartsWith('+') || digits.Length is < 8 or > 15 || digits[0]=='0' ||
            raw.Any(c => !(char.IsAsciiDigit(c) || "+ ()-".Contains(c))) || raw.Count(c=>c=='+')!=1)
            throw new CrmError(400,"Введите телефон в международном формате или российский номер с 8.");
        return "+"+digits;
    }
}

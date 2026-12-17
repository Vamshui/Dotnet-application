using System.Text.Json;
using Frontend;

var builder = WebApplication.CreateBuilder(args);

if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
    builder.WebHost.UseUrls($"http://+:{port}");

var apiUrl = Environment.GetEnvironmentVariable("API_URL") ?? "http://localhost:4000";
// Platforms sometimes provide a bare host:port; HttpClient needs a scheme.
if (!apiUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
    !apiUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
    apiUrl = "http://" + apiUrl;

builder.Services.AddRazorPages();
builder.Services.AddHttpContextAccessor();
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(o =>
{
    o.Cookie.HttpOnly = true;
    o.Cookie.IsEssential = true;
    o.IdleTimeout = TimeSpan.FromHours(2);
});
builder.Services.AddScoped<CartService>();
builder.Services.AddHttpClient<ApiClient>(c =>
{
    c.BaseAddress = new Uri(apiUrl.TrimEnd('/') + "/");
    c.Timeout = TimeSpan.FromSeconds(15);
});

var app = builder.Build();

app.Logger.LogInformation("Using API_URL {ApiUrl}", apiUrl);

app.UseStaticFiles();
app.UseRouting();
app.UseSession();
app.MapRazorPages();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

// Shows whether the frontend can reach the API and whether the API can reach the database.
app.MapGet("/diag", async (ApiClient api) =>
{
    async Task<object> Probe(string path)
    {
        try
        {
            var res = await api.Http.GetAsync(path);
            var body = await res.Content.ReadAsStringAsync();
            return new { path, status = (int)res.StatusCode, body = body.Length > 300 ? body[..300] : body };
        }
        catch (Exception ex)
        {
            return new { path, status = 0, body = ex.GetType().Name + ": " + ex.Message };
        }
    }

    return Results.Json(new
    {
        apiUrl,
        apiUrlFromEnv = Environment.GetEnvironmentVariable("API_URL") is not null,
        checks = new[] { await Probe("health"), await Probe("health/db"), await Probe("api/menu?category=none") }
    });
});

app.Run();

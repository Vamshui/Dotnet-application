using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var databaseUrl = Environment.GetEnvironmentVariable("DATABASE_URL")
    ?? "postgres://postgres:postgres@localhost:5432/foodapp";
builder.Services.AddSingleton(NpgsqlDataSource.Create(ToConnectionString(databaseUrl)));
var dbTarget = new NpgsqlConnectionStringBuilder(ToConnectionString(databaseUrl));

// Hosting platforms usually tell the app which port to listen on via PORT.
if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
    builder.WebHost.UseUrls($"http://+:{port}");

var app = builder.Build();

app.Logger.LogInformation("Database target {Host}:{Port}/{Database}", dbTarget.Host, dbTarget.Port, dbTarget.Database);

// Init runs after the server is listening so /health responds while the database is still starting.
app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
{
    try { await Database.InitAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), app.Logger); }
    catch (Exception ex) { app.Logger.LogError(ex, "Database initialization failed"); }
}));

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapGet("/health/db", async (NpgsqlDataSource db) =>
{
    try
    {
        await using var cmd = db.CreateCommand("SELECT COUNT(*) FROM menu_items");
        return Results.Ok(new { database = "ok", menuItems = (long)(await cmd.ExecuteScalarAsync())! });
    }
    catch (Exception ex)
    {
        return Results.Json(new { database = "error", error = ex.GetType().Name + ": " + ex.Message }, statusCode: 503);
    }
});

app.MapGet("/api/menu", async (NpgsqlDataSource db, string? category) =>
{
    await using var cmd = db.CreateCommand(
        "SELECT id, name, description, category, price, image_url FROM menu_items " +
        "WHERE @cat::text IS NULL OR category = @cat ORDER BY category, name");
    cmd.Parameters.AddWithValue("cat", (object?)category ?? DBNull.Value);
    return Results.Ok(await ReadMenu(cmd));
});

app.MapGet("/api/menu/{id:int}", async (NpgsqlDataSource db, int id) =>
{
    await using var cmd = db.CreateCommand(
        "SELECT id, name, description, category, price, image_url FROM menu_items WHERE id = @id");
    cmd.Parameters.AddWithValue("id", id);
    var items = await ReadMenu(cmd);
    return items.Count == 0 ? Results.NotFound() : Results.Ok(items[0]);
});

app.MapPost("/api/orders", async (NpgsqlDataSource db, CreateOrderRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.CustomerName) || string.IsNullOrWhiteSpace(req.Phone) ||
        string.IsNullOrWhiteSpace(req.Address) || req.Items is not { Count: > 0 } ||
        req.Items.Any(i => i.Quantity < 1 || i.Quantity > 50))
        return Results.BadRequest(new { error = "Name, phone, address and at least one valid item are required." });

    await using var conn = await db.OpenConnectionAsync();
    await using var tx = await conn.BeginTransactionAsync();

    var ids = req.Items.Select(i => i.MenuItemId).Distinct().ToArray();
    var prices = new Dictionary<int, decimal>();
    await using (var priceCmd = new NpgsqlCommand("SELECT id, price FROM menu_items WHERE id = ANY(@ids)", conn, tx))
    {
        priceCmd.Parameters.AddWithValue("ids", ids);
        await using var r = await priceCmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) prices[r.GetInt32(0)] = r.GetDecimal(1);
    }
    if (prices.Count != ids.Length)
        return Results.BadRequest(new { error = "One or more menu items do not exist." });

    var total = req.Items.Sum(i => prices[i.MenuItemId] * i.Quantity);

    int orderId;
    await using (var orderCmd = new NpgsqlCommand(
        "INSERT INTO orders (customer_name, phone, address, total) VALUES (@n, @p, @a, @t) RETURNING id", conn, tx))
    {
        orderCmd.Parameters.AddWithValue("n", req.CustomerName.Trim());
        orderCmd.Parameters.AddWithValue("p", req.Phone.Trim());
        orderCmd.Parameters.AddWithValue("a", req.Address.Trim());
        orderCmd.Parameters.AddWithValue("t", total);
        orderId = (int)(await orderCmd.ExecuteScalarAsync())!;
    }

    foreach (var item in req.Items)
    {
        await using var itemCmd = new NpgsqlCommand(
            "INSERT INTO order_items (order_id, menu_item_id, quantity, unit_price) VALUES (@o, @m, @q, @u)", conn, tx);
        itemCmd.Parameters.AddWithValue("o", orderId);
        itemCmd.Parameters.AddWithValue("m", item.MenuItemId);
        itemCmd.Parameters.AddWithValue("q", item.Quantity);
        itemCmd.Parameters.AddWithValue("u", prices[item.MenuItemId]);
        await itemCmd.ExecuteNonQueryAsync();
    }

    await tx.CommitAsync();
    return Results.Created($"/api/orders/{orderId}", new OrderConfirmation(orderId, total));
});

app.MapGet("/api/orders/{id:int}", async (NpgsqlDataSource db, int id) =>
{
    await using var cmd = db.CreateCommand(
        "SELECT id, customer_name, address, total, status, created_at FROM orders WHERE id = @id");
    cmd.Parameters.AddWithValue("id", id);
    await using var r = await cmd.ExecuteReaderAsync();
    if (!await r.ReadAsync()) return Results.NotFound();
    return Results.Ok(new
    {
        id = r.GetInt32(0),
        customerName = r.GetString(1),
        address = r.GetString(2),
        total = r.GetDecimal(3),
        status = r.GetString(4),
        createdAt = r.GetDateTime(5)
    });
});

app.Run();

static async Task<List<MenuItem>> ReadMenu(NpgsqlCommand cmd)
{
    var list = new List<MenuItem>();
    await using var r = await cmd.ExecuteReaderAsync();
    while (await r.ReadAsync())
        list.Add(new MenuItem(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetDecimal(4), r.GetString(5)));
    return list;
}

// Accepts either a postgres:// URL or a regular Npgsql connection string.
static string ToConnectionString(string value)
{
    if (!value.StartsWith("postgres://") && !value.StartsWith("postgresql://")) return value;
    var uri = new Uri(value);
    var userInfo = uri.UserInfo.Split(':', 2);
    return new NpgsqlConnectionStringBuilder
    {
        Host = uri.Host,
        Port = uri.Port > 0 ? uri.Port : 5432,
        Username = Uri.UnescapeDataString(userInfo[0]),
        Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
        Database = uri.AbsolutePath.TrimStart('/')
    }.ConnectionString;
}

record MenuItem(int Id, string Name, string Description, string Category, decimal Price, string ImageUrl);
record OrderLine(int MenuItemId, int Quantity);
record CreateOrderRequest(string CustomerName, string Phone, string Address, List<OrderLine> Items);
record OrderConfirmation(int OrderId, decimal Total);

static class Database
{
    public static async Task InitAsync(NpgsqlDataSource db, ILogger logger)
    {
        // The database container may still be starting, so retry for a while.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var cmd = db.CreateCommand(Schema);
                await cmd.ExecuteNonQueryAsync();
                break;
            }
            catch (Exception ex) when (attempt < 30)
            {
                logger.LogWarning("Database not ready ({Message}). Retrying {Attempt}/30...", ex.Message, attempt);
                await Task.Delay(2000);
            }
        }

        await using var count = db.CreateCommand("SELECT COUNT(*) FROM menu_items");
        if ((long)(await count.ExecuteScalarAsync())! > 0)
        {
            // Keep image URLs of already-seeded databases in sync with the seed data.
            foreach (var (name, _, _, _, img) in Seed)
            {
                await using var upd = db.CreateCommand("UPDATE menu_items SET image_url = @i WHERE name = @n AND image_url <> @i");
                upd.Parameters.AddWithValue("n", name);
                upd.Parameters.AddWithValue("i", img);
                await upd.ExecuteNonQueryAsync();
            }
            return;
        }

        foreach (var (name, desc, cat, price, img) in Seed)
        {
            await using var cmd = db.CreateCommand(
                "INSERT INTO menu_items (name, description, category, price, image_url) VALUES (@n, @d, @c, @p, @i)");
            cmd.Parameters.AddWithValue("n", name);
            cmd.Parameters.AddWithValue("d", desc);
            cmd.Parameters.AddWithValue("c", cat);
            cmd.Parameters.AddWithValue("p", price);
            cmd.Parameters.AddWithValue("i", img);
            await cmd.ExecuteNonQueryAsync();
        }
        logger.LogInformation("Seeded {Count} menu items.", Seed.Length);
    }

    const string Schema = """
        CREATE TABLE IF NOT EXISTS menu_items (
            id SERIAL PRIMARY KEY,
            name TEXT NOT NULL,
            description TEXT NOT NULL,
            category TEXT NOT NULL,
            price NUMERIC(10,2) NOT NULL,
            image_url TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS orders (
            id SERIAL PRIMARY KEY,
            customer_name TEXT NOT NULL,
            phone TEXT NOT NULL,
            address TEXT NOT NULL,
            total NUMERIC(10,2) NOT NULL,
            status TEXT NOT NULL DEFAULT 'Received',
            created_at TIMESTAMP NOT NULL DEFAULT (now() at time zone 'utc')
        );
        CREATE TABLE IF NOT EXISTS order_items (
            id SERIAL PRIMARY KEY,
            order_id INT NOT NULL REFERENCES orders(id),
            menu_item_id INT NOT NULL REFERENCES menu_items(id),
            quantity INT NOT NULL,
            unit_price NUMERIC(10,2) NOT NULL
        );
        """;

    static readonly (string, string, string, decimal, string)[] Seed =
    [
        ("Hyderabadi Chicken Biryani", "Fragrant basmati rice layered with spiced chicken, slow-cooked dum style.", "Main Course", 250m, "https://images.unsplash.com/photo-1563379091339-03b21ab4a4f8?w=600"),
        ("Paneer Butter Masala", "Soft paneer cubes in a rich, creamy tomato-butter gravy.", "Main Course", 220m, "https://images.unsplash.com/photo-1631452180519-c014fe946bc7?w=600"),
        ("Butter Chicken", "Tandoori chicken simmered in a velvety tomato and cashew sauce.", "Main Course", 280m, "https://images.unsplash.com/photo-1603894584373-5ac82b2ae398?w=600"),
        ("Veg Fried Rice", "Wok-tossed rice with crunchy vegetables and soy.", "Main Course", 160m, "https://images.unsplash.com/photo-1603133872878-684f208fb84b?w=600"),
        ("Masala Dosa", "Crispy rice crepe filled with spiced potato, served with chutneys and sambar.", "Breakfast", 90m, "https://images.unsplash.com/photo-1668236543090-82eba5ee5976?w=600"),
        ("Idli Sambar", "Steamed rice cakes with piping hot sambar and coconut chutney.", "Breakfast", 70m, "https://images.unsplash.com/photo-1589301760014-d929f3979dbc?w=600"),
        ("Samosa (2 pcs)", "Golden pastry stuffed with spiced potatoes and peas.", "Starters", 50m, "https://images.unsplash.com/photo-1601050690597-df0568f70950?w=600"),
        ("Chicken 65", "Spicy, deep-fried South Indian style chicken bites.", "Starters", 190m, "https://images.unsplash.com/photo-1610057099443-fde8c4d50f91?w=600"),
        ("Paneer Tikka", "Char-grilled marinated paneer with peppers and onion.", "Starters", 200m, "https://images.unsplash.com/photo-1567188040759-fb8a883dc6d8?w=600"),
        ("Gulab Jamun (2 pcs)", "Warm milk dumplings soaked in rose-cardamom syrup.", "Desserts", 80m, "/images/gulab-jamun.jpg"),
        ("Rasmalai", "Soft cheese patties in chilled saffron milk.", "Desserts", 110m, "https://images.unsplash.com/photo-1666190092159-3171cf0fbb12?w=600"),
        ("Masala Chai", "Aromatic spiced Indian tea brewed with milk.", "Drinks", 30m, "https://images.unsplash.com/photo-1561336313-0bd5e0b27ec8?w=600"),
        ("Mango Lassi", "Thick, chilled yogurt drink blended with ripe mango.", "Drinks", 90m, "https://images.unsplash.com/photo-1527661591475-527312dd65f5?w=600"),
    ];
}

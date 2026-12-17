using System.Net.Http.Json;
using System.Text.Json;

namespace Frontend;

public record MenuItem(int Id, string Name, string Description, string Category, decimal Price, string ImageUrl);
public record CartLine(int MenuItemId, string Name, decimal Price, int Quantity);
public record OrderLine(int MenuItemId, int Quantity);
public record CreateOrderRequest(string CustomerName, string Phone, string Address, List<OrderLine> Items);
public record OrderConfirmation(int OrderId, decimal Total);

public class ApiClient(HttpClient http)
{
    public HttpClient Http => http;

    public async Task<List<MenuItem>> GetMenuAsync(string? category = null)
    {
        var url = string.IsNullOrEmpty(category) ? "api/menu" : $"api/menu?category={Uri.EscapeDataString(category)}";
        return await http.GetFromJsonAsync<List<MenuItem>>(url) ?? [];
    }

    public async Task<MenuItem?> GetItemAsync(int id)
    {
        var res = await http.GetAsync($"api/menu/{id}");
        return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<MenuItem>() : null;
    }

    public async Task<(OrderConfirmation? Order, string? Error)> PlaceOrderAsync(CreateOrderRequest request)
    {
        var res = await http.PostAsJsonAsync("api/orders", request);
        if (res.IsSuccessStatusCode)
            return (await res.Content.ReadFromJsonAsync<OrderConfirmation>(), null);
        return (null, "Could not place the order. Please check your details and try again.");
    }
}

public class CartService(IHttpContextAccessor accessor)
{
    const string Key = "cart";
    ISession Session => accessor.HttpContext!.Session;

    public List<CartLine> Get()
    {
        var json = Session.GetString(Key);
        return json is null ? [] : JsonSerializer.Deserialize<List<CartLine>>(json) ?? [];
    }

    public int Count => Get().Sum(l => l.Quantity);

    public void Add(MenuItem item)
    {
        var cart = Get();
        var i = cart.FindIndex(l => l.MenuItemId == item.Id);
        if (i >= 0) cart[i] = cart[i] with { Quantity = Math.Min(50, cart[i].Quantity + 1) };
        else cart.Add(new CartLine(item.Id, item.Name, item.Price, 1));
        Save(cart);
    }

    public void SetQuantity(int menuItemId, int quantity)
    {
        var cart = Get();
        cart.RemoveAll(l => l.MenuItemId == menuItemId);
        if (quantity > 0)
        {
            var original = Get().FirstOrDefault(l => l.MenuItemId == menuItemId);
            if (original is not null) cart.Add(original with { Quantity = Math.Min(50, quantity) });
        }
        Save(cart.OrderBy(l => l.Name).ToList());
    }

    public void Clear() => Session.Remove(Key);

    void Save(List<CartLine> cart) => Session.SetString(Key, JsonSerializer.Serialize(cart));
}

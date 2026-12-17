using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Frontend.Pages;

public class CartModel(ApiClient api, CartService cart, ILogger<CartModel> logger) : PageModel
{
    public List<CartLine> Lines { get; private set; } = [];
    public decimal Total => Lines.Sum(l => l.Price * l.Quantity);
    public string? Error { get; private set; }
    public string? CustomerName { get; private set; }
    public string? Phone { get; private set; }
    public string? Address { get; private set; }

    public void OnGet() => Lines = cart.Get();

    public IActionResult OnPostUpdate(int id, int quantity)
    {
        cart.SetQuantity(id, quantity);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostPlaceAsync(string customerName, string phone, string address)
    {
        Lines = cart.Get();
        (CustomerName, Phone, Address) = (customerName, phone, address);
        if (Lines.Count == 0) return RedirectToPage();

        try
        {
            var request = new CreateOrderRequest(customerName, phone, address,
                Lines.Select(l => new OrderLine(l.MenuItemId, l.Quantity)).ToList());
            var (order, error) = await api.PlaceOrderAsync(request);
            if (order is null)
            {
                Error = error;
                return Page();
            }
            cart.Clear();
            return RedirectToPage("Order", new { id = order.OrderId, total = order.Total });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to place order");
            Error = "We couldn't reach the kitchen. Please try again.";
            return Page();
        }
    }
}

using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Frontend.Pages;

public class OrderModel : PageModel
{
    public int Id { get; private set; }
    public decimal Total { get; private set; }

    public void OnGet(int id, decimal total) => (Id, Total) = (id, total);
}

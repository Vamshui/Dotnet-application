using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Frontend.Pages;

public class IndexModel(ApiClient api, CartService cart, ILogger<IndexModel> logger) : PageModel
{
    public List<MenuItem> Items { get; private set; } = [];
    public List<string> Categories { get; private set; } = [];
    public string? Category { get; private set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync(string? category)
    {
        Category = string.IsNullOrWhiteSpace(category) ? null : category;
        try
        {
            var all = await api.GetMenuAsync();
            Categories = all.Select(i => i.Category).Distinct().Order().ToList();
            Items = Category is null ? all : all.Where(i => i.Category == Category).ToList();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load menu from API");
            Error = "The menu is unavailable right now. Please try again shortly.";
        }
    }

    public async Task<IActionResult> OnPostAddAsync(int id, string? category)
    {
        var item = await api.GetItemAsync(id);
        if (item is not null) cart.Add(item);
        return RedirectToPage(new { category });
    }
}

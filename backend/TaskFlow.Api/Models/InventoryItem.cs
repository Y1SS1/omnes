namespace TaskFlow.Api.Models;

// A product tracked in the user's own inventory, private per account.
public class InventoryItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public int InitialQuantity { get; set; } = 1;
    public int MinStock { get; set; }
    public string Unit { get; set; } = "unidades";
    public decimal UnitPrice { get; set; }
    public string? Notes { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

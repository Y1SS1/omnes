using TaskFlow.Api.Dtos;

namespace TaskFlow.Api.Services;

public record InventoryIntent(
    InventoryActionKind Action,
    string? Search = null,
    string? Category = null,
    bool LowStockOnly = false,
    bool SortByLowest = false,
    int? MaxQuantity = null,
    string? Name = null,
    int? Quantity = null,
    int? InitialQuantity = null,
    int? MinStock = null,
    string? Unit = null,
    decimal? UnitPrice = null,
    string? Notes = null,
    int? Delta = null);

public interface IInventoryAssistant
{
    Task<InventoryIntent> InterpretAsync(
        string question, IReadOnlyList<string> existingCategories, CancellationToken cancellationToken = default);

    Task<string> FormatAnswerAsync(
        string question,
        IReadOnlyList<InventoryItemDto> items,
        InventorySummaryDto? summary,
        CancellationToken cancellationToken = default);
}

public class InventoryAssistantException : Exception
{
    public InventoryAssistantException(string message, Exception? innerException = null) : base(message, innerException) { }
}

namespace TaskFlow.Api.Dtos;

public enum InventoryStockStatus
{
    Ok,
    LowStock,
    OutOfStock,
}

public record InventoryItemDto(
    Guid Id,
    string Name,
    string Category,
    int Quantity,
    int InitialQuantity,
    int MinStock,
    string Unit,
    decimal UnitPrice,
    string? Notes,
    int RemainingPercent,
    InventoryStockStatus Status,
    bool IsLowStock,
    DateTime UpdatedAt);

public record InventoryCategorySummaryDto(
    string Category,
    int ProductCount,
    int TotalUnits,
    decimal TotalValue,
    int LowStockCount,
    int OutOfStockCount);

public record InventorySummaryDto(
    int ProductCount,
    int TotalUnits,
    decimal TotalValue,
    int LowStockCount,
    int OutOfStockCount,
    IReadOnlyList<InventoryCategorySummaryDto> ByCategory);

public record InventoryListResponseDto(
    IReadOnlyList<InventoryItemDto> Items,
    InventorySummaryDto Summary);

public record UpsertInventoryItemRequest(
    string? Name,
    string? Category,
    int Quantity,
    int MinStock = 0,
    decimal UnitPrice = 0,
    string? Notes = null,
    int? InitialQuantity = null,
    string? Unit = null);

public record AdjustStockRequest(int Delta);

public enum InventoryImportPriceSource
{
    Estimated,
    AiQuote,
}

public record ImportProjectInventoryResultDto(
    int ImportedCount,
    int SkippedCount,
    IReadOnlyList<InventoryItemDto> Items,
    int AiPricedCount = 0);

public enum InventoryActionKind
{
    List,
    Summary,
    Create,
    Update,
    AdjustStock,
    Delete,
    Unknown,
}

public record InventoryAskRequest(string? Question);

public record InventoryProposalDto(
    InventoryActionKind Action,
    string Summary,
    Guid? ItemId,
    string? Name,
    string? Category,
    int? Quantity,
    int? InitialQuantity,
    int? MinStock,
    string? Unit,
    decimal? UnitPrice,
    string? Notes,
    int? Delta);

public record InventoryAskResponseDto(
    string Message,
    IReadOnlyList<InventoryItemDto>? Items,
    InventorySummaryDto? Summary,
    InventoryProposalDto? Proposal,
    int RemainingToday);

public record InventoryApplyRequest(
    InventoryActionKind Action,
    Guid? ItemId,
    string? Name,
    string? Category,
    int? Quantity,
    int? InitialQuantity,
    int? MinStock,
    string? Unit,
    decimal? UnitPrice,
    string? Notes,
    int? Delta);

public record InventoryApplyResponseDto(
    string Message,
    InventoryItemDto? Item);

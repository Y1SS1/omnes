using System.ComponentModel;
using ModelContextProtocol.Server;
using TaskFlow.Api.Dtos;

namespace TaskFlow.Api.Services;

// Read-only MCP tools exposed at /mcp (protected by JWT). Write actions are intentionally
// excluded here: changes only happen inside the app with explicit user confirmation.
[McpServerToolType]
public class InventoryMcpTools
{
    private readonly InventoryService _inventory;
    private readonly CurrentUserService _currentUser;

    public InventoryMcpTools(InventoryService inventory, CurrentUserService currentUser)
    {
        _inventory = inventory;
        _currentUser = currentUser;
    }

    [McpServerTool(
        Name = "listar_inventario",
        Title = "Listar inventario",
        ReadOnly = true,
        Idempotent = true,
        Destructive = false,
        OpenWorld = false)]
    [Description("Lista los productos del inventario del usuario autenticado, con filtros opcionales por texto, categoría o solo stock bajo.")]
    public Task<IReadOnlyList<InventoryItemDto>> ListInventoryAsync(
        [Description("Texto opcional para buscar por nombre, categoría o notas.")] string? busqueda = null,
        [Description("Nombre opcional de la categoría para filtrar.")] string? categoria = null,
        [Description("Si es true, devuelve solo productos agotados o con stock igual o menor al mínimo.")] bool soloStockBajo = false,
        CancellationToken cancellationToken = default) =>
        _inventory.ListAsync(_currentUser.UserId, busqueda, categoria, soloStockBajo, maxQuantity: null, cancellationToken);

    [McpServerTool(
        Name = "resumen_inventario",
        Title = "Resumen del inventario",
        ReadOnly = true,
        Idempotent = true,
        Destructive = false,
        OpenWorld = false)]
    [Description("Devuelve el resumen del inventario del usuario autenticado: cantidad de productos, unidades totales, valor total, desglose por categoría y alertas de stock bajo.")]
    public Task<InventorySummaryDto> GetInventorySummaryAsync(
        [Description("Nombre opcional de una categoría para resumir solo esa categoría.")] string? categoria = null,
        CancellationToken cancellationToken = default) =>
        _inventory.GetSummaryAsync(_currentUser.UserId, categoria, cancellationToken);
}

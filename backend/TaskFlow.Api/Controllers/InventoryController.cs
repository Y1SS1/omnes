using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Dtos;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/inventory")]
public class InventoryController : ControllerBase
{
    public const int MaxInventoryQueriesPerDay = 30;
    public const int MaxQuestionLength = 400;

    private readonly AppDbContext _db;
    private readonly CurrentUserService _currentUser;
    private readonly InventoryService _inventory;
    private readonly IInventoryAssistant _assistant;

    public InventoryController(
        AppDbContext db,
        CurrentUserService currentUser,
        InventoryService inventory,
        IInventoryAssistant assistant)
    {
        _db = db;
        _currentUser = currentUser;
        _inventory = inventory;
        _assistant = assistant;
    }

    [HttpGet]
    public async Task<ActionResult<InventoryListResponseDto>> List(
        [FromQuery] string? search = null,
        [FromQuery] string? category = null,
        [FromQuery] bool lowStockOnly = false,
        CancellationToken cancellationToken = default)
    {
        var result = await _inventory.GetListWithSummaryAsync(
            _currentUser.UserId, search, category, lowStockOnly, cancellationToken);
        return Ok(result);
    }

    [HttpGet("summary")]
    public async Task<ActionResult<InventorySummaryDto>> Summary(
        [FromQuery] string? category = null, CancellationToken cancellationToken = default)
    {
        var summary = await _inventory.GetSummaryAsync(_currentUser.UserId, category, cancellationToken);
        return Ok(summary);
    }

    [HttpPost]
    public async Task<ActionResult<InventoryItemDto>> Create(
        UpsertInventoryItemRequest req, CancellationToken cancellationToken = default)
    {
        var result = await _inventory.CreateAsync(_currentUser.UserId, req, cancellationToken);
        if (!result.Succeeded) return BadRequest(result.Error);
        return Created($"/api/inventory/{result.Value!.Id}", result.Value);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<InventoryItemDto>> Update(
        Guid id, UpsertInventoryItemRequest req, CancellationToken cancellationToken = default)
    {
        var result = await _inventory.UpdateAsync(_currentUser.UserId, id, req, cancellationToken);
        if (result.NotFound) return NotFound();
        if (!result.Succeeded) return BadRequest(result.Error);
        return Ok(result.Value);
    }

    [HttpPatch("{id:guid}/stock")]
    public async Task<ActionResult<InventoryItemDto>> AdjustStock(
        Guid id, AdjustStockRequest req, CancellationToken cancellationToken = default)
    {
        var result = await _inventory.AdjustStockAsync(_currentUser.UserId, id, req.Delta, cancellationToken);
        if (result.NotFound) return NotFound();
        if (!result.Succeeded) return BadRequest(result.Error);
        return Ok(result.Value);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await _inventory.DeleteAsync(_currentUser.UserId, id, cancellationToken);
        if (result.NotFound) return NotFound();
        return NoContent();
    }

    [HttpPost("import-project/{projectId:guid}")]
    public async Task<ActionResult<ImportProjectInventoryResultDto>> ImportFromProject(
        Guid projectId,
        [FromQuery] InventoryImportPriceSource priceSource = InventoryImportPriceSource.Estimated,
        CancellationToken cancellationToken = default)
    {
        var result = await _inventory.ImportFromProjectAsync(_currentUser.UserId, projectId, priceSource, cancellationToken);
        if (result.NotFound) return NotFound();
        return Ok(result.Value);
    }

    // Interprets a plain-language request. Queries fetch real numbers from PostgreSQL and ask the
    // AI to explain them naturally; mutations only return a proposal waiting for explicit confirmation.
    [HttpPost("ask")]
    public async Task<ActionResult<InventoryAskResponseDto>> Ask(
        InventoryAskRequest req, CancellationToken cancellationToken = default)
    {
        var question = req.Question?.Trim() ?? string.Empty;
        if (question.Length == 0)
            return BadRequest("Escribe una pregunta o instrucción sobre tu inventario.");
        if (question.Length > MaxQuestionLength)
            return BadRequest($"La consulta no puede superar los {MaxQuestionLength} caracteres.");

        var userId = _currentUser.UserId;
        var remaining = await AiDailyLimit.TryUseAsync(
            _db, userId, AiUsage.InventoryQuery, MaxInventoryQueriesPerDay, cancellationToken);
        if (remaining is null)
            return StatusCode(StatusCodes.Status429TooManyRequests,
                $"Llegaste al máximo de {MaxInventoryQueriesPerDay} consultas de inventario con IA por día. Intenta de nuevo mañana.");

        var existingCategories = await _db.InventoryItems
            .AsNoTracking()
            .Where(i => i.UserId == userId)
            .Select(i => i.Category)
            .Distinct()
            .OrderBy(c => c)
            .ToListAsync(cancellationToken);

        InventoryIntent intent;
        try
        {
            intent = await _assistant.InterpretAsync(question, existingCategories, cancellationToken);
        }
        catch (InventoryAssistantException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ex.Message);
        }

        return intent.Action switch
        {
            InventoryActionKind.List => Ok(await HandleListIntentAsync(userId, question, intent, remaining.Value, cancellationToken)),
            InventoryActionKind.Summary => Ok(await HandleSummaryIntentAsync(userId, question, intent, remaining.Value, cancellationToken)),
            InventoryActionKind.Create => Ok(HandleCreateIntent(intent, remaining.Value)),
            InventoryActionKind.Update => Ok(await HandleUpdateIntentAsync(userId, intent, remaining.Value, cancellationToken)),
            InventoryActionKind.AdjustStock => Ok(await HandleAdjustStockIntentAsync(userId, intent, remaining.Value, cancellationToken)),
            InventoryActionKind.Delete => Ok(await HandleDeleteIntentAsync(userId, intent, remaining.Value, cancellationToken)),
            _ => Ok(new InventoryAskResponseDto(
                "No entendí qué quieres revisar o cambiar en tu inventario. Prueba con algo como \"¿qué es lo que menos tengo en stock?\", \"¿qué está por reponer?\" o \"agrega 10 kilos de papas fritas en Insumos\".",
                null, null, null, remaining.Value)),
        };
    }

    // Executes a previously proposed mutation after revalidating ownership and current stock.
    // Does not consume AiDailyLimit because no AI call is made here.
    [HttpPost("apply")]
    public async Task<ActionResult<InventoryApplyResponseDto>> Apply(
        InventoryApplyRequest req, CancellationToken cancellationToken = default)
    {
        var userId = _currentUser.UserId;
        switch (req.Action)
        {
            case InventoryActionKind.Create:
            {
                var qty = req.Quantity ?? 1;
                var upsert = new UpsertInventoryItemRequest(
                    req.Name,
                    req.Category,
                    qty,
                    req.MinStock ?? 0,
                    req.UnitPrice ?? 0,
                    req.Notes,
                    req.InitialQuantity ?? Math.Max(qty, 1),
                    req.Unit);
                var result = await _inventory.CreateAsync(userId, upsert, cancellationToken);
                if (!result.Succeeded) return BadRequest(result.Error);
                return Ok(new InventoryApplyResponseDto(
                    $"Producto \"{result.Value!.Name}\" agregado al inventario ({FormatAmount(result.Value.Quantity, result.Value.Unit)}).",
                    result.Value));
            }

            case InventoryActionKind.Update:
            {
                if (req.ItemId is not { } itemId) return BadRequest("Falta identificar el producto a actualizar.");
                var current = await _inventory.GetByIdAsync(userId, itemId, cancellationToken);
                if (current is null) return NotFound("El producto ya no existe en tu inventario.");

                var upsert = new UpsertInventoryItemRequest(
                    req.Name ?? current.Name,
                    req.Category ?? current.Category,
                    req.Quantity ?? current.Quantity,
                    req.MinStock ?? current.MinStock,
                    req.UnitPrice ?? current.UnitPrice,
                    req.Notes ?? current.Notes,
                    req.InitialQuantity ?? current.InitialQuantity,
                    req.Unit ?? current.Unit);
                var result = await _inventory.UpdateAsync(userId, itemId, upsert, cancellationToken);
                if (result.NotFound) return NotFound("El producto ya no existe en tu inventario.");
                if (!result.Succeeded) return BadRequest(result.Error);
                return Ok(new InventoryApplyResponseDto($"Producto \"{result.Value!.Name}\" actualizado.", result.Value));
            }

            case InventoryActionKind.AdjustStock:
            {
                if (req.ItemId is not { } itemId) return BadRequest("Falta identificar el producto a ajustar.");
                if (req.Delta is not { } delta || delta == 0) return BadRequest("El ajuste de stock no puede ser 0.");
                var result = await _inventory.AdjustStockAsync(userId, itemId, delta, cancellationToken);
                if (result.NotFound) return NotFound("El producto ya no existe en tu inventario.");
                if (!result.Succeeded) return BadRequest(result.Error);
                return Ok(new InventoryApplyResponseDto(
                    $"Stock de \"{result.Value!.Name}\" actualizado a {FormatAmount(result.Value.Quantity, result.Value.Unit)} (de {result.Value.InitialQuantity}).",
                    result.Value));
            }

            case InventoryActionKind.Delete:
            {
                if (req.ItemId is not { } itemId) return BadRequest("Falta identificar el producto a eliminar.");
                var current = await _inventory.GetByIdAsync(userId, itemId, cancellationToken);
                if (current is null) return NotFound("El producto ya no existe en tu inventario.");

                var result = await _inventory.DeleteAsync(userId, itemId, cancellationToken);
                if (result.NotFound) return NotFound("El producto ya no existe en tu inventario.");
                return Ok(new InventoryApplyResponseDto($"Producto \"{current.Name}\" eliminado del inventario.", null));
            }

            default:
                return BadRequest("Acción no válida para aplicar cambios.");
        }
    }

    private async Task<InventoryAskResponseDto> HandleListIntentAsync(
        Guid userId, string question, InventoryIntent intent, int remaining, CancellationToken cancellationToken)
    {
        var items = await _inventory.ListAsync(
            userId,
            intent.Search,
            intent.Category,
            intent.LowStockOnly,
            intent.MaxQuantity,
            cancellationToken,
            sortByLowest: intent.SortByLowest || intent.LowStockOnly);

        if (items.Count == 0)
        {
            var emptyMessage = intent.LowStockOnly
                ? "No tienes productos por reponer ni agotados en este momento."
                : "No encontré productos que coincidan con esa consulta.";
            return new InventoryAskResponseDto(emptyMessage, items, null, null, remaining);
        }

        var message = await BuildNaturalAnswerAsync(question, items, summary: null, () => FallbackListAnswer(items), cancellationToken);
        return new InventoryAskResponseDto(message, items, null, null, remaining);
    }

    private async Task<InventoryAskResponseDto> HandleSummaryIntentAsync(
        Guid userId, string question, InventoryIntent intent, int remaining, CancellationToken cancellationToken)
    {
        var summary = await _inventory.GetSummaryAsync(userId, intent.Category, cancellationToken);
        var items = await _inventory.ListAsync(
            userId, category: intent.Category, cancellationToken: cancellationToken, sortByLowest: true);

        if (summary.ProductCount == 0)
        {
            var emptyMessage = string.IsNullOrWhiteSpace(intent.Category)
                ? "Todavía no tienes productos registrados en tu inventario."
                : $"No tienes productos registrados en {intent.Category.Trim()}.";
            return new InventoryAskResponseDto(emptyMessage, items, summary, null, remaining);
        }

        var message = await BuildNaturalAnswerAsync(
            question, items, summary, () => FallbackSummaryAnswer(summary, items, intent.Category), cancellationToken);
        return new InventoryAskResponseDto(message, items, summary, null, remaining);
    }

    private async Task<string> BuildNaturalAnswerAsync(
        string question,
        IReadOnlyList<InventoryItemDto> items,
        InventorySummaryDto? summary,
        Func<string> fallback,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _assistant.FormatAnswerAsync(question, items, summary, cancellationToken);
        }
        catch (InventoryAssistantException)
        {
            return fallback();
        }
    }

    private static InventoryAskResponseDto HandleCreateIntent(InventoryIntent intent, int remaining)
    {
        var name = intent.Name?.Trim() ?? intent.Search?.Trim() ?? string.Empty;
        var category = string.IsNullOrWhiteSpace(intent.Category) ? "General" : intent.Category.Trim();
        var quantity = intent.Quantity ?? 1;
        var initialQty = intent.InitialQuantity is > 0 ? intent.InitialQuantity.Value : Math.Max(quantity, 1);
        var minStock = intent.MinStock ?? 0;
        var unitPrice = intent.UnitPrice ?? 0;

        var candidate = new UpsertInventoryItemRequest(name, category, quantity, minStock, unitPrice, intent.Notes, initialQty, intent.Unit);
        var error = InventoryService.ValidateFields(candidate, out var cleanName, out var cleanCategory, out var cleanUnit, out var cleanNotes);
        if (error is not null)
        {
            return new InventoryAskResponseDto(
                $"No pude preparar la creación del producto: {error}", null, null, null, remaining);
        }

        var stockText = initialQty == quantity
            ? FormatAmount(quantity, cleanUnit)
            : $"{FormatAmount(quantity, cleanUnit)} de un stock inicial de {initialQty}";
        var summary = $"Agregar \"{cleanName}\" en {cleanCategory} con {stockText}.";
        var proposal = new InventoryProposalDto(
            InventoryActionKind.Create,
            summary,
            null,
            cleanName,
            cleanCategory,
            quantity,
            initialQty,
            minStock,
            cleanUnit,
            Math.Round(unitPrice, 2),
            cleanNotes,
            null);
        return new InventoryAskResponseDto("Revisa los datos y confirma para agregar el producto.", null, null, proposal, remaining);
    }

    private async Task<InventoryAskResponseDto> HandleUpdateIntentAsync(
        Guid userId, InventoryIntent intent, int remaining, CancellationToken cancellationToken)
    {
        var target = intent.Search ?? intent.Name;
        var matches = await _inventory.FindMatchesAsync(userId, target, cancellationToken);
        if (matches.Count == 0)
            return new InventoryAskResponseDto("No encontré ningún producto con ese nombre para editar.", null, null, null, remaining);
        if (matches.Count > 1)
            return AmbiguousResponse(matches, remaining);

        var current = matches[0];
        var nextName = !string.IsNullOrWhiteSpace(intent.Name) && !string.IsNullOrWhiteSpace(intent.Search)
            ? intent.Name.Trim()
            : current.Name;
        var nextCategory = intent.Category ?? current.Category;
        var nextQuantity = intent.Quantity ?? current.Quantity;
        var nextInitial = intent.InitialQuantity ?? Math.Max(current.InitialQuantity, nextQuantity);
        var nextMinStock = intent.MinStock ?? current.MinStock;
        var nextUnit = intent.Unit ?? current.Unit;
        var nextPrice = intent.UnitPrice ?? current.UnitPrice;
        var nextNotes = intent.Notes ?? current.Notes;

        var candidate = new UpsertInventoryItemRequest(
            nextName, nextCategory, nextQuantity, nextMinStock, nextPrice, nextNotes, nextInitial, nextUnit);
        var error = InventoryService.ValidateFields(candidate, out var cleanName, out var cleanCategory, out var cleanUnit, out var cleanNotes);
        if (error is not null)
            return new InventoryAskResponseDto($"No se puede proponer esa edición: {error}", [current], null, null, remaining);

        var changes = new List<string>();
        if (!cleanName.Equals(current.Name, StringComparison.Ordinal))
            changes.Add($"nombre: \"{current.Name}\" → \"{cleanName}\"");
        if (!cleanCategory.Equals(current.Category, StringComparison.Ordinal))
            changes.Add($"categoría: {current.Category} → {cleanCategory}");
        if (nextQuantity != current.Quantity)
            changes.Add($"stock actual: {current.Quantity} → {nextQuantity} {cleanUnit}");
        if (nextInitial != current.InitialQuantity)
            changes.Add($"stock inicial: {current.InitialQuantity} → {nextInitial} {cleanUnit}");
        if (!cleanUnit.Equals(current.Unit, StringComparison.Ordinal))
            changes.Add($"unidad: {current.Unit} → {cleanUnit}");
        if (nextMinStock != current.MinStock)
            changes.Add($"mínimo: {current.MinStock} → {nextMinStock}");
        if (!string.Equals(cleanNotes, current.Notes, StringComparison.Ordinal))
            changes.Add("notas actualizadas");

        if (changes.Count == 0)
            return new InventoryAskResponseDto($"No detecté cambios nuevos para \"{current.Name}\".", [current], null, null, remaining);

        var summary = $"Editar \"{current.Name}\": {string.Join(", ", changes)}.";
        var proposal = new InventoryProposalDto(
            InventoryActionKind.Update,
            summary,
            current.Id,
            cleanName,
            cleanCategory,
            nextQuantity,
            nextInitial,
            nextMinStock,
            cleanUnit,
            Math.Round(nextPrice, 2),
            cleanNotes,
            null);
        return new InventoryAskResponseDto("Revisa el cambio propuesto y confirma para guardar.", [current], null, proposal, remaining);
    }

    private async Task<InventoryAskResponseDto> HandleAdjustStockIntentAsync(
        Guid userId, InventoryIntent intent, int remaining, CancellationToken cancellationToken)
    {
        if (intent.Delta is not { } delta || delta == 0)
            return new InventoryAskResponseDto("Indica cuánto quieres sumar o restar al stock.", null, null, null, remaining);

        var target = intent.Search ?? intent.Name;
        var matches = await _inventory.FindMatchesAsync(userId, target, cancellationToken);
        if (matches.Count == 0)
            return new InventoryAskResponseDto("No encontré ningún producto con ese nombre para ajustar su stock.", null, null, null, remaining);
        if (matches.Count > 1)
            return AmbiguousResponse(matches, remaining);

        var current = matches[0];
        var nextQuantity = (long)current.Quantity + delta;
        if (nextQuantity < 0)
            return new InventoryAskResponseDto(
                $"No hay stock suficiente de \"{current.Name}\": actualmente tiene {FormatAmount(current.Quantity, current.Unit)}.",
                [current], null, null, remaining);

        var summary = $"Ajustar stock de \"{current.Name}\" ({current.Quantity} → {nextQuantity} {current.Unit}).";
        var proposal = new InventoryProposalDto(
            InventoryActionKind.AdjustStock,
            summary,
            current.Id,
            current.Name,
            current.Category,
            (int)nextQuantity,
            Math.Max(current.InitialQuantity, (int)nextQuantity),
            current.MinStock,
            current.Unit,
            current.UnitPrice,
            current.Notes,
            delta);
        return new InventoryAskResponseDto("Revisa el ajuste de stock y confirma para aplicar.", [current], null, proposal, remaining);
    }

    private async Task<InventoryAskResponseDto> HandleDeleteIntentAsync(
        Guid userId, InventoryIntent intent, int remaining, CancellationToken cancellationToken)
    {
        var target = intent.Search ?? intent.Name;
        var matches = await _inventory.FindMatchesAsync(userId, target, cancellationToken);
        if (matches.Count == 0)
            return new InventoryAskResponseDto("No encontré ningún producto con ese nombre para eliminar.", null, null, null, remaining);
        if (matches.Count > 1)
            return AmbiguousResponse(matches, remaining);

        var current = matches[0];
        var summary = $"Eliminar \"{current.Name}\" del inventario (actualmente tiene {FormatAmount(current.Quantity, current.Unit)}).";
        var proposal = new InventoryProposalDto(
            InventoryActionKind.Delete,
            summary,
            current.Id,
            current.Name,
            current.Category,
            current.Quantity,
            current.InitialQuantity,
            current.MinStock,
            current.Unit,
            current.UnitPrice,
            current.Notes,
            null);
        return new InventoryAskResponseDto("Confirma si deseas eliminar este producto del inventario.", [current], null, proposal, remaining);
    }

    private static InventoryAskResponseDto AmbiguousResponse(IReadOnlyList<InventoryItemDto> matches, int remaining) =>
        new(
            $"Encontré {matches.Count} productos parecidos. Escribe un nombre más específico para proponer el cambio.",
            matches,
            null,
            null,
            remaining);

    private static string FallbackListAnswer(IReadOnlyList<InventoryItemDto> items)
    {
        var lowest = items[0];
        var detail = $"Lo más bajo es \"{lowest.Name}\": partiste con {FormatAmount(lowest.InitialQuantity, lowest.Unit)} y te quedan {FormatAmount(lowest.Quantity, lowest.Unit)} ({lowest.RemainingPercent} %).";
        return items.Count == 1 ? detail : $"Encontré {items.Count} productos. {detail}";
    }

    private static string FallbackSummaryAnswer(
        InventorySummaryDto summary, IReadOnlyList<InventoryItemDto> items, string? category)
    {
        var scope = string.IsNullOrWhiteSpace(category) ? "Tu inventario" : category.Trim();
        var lowest = items.FirstOrDefault();
        var lowestNote = lowest is null
            ? string.Empty
            : $" Lo más bajo ahora es \"{lowest.Name}\" ({lowest.Quantity} de {lowest.InitialQuantity} {lowest.Unit}, {lowest.RemainingPercent} %).";
        return $"{scope} tiene {summary.ProductCount} {(summary.ProductCount == 1 ? "producto" : "productos")}: {summary.LowStockCount} por reponer y {summary.OutOfStockCount} agotados.{lowestNote}";
    }

    private static string FormatAmount(int qty, string unit)
    {
        if (qty == 1 && unit.Equals("unidades", StringComparison.OrdinalIgnoreCase)) return "1 unidad";
        if (qty == 1 && unit.Equals("kilos", StringComparison.OrdinalIgnoreCase)) return "1 kilo";
        if (qty == 1 && unit.Equals("litros", StringComparison.OrdinalIgnoreCase)) return "1 litro";
        return $"{qty} {unit}";
    }
}

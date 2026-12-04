using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Dtos;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Services;

public record InventoryOpResult<T>(T? Value, string? Error = null, bool NotFound = false)
{
    public bool Succeeded => Error is null && !NotFound;
}

// Shared business logic for the user's private inventory, used by REST endpoints,
// the plain-language assistant, and the read-only MCP server.
public class InventoryService
{
    public const int MaxTextLength = BudgetExcelReader.MaxTextLength;
    public const int MaxNotesLength = 500;
    public const int MaxUnitLength = 40;
    public const string DefaultUnit = "unidades";

    private readonly AppDbContext _db;

    public InventoryService(AppDbContext db)
    {
        _db = db;
    }

    public static int GetRemainingPercent(InventoryItem item)
    {
        if (item.Quantity <= 0) return 0;
        if (item.InitialQuantity <= 0) return 100;
        var pct = Math.Round(item.Quantity * 100m / item.InitialQuantity, MidpointRounding.AwayFromZero);
        return (int)Math.Clamp(pct, 0, 100);
    }

    // Automatic replenishment rule: 0 is OutOfStock; <= 25% of InitialQuantity (or <= explicit MinStock) is LowStock.
    public static InventoryStockStatus GetStatus(InventoryItem item)
    {
        if (item.Quantity <= 0) return InventoryStockStatus.OutOfStock;
        if (item.InitialQuantity > 0 && (long)item.Quantity * 4 <= item.InitialQuantity)
            return InventoryStockStatus.LowStock;
        if (item.MinStock > 0 && item.Quantity <= item.MinStock)
            return InventoryStockStatus.LowStock;
        return InventoryStockStatus.Ok;
    }

    public static bool IsLowStock(InventoryItem item) => GetStatus(item) != InventoryStockStatus.Ok;

    public static InventoryItemDto ToDto(InventoryItem item)
    {
        var status = GetStatus(item);
        return new(
            item.Id,
            item.Name,
            item.Category,
            item.Quantity,
            item.InitialQuantity,
            item.MinStock,
            string.IsNullOrWhiteSpace(item.Unit) ? DefaultUnit : item.Unit,
            item.UnitPrice,
            item.Notes,
            GetRemainingPercent(item),
            status,
            status != InventoryStockStatus.Ok,
            item.UpdatedAt);
    }

    public async Task<IReadOnlyList<InventoryItemDto>> ListAsync(
        Guid userId,
        string? search = null,
        string? category = null,
        bool lowStockOnly = false,
        int? maxQuantity = null,
        CancellationToken cancellationToken = default,
        bool sortByLowest = false)
    {
        var items = await _db.InventoryItems
            .AsNoTracking()
            .Where(i => i.UserId == userId)
            .OrderBy(i => i.Category)
            .ThenBy(i => i.Name)
            .ToListAsync(cancellationToken);

        var filtered = ApplyFilters(items, search, category, lowStockOnly, maxQuantity);
        var dtos = filtered.Select(ToDto).ToList();
        if (sortByLowest)
        {
            dtos = dtos
                .OrderBy(i => i.RemainingPercent)
                .ThenBy(i => i.Quantity)
                .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        return dtos;
    }

    public async Task<InventorySummaryDto> GetSummaryAsync(
        Guid userId, string? category = null, CancellationToken cancellationToken = default)
    {
        var items = await _db.InventoryItems
            .AsNoTracking()
            .Where(i => i.UserId == userId)
            .ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(category))
        {
            var cat = category.Trim();
            items = items.Where(i => i.Category.Equals(cat, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return BuildSummary(items);
    }

    public async Task<InventoryListResponseDto> GetListWithSummaryAsync(
        Guid userId,
        string? search = null,
        string? category = null,
        bool lowStockOnly = false,
        CancellationToken cancellationToken = default)
    {
        var allItems = await _db.InventoryItems
            .AsNoTracking()
            .Where(i => i.UserId == userId)
            .OrderBy(i => i.Category)
            .ThenBy(i => i.Name)
            .ToListAsync(cancellationToken);

        var filtered = ApplyFilters(allItems, search, category, lowStockOnly, maxQuantity: null);
        return new InventoryListResponseDto(filtered.Select(ToDto).ToList(), BuildSummary(allItems));
    }

    public async Task<InventoryItemDto?> GetByIdAsync(
        Guid userId, Guid id, CancellationToken cancellationToken = default)
    {
        var item = await _db.InventoryItems
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == id && i.UserId == userId, cancellationToken);
        return item is null ? null : ToDto(item);
    }

    public async Task<IReadOnlyList<InventoryItemDto>> FindMatchesAsync(
        Guid userId, string? query, CancellationToken cancellationToken = default)
    {
        var term = query?.Trim() ?? string.Empty;
        if (term.Length == 0) return Array.Empty<InventoryItemDto>();

        var items = await _db.InventoryItems
            .AsNoTracking()
            .Where(i => i.UserId == userId)
            .OrderBy(i => i.Name)
            .ToListAsync(cancellationToken);

        var exact = items.Where(i => i.Name.Equals(term, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1) return [ToDto(exact[0])];

        var contains = items.Where(i => i.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        if (contains.Count > 0) return contains.Select(ToDto).ToList();

        var words = term.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(w => w.Length >= 2)
            .ToArray();
        if (words.Length > 1)
        {
            var tokenMatches = items
                .Where(i => words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (tokenMatches.Count > 0) return tokenMatches.Select(ToDto).ToList();
        }

        return Array.Empty<InventoryItemDto>();
    }

    public async Task<InventoryOpResult<InventoryItemDto>> CreateAsync(
        Guid userId, UpsertInventoryItemRequest req, CancellationToken cancellationToken = default)
    {
        var validationError = ValidateFields(req, out var name, out var category, out var unit, out var notes);
        if (validationError is not null) return new(null, validationError);

        var initialQty = req.InitialQuantity is > 0 ? req.InitialQuantity.Value : Math.Max(req.Quantity, 1);

        var item = new InventoryItem
        {
            UserId = userId,
            Name = name,
            Category = category,
            Quantity = req.Quantity,
            InitialQuantity = initialQty,
            MinStock = req.MinStock,
            Unit = unit,
            UnitPrice = Math.Round(req.UnitPrice, 2),
            Notes = notes,
            UpdatedAt = DateTime.UtcNow,
        };

        _db.InventoryItems.Add(item);
        await _db.SaveChangesAsync(cancellationToken);
        return new(ToDto(item));
    }

    public async Task<InventoryOpResult<InventoryItemDto>> UpdateAsync(
        Guid userId, Guid id, UpsertInventoryItemRequest req, CancellationToken cancellationToken = default)
    {
        var validationError = ValidateFields(req, out var name, out var category, out var unit, out var notes);
        if (validationError is not null) return new(null, validationError);

        var item = await _db.InventoryItems
            .FirstOrDefaultAsync(i => i.Id == id && i.UserId == userId, cancellationToken);
        if (item is null) return new(null, NotFound: true);

        item.Name = name;
        item.Category = category;
        item.Quantity = req.Quantity;
        if (req.InitialQuantity is { } nextInitial)
            item.InitialQuantity = Math.Max(nextInitial, 1);
        else if (item.Quantity > item.InitialQuantity)
            item.InitialQuantity = item.Quantity;
        item.MinStock = req.MinStock;
        item.Unit = unit;
        item.UnitPrice = Math.Round(req.UnitPrice, 2);
        item.Notes = notes;
        item.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(cancellationToken);
        return new(ToDto(item));
    }

    public async Task<InventoryOpResult<InventoryItemDto>> AdjustStockAsync(
        Guid userId, Guid id, int delta, CancellationToken cancellationToken = default)
    {
        if (delta == 0) return new(null, "El ajuste de stock no puede ser 0.");

        var item = await _db.InventoryItems
            .FirstOrDefaultAsync(i => i.Id == id && i.UserId == userId, cancellationToken);
        if (item is null) return new(null, NotFound: true);

        var nextQuantity = (long)item.Quantity + delta;
        if (nextQuantity < 0)
            return new(null, $"No hay stock suficiente de \"{item.Name}\": actualmente hay {item.Quantity} {item.Unit}.");
        if (nextQuantity > int.MaxValue)
            return new(null, "La cantidad resultante supera el máximo permitido.");

        item.Quantity = (int)nextQuantity;
        // Restocking above the previous initial reference raises the baseline so percentages stay meaningful.
        if (item.Quantity > item.InitialQuantity)
            item.InitialQuantity = item.Quantity;
        item.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
        return new(ToDto(item));
    }

    public async Task<InventoryOpResult<bool>> DeleteAsync(
        Guid userId, Guid id, CancellationToken cancellationToken = default)
    {
        var item = await _db.InventoryItems
            .FirstOrDefaultAsync(i => i.Id == id && i.UserId == userId, cancellationToken);
        if (item is null) return new(false, NotFound: true);

        _db.InventoryItems.Remove(item);
        await _db.SaveChangesAsync(cancellationToken);
        return new(true);
    }

    // Copies Asset items from a budget project with Quantity = 1, InitialQuantity = 1, Unit = "unidades".
    // Duplicates (same name, trimmed and case-insensitive) are skipped instead of summed.
    public async Task<InventoryOpResult<ImportProjectInventoryResultDto>> ImportFromProjectAsync(
        Guid userId,
        Guid projectId,
        InventoryImportPriceSource priceSource = InventoryImportPriceSource.Estimated,
        CancellationToken cancellationToken = default)
    {
        var project = await _db.BudgetProjects
            .Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == projectId && p.UserId == userId, cancellationToken);
        if (project is null) return new(null, NotFound: true);

        var existingNames = await _db.InventoryItems
            .AsNoTracking()
            .Where(i => i.UserId == userId)
            .Select(i => i.Name)
            .ToListAsync(cancellationToken);

        var seen = new HashSet<string>(
            existingNames.Select(NormalizeName),
            StringComparer.Ordinal);

        var created = new List<InventoryItem>();
        var skipped = 0;
        var aiPricedCount = 0;

        foreach (var item in project.OrderedItems().Where(i => i.Type == BudgetItemType.Asset))
        {
            var cleanName = item.Name.Trim();
            if (cleanName.Length == 0) continue;

            if (!seen.Add(NormalizeName(cleanName)))
            {
                skipped++;
                continue;
            }

            var unitPrice = ResolveImportPrice(item, priceSource, out var usedAiPrice);
            if (usedAiPrice) aiPricedCount++;

            var cleanCategory = item.Category.Trim();
            created.Add(new InventoryItem
            {
                UserId = userId,
                Name = cleanName.Length > MaxTextLength ? cleanName[..MaxTextLength] : cleanName,
                Category = cleanCategory.Length == 0
                    ? "General"
                    : (cleanCategory.Length > MaxTextLength ? cleanCategory[..MaxTextLength] : cleanCategory),
                Quantity = 1,
                InitialQuantity = 1,
                MinStock = 0,
                Unit = DefaultUnit,
                UnitPrice = unitPrice,
                UpdatedAt = DateTime.UtcNow,
            });
        }

        if (created.Count > 0)
        {
            _db.InventoryItems.AddRange(created);
            await _db.SaveChangesAsync(cancellationToken);
        }

        return new(new ImportProjectInventoryResultDto(
            created.Count,
            skipped,
            created.Select(ToDto).ToList(),
            aiPricedCount));
    }

    private static decimal ResolveImportPrice(
        BudgetItem item, InventoryImportPriceSource priceSource, out bool usedAiPrice)
    {
        usedAiPrice = false;
        if (priceSource == InventoryImportPriceSource.AiQuote)
        {
            var range = PriceRangeParser.Parse(BudgetQuoteSummary.Parse(item.AiQuoteSummary)?.PriceRange);
            if (range is not null)
            {
                var midpoint = Math.Round((range.Min + range.Max) / 2m, 0);
                if (MoneyValidation.IsWithinRange(midpoint))
                {
                    usedAiPrice = true;
                    return midpoint;
                }
            }
        }

        return Math.Round(item.EstimatedAmount, 2);
    }

    public static string? ValidateFields(
        UpsertInventoryItemRequest req, out string name, out string category, out string unit, out string? notes)
    {
        name = req.Name?.Trim() ?? string.Empty;
        category = req.Category?.Trim() ?? string.Empty;
        var trimmedUnit = req.Unit?.Trim();
        unit = string.IsNullOrEmpty(trimmedUnit) ? DefaultUnit : trimmedUnit;
        var trimmedNotes = req.Notes?.Trim();
        notes = string.IsNullOrEmpty(trimmedNotes) ? null : trimmedNotes;

        if (name.Length == 0) return "El nombre del producto es obligatorio.";
        if (category.Length == 0) return "La categoría es obligatoria.";
        if (name.Length > MaxTextLength || category.Length > MaxTextLength)
            return $"El nombre y la categoría no pueden superar los {MaxTextLength} caracteres.";
        if (unit.Length > MaxUnitLength)
            return $"La unidad no puede superar los {MaxUnitLength} caracteres.";
        if (notes is not null && notes.Length > MaxNotesLength)
            return $"Las notas no pueden superar los {MaxNotesLength} caracteres.";
        if (req.Quantity < 0) return "La cantidad no puede ser negativa.";
        if (req.InitialQuantity is < 1) return "El stock inicial debe ser al menos 1.";
        if (req.MinStock < 0) return "El stock mínimo no puede ser negativo.";
        if (!MoneyValidation.IsWithinRange(req.UnitPrice))
            return $"El precio unitario debe estar entre 0 y {MoneyValidation.MaxAmount:N0}.";

        return null;
    }

    private static string NormalizeName(string name) => name.Trim().ToLowerInvariant();

    private static List<InventoryItem> ApplyFilters(
        List<InventoryItem> items, string? search, string? category, bool lowStockOnly, int? maxQuantity)
    {
        IEnumerable<InventoryItem> query = items;

        if (!string.IsNullOrWhiteSpace(category))
        {
            var cat = category.Trim();
            query = query.Where(i => i.Category.Equals(cat, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(i =>
                i.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || i.Category.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (i.Notes is not null && i.Notes.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        if (lowStockOnly)
            query = query.Where(IsLowStock);

        if (maxQuantity is { } limit)
            query = query.Where(i => i.Quantity <= limit);

        return query.ToList();
    }

    private static InventorySummaryDto BuildSummary(List<InventoryItem> items)
    {
        var byCategory = items
            .GroupBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
            .Select(g => new InventoryCategorySummaryDto(
                g.First().Category,
                g.Count(),
                g.Sum(i => i.Quantity),
                g.Sum(i => i.Quantity * i.UnitPrice),
                g.Count(i => GetStatus(i) == InventoryStockStatus.LowStock),
                g.Count(i => GetStatus(i) == InventoryStockStatus.OutOfStock)))
            .OrderByDescending(c => c.OutOfStockCount + c.LowStockCount)
            .ThenBy(c => c.Category, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new InventorySummaryDto(
            items.Count,
            items.Sum(i => i.Quantity),
            items.Sum(i => i.Quantity * i.UnitPrice),
            items.Count(i => GetStatus(i) == InventoryStockStatus.LowStock),
            items.Count(i => GetStatus(i) == InventoryStockStatus.OutOfStock),
            byCategory);
    }
}

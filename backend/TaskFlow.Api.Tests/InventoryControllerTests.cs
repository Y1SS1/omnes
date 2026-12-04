using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ModelContextProtocol.Server;
using TaskFlow.Api.Controllers;
using TaskFlow.Api.Data;
using TaskFlow.Api.Dtos;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class InventoryControllerTests
{
    private sealed class FakeInventoryAssistant : IInventoryAssistant
    {
        public Func<string, IReadOnlyList<string>, InventoryIntent> Handler { get; set; } =
            (_, _) => new InventoryIntent(InventoryActionKind.Unknown);

        public Func<string, IReadOnlyList<InventoryItemDto>, InventorySummaryDto?, string> AnswerHandler { get; set; } =
            (_, items, _) =>
            {
                var first = items.FirstOrDefault();
                return first is null
                    ? "Sin productos."
                    : $"Lo que menos tienes es {first.Name}: partiste con {first.InitialQuantity} {first.Unit} y te quedan {first.Quantity} {first.Unit}.";
            };

        public Task<InventoryIntent> InterpretAsync(
            string question, IReadOnlyList<string> existingCategories, CancellationToken cancellationToken = default) =>
            Task.FromResult(Handler(question, existingCategories));

        public Task<string> FormatAnswerAsync(
            string question,
            IReadOnlyList<InventoryItemDto> items,
            InventorySummaryDto? summary,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(AnswerHandler(question, items, summary));
    }

    private static (InventoryController Controller, InventoryService Service, FakeInventoryAssistant Assistant) NewController(
        AppDbContext db, Guid userId)
    {
        var service = new InventoryService(db);
        var assistant = new FakeInventoryAssistant();
        var controller = new InventoryController(db, TestHelpers.NewCurrentUser(userId), service, assistant);
        return (controller, service, assistant);
    }

    [Fact]
    public async Task Crud_TracksInitialStockUnitAndAutomatic25PercentRule()
    {
        await using var db = TestHelpers.NewDbContext();
        var userId = Guid.NewGuid();
        var (controller, _, _) = NewController(db, userId);

        var createdResult = await controller.Create(
            new UpsertInventoryItemRequest("Papas fritas", "Insumos", 10, 0, 0m, "Congeladas", 10, "kilos"));
        var created = Assert.IsType<InventoryItemDto>(Assert.IsType<CreatedResult>(createdResult.Result).Value);
        Assert.Equal("Papas fritas", created.Name);
        Assert.Equal(10, created.InitialQuantity);
        Assert.Equal("kilos", created.Unit);
        Assert.Equal(100, created.RemainingPercent);
        Assert.Equal(InventoryStockStatus.Ok, created.Status);

        // Dropping to 2 of 10 kilos (20% <= 25%) automatically flags LowStock.
        var updatedResult = await controller.Update(
            created.Id,
            new UpsertInventoryItemRequest("Papas fritas", "Insumos", 2, 0, 0m, "Congeladas", 10, "kilos"));
        var updated = Assert.IsType<InventoryItemDto>(Assert.IsType<OkObjectResult>(updatedResult.Result).Value);
        Assert.Equal(20, updated.RemainingPercent);
        Assert.Equal(InventoryStockStatus.LowStock, updated.Status);
        Assert.True(updated.IsLowStock);

        // Dropping to 0 marks OutOfStock separately from LowStockCount.
        var zeroResult = await controller.AdjustStock(created.Id, new AdjustStockRequest(-2));
        var zeroed = Assert.IsType<InventoryItemDto>(Assert.IsType<OkObjectResult>(zeroResult.Result).Value);
        Assert.Equal(InventoryStockStatus.OutOfStock, zeroed.Status);

        var list = Assert.IsType<InventoryListResponseDto>(
            Assert.IsType<OkObjectResult>((await controller.List()).Result).Value);
        Assert.Equal(1, list.Summary.ProductCount);
        Assert.Equal(0, list.Summary.LowStockCount);
        Assert.Equal(1, list.Summary.OutOfStockCount);

        var deleteResult = await controller.Delete(created.Id);
        Assert.IsType<NoContentResult>(deleteResult);
        Assert.Empty(db.InventoryItems);
    }

    [Fact]
    public async Task Create_RejectsNegativeValuesAndEmptyName()
    {
        await using var db = TestHelpers.NewDbContext();
        var (controller, _, _) = NewController(db, Guid.NewGuid());

        Assert.IsType<BadRequestObjectResult>(
            (await controller.Create(new UpsertInventoryItemRequest("  ", "Cocina", 1))).Result);
        Assert.IsType<BadRequestObjectResult>(
            (await controller.Create(new UpsertInventoryItemRequest("Taza", "Cocina", -1))).Result);
        Assert.IsType<BadRequestObjectResult>(
            (await controller.Create(new UpsertInventoryItemRequest("Taza", "Cocina", 1, InitialQuantity: 0))).Result);
        Assert.IsType<BadRequestObjectResult>(
            (await controller.Create(new UpsertInventoryItemRequest("Taza", "Cocina", 1, UnitPrice: -50m))).Result);
    }

    [Fact]
    public async Task Isolation_OtherUserCannotSeeEditOrDeleteItems()
    {
        await using var db = TestHelpers.NewDbContext();
        var ownerId = Guid.NewGuid();
        var intruderId = Guid.NewGuid();

        var item = new InventoryItem
        {
            UserId = ownerId,
            Name = "Molinillo",
            Category = "Cocina",
            Quantity = 3,
            InitialQuantity = 3,
            Unit = "unidades",
            UnitPrice = 380_000m,
        };
        db.InventoryItems.Add(item);
        await db.SaveChangesAsync();

        var (intruderController, _, _) = NewController(db, intruderId);

        var list = Assert.IsType<InventoryListResponseDto>(
            Assert.IsType<OkObjectResult>((await intruderController.List()).Result).Value);
        Assert.Empty(list.Items);

        Assert.IsType<NotFoundResult>((await intruderController.Update(
            item.Id, new UpsertInventoryItemRequest("Hack", "Cocina", 1))).Result);
        Assert.IsType<NotFoundResult>((await intruderController.AdjustStock(item.Id, new AdjustStockRequest(-1))).Result);
        Assert.IsType<NotFoundResult>(await intruderController.Delete(item.Id));
        Assert.IsType<NotFoundObjectResult>((await intruderController.Apply(
            new InventoryApplyRequest(InventoryActionKind.Delete, item.Id, null, null, null, null, null, null, null, null, null))).Result);
    }

    [Fact]
    public async Task ImportFromProject_ImportsOnlyAssetsAndSkipsCaseInsensitiveDuplicates()
    {
        await using var db = TestHelpers.NewDbContext();
        var userId = Guid.NewGuid();
        var project = new BudgetProject
        {
            UserId = userId,
            Name = "Cafetería",
            Items =
            [
                new BudgetItem { Name = "Cafetera espresso", Category = "Cocina", Type = BudgetItemType.Asset, EstimatedAmount = 1_150_000m },
                new BudgetItem { Name = "Sillas", Category = "Mobiliario", Type = BudgetItemType.Asset, EstimatedAmount = 640_000m },
                new BudgetItem { Name = "Arriendo mensual", Category = "Gastos", Type = BudgetItemType.Liability, EstimatedAmount = 850_000m },
            ],
        };
        db.BudgetProjects.Add(project);
        db.InventoryItems.Add(new InventoryItem
        {
            UserId = userId,
            Name = "  CAFETERA ESPRESSO  ",
            Category = "Cocina",
            Quantity = 4,
            InitialQuantity = 4,
            Unit = "unidades",
            UnitPrice = 999_000m,
        });
        await db.SaveChangesAsync();

        var (controller, _, _) = NewController(db, userId);
        var result = await controller.ImportFromProject(project.Id);
        var imported = Assert.IsType<ImportProjectInventoryResultDto>(Assert.IsType<OkObjectResult>(result.Result).Value);

        Assert.Equal(1, imported.ImportedCount);
        Assert.Equal(1, imported.SkippedCount);
        var added = Assert.Single(imported.Items);
        Assert.Equal("Sillas", added.Name);
        Assert.Equal(1, added.Quantity);
        Assert.Equal(1, added.InitialQuantity);
        Assert.Equal("unidades", added.Unit);
        Assert.Equal(InventoryStockStatus.Ok, added.Status);

        var existing = db.InventoryItems.Single(i => i.Name.Contains("CAFETERA"));
        Assert.Equal(4, existing.Quantity);
    }

    [Fact]
    public async Task ImportFromProject_WithAiQuote_UsesMidpointAndFallsBackToEstimatedWhenUnquoted()
    {
        await using var db = TestHelpers.NewDbContext();
        var userId = Guid.NewGuid();
        var project = new BudgetProject
        {
            UserId = userId,
            Name = "Cafetería cotizada",
            Items =
            [
                new BudgetItem
                {
                    Name = "Molinillo",
                    Category = "Cocina",
                    Type = BudgetItemType.Asset,
                    EstimatedAmount = 380_000m,
                    AiQuoteSummary = BudgetQuoteSummary.Format("$300.000 - $400.000 CLP", "Modelo X", "Tienda A", []),
                },
                new BudgetItem
                {
                    Name = "Estantería",
                    Category = "Mobiliario",
                    Type = BudgetItemType.Asset,
                    EstimatedAmount = 110_000m,
                    AiQuoteSummary = null,
                },
            ],
        };
        db.BudgetProjects.Add(project);
        await db.SaveChangesAsync();

        var (controller, _, _) = NewController(db, userId);
        var result = await controller.ImportFromProject(project.Id, InventoryImportPriceSource.AiQuote);
        var imported = Assert.IsType<ImportProjectInventoryResultDto>(Assert.IsType<OkObjectResult>(result.Result).Value);

        Assert.Equal(2, imported.ImportedCount);
        Assert.Equal(1, imported.AiPricedCount);
        Assert.Equal(350_000m, imported.Items.Single(i => i.Name == "Molinillo").UnitPrice);
        Assert.Equal(110_000m, imported.Items.Single(i => i.Name == "Estantería").UnitPrice);
    }

    [Fact]
    public async Task AdjustStock_BlocksDroppingBelowZero_OnPatchAndOnApply()
    {
        await using var db = TestHelpers.NewDbContext();
        var userId = Guid.NewGuid();
        var item = new InventoryItem
        {
            UserId = userId,
            Name = "Cafetera",
            Category = "Cocina",
            Quantity = 2,
            InitialQuantity = 4,
            Unit = "unidades",
        };
        db.InventoryItems.Add(item);
        await db.SaveChangesAsync();

        var (controller, _, _) = NewController(db, userId);

        Assert.IsType<BadRequestObjectResult>(
            (await controller.AdjustStock(item.Id, new AdjustStockRequest(-3))).Result);

        var ok = Assert.IsType<InventoryItemDto>(
            Assert.IsType<OkObjectResult>((await controller.AdjustStock(item.Id, new AdjustStockRequest(-1))).Result).Value);
        Assert.Equal(1, ok.Quantity);
        Assert.Equal(InventoryStockStatus.LowStock, ok.Status);

        var staleApply = await controller.Apply(
            new InventoryApplyRequest(InventoryActionKind.AdjustStock, item.Id, null, null, null, null, null, null, null, null, -2));
        Assert.IsType<BadRequestObjectResult>(staleApply.Result);
    }

    [Fact]
    public async Task McpTools_ExposeOnlyReadOnlyToolsAndIsolateByUser()
    {
        var toolMethods = typeof(InventoryMcpTools)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(m => (Method: m, Attr: m.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(x => x.Attr is not null)
            .ToList();

        Assert.Equal(2, toolMethods.Count);
        Assert.Contains(toolMethods, x => x.Attr!.Name == "listar_inventario" && x.Attr.ReadOnly);
        Assert.Contains(toolMethods, x => x.Attr!.Name == "resumen_inventario" && x.Attr.ReadOnly);

        await using var db = TestHelpers.NewDbContext();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        db.InventoryItems.AddRange(
            new InventoryItem { UserId = userA, Name = "Papas fritas", Category = "Insumos", Quantity = 2, InitialQuantity = 10, Unit = "kilos" },
            new InventoryItem { UserId = userA, Name = "Aceite", Category = "Insumos", Quantity = 8, InitialQuantity = 10, Unit = "litros" },
            new InventoryItem { UserId = userB, Name = "Otro producto", Category = "Insumos", Quantity = 0, InitialQuantity = 5, Unit = "kilos" });
        await db.SaveChangesAsync();

        var toolsA = new InventoryMcpTools(new InventoryService(db), TestHelpers.NewCurrentUser(userA));

        var lowStock = await toolsA.ListInventoryAsync(soloStockBajo: true);
        var onlyLow = Assert.Single(lowStock);
        Assert.Equal("Papas fritas", onlyLow.Name);
        Assert.Equal(20, onlyLow.RemainingPercent);

        var summary = await toolsA.GetInventorySummaryAsync(categoria: "Insumos");
        Assert.Equal(2, summary.ProductCount);
        Assert.Equal(1, summary.LowStockCount);
        Assert.Equal(0, summary.OutOfStockCount);
    }

    [Fact]
    public async Task Assistant_AnswersNaturallyFromRealDb_AndMutationsRequireApply()
    {
        await using var db = TestHelpers.NewDbContext();
        var userId = Guid.NewGuid();
        db.InventoryItems.AddRange(
            new InventoryItem { UserId = userId, Name = "Papas fritas", Category = "Insumos", Quantity = 2, InitialQuantity = 10, Unit = "kilos" },
            new InventoryItem { UserId = userId, Name = "Silla de comedor", Category = "Mobiliario", Quantity = 6, InitialQuantity = 6, Unit = "unidades" },
            new InventoryItem { UserId = userId, Name = "Silla de barra", Category = "Mobiliario", Quantity = 4, InitialQuantity = 4, Unit = "unidades" });
        await db.SaveChangesAsync();

        var (controller, _, assistant) = NewController(db, userId);

        // 1. Lowest-stock query orders Papas fritas (20%) first and formats naturally.
        assistant.Handler = (_, _) => new InventoryIntent(InventoryActionKind.List, SortByLowest: true);
        var lowestRes = Assert.IsType<InventoryAskResponseDto>(
            Assert.IsType<OkObjectResult>((await controller.Ask(new InventoryAskRequest("qué es lo que menos tengo"))).Result).Value);
        Assert.Null(lowestRes.Proposal);
        Assert.Equal("Papas fritas", lowestRes.Items![0].Name);
        Assert.Contains("10 kilos", lowestRes.Message);
        Assert.Contains("2 kilos", lowestRes.Message);

        // 2. Ambiguous target returns matches without proposing a mutation.
        assistant.Handler = (_, _) => new InventoryIntent(InventoryActionKind.AdjustStock, Search: "silla", Delta: -1);
        var ambiguousRes = Assert.IsType<InventoryAskResponseDto>(
            Assert.IsType<OkObjectResult>((await controller.Ask(new InventoryAskRequest("resta 1 a la silla"))).Result).Value);
        Assert.Null(ambiguousRes.Proposal);
        Assert.Equal(2, ambiguousRes.Items!.Count);

        // 3. Unambiguous mutation returns proposal without modifying DB until /apply.
        assistant.Handler = (_, _) => new InventoryIntent(InventoryActionKind.AdjustStock, Search: "papas", Delta: -1);
        var proposalRes = Assert.IsType<InventoryAskResponseDto>(
            Assert.IsType<OkObjectResult>((await controller.Ask(new InventoryAskRequest("resta 1 kilo a las papas"))).Result).Value);
        Assert.NotNull(proposalRes.Proposal);
        Assert.Equal(2, db.InventoryItems.Single(i => i.Name == "Papas fritas").Quantity);

        var usagesBeforeApply = db.AiUsages.Count();
        var applyRes = Assert.IsType<InventoryApplyResponseDto>(
            Assert.IsType<OkObjectResult>((await controller.Apply(new InventoryApplyRequest(
                proposalRes.Proposal!.Action,
                proposalRes.Proposal.ItemId,
                proposalRes.Proposal.Name,
                proposalRes.Proposal.Category,
                proposalRes.Proposal.Quantity,
                proposalRes.Proposal.InitialQuantity,
                proposalRes.Proposal.MinStock,
                proposalRes.Proposal.Unit,
                proposalRes.Proposal.UnitPrice,
                proposalRes.Proposal.Notes,
                proposalRes.Proposal.Delta))).Result).Value);
        Assert.Equal(1, applyRes.Item!.Quantity);
        Assert.Equal(usagesBeforeApply, db.AiUsages.Count());
    }

    [Fact]
    public async Task Assistant_EnforcesDailyLimitOf30Queries()
    {
        await using var db = TestHelpers.NewDbContext();
        var userId = Guid.NewGuid();
        for (var i = 0; i < InventoryController.MaxInventoryQueriesPerDay; i++)
            db.AiUsages.Add(new AiUsage { UserId = userId, Kind = AiUsage.InventoryQuery });
        await db.SaveChangesAsync();

        var (controller, _, assistant) = NewController(db, userId);
        assistant.Handler = (_, _) => new InventoryIntent(InventoryActionKind.Summary);

        var blocked = await controller.Ask(new InventoryAskRequest("resumen"));
        var obj = Assert.IsType<ObjectResult>(blocked.Result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, obj.StatusCode);
    }
}

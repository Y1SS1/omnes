using TaskFlow.Api.Dtos;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class FoundryInventoryAssistantTests
{
    [Fact]
    public void ParseResponse_ReadsLowestStockQueryIntent()
    {
        var json = """
            {
              "action": "List",
              "search": null,
              "category": null,
              "lowStockOnly": false,
              "sortByLowest": true,
              "maxQuantity": null,
              "name": null,
              "quantity": null,
              "initialQuantity": null,
              "minStock": null,
              "unit": null,
              "unitPrice": null,
              "notes": null,
              "delta": null
            }
            """;

        var intent = FoundryInventoryAssistant.ParseResponse(json);

        Assert.Equal(InventoryActionKind.List, intent.Action);
        Assert.True(intent.SortByLowest);
        Assert.False(intent.LowStockOnly);
    }

    [Fact]
    public void ParseResponse_ReadsCreateWithInitialStockAndUnit()
    {
        var json = """
            {
              "action": "Create",
              "search": null,
              "category": "Insumos",
              "lowStockOnly": null,
              "sortByLowest": null,
              "maxQuantity": null,
              "name": "Papas fritas",
              "quantity": 2,
              "initialQuantity": 10,
              "minStock": null,
              "unit": "kilos",
              "unitPrice": null,
              "notes": null,
              "delta": null
            }
            """;

        var intent = FoundryInventoryAssistant.ParseResponse(json);

        Assert.Equal(InventoryActionKind.Create, intent.Action);
        Assert.Equal("Papas fritas", intent.Name);
        Assert.Equal(2, intent.Quantity);
        Assert.Equal(10, intent.InitialQuantity);
        Assert.Equal("kilos", intent.Unit);
    }

    [Fact]
    public void ParseResponse_RejectsInvalidJson()
    {
        Assert.Throws<InventoryAssistantException>(() => FoundryInventoryAssistant.ParseResponse("not json"));
    }
}

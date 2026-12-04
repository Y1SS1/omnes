export type BudgetItemType = "Asset" | "Liability";

export interface BudgetQuoteBlocks {
  priceRange: string;
  bestValue: string;
  suppliers: string;
  sources: string | null;
  // Product pages where the best option can be bought; when present they replace the sources.
  buyLinks: BudgetBuyLink[] | null;
}

export interface BudgetBuyLink {
  store: string;
  url: string;
}

export interface BudgetItemDto {
  id: string;
  name: string;
  type: BudgetItemType;
  category: string;
  estimatedAmount: number;
  aiQuoteSummary: string | null;
  aiQuotedAt: string | null;
  quote: BudgetQuoteBlocks | null;
}

export interface BudgetProjectDto {
  id: string;
  name: string;
  createdAt: string;
  items: BudgetItemDto[];
}

export interface BudgetProjectSummaryDto {
  id: string;
  name: string;
  createdAt: string;
  itemCount: number;
  // How far quoting got (quotedCount of assetCount) and whether the wallet executes this budget.
  assetCount: number;
  quotedCount: number;
  inWallet: boolean;
}

// A budget line copied from an imported Excel into the wallet ("Presupuesto planificado").
export interface PlannedItemDto {
  id: string;
  budgetProjectId: string;
  budgetProjectName: string;
  name: string;
  category: string;
  type: BudgetItemType;
  amount: number;
  createdAt: string;
}

export interface UpdatePlannedItemRequest {
  name: string;
  category: string;
  type: BudgetItemType;
  amount: number;
}

// Reports on the budget the wallet is executing.
export interface PlannedCategorySlice {
  category: string;
  amount: number;
  percent: number;
}

// priceMin/priceMax are null when the asset is not quoted yet or the AI gave no CLP amount.
export interface AssetQuoteComparison {
  name: string;
  estimatedAmount: number;
  priceMin: number | null;
  priceMax: number | null;
}

export interface PlannedBudgetReportDto {
  projectId: string | null;
  projectName: string | null;
  // True when the analysed budget is the one in the wallet (its split then uses the wallet's edits).
  inWallet: boolean;
  assetsTotal: number;
  liabilitiesTotal: number;
  byCategory: PlannedCategorySlice[];
  assetQuotes: AssetQuoteComparison[];
}

// "Describir con IA": a budget the AI proposes from a description, not saved until reviewed.
export interface BudgetDraftItemDto {
  name: string;
  category: string;
  type: BudgetItemType;
  estimatedAmount: number;
}

export interface BudgetDraftDto {
  items: BudgetDraftItemDto[];
  remainingToday: number;
}

// "¿Qué me falta?": what the AI thinks a saved budget is missing; nothing is saved until the user adds it.
export interface BudgetSuggestionDto {
  name: string;
  category: string;
  type: BudgetItemType;
  estimatedAmount: number;
  reason: string;
}

export interface BudgetReviewDto {
  suggestions: BudgetSuggestionDto[];
  remainingToday: number;
}

// Inventory module: private per account, focused on stock & replenishment, with read-only MCP.
export type InventoryStockStatus = "Ok" | "LowStock" | "OutOfStock";

export interface InventoryItemDto {
  id: string;
  name: string;
  category: string;
  quantity: number;
  initialQuantity: number;
  minStock: number;
  unit: string;
  unitPrice: number;
  notes: string | null;
  remainingPercent: number;
  status: InventoryStockStatus;
  isLowStock: boolean;
  updatedAt: string;
}

export interface InventoryCategorySummaryDto {
  category: string;
  productCount: number;
  totalUnits: number;
  totalValue: number;
  lowStockCount: number;
  outOfStockCount: number;
}

export interface InventorySummaryDto {
  productCount: number;
  totalUnits: number;
  totalValue: number;
  lowStockCount: number;
  outOfStockCount: number;
  byCategory: InventoryCategorySummaryDto[];
}

export interface InventoryListResponseDto {
  items: InventoryItemDto[];
  summary: InventorySummaryDto;
}

export interface UpsertInventoryItemRequest {
  name: string;
  category: string;
  quantity: number;
  initialQuantity?: number;
  minStock?: number;
  unit?: string;
  unitPrice?: number;
  notes: string | null;
}

export type InventoryImportPriceSource = "Estimated" | "AiQuote";

export interface ImportProjectInventoryResultDto {
  importedCount: number;
  skippedCount: number;
  items: InventoryItemDto[];
  aiPricedCount: number;
}

export type InventoryActionKind = "List" | "Summary" | "Create" | "Update" | "AdjustStock" | "Delete" | "Unknown";

export interface InventoryProposalDto {
  action: InventoryActionKind;
  summary: string;
  itemId: string | null;
  name: string | null;
  category: string | null;
  quantity: number | null;
  initialQuantity: number | null;
  minStock: number | null;
  unit: string | null;
  unitPrice: number | null;
  notes: string | null;
  delta: number | null;
}

export interface InventoryAskResponseDto {
  message: string;
  items: InventoryItemDto[] | null;
  summary: InventorySummaryDto | null;
  proposal: InventoryProposalDto | null;
  remainingToday: number;
}

export interface InventoryApplyRequest {
  action: InventoryActionKind;
  itemId: string | null;
  name: string | null;
  category: string | null;
  quantity: number | null;
  initialQuantity: number | null;
  minStock: number | null;
  unit: string | null;
  unitPrice: number | null;
  notes: string | null;
  delta: number | null;
}

export interface InventoryApplyResponseDto {
  message: string;
  item: InventoryItemDto | null;
}

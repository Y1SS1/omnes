import { api } from "./client";
import type {
  ImportProjectInventoryResultDto,
  InventoryApplyRequest,
  InventoryApplyResponseDto,
  InventoryAskResponseDto,
  InventoryImportPriceSource,
  InventoryItemDto,
  InventoryListResponseDto,
  UpsertInventoryItemRequest,
} from "./types";

export async function getInventory(params?: { search?: string; category?: string; lowStockOnly?: boolean }) {
  const { data } = await api.get<InventoryListResponseDto>("/inventory", { params });
  return data;
}

export async function createInventoryItem(request: UpsertInventoryItemRequest) {
  const { data } = await api.post<InventoryItemDto>("/inventory", request);
  return data;
}

export async function updateInventoryItem(id: string, request: UpsertInventoryItemRequest) {
  const { data } = await api.put<InventoryItemDto>(`/inventory/${id}`, request);
  return data;
}

export async function adjustInventoryStock(id: string, delta: number) {
  const { data } = await api.patch<InventoryItemDto>(`/inventory/${id}/stock`, { delta });
  return data;
}

export async function deleteInventoryItem(id: string) {
  await api.delete(`/inventory/${id}`);
}

export async function importInventoryFromProject(
  projectId: string,
  priceSource: InventoryImportPriceSource = "Estimated"
) {
  const { data } = await api.post<ImportProjectInventoryResultDto>(`/inventory/import-project/${projectId}`, null, {
    params: { priceSource },
  });
  return data;
}

export async function askInventoryAssistant(question: string) {
  const { data } = await api.post<InventoryAskResponseDto>("/inventory/ask", { question });
  return data;
}

export async function applyInventoryProposal(request: InventoryApplyRequest) {
  const { data } = await api.post<InventoryApplyResponseDto>("/inventory/apply", request);
  return data;
}

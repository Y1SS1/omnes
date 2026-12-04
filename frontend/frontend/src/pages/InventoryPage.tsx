import { useEffect, useMemo, useState, type FormEvent } from "react";
import {
  AlertTriangle,
  CheckCircle2,
  Download,
  Minus,
  Package,
  Pencil,
  Plus,
  Search,
  Sparkles,
  Trash2,
  XCircle,
} from "lucide-react";
import {
  adjustInventoryStock,
  applyInventoryProposal,
  askInventoryAssistant,
  createInventoryItem,
  deleteInventoryItem,
  getInventory,
  importInventoryFromProject,
  updateInventoryItem,
} from "../api/inventory";
import { apiErrorMessage, getProjects } from "../api/budgetProjects";
import type {
  BudgetProjectSummaryDto,
  InventoryAskResponseDto,
  InventoryItemDto,
  InventoryStockStatus,
  InventorySummaryDto,
} from "../api/types";
import { Select } from "../components/Select";
import { Button, Card, Input, Modal, PageTitle } from "../components/ui";
import { useConfirm } from "../components/useConfirm";

const EMPTY_SUMMARY: InventorySummaryDto = {
  productCount: 0,
  totalUnits: 0,
  totalValue: 0,
  lowStockCount: 0,
  outOfStockCount: 0,
  byCategory: [],
};

const QUICK_EXAMPLES = [
  "¿Qué es lo que menos tengo en stock?",
  "¿Qué productos están por reponer?",
  "Agrega 10 kilos de papas fritas en Insumos",
];

const UNIT_SUGGESTIONS = ["unidades", "kilos", "gramos", "litros", "cajas", "paquetes"];

type FormState = {
  name: string;
  category: string;
  quantity: string;
  initialQuantity: string;
  unit: string;
  notes: string;
};

const INITIAL_FORM: FormState = {
  name: "",
  category: "",
  quantity: "10",
  initialQuantity: "10",
  unit: "unidades",
  notes: "",
};

function StatusBadge({ status }: { status: InventoryStockStatus }) {
  if (status === "OutOfStock") {
    return (
      <span className="inline-flex items-center gap-1 rounded-full bg-danger-soft px-2.5 py-0.5 text-xs font-semibold text-ember">
        <XCircle size={12} aria-hidden="true" />
        Agotado
      </span>
    );
  }
  if (status === "LowStock") {
    return (
      <span className="inline-flex items-center gap-1 rounded-full bg-warn-soft px-2.5 py-0.5 text-xs font-semibold text-warn">
        <AlertTriangle size={12} aria-hidden="true" />
        Stock bajo
      </span>
    );
  }
  return (
    <span className="inline-flex items-center gap-1 rounded-full bg-mint/15 px-2.5 py-0.5 text-xs font-semibold text-mint">
      <CheckCircle2 size={12} aria-hidden="true" />
      OK
    </span>
  );
}

function stockBarColor(status: InventoryStockStatus) {
  if (status === "OutOfStock") return "bg-ember";
  if (status === "LowStock") return "bg-brand";
  return "bg-mint";
}

export default function InventoryPage() {
  const { confirm, confirmDialog } = useConfirm();

  const [items, setItems] = useState<InventoryItemDto[]>([]);
  const [summary, setSummary] = useState<InventorySummaryDto>(EMPTY_SUMMARY);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  // Table filters
  const [search, setSearch] = useState("");
  const [selectedCategory, setSelectedCategory] = useState("__all__");
  const [lowStockOnly, setLowStockOnly] = useState(false);

  // Plain-language assistant
  const [question, setQuestion] = useState("");
  const [asking, setAsking] = useState(false);
  const [askError, setAskError] = useState<string | null>(null);
  const [askResult, setAskResult] = useState<InventoryAskResponseDto | null>(null);
  const [applying, setApplying] = useState(false);

  // Create / Edit modal
  const [formOpen, setFormOpen] = useState(false);
  const [editingItem, setEditingItem] = useState<InventoryItemDto | null>(null);
  const [form, setForm] = useState<FormState>(INITIAL_FORM);
  const [formError, setFormError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  // Import from budget modal
  const [importOpen, setImportOpen] = useState(false);
  const [projects, setProjects] = useState<BudgetProjectSummaryDto[]>([]);
  const [loadingProjects, setLoadingProjects] = useState(false);
  const [selectedProjectId, setSelectedProjectId] = useState("");
  const [importing, setImporting] = useState(false);
  const [importError, setImportError] = useState<string | null>(null);

  // Busy row id for +/- stock buttons
  const [adjustingId, setAdjustingId] = useState<string | null>(null);

  const refreshInventory = async () => {
    try {
      const data = await getInventory();
      setItems(data.items);
      setSummary(data.summary);
      setError(null);
    } catch (err) {
      setError(apiErrorMessage(err, "No se pudo cargar el inventario."));
    }
  };

  useEffect(() => {
    let cancelled = false;
    getInventory()
      .then((data) => {
        if (cancelled) return;
        setItems(data.items);
        setSummary(data.summary);
        setError(null);
      })
      .catch((err) => {
        if (cancelled) return;
        setError(apiErrorMessage(err, "No se pudo cargar el inventario."));
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const categoryOptions = useMemo(() => {
    const names = Array.from(new Set(items.map((i) => i.category))).sort((a, b) => a.localeCompare(b, "es"));
    return [{ value: "__all__", label: "Todas las categorías" }, ...names.map((c) => ({ value: c, label: c }))];
  }, [items]);

  const filteredItems = useMemo(() => {
    const term = search.trim().toLowerCase();
    return items.filter((item) => {
      if (selectedCategory !== "__all__" && item.category !== selectedCategory) return false;
      if (lowStockOnly && !item.isLowStock) return false;
      if (term.length > 0) {
        const haystack = `${item.name} ${item.category} ${item.unit} ${item.notes ?? ""}`.toLowerCase();
        if (!haystack.includes(term)) return false;
      }
      return true;
    });
  }, [items, search, selectedCategory, lowStockOnly]);

  const openCreateModal = () => {
    setEditingItem(null);
    setForm(INITIAL_FORM);
    setFormError(null);
    setFormOpen(true);
  };

  const openEditModal = (item: InventoryItemDto) => {
    setEditingItem(item);
    setForm({
      name: item.name,
      category: item.category,
      quantity: String(item.quantity),
      initialQuantity: String(item.initialQuantity),
      unit: item.unit,
      notes: item.notes ?? "",
    });
    setFormError(null);
    setFormOpen(true);
  };

  const handleSaveItem = async (e: FormEvent) => {
    e.preventDefault();
    const quantity = Number.parseInt(form.quantity, 10);
    const initialQuantity = Number.parseInt(form.initialQuantity, 10);
    if (Number.isNaN(quantity) || quantity < 0) {
      setFormError("El stock actual debe ser un número entero mayor o igual a 0.");
      return;
    }
    if (Number.isNaN(initialQuantity) || initialQuantity < 1) {
      setFormError("El stock inicial debe ser al menos 1.");
      return;
    }

    setSaving(true);
    setFormError(null);
    try {
      const payload = {
        name: form.name.trim(),
        category: form.category.trim(),
        quantity,
        initialQuantity,
        unit: form.unit.trim() || "unidades",
        minStock: editingItem?.minStock ?? 0,
        unitPrice: editingItem?.unitPrice ?? 0,
        notes: form.notes.trim() || null,
      };
      if (editingItem) {
        await updateInventoryItem(editingItem.id, payload);
        setNotice(`Producto "${payload.name}" actualizado.`);
      } else {
        await createInventoryItem(payload);
        setNotice(`Producto "${payload.name}" agregado al inventario.`);
      }
      setFormOpen(false);
      await refreshInventory();
    } catch (err) {
      setFormError(apiErrorMessage(err, "No se pudo guardar el producto."));
    } finally {
      setSaving(false);
    }
  };

  const handleDeleteItem = async (item: InventoryItemDto) => {
    const ok = await confirm({
      title: "Eliminar producto",
      message: `¿Seguro que quieres eliminar "${item.name}" de tu inventario?`,
      confirmLabel: "Eliminar",
      danger: true,
    });
    if (!ok) return;

    try {
      await deleteInventoryItem(item.id);
      setNotice(`Producto "${item.name}" eliminado.`);
      await refreshInventory();
    } catch (err) {
      setError(apiErrorMessage(err, "No se pudo eliminar el producto."));
    }
  };

  const handleQuickStock = async (item: InventoryItemDto, delta: number) => {
    if (item.quantity + delta < 0) return;
    setAdjustingId(item.id);
    setError(null);
    try {
      await adjustInventoryStock(item.id, delta);
      await refreshInventory();
    } catch (err) {
      setError(apiErrorMessage(err, "No se pudo ajustar el stock."));
    } finally {
      setAdjustingId(null);
    }
  };

  const openImportModal = async () => {
    setImportOpen(true);
    setImportError(null);
    setLoadingProjects(true);
    try {
      const list = await getProjects();
      setProjects(list);
      setSelectedProjectId(list[0]?.id ?? "");
    } catch (err) {
      setImportError(apiErrorMessage(err, "No se pudieron cargar tus presupuestos."));
    } finally {
      setLoadingProjects(false);
    }
  };

  const handleImportProject = async () => {
    if (!selectedProjectId) return;
    setImporting(true);
    setImportError(null);
    try {
      const res = await importInventoryFromProject(selectedProjectId);
      setImportOpen(false);
      if (res.importedCount === 0 && res.skippedCount === 0) {
        setNotice("El presupuesto seleccionado no tenía activos para importar.");
      } else {
        const importedText = res.importedCount === 1 ? "1 producto" : `${res.importedCount} productos`;
        const skippedText = res.skippedCount === 1 ? "1 duplicado" : `${res.skippedCount} duplicados`;
        setNotice(`Se importaron ${importedText} al inventario y se saltaron ${skippedText}.`);
      }
      await refreshInventory();
    } catch (err) {
      setImportError(apiErrorMessage(err, "No se pudieron importar los productos del presupuesto."));
    } finally {
      setImporting(false);
    }
  };

  const runAsk = async (text: string) => {
    const trimmed = text.trim();
    if (!trimmed) return;
    setAsking(true);
    setAskError(null);
    setNotice(null);
    try {
      const res = await askInventoryAssistant(trimmed);
      setAskResult(res);
    } catch (err) {
      setAskError(apiErrorMessage(err, "No se pudo consultar el asistente de inventario."));
    } finally {
      setAsking(false);
    }
  };

  const handleAskSubmit = async (e: FormEvent) => {
    e.preventDefault();
    await runAsk(question);
  };

  const handleConfirmProposal = async () => {
    const proposal = askResult?.proposal;
    if (!proposal) return;
    setApplying(true);
    setAskError(null);
    try {
      const applied = await applyInventoryProposal({
        action: proposal.action,
        itemId: proposal.itemId,
        name: proposal.name,
        category: proposal.category,
        quantity: proposal.quantity,
        initialQuantity: proposal.initialQuantity,
        minStock: proposal.minStock,
        unit: proposal.unit,
        unitPrice: proposal.unitPrice,
        notes: proposal.notes,
        delta: proposal.delta,
      });
      setNotice(applied.message);
      setAskResult(null);
      setQuestion("");
      await refreshInventory();
    } catch (err) {
      setAskError(apiErrorMessage(err, "No se pudo aplicar el cambio."));
    } finally {
      setApplying(false);
    }
  };

  return (
    <div className="space-y-6 motion-safe:animate-page-in">
      <div className="flex flex-col sm:flex-row sm:items-start sm:justify-between gap-4">
        <PageTitle
          title="Inventario"
          subtitle="Controla tu stock y pregúntale a la IA qué te falta reponer en lenguaje normal."
        />
        <div className="flex flex-wrap gap-2 shrink-0">
          <Button variant="secondary" onClick={openImportModal}>
            <Download size={16} aria-hidden="true" />
            Traer desde un presupuesto
          </Button>
          <Button variant="primary" onClick={openCreateModal}>
            <Plus size={16} aria-hidden="true" />
            Nuevo producto
          </Button>
        </div>
      </div>

      {error && (
        <div className="rounded-[16px] border border-ember/30 bg-danger-soft px-4 py-3 text-sm text-ember motion-safe:animate-panel-in">
          {error}
        </div>
      )}

      {notice && (
        <div className="rounded-[16px] border border-mint/30 bg-paper px-4 py-3 text-sm text-mint flex items-center justify-between gap-3 motion-safe:animate-panel-in">
          <span>{notice}</span>
          <button
            type="button"
            onClick={() => setNotice(null)}
            className="text-xs font-semibold text-mid-gray hover:text-ink"
          >
            Cerrar
          </button>
        </div>
      )}

      {/* Plain-language assistant */}
      <Card>
        <div className="flex items-center justify-between gap-2 mb-3">
          <div className="flex items-center gap-2">
            <Sparkles size={18} className="text-accent shrink-0" aria-hidden="true" />
            <h2 className="text-base font-bold text-ink">Pregunta o actualiza tu stock en lenguaje normal</h2>
          </div>
          {askResult && (
            <span className="text-xs text-mid-gray">Quedan {askResult.remainingToday} consultas hoy</span>
          )}
        </div>

        <form onSubmit={handleAskSubmit} className="flex flex-col sm:flex-row gap-2">
          <Input
            value={question}
            onChange={(e) => setQuestion(e.target.value)}
            maxLength={400}
            placeholder='Ej: "¿Qué es lo que menos tengo en stock?" o "Resta 3 kilos a las papas fritas"'
            aria-label="Consulta o instrucción de inventario"
          />
          <Button type="submit" disabled={asking || !question.trim()} className="sm:shrink-0">
            {asking ? "Consultando..." : "Ir"}
          </Button>
        </form>

        <div className="mt-2.5 flex flex-wrap gap-1.5">
          {QUICK_EXAMPLES.map((example) => (
            <button
              key={example}
              type="button"
              disabled={asking}
              onClick={() => {
                setQuestion(example);
                void runAsk(example);
              }}
              className="rounded-full border border-hairline bg-canvas px-3 py-1 text-xs text-ink-soft hover:border-brand hover:text-accent transition-colors disabled:opacity-50"
            >
              {example}
            </button>
          ))}
        </div>

        {askError && (
          <div className="mt-3 rounded-[14px] border border-ember/30 bg-danger-soft px-3.5 py-2.5 text-sm text-ember motion-safe:animate-panel-in">
            {askError}
          </div>
        )}

        {askResult && (
          <div className="mt-4 space-y-3 motion-safe:animate-panel-in">
            <div className="rounded-[14px] bg-canvas border border-hairline px-4 py-3.5 text-sm text-ink space-y-3">
              <p className="leading-relaxed">{askResult.message}</p>

              {askResult.items && askResult.items.length > 0 && !askResult.proposal && (
                <ul className="divide-y divide-hairline/70 border-t border-hairline/70 pt-2">
                  {askResult.items.slice(0, 8).map((item) => (
                    <li key={item.id} className="flex flex-wrap items-center justify-between gap-2 py-1.5 text-xs">
                      <span className="font-semibold text-ink">
                        {item.name} <span className="font-normal text-mid-gray">({item.category})</span>
                      </span>
                      <span className="inline-flex items-center gap-2 text-ink-soft">
                        <span>
                          <strong className="text-ink">{item.quantity}</strong> / {item.initialQuantity} {item.unit} (
                          {item.remainingPercent}%)
                        </span>
                        <StatusBadge status={item.status} />
                      </span>
                    </li>
                  ))}
                </ul>
              )}
            </div>

            {askResult.proposal && (
              <div className="rounded-[16px] border-2 border-brand bg-brand-soft/45 p-4 flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3 motion-safe:animate-panel-in">
                <div>
                  <p className="text-xs font-bold uppercase tracking-wide text-accent">Propuesta pendiente de confirmación</p>
                  <p className="text-sm font-semibold text-ink mt-1">{askResult.proposal.summary}</p>
                </div>
                <div className="flex items-center gap-2 shrink-0">
                  <Button variant="secondary" disabled={applying} onClick={() => setAskResult(null)}>
                    Cancelar
                  </Button>
                  <Button
                    variant={askResult.proposal.action === "Delete" ? "danger" : "primary"}
                    disabled={applying}
                    onClick={handleConfirmProposal}
                  >
                    {applying ? "Aplicando..." : "Confirmar"}
                  </Button>
                </div>
              </div>
            )}
          </div>
        )}
      </Card>

      {/* 3 focused stock summary cards (no duplicate unit count or money value) */}
      <div className="grid grid-cols-1 sm:grid-cols-3 gap-3 sm:gap-4">
        <Card>
          <p className="text-xs font-semibold uppercase tracking-wide text-mid-gray">Productos</p>
          <p className="font-display text-2xl font-extrabold text-ink mt-1">{summary.productCount}</p>
          <p className="text-xs text-mid-gray mt-0.5">Registrados en tu inventario</p>
        </Card>
        <Card>
          <p className="text-xs font-semibold uppercase tracking-wide text-mid-gray">Por reponer (≤ 25%)</p>
          <p className={`font-display text-2xl font-extrabold mt-1 ${summary.lowStockCount > 0 ? "text-warn" : "text-mint"}`}>
            {summary.lowStockCount}
          </p>
          <p className="text-xs text-mid-gray mt-0.5">Queda un 25% o menos del stock inicial</p>
        </Card>
        <Card>
          <p className="text-xs font-semibold uppercase tracking-wide text-mid-gray">Agotados</p>
          <p className={`font-display text-2xl font-extrabold mt-1 ${summary.outOfStockCount > 0 ? "text-ember" : "text-mint"}`}>
            {summary.outOfStockCount}
          </p>
          <p className="text-xs text-mid-gray mt-0.5">Productos en 0</p>
        </Card>
      </div>

      {/* Filters + stock table */}
      <Card>
        <div className="flex flex-col md:flex-row md:items-center gap-3 mb-4">
          <div className="relative flex-1">
            <Search size={16} className="absolute left-3 top-1/2 -translate-y-1/2 text-mid-gray" aria-hidden="true" />
            <Input
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder="Buscar producto, categoría o nota..."
              aria-label="Buscar en inventario"
              className="!pl-9"
            />
          </div>
          <div className="w-full md:w-56">
            <Select
              aria-label="Filtrar por categoría"
              value={selectedCategory}
              onChange={setSelectedCategory}
              options={categoryOptions}
            />
          </div>
          <label className="inline-flex items-center gap-2 text-sm text-ink-soft cursor-pointer select-none shrink-0">
            <input
              type="checkbox"
              checked={lowStockOnly}
              onChange={(e) => setLowStockOnly(e.target.checked)}
              className="h-4 w-4 rounded accent-brand"
            />
            Solo por reponer o agotados
          </label>
        </div>

        {loading ? (
          <p className="py-10 text-center text-sm text-mid-gray">Cargando inventario...</p>
        ) : items.length === 0 ? (
          <div className="py-12 text-center space-y-3">
            <Package size={36} className="mx-auto text-mid-gray" aria-hidden="true" />
            <p className="text-sm font-semibold text-ink">Tu inventario está vacío</p>
            <p className="text-xs text-mid-gray max-w-md mx-auto">
              Agrega productos con su stock inicial y unidad (kilos, litros, unidades) o tráelos desde uno de tus presupuestos.
            </p>
            <div className="flex flex-wrap justify-center gap-2 pt-2">
              <Button variant="secondary" onClick={openImportModal}>
                Traer desde un presupuesto
              </Button>
              <Button variant="primary" onClick={openCreateModal}>
                Agregar primer producto
              </Button>
            </div>
          </div>
        ) : filteredItems.length === 0 ? (
          <p className="py-8 text-center text-sm text-mid-gray">No hay productos que coincidan con esos filtros.</p>
        ) : (
          <div className="overflow-x-auto -mx-4 sm:-mx-5 px-4 sm:px-5">
            <table className="w-full text-sm text-left border-collapse">
              <thead>
                <tr className="border-b border-hairline text-xs uppercase tracking-wide text-mid-gray">
                  <th className="py-2.5 pr-3 font-semibold">Producto</th>
                  <th className="py-2.5 px-3 font-semibold">Categoría</th>
                  <th className="py-2.5 px-3 font-semibold">Stock</th>
                  <th className="py-2.5 px-3 font-semibold">Estado</th>
                  <th className="py-2.5 pl-3 font-semibold text-right">Acciones</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-hairline/70">
                {filteredItems.map((item) => (
                  <tr key={item.id} className="hover:bg-canvas/70 transition-colors">
                    <td className="py-3 pr-3">
                      <div className="font-semibold text-ink">{item.name}</div>
                      {item.notes && <div className="text-xs text-mid-gray mt-0.5">{item.notes}</div>}
                    </td>
                    <td className="py-3 px-3">
                      <span className="inline-block rounded-full bg-canvas border border-hairline px-2.5 py-0.5 text-xs text-ink-soft">
                        {item.category}
                      </span>
                    </td>
                    <td className="py-3 px-3 min-w-[210px]">
                      <div className="flex items-center gap-2">
                        <button
                          type="button"
                          disabled={adjustingId === item.id || item.quantity <= 0}
                          onClick={() => handleQuickStock(item, -1)}
                          aria-label={`Restar 1 a ${item.name}`}
                          className="h-7 w-7 rounded-full border border-hairline bg-paper flex items-center justify-center text-ink-soft hover:border-brand hover:text-accent disabled:opacity-40 shrink-0"
                        >
                          <Minus size={13} aria-hidden="true" />
                        </button>
                        <div className="flex-1 min-w-0">
                          <div className="flex items-baseline justify-between gap-2 text-xs">
                            <span className="font-bold text-ink tabular-nums">
                              {item.quantity} / {item.initialQuantity} {item.unit}
                            </span>
                            <span className="text-mid-gray tabular-nums">{item.remainingPercent}%</span>
                          </div>
                          <div className="mt-1 h-1.5 w-full rounded-full bg-canvas overflow-hidden">
                            <div
                              className={`h-full rounded-full transition-all duration-300 ${stockBarColor(item.status)}`}
                              style={{ width: `${Math.min(100, Math.max(0, item.remainingPercent))}%` }}
                            />
                          </div>
                        </div>
                        <button
                          type="button"
                          disabled={adjustingId === item.id}
                          onClick={() => handleQuickStock(item, 1)}
                          aria-label={`Sumar 1 a ${item.name}`}
                          className="h-7 w-7 rounded-full border border-hairline bg-paper flex items-center justify-center text-ink-soft hover:border-brand hover:text-accent disabled:opacity-40 shrink-0"
                        >
                          <Plus size={13} aria-hidden="true" />
                        </button>
                      </div>
                    </td>
                    <td className="py-3 px-3 whitespace-nowrap">
                      <StatusBadge status={item.status} />
                    </td>
                    <td className="py-3 pl-3">
                      <div className="flex items-center justify-end gap-1">
                        <button
                          type="button"
                          onClick={() => openEditModal(item)}
                          aria-label={`Editar ${item.name}`}
                          className="rounded-full p-2 text-mid-gray hover:bg-surface-alt hover:text-ink transition-colors"
                        >
                          <Pencil size={15} aria-hidden="true" />
                        </button>
                        <button
                          type="button"
                          onClick={() => handleDeleteItem(item)}
                          aria-label={`Eliminar ${item.name}`}
                          className="rounded-full p-2 text-mid-gray hover:bg-danger-soft hover:text-ember transition-colors"
                        >
                          <Trash2 size={15} aria-hidden="true" />
                        </button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>

      {/* Create / Edit modal */}
      <Modal
        open={formOpen}
        onClose={() => setFormOpen(false)}
        title={editingItem ? "Editar producto" : "Nuevo producto"}
      >
        <form onSubmit={handleSaveItem} className="space-y-4">
          {formError && (
            <div className="rounded-[12px] border border-ember/30 bg-danger-soft px-3 py-2 text-xs text-ember">
              {formError}
            </div>
          )}

          <div>
            <label htmlFor="inv-name" className="block text-xs font-semibold text-ink-soft mb-1">
              Nombre del producto
            </label>
            <Input
              id="inv-name"
              required
              maxLength={200}
              value={form.name}
              onChange={(e) => setForm((f) => ({ ...f, name: e.target.value }))}
              placeholder="Ej: Papas fritas"
            />
          </div>

          <div>
            <label htmlFor="inv-category" className="block text-xs font-semibold text-ink-soft mb-1">
              Categoría
            </label>
            <Input
              id="inv-category"
              required
              maxLength={200}
              value={form.category}
              onChange={(e) => setForm((f) => ({ ...f, category: e.target.value }))}
              placeholder="Ej: Insumos"
            />
          </div>

          <div className="grid grid-cols-2 gap-3">
            <div>
              <label htmlFor="inv-qty" className="block text-xs font-semibold text-ink-soft mb-1">
                Stock actual
              </label>
              <Input
                id="inv-qty"
                type="number"
                min={0}
                required
                value={form.quantity}
                onChange={(e) => {
                  const val = e.target.value;
                  setForm((f) => ({
                    ...f,
                    quantity: val,
                    // While creating, keep initial stock synced with quantity unless edited separately.
                    initialQuantity: !editingItem && f.initialQuantity === f.quantity ? val : f.initialQuantity,
                  }));
                }}
              />
            </div>
            <div>
              <label htmlFor="inv-initial" className="block text-xs font-semibold text-ink-soft mb-1">
                Stock inicial (referencia)
              </label>
              <Input
                id="inv-initial"
                type="number"
                min={1}
                required
                value={form.initialQuantity}
                onChange={(e) => setForm((f) => ({ ...f, initialQuantity: e.target.value }))}
              />
            </div>
          </div>

          <div>
            <label htmlFor="inv-unit" className="block text-xs font-semibold text-ink-soft mb-1">
              Unidad de medida
            </label>
            <Input
              id="inv-unit"
              required
              maxLength={40}
              value={form.unit}
              onChange={(e) => setForm((f) => ({ ...f, unit: e.target.value }))}
              placeholder="Ej: kilos, litros, unidades, cajas"
            />
            <div className="mt-1.5 flex flex-wrap gap-1.5">
              {UNIT_SUGGESTIONS.map((u) => (
                <button
                  key={u}
                  type="button"
                  onClick={() => setForm((f) => ({ ...f, unit: u }))}
                  className={`rounded-full px-2.5 py-0.5 text-xs border transition-colors ${
                    form.unit === u
                      ? "border-brand bg-brand-soft text-accent font-semibold"
                      : "border-hairline bg-canvas text-ink-soft hover:border-brand"
                  }`}
                >
                  {u}
                </button>
              ))}
            </div>
          </div>

          <div>
            <label htmlFor="inv-notes" className="block text-xs font-semibold text-ink-soft mb-1">
              Notas (opcional)
            </label>
            <Input
              id="inv-notes"
              maxLength={500}
              value={form.notes}
              onChange={(e) => setForm((f) => ({ ...f, notes: e.target.value }))}
              placeholder="Proveedor, marca o detalle"
            />
          </div>

          <div className="flex justify-end gap-2 pt-2">
            <Button variant="secondary" onClick={() => setFormOpen(false)}>
              Cancelar
            </Button>
            <Button type="submit" disabled={saving}>
              {saving ? "Guardando..." : editingItem ? "Guardar cambios" : "Agregar"}
            </Button>
          </div>
        </form>
      </Modal>

      {/* Import from budget modal */}
      <Modal open={importOpen} onClose={() => setImportOpen(false)} title="Traer desde un presupuesto">
        <div className="space-y-4">
          <p className="text-sm text-ink-soft">
            Se importarán los ítems de tipo <strong>Activo</strong> con stock inicial 1 unidad (luego puedes ajustar
            cantidades y unidades). Los productos que ya existan con el mismo nombre se saltan sin duplicarse.
          </p>

          {importError && (
            <div className="rounded-[12px] border border-ember/30 bg-danger-soft px-3 py-2 text-xs text-ember">
              {importError}
            </div>
          )}

          {loadingProjects ? (
            <p className="text-sm text-mid-gray">Cargando presupuestos...</p>
          ) : projects.length === 0 ? (
            <p className="text-sm text-mid-gray">Todavía no tienes presupuestos creados.</p>
          ) : (
            <div>
              <label htmlFor="import-project" className="block text-xs font-semibold text-ink-soft mb-1">
                Presupuesto
              </label>
              <Select
                id="import-project"
                value={selectedProjectId}
                onChange={setSelectedProjectId}
                options={projects.map((p) => ({
                  value: p.id,
                  label: `${p.name} (${p.assetCount} activos)`,
                }))}
              />
            </div>
          )}

          <div className="flex justify-end gap-2 pt-2">
            <Button variant="secondary" onClick={() => setImportOpen(false)}>
              Cancelar
            </Button>
            <Button
              variant="primary"
              disabled={importing || loadingProjects || !selectedProjectId}
              onClick={handleImportProject}
            >
              {importing ? "Importando..." : "Importar productos"}
            </Button>
          </div>
        </div>
      </Modal>

      {confirmDialog}
    </div>
  );
}

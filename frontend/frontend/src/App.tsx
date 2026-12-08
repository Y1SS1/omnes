import { Navigate, Route, Routes } from "react-router-dom";
import { AuthProvider, useAuth } from "./context/AuthContext";
import { CurrencyProvider } from "./context/CurrencyContext";
import Layout from "./components/Layout";
import LoginPage from "./pages/LoginPage";
import PrivacyPage from "./pages/PrivacyPage";
import WalletPage from "./pages/WalletPage";
import InventoryPage from "./pages/InventoryPage";
import ReportsPage from "./pages/ReportsPage";
import BudgetProjectsPage from "./pages/BudgetProjectsPage";
import BudgetProjectPage from "./pages/BudgetProjectPage";
import WorkersAdminPage from "./pages/WorkersAdminPage";

function ProtectedRoute({ children }: { children: React.ReactNode }) {
  const { user } = useAuth();
  if (!user) return <Navigate to="/login" replace />;
  return <>{children}</>;
}

function AdminRoute({ children }: { children: React.ReactNode }) {
  const { isAdmin } = useAuth();
  if (!isAdmin) return <Navigate to="/" replace />;
  return <>{children}</>;
}

function AppRoutes() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route path="/privacidad" element={<PrivacyPage />} />
      <Route path="/register" element={<Navigate to="/login" replace />} />
      <Route path="/registro-trabajador" element={<Navigate to="/login" replace />} />
      <Route
        element={
          <ProtectedRoute>
            <Layout />
          </ProtectedRoute>
        }
      >
        {/* La pantalla de inicio es donde se suben y cotizan los presupuestos. */}
        <Route path="/" element={<BudgetProjectsPage />} />
        <Route path="/wallet" element={<WalletPage />} />
        <Route path="/inventory" element={<InventoryPage />} />
        {/* Presupuesto y Ahorros ahora viven dentro de Billetera. */}
        <Route path="/budget" element={<Navigate to="/wallet" replace />} />
        <Route path="/savings" element={<Navigate to="/wallet" replace />} />
        <Route path="/reports" element={<ReportsPage />} />
        <Route path="/presupuestos" element={<Navigate to="/" replace />} />
        <Route path="/presupuestos/:id" element={<BudgetProjectPage />} />
        <Route
          path="/trabajadores"
          element={
            <AdminRoute>
              <WorkersAdminPage />
            </AdminRoute>
          }
        />
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}

export default function App() {
  return (
    <AuthProvider>
      <CurrencyProvider>
        <AppRoutes />
      </CurrencyProvider>
    </AuthProvider>
  );
}

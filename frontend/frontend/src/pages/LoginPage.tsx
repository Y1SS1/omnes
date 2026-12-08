import { useEffect, useRef, useState } from "react";
import { Link, useNavigate } from "react-router-dom";
import * as authApi from "../api/auth";
import { useAuth } from "../context/AuthContext";
import { Logo } from "../components/Logo";

interface GoogleCredentialResponse {
  credential?: string;
}

interface GoogleIdApi {
  initialize: (options: {
    client_id: string;
    callback: (response: GoogleCredentialResponse) => void;
    auto_select?: boolean;
    cancel_on_tap_outside?: boolean;
    use_fedcm_for_prompt?: boolean;
  }) => void;
  renderButton: (
    parent: HTMLElement,
    options: {
      theme?: "outline" | "filled_blue" | "filled_black";
      size?: "large" | "medium" | "small";
      shape?: "rectangular" | "pill" | "circle" | "square";
      text?: "signin_with" | "signup_with" | "continue_with" | "signin";
      locale?: string;
      width?: number;
    }
  ) => void;
  prompt: () => void;
  cancel: () => void;
}

declare global {
  interface Window {
    google?: {
      accounts?: {
        id?: GoogleIdApi;
      };
    };
  }
}

const GSI_SCRIPT_SRC = "https://accounts.google.com/gsi/client";

function loadGoogleScript(): Promise<void> {
  if (window.google?.accounts?.id) return Promise.resolve();
  return new Promise((resolve, reject) => {
    const existing = document.querySelector<HTMLScriptElement>(`script[src="${GSI_SCRIPT_SRC}"]`);
    if (existing) {
      existing.addEventListener("load", () => resolve(), { once: true });
      existing.addEventListener("error", () => reject(new Error("No se pudo cargar Google.")), { once: true });
      return;
    }
    const script = document.createElement("script");
    script.src = GSI_SCRIPT_SRC;
    script.async = true;
    script.defer = true;
    script.onload = () => resolve();
    script.onerror = () => reject(new Error("No se pudo cargar el servicio de Google."));
    document.head.appendChild(script);
  });
}

export default function LoginPage() {
  const { loginWithGoogle } = useAuth();
  const navigate = useNavigate();
  const buttonHostRef = useRef<HTMLDivElement>(null);
  const [clientId, setClientId] = useState<string | null>(null);
  const [configLoaded, setConfigLoaded] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    let cancelled = false;
    authApi
      .getAuthConfig()
      .then((cfg) => {
        if (cancelled) return;
        setClientId(cfg.googleClientId);
        if (!cfg.googleClientId) {
          setError("El inicio de sesión con Google no está configurado en el servidor.");
        }
      })
      .catch(() => {
        if (!cancelled) setError("No se pudo conectar con el servidor para iniciar sesión.");
      })
      .finally(() => {
        if (!cancelled) setConfigLoaded(true);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    if (!clientId) return;
    let cancelled = false;

    loadGoogleScript()
      .then(() => {
        if (cancelled) return;
        const gsi = window.google?.accounts?.id;
        const host = buttonHostRef.current;
        if (!gsi || !host) return;

        gsi.initialize({
          client_id: clientId,
          auto_select: false,
          cancel_on_tap_outside: false,
          use_fedcm_for_prompt: true,
          callback: async (response) => {
            if (!response.credential) {
              setError("No se recibió la respuesta de Google. Intenta nuevamente.");
              return;
            }
            setError(null);
            setLoading(true);
            try {
              await loginWithGoogle(response.credential);
              navigate("/");
            } catch (err: unknown) {
              const message = (err as { response?: { data?: string } })?.response?.data;
              setError(typeof message === "string" && message ? message : "No se pudo iniciar sesión con Google.");
            } finally {
              setLoading(false);
            }
          },
        });

        host.innerHTML = "";
        gsi.renderButton(host, {
          theme: "outline",
          size: "large",
          shape: "pill",
          text: "continue_with",
          locale: "es",
          width: 312,
        });
        // Show Google One Tap directly on top of the login screen for 1-click sign-in.
        gsi.prompt();
      })
      .catch(() => {
        if (!cancelled) setError("No se pudo cargar el botón de Google. Revisa tu conexión e intenta de nuevo.");
      });

    return () => {
      cancelled = true;
      window.google?.accounts?.id?.cancel();
    };
  }, [clientId, loginWithGoogle, navigate]);

  return (
    <main className="min-h-screen flex items-center justify-center bg-night px-4 py-10 bg-[radial-gradient(circle_at_15%_10%,rgba(229,101,21,0.28),transparent_45%),radial-gradient(circle_at_90%_95%,rgba(248,248,248,0.07),transparent_40%)]">
      <div className="w-full max-w-sm bg-paper rounded-[28px] shadow-2xl p-8 motion-safe:animate-dialog-in">
        <div className="flex justify-center mb-2">
          <Logo width={40} height={40} />
        </div>
        <h1 className="font-display text-4xl font-extrabold text-center mb-1 text-ink">Omnes</h1>
        <p className="text-sm text-mid-gray text-center mb-6">Tus finanzas, presupuestos e inventario con IA</p>

        <div className="space-y-4">
          <div className="flex justify-center min-h-[44px]">
            {!configLoaded ? (
              <p className="text-sm text-mid-gray self-center">Cargando inicio de sesión...</p>
            ) : (
              <div ref={buttonHostRef} className={loading ? "opacity-60 pointer-events-none" : ""} />
            )}
          </div>

          {loading && <p className="text-xs text-center text-mid-gray">Verificando tu cuenta de Google...</p>}
          {error && <p className="text-sm text-center text-ember">{error}</p>}
        </div>

        <p className="text-xs text-center text-mid-gray mt-6 leading-relaxed">
          Al ingresar con Google, tu cuenta se crea automáticamente con tu nombre y correo.{" "}
          <Link to="/privacidad" className="text-accent font-semibold hover:underline">
            Política de privacidad
          </Link>
        </p>
      </div>
    </main>
  );
}

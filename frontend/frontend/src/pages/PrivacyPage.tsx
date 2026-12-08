import { Link } from "react-router-dom";
import { Logo } from "../components/Logo";
import { Card } from "../components/ui";

export default function PrivacyPage() {
  return (
    <main className="min-h-screen bg-canvas px-4 py-10">
      <div className="max-w-2xl mx-auto space-y-6 motion-safe:animate-page-in">
        <div className="flex items-center justify-between gap-4">
          <Link to="/login" className="inline-flex items-center gap-2 hover:opacity-80 transition-opacity">
            <Logo width={28} height={28} />
            <span className="font-display text-xl font-extrabold text-ink">Omnes</span>
          </Link>
          <Link to="/login" className="text-sm font-semibold text-accent hover:underline">
            Volver a iniciar sesión
          </Link>
        </div>

        <Card className="space-y-4">
          <h1 className="font-display text-2xl sm:text-3xl font-extrabold text-ink">Política de Privacidad</h1>
          <p className="text-sm text-ink-soft leading-relaxed">
            Omnes es una aplicación web para armar presupuestos, cotizar con IA y administrar inventario de negocios.
            Esta política explica en términos simples qué información recibimos cuando inicias sesión con Google.
          </p>

          <section className="space-y-1.5">
            <h2 className="text-base font-bold text-ink">1. Datos que recopilamos</h2>
            <p className="text-sm text-ink-soft leading-relaxed">
              Al ingresar con tu cuenta de Google, Omnes recibe únicamente tu <strong>nombre</strong> y tu{" "}
              <strong>correo electrónico verificado</strong>. No accedemos a tu contraseña de Google, tus correos, tu
              Drive ni ningún otro servicio de tu cuenta.
            </p>
          </section>

          <section className="space-y-1.5">
            <h2 className="text-base font-bold text-ink">2. Para qué usamos esos datos</h2>
            <p className="text-sm text-ink-soft leading-relaxed">
              Usamos tu nombre y correo exclusivamente para crear tu perfil, mostrar tu nombre dentro de la aplicación y
              mantener privados tus presupuestos, tu billetera y tu inventario.
            </p>
          </section>

          <section className="space-y-1.5">
            <h2 className="text-base font-bold text-ink">3. Compartición y eliminación de datos</h2>
            <p className="text-sm text-ink-soft leading-relaxed">
              No vendemos ni compartimos tus datos personales con terceros con fines comerciales. Si deseas eliminar tu
              cuenta y los registros asociados, puedes solicitarlo escribiendo al administrador del proyecto Omnes.
            </p>
          </section>
        </Card>
      </div>
    </main>
  );
}

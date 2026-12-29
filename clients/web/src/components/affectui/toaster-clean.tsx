import { useCallback, useState } from "react";
import { RiCheckLine, RiCloseLine, RiErrorWarningLine, RiInformationLine } from "@remixicon/react";

export type ToastTone = "info" | "success" | "error" | "warning";

export type ToastItem = {
  id: string;
  title: string;
  message?: string;
  tone?: ToastTone;
};

export function useToasts() {
  const [toasts, setToasts] = useState<ToastItem[]>([]);

  const dismiss = useCallback((id: string) => {
    setToasts((prev) => prev.filter((t) => t.id !== id));
  }, []);

  const push = useCallback(
    (toast: Omit<ToastItem, "id">) => {
      const id = `t-${Date.now()}-${Math.random().toString(36).slice(2, 7)}`;
      setToasts((prev) => [...prev.slice(-3), { ...toast, id }]);
      window.setTimeout(() => {
        setToasts((prev) => prev.filter((t) => t.id !== id));
      }, 4200);
    },
    []
  );

  return { toasts, push, dismiss };
}

type ToastStackProps = {
  toasts: ToastItem[];
  onDismiss: (id: string) => void;
};

export function ToastStack({ toasts, onDismiss }: ToastStackProps) {
  if (!toasts.length) return null;
  return (
    <div className="pointer-events-none fixed bottom-5 right-5 z-50 flex w-80 flex-col gap-2">
      {toasts.map((toast) => {
        const tone = toast.tone || "info";
        const toneClass =
          tone === "success"
            ? "border-emerald-500/30 text-emerald-400"
            : tone === "error"
              ? "border-red-500/30 text-red-400"
              : tone === "warning"
                ? "border-amber-500/30 text-amber-400"
                : "border-blue-500/30 text-blue-400";
        return (
          <div
            key={toast.id}
            className={`pointer-events-auto flex items-start gap-2.5 rounded-2xl border bg-[var(--bg-primary)]/95 p-3 shadow-xl backdrop-blur ${toneClass}`}
          >
            <span className="mt-0.5 shrink-0">
              {tone === "success" ? (
                <RiCheckLine size={15} />
              ) : tone === "error" || tone === "warning" ? (
                <RiErrorWarningLine size={15} />
              ) : (
                <RiInformationLine size={15} />
              )}
            </span>
            <div className="min-w-0 flex-1">
              <div className="text-xs font-semibold text-[var(--text-primary)]">{toast.title}</div>
              {toast.message && (
                <div className="mt-0.5 break-words text-[11px] text-[var(--text-secondary)]">{toast.message}</div>
              )}
            </div>
            <button
              type="button"
              onClick={() => onDismiss(toast.id)}
              className="shrink-0 rounded-md p-0.5 text-[var(--text-muted)] hover:bg-white/10 hover:text-[var(--text-primary)]"
            >
              <RiCloseLine size={13} />
            </button>
          </div>
        );
      })}
    </div>
  );
}

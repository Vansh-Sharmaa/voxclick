import { useEffect, useRef, useState } from "react";
import { RiCheckLine, RiCloseLine, RiShieldCheckLine } from "@remixicon/react";

export type ApprovalRequest = {
  id: string;
  title?: string;
  tool?: string;
  detail?: string;
  risk?: string;
};

type ApprovalCardProps = {
  request: ApprovalRequest;
  onRespond: (id: string, decision: "allow" | "deny" | "always") => void;
  compact?: boolean;
  deadline?: number;
};

export function ApprovalCard({ request, onRespond, compact = false, deadline }: ApprovalCardProps) {
  const [remaining, setRemaining] = useState<number>(() =>
    typeof deadline === "number" ? Math.max(0, Math.ceil((deadline - Date.now()) / 1000)) : -1
  );
  const expiredRef = useRef(false);
  useEffect(() => {
    if (typeof deadline !== "number") {
      setRemaining(-1);
      return;
    }
    expiredRef.current = false;
    const tick = () => {
      const left = Math.max(0, Math.ceil((deadline - Date.now()) / 1000));
      setRemaining(left);
      if (left <= 0 && !expiredRef.current) {
        expiredRef.current = true;
        onRespond(request.id, "deny");
      }
    };
    tick();
    const timer = window.setInterval(tick, 500);
    return () => window.clearInterval(timer);
  }, [deadline, onRespond, request.id]);
  const risk = (request.risk || "medium").toLowerCase();
  const riskClass =
    risk === "high"
      ? "border-red-500/40 bg-red-500/15 text-red-300"
      : risk === "low"
        ? "border-emerald-500/40 bg-emerald-500/15 text-emerald-300"
        : "border-amber-500/40 bg-amber-500/15 text-amber-300";
  return (
    <div className={`rounded-2xl border border-amber-500/30 bg-[var(--bg-secondary)] ${compact ? "p-3" : "p-4"}`}>
      <div className="flex items-start justify-between gap-3">
        <div className="flex items-start gap-2.5 min-w-0">
          <span className="mt-0.5 flex h-7 w-7 shrink-0 items-center justify-center rounded-xl border border-amber-500/30 bg-amber-500/15 text-amber-300">
            <RiShieldCheckLine size={15} />
          </span>
          <div className="min-w-0">
            <div className="text-sm font-semibold text-[var(--text-primary)]">
              {request.title || "Approve this action?"}
            </div>
            <div className="mt-0.5 text-xs text-[var(--text-secondary)]">
              {request.tool ? (
                <span className="font-mono text-[11px] text-amber-300">{request.tool}</span>
              ) : null}
              {request.detail ? `${request.tool ? " · " : ""}${request.detail}` : ""}
            </div>
          </div>
        </div>
        <div className="flex shrink-0 flex-col items-end gap-1">
          <span className={`rounded-full border px-2 py-0.5 text-[10px] font-semibold uppercase ${riskClass}`}>
            {risk} risk
          </span>
          {remaining >= 0 && (
            <span className="font-mono text-[10px] text-amber-300/80">
              auto-deny in {Math.floor(remaining / 60)}:{String(remaining % 60).padStart(2, "0")}
            </span>
          )}
        </div>
      </div>
      <div className="mt-3 flex flex-wrap items-center justify-end gap-2">
        <button
          type="button"
          onClick={() => onRespond(request.id, "deny")}
          className="inline-flex items-center gap-1.5 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-1.5 text-xs font-medium text-[var(--text-secondary)] hover:text-red-300"
        >
          <RiCloseLine size={14} />
          <span>Deny</span>
        </button>
        <button
          type="button"
          onClick={() => onRespond(request.id, "always")}
          className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-1.5 text-xs font-medium text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
        >
          Always allow
        </button>
        <button
          type="button"
          onClick={() => onRespond(request.id, "allow")}
          className="inline-flex items-center gap-1.5 rounded-xl bg-blue-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-blue-500"
        >
          <RiCheckLine size={14} />
          <span>Allow once</span>
        </button>
      </div>
    </div>
  );
}

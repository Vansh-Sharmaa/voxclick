import { useEffect, useState } from "react";
import { RiCheckLine, RiCloseLine, RiErrorWarningLine, RiLoader4Line, RiTimeLine } from "@remixicon/react";

export type AgentPlanStatus = "pending" | "active" | "running" | "done" | "completed" | "error" | "failed" | "cancelled";

export type AgentPlanStep = {
  id: string;
  title: string;
  status: string;
  detail?: string;
};

type AgentPlanProps = {
  title?: string;
  steps: AgentPlanStep[];
  compact?: boolean;
  startedAt?: number;
  onCancel?: () => void;
};

export function AgentPlan({ title = "Agent Plan", steps, compact = false, startedAt, onCancel }: AgentPlanProps) {
  const doneCount = steps.filter((s) => ["done", "completed"].includes(s.status)).length;
  const hasActive = steps.some((s) => ["active", "running"].includes(s.status));
  const pct = steps.length ? Math.round((doneCount / steps.length) * 100) : 0;
  const [elapsed, setElapsed] = useState(0);

  useEffect(() => {
    if (!startedAt || !hasActive) return;
    const update = () => setElapsed(Math.max(0, Math.floor((Date.now() - startedAt) / 1000)));
    update();
    const timer = window.setInterval(update, 1000);
    return () => window.clearInterval(timer);
  }, [startedAt, hasActive]);

  if (!steps.length) return null;

  return (
    <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
      <div className="flex items-center justify-between gap-2">
        <div className="flex items-center gap-2 min-w-0">
          <span className="text-xs font-semibold text-[var(--text-primary)]">{title}</span>
          <span className="rounded-full bg-[var(--bg-hover)] px-2 py-0.5 text-[10px] text-[var(--text-secondary)]">
            {doneCount}/{steps.length}
          </span>
        </div>
        <div className="flex items-center gap-2 shrink-0">
          {startedAt && hasActive && (
            <span className="inline-flex items-center gap-1 text-[10px] text-[var(--text-muted)]">
              <RiTimeLine size={11} />
              {String(Math.floor(elapsed / 60)).padStart(2, "0")}:{String(elapsed % 60).padStart(2, "0")}
            </span>
          )}
          {onCancel && hasActive && (
            <button
              type="button"
              onClick={onCancel}
              className="rounded-full border border-[var(--border-subtle)] px-2 py-0.5 text-[10px] text-[var(--text-secondary)] hover:text-red-400"
            >
              Stop
            </button>
          )}
        </div>
      </div>

      <div className="mt-2.5 h-1 overflow-hidden rounded-full bg-white/10">
        <div
          className="h-full rounded-full bg-gradient-to-r from-blue-500 to-cyan-400 transition-all duration-500"
          style={{ width: `${pct}%` }}
        />
      </div>

      <ol className={`mt-2.5 space-y-1 ${compact ? "max-h-36 overflow-y-auto" : ""}`}>
        {steps.map((step) => {
          const done = ["done", "completed"].includes(step.status);
          const active = ["active", "running"].includes(step.status);
          const failed = ["error", "failed", "cancelled"].includes(step.status);
          return (
            <li key={step.id} className="flex items-start gap-2 text-xs">
              <span className="mt-0.5 flex h-4 w-4 shrink-0 items-center justify-center">
                {done ? (
                  <RiCheckLine size={13} className="text-emerald-400" />
                ) : active ? (
                  <RiLoader4Line size={13} className="animate-spin text-blue-400" />
                ) : failed ? (
                  <RiErrorWarningLine size={13} className="text-red-400" />
                ) : (
                  <span className="h-1.5 w-1.5 rounded-full bg-zinc-600" />
                )}
              </span>
              <div className="min-w-0 flex-1">
                <div
                  className={`leading-snug ${
                    active
                      ? "font-medium text-[var(--text-primary)]"
                      : done
                        ? "text-[var(--text-secondary)] line-through decoration-white/20"
                        : failed
                          ? "text-red-300"
                          : "text-[var(--text-secondary)]"
                  }`}
                >
                  {step.title}
                </div>
                {step.detail && <div className="text-[10px] text-[var(--text-muted)]">{step.detail}</div>}
              </div>
            </li>
          );
        })}
      </ol>
    </div>
  );
}

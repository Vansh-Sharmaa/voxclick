import { RiCheckLine, RiCloseLine, RiErrorWarningLine, RiLoader4Line } from "@remixicon/react";
import type { ToolCallStatus } from "@/components/affectui/tool-call-card-clean";

export type ActivityEntry = {
  id: string;
  name: string;
  summary?: string;
  status: ToolCallStatus;
  duration?: number;
  startedAt?: number;
};

type ActivityLogProps = {
  title?: string;
  entries: ActivityEntry[];
  maxHeight?: number;
};

export function ActivityLog({ title = "Agent Activity", entries, maxHeight = 260 }: ActivityLogProps) {
  return (
    <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
      <div className="flex items-center justify-between">
        <span className="text-xs font-semibold text-[var(--text-primary)]">{title}</span>
        <span className="rounded-full bg-[var(--bg-hover)] px-2 py-0.5 text-[10px] text-[var(--text-secondary)]">
          {entries.length} call{entries.length === 1 ? "" : "s"}
        </span>
      </div>
      <div className="mt-3 overflow-y-auto pr-1" style={{ maxHeight }}>
        {entries.length === 0 ? (
          <div className="py-5 text-center text-xs text-[var(--text-muted)]">
            Tool calls and verification steps will appear here.
          </div>
        ) : (
          <ol className="relative space-y-2.5 pl-4">
            <span className="absolute left-[5px] top-1.5 bottom-1.5 w-px bg-[var(--border-subtle)]" />
            {entries.map((entry) => (
              <li key={entry.id} className="relative">
                <span className="absolute -left-4 top-1 flex h-2.5 w-2.5 items-center justify-center rounded-full bg-[var(--bg-secondary)]">
                  {entry.status === "success" ? (
                    <span className="h-2 w-2 rounded-full bg-emerald-400" />
                  ) : entry.status === "error" ? (
                    <span className="h-2 w-2 rounded-full bg-red-400" />
                  ) : entry.status === "running" ? (
                    <span className="h-2 w-2 animate-pulse rounded-full bg-blue-400" />
                  ) : (
                    <span className="h-2 w-2 rounded-full bg-zinc-500" />
                  )}
                </span>
                <div className="flex items-start justify-between gap-2">
                  <div className="min-w-0">
                    <div className="flex items-center gap-1.5 text-xs font-medium text-[var(--text-primary)]">
                      {entry.status === "success" ? (
                        <RiCheckLine size={12} className="shrink-0 text-emerald-400" />
                      ) : entry.status === "error" ? (
                        <RiErrorWarningLine size={12} className="shrink-0 text-red-400" />
                      ) : entry.status === "running" ? (
                        <RiLoader4Line size={12} className="shrink-0 animate-spin text-blue-400" />
                      ) : (
                        <RiCloseLine size={12} className="shrink-0 text-zinc-500" />
                      )}
                      <span className="truncate">{entry.name}</span>
                    </div>
                    {entry.summary && (
                      <div className="mt-0.5 truncate text-[11px] text-[var(--text-secondary)]">{entry.summary}</div>
                    )}
                  </div>
                  {typeof entry.duration === "number" && (
                    <span className="shrink-0 font-mono text-[10px] text-[var(--text-muted)]">
                      {entry.duration < 1000 ? `${Math.round(entry.duration)}ms` : `${(entry.duration / 1000).toFixed(1)}s`}
                    </span>
                  )}
                </div>
              </li>
            ))}
          </ol>
        )}
      </div>
    </div>
  );
}

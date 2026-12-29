import { RiArrowDownSLine, RiArrowUpSLine } from "@remixicon/react";

type UsageMeterProps = {
  provider?: string;
  inputTokens?: number;
  outputTokens?: number;
  compact?: boolean;
};

function formatTokens(value: number): string {
  if (!value) return "0";
  if (value >= 1_000_000) return `${(value / 1_000_000).toFixed(1)}M`;
  if (value >= 1_000) return `${(value / 1_000).toFixed(1)}k`;
  return String(value);
}

export function UsageMeter({ provider, inputTokens = 0, outputTokens = 0, compact = false }: UsageMeterProps) {
  const total = inputTokens + outputTokens;
  if (!provider && !total) return null;
  if (compact) {
    return (
      <span
        className="inline-flex items-center gap-1.5 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2 py-0.5 text-[10px] text-[var(--text-secondary)]"
        title={`${provider || "model"} · input ${inputTokens} · output ${outputTokens}`}
      >
        <span className="h-1.5 w-1.5 rounded-full bg-emerald-400" />
        <span className="max-w-[90px] truncate">{provider || "model"}</span>
        {total > 0 && <span className="text-[var(--text-muted)]">· {formatTokens(total)} tok</span>}
      </span>
    );
  }
  return (
    <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
      <div className="flex items-center justify-between">
        <span className="text-xs font-semibold text-[var(--text-primary)]">Usage</span>
        <span className="inline-flex items-center gap-1.5 text-[10px] text-[var(--text-secondary)]">
          <span className="h-1.5 w-1.5 rounded-full bg-emerald-400" />
          <span className="max-w-[140px] truncate">{provider || "no model call yet"}</span>
        </span>
      </div>
      <div className="mt-3 grid grid-cols-2 gap-2">
        <div className="rounded-xl bg-[var(--bg-primary)] px-3 py-2">
          <div className="flex items-center gap-1 text-[10px] uppercase tracking-wider text-[var(--text-muted)]">
            <RiArrowDownSLine size={12} className="text-blue-400" />
            <span>Input</span>
          </div>
          <div className="mt-0.5 text-base font-semibold tabular-nums">{formatTokens(inputTokens)}</div>
        </div>
        <div className="rounded-xl bg-[var(--bg-primary)] px-3 py-2">
          <div className="flex items-center gap-1 text-[10px] uppercase tracking-wider text-[var(--text-muted)]">
            <RiArrowUpSLine size={12} className="text-cyan-400" />
            <span>Output</span>
          </div>
          <div className="mt-0.5 text-base font-semibold tabular-nums">{formatTokens(outputTokens)}</div>
        </div>
      </div>
      <div className="mt-2.5 flex h-1.5 overflow-hidden rounded-full bg-white/10">
        <div
          className="h-full bg-blue-500"
          style={{ width: `${total ? Math.max(4, (inputTokens / total) * 100) : 0}%` }}
        />
        <div
          className="h-full bg-cyan-400"
          style={{ width: `${total ? Math.max(4, (outputTokens / total) * 100) : 0}%` }}
        />
      </div>
      <div className="mt-1.5 text-right text-[10px] text-[var(--text-muted)]">{total.toLocaleString()} tokens total</div>
    </div>
  );
}

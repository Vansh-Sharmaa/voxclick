import {
  RiAlertLine,
  RiArrowRightLine,
  RiCheckLine,
  RiCloseLine,
  RiContractLeftRightLine,
  RiExpandLeftRightLine,
  RiMicLine,
  RiPauseLine,
  RiSparkling2Line,
  RiStopLine,
  RiTimeLine,
} from "@remixicon/react";
import { ThinkingLoader } from "@/components/affectui/thinking-loader-clean";
import { postToHost } from "../bridge";
import {
  ACTIVE_JOB_STATUSES,
  WAITING_JOB_STATUSES,
  formatElapsed,
  jobStepLabel,
  shortTitle,
  type LiveJob,
  type NotchMusic,
  type NotchState,
  type ToolEntry,
} from "./types";

type NotchHeaderProps = {
  open: boolean;
  expanded: boolean;
  machine: NotchState;
  micLevel: number;
  phase: string | null;
  lastErrorText: string;
  tools: ToolEntry[];
  pillJob: LiveJob | null;
  nowTick: number;
  music: NotchMusic;
  blackout: boolean;
  hasApprovals: boolean;
  hasPeek: boolean;
  onOpen: () => void;
  onToggleExpanded: () => void;
  onCollapse: () => void;
  onOpenFromPeek: () => void;
};

export function NotchHeader({
  open,
  expanded,
  machine,
  micLevel,
  phase,
  lastErrorText,
  tools,
  pillJob,
  nowTick,
  music,
  blackout,
  hasApprovals,
  hasPeek,
  onOpen,
  onToggleExpanded,
  onCollapse,
  onOpenFromPeek,
}: NotchHeaderProps) {
  return (
    <div
      role="button"
      tabIndex={0}
      aria-label={open ? "VoxClick notch header" : "Open VoxClick notch"}
      onClick={() => {
        if (!open) onOpen();
      }}
      onKeyDown={(e) => {
        if (!open && (e.key === "Enter" || e.key === " ")) {
          e.preventDefault();
          onOpen();
        }
      }}
      className="flex cursor-pointer items-center justify-between gap-2 px-3.5 py-2 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-[var(--accent)]"
    >
      <div className="flex min-w-0 items-center gap-2">
        <span
          className={`flex h-5 w-5 shrink-0 items-center justify-center rounded-full ${
            machine === "error"
              ? "bg-rose-500/20 text-rose-400"
              : machine === "needs_approval"
                ? "bg-amber-500/20 text-amber-400"
                : machine === "done"
                  ? "bg-emerald-500/20 text-emerald-400"
                  : "bg-[var(--accent)]/20 text-[var(--accent)]"
          }`}
        >
          {machine === "listening" ? (
            <RiMicLine size={12} />
          ) : machine === "error" ? (
            <RiAlertLine size={12} />
          ) : machine === "done" ? (
            <RiCheckLine size={12} />
          ) : pillJob ? (
            <RiTimeLine size={12} />
          ) : (
            <RiSparkling2Line size={12} />
          )}
        </span>

        {machine === "listening" ? (
          <div className="flex min-w-0 items-center gap-2">
            <span className="text-xs font-medium text-[var(--text-primary)]">Listening…</span>
            <span className="flex h-3.5 items-end gap-0.5" aria-hidden="true">
              {[0.35, 0.6, 1, 0.75, 0.45].map((weight, idx) => (
                <span
                  key={idx}
                  className="w-[2px] animate-pulse rounded-full bg-[var(--accent)] transition-[height] duration-150 ease-out"
                  style={{
                    height: `${Math.max(3, Math.round(14 * micLevel * weight + 2))}px`,
                    animationDelay: `${idx * 90}ms`,
                  }}
                />
              ))}
            </span>
          </div>
        ) : machine === "thinking" || machine === "tool" ? (
          <ThinkingLoader
            phases={[
              machine === "tool"
                ? tools[tools.length - 1]?.summary || tools[tools.length - 1]?.name || "Running tool…"
                : phase || "Thinking…",
            ]}
            done={false}
            size="sm"
            variant="plain"
          />
        ) : machine === "streaming" ? (
          <ThinkingLoader phases={[phase || "Replying…"]} done={false} size="sm" variant="plain" />
        ) : machine === "needs_approval" ? (
          <span className="text-xs font-medium text-amber-400">Approval needed</span>
        ) : machine === "error" ? (
          <span className="max-w-[230px] truncate text-xs font-medium text-rose-400">
            {lastErrorText || "Something went wrong"}
          </span>
        ) : machine === "done" ? (
          <span className="text-xs font-medium text-emerald-400">Done</span>
        ) : pillJob ? (
          <span className="truncate font-mono text-[11px] font-medium text-[var(--text-primary)]">
            {shortTitle(pillJob.title)} · {jobStepLabel(pillJob)}
            {ACTIVE_JOB_STATUSES.has(pillJob.status) ? ` · ${formatElapsed(nowTick - pillJob.startedAt)}` : ""}
          </span>
        ) : music.playing && music.title ? (
          <span className="truncate text-xs font-medium text-[var(--text-primary)]">{music.title}</span>
        ) : (
          <span className="text-xs font-semibold tracking-tight text-[var(--text-primary)]">VoxClick</span>
        )}
      </div>

      <div className="flex shrink-0 items-center gap-1.5">
        {blackout && (
          <span className="rounded-full border border-emerald-500/30 bg-emerald-500/20 px-2 py-0.5 text-[11px] font-semibold text-emerald-400">
            PRIVATE
          </span>
        )}
        {open && pillJob && (
          <>
            {ACTIVE_JOB_STATUSES.has(pillJob.status) && (
              <>
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    postToHost("job_pause", { id: pillJob.id });
                  }}
                  className="flex h-6 w-6 items-center justify-center rounded-full text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
                  title="Pause job"
                  aria-label="Pause active job"
                >
                  <RiPauseLine size={12} />
                </button>
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    postToHost("job_stop", { id: pillJob.id });
                  }}
                  className="flex h-6 w-6 items-center justify-center rounded-full text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-rose-400"
                  title="Stop job"
                  aria-label="Stop active job"
                >
                  <RiStopLine size={12} />
                </button>
              </>
            )}
            {WAITING_JOB_STATUSES.has(pillJob.status) && (
              <button
                type="button"
                onClick={(e) => {
                  e.stopPropagation();
                  postToHost("job_resume", { id: pillJob.id });
                }}
                className="flex h-6 items-center rounded-full border border-amber-400/40 bg-amber-500/15 px-2 text-[11px] text-amber-300 hover:bg-amber-500/25"
                title="Resume job"
                aria-label="Resume active job"
              >
                Resume
              </button>
            )}
          </>
        )}
        {open && (
          <button
            type="button"
            onClick={(e) => {
              e.stopPropagation();
              onToggleExpanded();
            }}
            className="flex h-6 w-6 items-center justify-center rounded-full text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
            title={expanded ? "Compact Notch" : "Expand Workspace"}
            aria-label={expanded ? "Compact Notch" : "Expand Workspace"}
          >
            {expanded ? <RiContractLeftRightLine size={13} /> : <RiExpandLeftRightLine size={13} />}
          </button>
        )}
        {open && (
          <button
            type="button"
            onClick={(e) => {
              e.stopPropagation();
              onCollapse();
            }}
            className="flex h-6 w-6 items-center justify-center rounded-full text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
            title="Collapse Notch"
            aria-label="Collapse Notch"
          >
            <RiCloseLine size={14} />
          </button>
        )}
        {!open && (hasApprovals || hasPeek) && (
          <button
            type="button"
            onClick={(e) => {
              e.stopPropagation();
              onOpenFromPeek();
            }}
            className="flex h-6 w-6 items-center justify-center rounded-full text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
            title="Open"
            aria-label="Open Notch"
          >
            <RiArrowRightLine size={13} />
          </button>
        )}
      </div>
    </div>
  );
}

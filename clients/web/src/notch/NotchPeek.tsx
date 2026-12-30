import { type ReactNode } from "react";
import { RiCheckLine, RiCloseLine, RiTimeLine } from "@remixicon/react";
import { DecisionInbox, type Decision } from "@/components/affectui/decision-inbox-clean";
import { ArtifactChip } from "@/components/affectui/artifact-chip-clean";
import { Markdown } from "@/components/ui/markdown";
import { postToHost } from "../bridge";
import type { Peek, Toast } from "./types";

type NotchPeekProps = {
  open: boolean;
  hasApprovals: boolean;
  approvalsBlock: ReactNode;
  decisions: Decision[];
  peek: Peek | null;
  toast: Toast | null;
  onClearDecisions: () => void;
  onDismissPeek: () => void;
  onOpenJobs: () => void;
  onOpenChat: () => void;
  onDismissToast: () => void;
};

export function NotchPeek({
  open,
  hasApprovals,
  approvalsBlock,
  decisions,
  peek,
  toast,
  onClearDecisions,
  onDismissPeek,
  onOpenJobs,
  onOpenChat,
  onDismissToast,
}: NotchPeekProps) {
  return (
    <>
      {!open && hasApprovals && (
        <div className="space-y-2 px-3 pb-3">
          {approvalsBlock}
          {decisions.length > 0 && (
            <DecisionInbox
              decisions={decisions}
              onDecide={(d, answer) => {
                postToHost("decision_reply", { id: d.id, answer });
                setTimeout(onClearDecisions, 1200);
              }}
            />
          )}
        </div>
      )}

      {!open && !hasApprovals && peek && (
        <div className="space-y-2 px-3 pb-3">
          <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-3 text-left">
            {peek.kind === "waiting" ? (
              <>
                <div className="mb-1 flex items-center gap-1.5 text-xs font-semibold text-amber-400">
                  <RiTimeLine size={12} />
                  <span>Needs you</span>
                </div>
                <div className="max-h-[72px] overflow-y-auto text-xs leading-relaxed text-[var(--text-secondary)]">
                  {peek.waitingStep}
                </div>
                <div className="mt-2.5 flex items-center justify-end gap-1.5">
                  <button
                    type="button"
                    onClick={onDismissPeek}
                    className="rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                    title="Dismiss"
                    aria-label="Dismiss waiting peek"
                  >
                    Dismiss
                  </button>
                  {peek.jobId && (
                    <button
                      type="button"
                      onClick={() => {
                        postToHost("job_resume", { id: peek.jobId });
                        onDismissPeek();
                      }}
                      className="rounded-full border border-amber-400/40 bg-amber-500/20 px-2.5 py-1 text-[11px] font-medium text-amber-300 hover:bg-amber-500/30"
                      title="Resume job"
                      aria-label="Resume waiting job"
                    >
                      Resume
                    </button>
                  )}
                  <button
                    type="button"
                    onClick={onOpenJobs}
                    className="rounded-full bg-[var(--accent)] px-2.5 py-1 text-[11px] font-medium text-white hover:opacity-90"
                    title="Open jobs"
                    aria-label="Open jobs"
                  >
                    Jobs
                  </button>
                </div>
              </>
            ) : (
              <>
                <div className="mb-1 text-xs font-semibold text-[var(--text-primary)]">VoxClick</div>
                <div className="max-h-[80px] overflow-y-auto text-xs leading-relaxed text-[var(--text-secondary)]">
                  <Markdown text={peek.text} />
                </div>
                {peek.artifacts && peek.artifacts.length > 0 && (
                  <div className="mt-2 flex flex-wrap gap-1.5">
                    {peek.artifacts.map((art) => (
                      <ArtifactChip
                        key={art}
                        path={art}
                        compact
                        onOpen={(path) => postToHost("open_artifact", { path })}
                      />
                    ))}
                  </div>
                )}
                <div className="mt-2.5 flex items-center justify-end gap-1.5">
                  <button
                    type="button"
                    onClick={onDismissPeek}
                    className="rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                    title="Dismiss"
                    aria-label="Dismiss reply peek"
                  >
                    Dismiss
                  </button>
                  <button
                    type="button"
                    onClick={onOpenChat}
                    className="rounded-full bg-[var(--accent)] px-2.5 py-1 text-[11px] font-medium text-white hover:opacity-90"
                    title="Open chat"
                    aria-label="Open chat"
                  >
                    Open chat
                  </button>
                </div>
              </>
            )}
          </div>
        </div>
      )}

      {toast && (
        <div className="px-3 pb-2">
          <div className="flex items-center justify-between gap-2 rounded-xl border border-emerald-500/30 bg-emerald-500/10 px-2.5 py-1.5">
            <span className="inline-flex min-w-0 items-center gap-1.5 text-[11px] text-emerald-300">
              <RiCheckLine size={12} className="shrink-0 text-emerald-400" />
              <span className="truncate">Saved · {toast.title}</span>
            </span>
            <div className="flex shrink-0 items-center gap-1">
              <button
                type="button"
                onClick={() => postToHost("open_artifact", { path: toast.path })}
                className="rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2 py-0.5 text-[11px] text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
                title="Open artifact"
                aria-label={`Open saved artifact ${toast.title}`}
              >
                Open
              </button>
              <button
                type="button"
                onClick={onDismissToast}
                className="flex h-5 w-5 items-center justify-center rounded-full text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
                title="Dismiss"
                aria-label="Dismiss artifact toast"
              >
                <RiCloseLine size={11} />
              </button>
            </div>
          </div>
        </div>
      )}
    </>
  );
}

import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import {
  RiAddLine,
  RiAlertLine,
  RiArrowRightLine,
  RiBookOpenLine,
  RiCheckLine,
  RiCloseLine,
  RiDeleteBinLine,
  RiEditLine,
  RiExternalLinkLine,
  RiFileSearchLine,
  RiFolderOpenLine,
  RiInboxLine,
  RiMicLine,
  RiPauseLine,
  RiPlayLine,
  RiRefreshLine,
  RiSaveLine,
  RiSettings3Line,
  RiSparkling2Line,
  RiStopCircleLine,
  RiTimeLine,
  RiUploadCloud2Line,
} from "@remixicon/react";
import { SegmentedControl } from "@/components/affectui/segmented-control-clean";
import { Switch } from "@/components/affectui/switch-clean";
import { UsageMeter } from "@/components/affectui/usage-meter-clean";
import { ApprovalCard } from "@/components/affectui/approval-card-clean";
import { CodeBlock } from "@/components/ui/code-block";
import type {
  ActionFeedback,
  ActivityRow,
  ApprovalScope,
  ConnectionsPayload,
  DataMap,
  EnabledTool,
  LessonItem,
  MemoryFact,
  MemoryPayload,
  PendingApproval,
  PrivacyReport,
  Routine,
  RunsPayload,
  SettingKey,
  SkillsPayload,
  UiPrefs,
  UsageBucket,
  UsagePayload,
} from "./types";
import type { StudioHostState } from "../bridge";

export type ScreenProps = {
  route: Exclude<import("./types").RouteKey, "chat">;
  host: StudioHostState;
  data: DataMap;
  actionResult: ActionFeedback | null;
  pendingApprovals: PendingApproval[];
  onRefresh: (key: string) => void;
  onAction: (action: string, payload?: Record<string, unknown>) => void;
  onSetting: (key: SettingKey, value: string | boolean | number) => void;
  onOpenArtifact: (path: string, title?: string) => void;
  onViewJob: (id: string) => void;
  onResumeJob: (id: string) => void;
  onApprove: (id: string, decision: "allow" | "deny" | "always") => void;
  onNavigate: (route: import("./types").RouteKey) => void;
  uiPrefs: UiPrefs;
  onUiPref: <K extends keyof UiPrefs>(key: K, value: UiPrefs[K]) => void;
};

function payloadOf<T>(data: DataMap, key: string): T | null {
  const entry = data[key];
  if (!entry || !entry.ok || entry.payload == null) return null;
  return entry.payload as T;
}

function Loading({ text = "Loading…" }: { text?: string }) {
  return (
    <div className="flex items-center justify-center gap-2 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-6 text-xs text-[var(--text-secondary)]">
      <RiRefreshLine size={14} className="animate-spin" />
      <span>{text}</span>
    </div>
  );
}

function DataError({ message, onRetry }: { message: string; onRetry: () => void }) {
  return (
    <div className="flex items-center justify-between gap-3 rounded-xl border border-amber-500/25 bg-amber-500/10 p-3.5 text-xs text-amber-200">
      <div className="min-w-0">
        <div className="font-semibold">Could not load data</div>
        <div className="mt-0.5 break-words text-amber-200/80">{message}</div>
      </div>
      <button
        type="button"
        onClick={onRetry}
        className="inline-flex shrink-0 items-center gap-1 rounded-lg border border-amber-500/30 px-2.5 py-1 text-[11px] hover:bg-amber-500/10"
      >
        <RiRefreshLine size={12} /> Retry
      </button>
    </div>
  );
}

function Panel({
  title,
  subtitle,
  actions,
  children,
  className = "",
}: {
  title?: string;
  subtitle?: string;
  actions?: ReactNode;
  children: ReactNode;
  className?: string;
}) {
  return (
    <section className={`rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-4 ${className}`}>
      {(title || actions) && (
        <div className="mb-3 flex items-start justify-between gap-3">
          <div className="min-w-0">
            {title && <h2 className="text-sm font-semibold text-[var(--text-primary)]">{title}</h2>}
            {subtitle && <p className="mt-0.5 text-xs text-[var(--text-secondary)]">{subtitle}</p>}
          </div>
          {actions && <div className="flex shrink-0 flex-wrap items-center gap-1.5">{actions}</div>}
        </div>
      )}
      {children}
    </section>
  );
}

function RefreshButton({ onClick, label = "Refresh" }: { onClick: () => void; label?: string }) {
  return (
    <button
      type="button"
      onClick={onClick}
      className="inline-flex items-center gap-1.5 rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1.5 text-[11px] font-medium text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
    >
      <RiRefreshLine size={13} />
      <span>{label}</span>
    </button>
  );
}

function Badge({ tone = "neutral", children }: { tone?: "neutral" | "ok" | "warn" | "bad" | "info"; children: ReactNode }) {
  const cls =
    tone === "ok"
      ? "border-emerald-500/30 bg-emerald-500/10 text-emerald-300"
      : tone === "warn"
        ? "border-amber-500/30 bg-amber-500/10 text-amber-300"
        : tone === "bad"
          ? "border-red-500/30 bg-red-500/10 text-red-300"
          : tone === "info"
            ? "border-blue-500/30 bg-blue-500/10 text-blue-300"
            : "border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-[var(--text-secondary)]";
  return <span className={`inline-flex items-center rounded-full border px-2 py-0.5 text-[10px] font-semibold uppercase tracking-wide ${cls}`}>{children}</span>;
}

function statusTone(status: string): "ok" | "warn" | "bad" | "info" | "neutral" {
  const s = status.toLowerCase();
  if (["done", "completed", "success", "ok", "active", "enabled"].includes(s)) return "ok";
  if (["waiting", "paused", "pending", "proposed"].includes(s)) return "warn";
  if (["failed", "error", "cancelled", "stopped"].includes(s)) return "bad";
  if (["running", "planning", "queued", "resuming"].includes(s)) return "info";
  return "neutral";
}

function formatBytes(bytes: number) {
  if (!Number.isFinite(bytes) || bytes <= 0) return "0 B";
  if (bytes >= 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  if (bytes >= 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${bytes} B`;
}

function splitList(value?: string): string[] {
  return (value || "")
    .split(/[,\n]/)
    .map((s) => s.trim())
    .filter(Boolean);
}

function ActionFeedbackBanner({ feedback }: { feedback: ActionFeedback | null }) {
  if (!feedback) return null;
  const ok = feedback.ok !== false;
  const payloadText =
    feedback.payload && typeof feedback.payload === "object"
      ? JSON.stringify(feedback.payload, null, 2)
      : typeof feedback.payload === "string"
        ? feedback.payload
        : "";
  return (
    <div
      className={`rounded-xl border p-3 text-xs ${
        ok ? "border-emerald-500/25 bg-emerald-500/10 text-emerald-200" : "border-red-500/25 bg-red-500/10 text-red-200"
      }`}
    >
      <div className="font-medium">{feedback.message || (ok ? "Done." : "Action failed.")}</div>
      {feedback.detail && feedback.detail !== feedback.message && (
        <div className="mt-1 whitespace-pre-wrap break-words opacity-85">{feedback.detail}</div>
      )}
      {payloadText && payloadText !== "{}" && (
        <details className="mt-2">
          <summary className="cursor-pointer text-[11px] opacity-80">Details</summary>
          <pre className="mt-1.5 max-h-52 overflow-auto rounded-lg bg-black/30 p-2 font-mono text-[10.5px] whitespace-pre-wrap">
            {payloadText}
          </pre>
        </details>
      )}
    </div>
  );
}

/* ------------------------------- Agent HQ / Inbox ------------------------------ */

export function InboxScreen(props: ScreenProps) {
  const { host, pendingApprovals, onViewJob, onResumeJob, onAction, data, onRefresh, onApprove } = props;
  const [tab, setTab] = useState<"needs" | "running" | "done" | "failed">("needs");
  const jobs = host.jobs || [];
  const waitingJobs = jobs.filter((j) => j.status === "waiting" || j.waiting);
  const runningJobs = jobs.filter((j) => ["active", "running", "planning", "queued", "resuming"].includes(j.status));
  const doneJobs = jobs.filter((j) => ["done", "completed"].includes(j.status));
  const failedJobs = jobs.filter((j) => ["failed", "error", "cancelled", "paused"].includes(j.status));
  const counts = { needs: waitingJobs.length + pendingApprovals.length, running: runningJobs.length, done: doneJobs.length, failed: failedJobs.length };
  const savedApprovals = (data.approvals?.payload as ApprovalScope[] | undefined) || [];

  const renderJob = (job: (typeof jobs)[number]) => (
    <div key={job.id} className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
      <div className="flex items-start justify-between gap-2">
        <div className="min-w-0">
          <div className="truncate text-xs font-semibold text-[var(--text-primary)]">{job.title}</div>
          <div className="mt-0.5 font-mono text-[10px] text-[var(--text-muted)]">{job.id}</div>
          {job.waitingStep && <div className="mt-1 text-[11px] text-amber-300">Waiting: {job.waitingStep}</div>}
        </div>
        <div className="flex shrink-0 flex-col items-end gap-1">
          <Badge tone={statusTone(job.status)}>{job.status}</Badge>
          <span className="text-[10px] text-[var(--text-muted)]">{job.updatedAt}</span>
        </div>
      </div>
      <div className="mt-2 flex flex-wrap items-center gap-1.5 text-[10px] text-[var(--text-muted)]">
        <span>{job.step ?? 0} step(s)</span>
        {job.routine && <Badge>routine</Badge>}
      </div>
      <div className="mt-3 flex flex-wrap gap-1.5">
        <button
          type="button"
          onClick={() => onViewJob(job.id)}
          className="rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
        >
          Open details
        </button>
        {(job.status === "failed" || job.status === "waiting" || job.status === "paused" || job.status === "cancelled") && (
          <button
            type="button"
            onClick={() => onResumeJob(job.id)}
            className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-2.5 py-1 text-[11px] font-medium text-white hover:bg-blue-500"
          >
            <RiPlayLine size={11} /> Resume
          </button>
        )}
        {["active", "running"].includes(job.status) && (
          <>
            <button
              type="button"
              onClick={() => onAction("job_pause")}
              className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
            >
              <RiPauseLine size={11} /> Pause
            </button>
            <button
              type="button"
              onClick={() => onAction("job_stop")}
              className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:text-red-300"
            >
              <RiStopCircleLine size={11} /> Stop
            </button>
          </>
        )}
      </div>
    </div>
  );

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="inline-flex items-center gap-1 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-1">
          {(
            [
              ["needs", "Needs you"],
              ["running", "Running"],
              ["done", "Done"],
              ["failed", "Failed"],
            ] as const
          ).map(([key, label]) => (
            <button
              key={key}
              type="button"
              onClick={() => setTab(key)}
              className={`inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-medium ${
                tab === key ? "bg-[var(--bg-hover)] text-[var(--text-primary)]" : "text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
              }`}
            >
              <span>{label}</span>
              <span className="rounded-full bg-white/10 px-1.5 text-[10px]">{counts[key]}</span>
            </button>
          ))}
        </div>
        <div className="flex items-center gap-1.5">
          <RefreshButton onClick={() => onRefresh("approvals")} label="Refresh approvals" />
          <button
            type="button"
            onClick={() => props.onAction("refresh_jobs")}
            className="inline-flex items-center gap-1.5 rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
          >
            <RiRefreshLine size={13} /> Jobs
          </button>
        </div>
      </div>

      {tab === "needs" && (
        <div className="space-y-3">
          {pendingApprovals.length > 0 && (
            <Panel title="Live approvals" subtitle="Mutating actions waiting for your decision.">
              <div className="space-y-2">
                {pendingApprovals.map((req) => (
                  <ApprovalCard key={req.id} request={req} onRespond={onApprove} deadline={req.deadline} />
                ))}
              </div>
            </Panel>
          )}
          {waitingJobs.length > 0 && (
            <Panel title="Jobs waiting for you" subtitle="Resume after you finish the manual step.">
              <div className="grid gap-2 md:grid-cols-2">{waitingJobs.map(renderJob)}</div>
            </Panel>
          )}
          {!pendingApprovals.length && !waitingJobs.length && (
            <div className="flex flex-col items-center justify-center gap-2 rounded-2xl border border-dashed border-[var(--border-strong)] bg-[var(--bg-primary)] p-10 text-center">
              <RiInboxLine size={24} className="text-[var(--text-muted)]" />
              <div className="text-sm font-medium text-[var(--text-primary)]">You're all caught up</div>
              <div className="max-w-sm text-xs text-[var(--text-secondary)]">
                Approvals, waiting jobs and decisions will show up here. Saved Always-allow scopes: {savedApprovals.length}.
              </div>
            </div>
          )}
        </div>
      )}

      {tab === "running" && (
        <div className="grid gap-2 md:grid-cols-2">
          {runningJobs.length ? runningJobs.map(renderJob) : <Empty label="No jobs are running right now." />}
        </div>
      )}
      {tab === "done" && (
        <div className="grid gap-2 md:grid-cols-2">
          {doneJobs.length ? doneJobs.map(renderJob) : <Empty label="No completed jobs yet." />}
        </div>
      )}
      {tab === "failed" && (
        <div className="grid gap-2 md:grid-cols-2">
          {failedJobs.length ? failedJobs.map(renderJob) : <Empty label="No failed jobs. Nice." />}
        </div>
      )}
    </div>
  );
}

function Empty({ label }: { label: string }) {
  return (
    <div className="col-span-full rounded-xl border border-dashed border-[var(--border-strong)] bg-[var(--bg-primary)] p-8 text-center text-xs text-[var(--text-secondary)]">
      {label}
    </div>
  );
}

/* ------------------------------- Conversations / Runs ------------------------------ */

export function RunsScreen(props: ScreenProps) {
  const { data, onRefresh } = props;
  const [tab, setTab] = useState<"turns" | "local" | "activity">("turns");
  const runs = payloadOf<RunsPayload>(data, "runs");
  const activity = (data.activity?.payload as ActivityRow[] | undefined) || [];
  const turns = runs?.turns || [];
  const local = runs?.local || [];
  const loading = data.runs?.loading || data.activity?.loading;

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="inline-flex items-center gap-1 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-1">
          {(
            [
              ["turns", `Brain turns (${turns.length})`],
              ["local", `Local runs (${local.length})`],
              ["activity", `Activity (${activity.length})`],
            ] as const
          ).map(([key, label]) => (
            <button
              key={key}
              type="button"
              onClick={() => setTab(key)}
              className={`rounded-lg px-2.5 py-1.5 text-xs font-medium ${
                tab === key ? "bg-[var(--bg-hover)] text-[var(--text-primary)]" : "text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
              }`}
            >
              {label}
            </button>
          ))}
        </div>
        <div className="flex items-center gap-1.5">
          <RefreshButton onClick={() => { onRefresh("runs"); onRefresh("activity"); }} />
          <button
            type="button"
            onClick={() => props.onAction("clear_run_history")}
            className="rounded-lg border border-[var(--border-subtle)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:text-red-300"
          >
            Clear local history
          </button>
        </div>
      </div>

      {data.runs?.error && !runs && <DataError message={data.runs.error} onRetry={() => onRefresh("runs")} />}
      {loading && !runs && !activity.length && <Loading text="Loading run history…" />}

      {tab === "turns" && (
        <Panel title="Conversation turns" subtitle="Recent brain turns from the local usage/turn log.">
          {turns.length ? (
            <div className="overflow-x-auto rounded-xl border border-[var(--border-subtle)]">
              <table className="min-w-full text-left text-xs">
                <thead className="bg-white/5 text-[10px] uppercase tracking-wider text-[var(--text-muted)]">
                  <tr>
                    <th className="px-2.5 py-2">Heard</th>
                    <th className="px-2.5 py-2">Route</th>
                    <th className="px-2.5 py-2">Phase</th>
                    <th className="px-2.5 py-2">Status</th>
                    <th className="px-2.5 py-2">Tools</th>
                    <th className="px-2.5 py-2">ms</th>
                  </tr>
                </thead>
                <tbody>
                  {turns.map((turn, idx) => (
                    <tr key={`${turn.task_id || idx}`} className="border-t border-[var(--border-subtle)]">
                      <td className="max-w-[260px] px-2.5 py-2 text-[var(--text-primary)]">
                        <div className="truncate">{turn.heard || "—"}</div>
                        {turn.error && <div className="mt-0.5 truncate text-[10px] text-red-300">{turn.error}</div>}
                      </td>
                      <td className="px-2.5 py-2 font-mono text-[10px] text-[var(--text-secondary)]">{turn.route || "—"}</td>
                      <td className="px-2.5 py-2 text-[var(--text-secondary)]">{turn.phase || "—"}</td>
                      <td className="px-2.5 py-2">
                        <Badge tone={statusTone(turn.status || "")}>{turn.status || "—"}</Badge>
                      </td>
                      <td className="px-2.5 py-2 text-[var(--text-secondary)]">
                        {Array.isArray(turn.tools) ? turn.tools.length : typeof turn.tools === "number" ? turn.tools : 0}
                      </td>
                      <td className="px-2.5 py-2 tabular-nums text-[var(--text-muted)]">{typeof turn.ms === "number" ? Math.round(turn.ms) : "—"}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : (
            <Empty label="No brain turns recorded yet." />
          )}
        </Panel>
      )}

      {tab === "local" && (
        <div className="space-y-2">
          {local.length ? (
            local.map((run) => (
              <details key={run.runId} className="group rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-3.5">
                <summary className="flex cursor-pointer list-none items-center justify-between gap-2">
                  <div className="min-w-0">
                    <div className="truncate text-xs font-semibold text-[var(--text-primary)]">{run.task || run.summary || run.runId}</div>
                    <div className="mt-0.5 flex flex-wrap items-center gap-2 text-[10px] text-[var(--text-muted)]">
                      <span>{run.started}</span>
                      <span>· {run.stepCount ?? run.steps?.length ?? 0} step(s)</span>
                      {run.mode && <span>· {run.mode}</span>}
                    </div>
                  </div>
                  <Badge tone={statusTone(run.state || "")}>{run.state || "run"}</Badge>
                </summary>
                {run.summary && <div className="mt-1.5 text-[11px] text-[var(--text-secondary)]">{run.summary}</div>}
                {!!run.steps?.length && (
                  <div className="mt-2.5 space-y-1">
                    {run.steps.map((step, idx) => (
                      <div key={idx} className="flex items-start justify-between gap-2 rounded-lg bg-[var(--bg-secondary)] px-2.5 py-1.5 text-[11px]">
                        <div className="min-w-0">
                          <span className="mr-1.5 text-[var(--text-primary)]">{step.text || "step"}</span>
                          {step.app && <span className="font-mono text-[10px] text-[var(--text-muted)]">{step.app}</span>}
                          {step.error && <div className="text-[10px] text-red-300">{step.error}</div>}
                        </div>
                        <Badge tone={statusTone(step.status || "")}>{step.status || "—"}</Badge>
                      </div>
                    ))}
                  </div>
                )}
              </details>
            ))
          ) : (
            <Empty label="No local engine runs saved yet." />
          )}
        </div>
      )}

      {tab === "activity" && (
        <Panel
          title="Activity log & Data Table"
          subtitle="Background activity recorded by the engine."
          actions={<RefreshButton onClick={() => onRefresh("activity")} />}
        >
          {activity.length ? (
            <div className="overflow-x-auto rounded-xl border border-[var(--border-subtle)]">
              <table className="min-w-full text-left text-xs">
                <thead className="bg-white/5 text-[10px] uppercase tracking-wider text-[var(--text-muted)]">
                  <tr>
                    <th className="px-2.5 py-2">Kind</th>
                    <th className="px-2.5 py-2">Status</th>
                    <th className="px-2.5 py-2">Summary</th>
                  </tr>
                </thead>
                <tbody>
                  {activity.map((row, idx) => (
                    <tr key={idx} className="border-t border-[var(--border-subtle)] align-top">
                      <td className="px-2.5 py-2 font-mono text-[10px] text-[var(--text-secondary)]">{row.kind || "—"}</td>
                      <td className="px-2.5 py-2">
                        <Badge tone={statusTone(row.status || "")}>{row.status || "—"}</Badge>
                      </td>
                      <td className="px-2.5 py-2 text-[var(--text-secondary)]">
                        <div className="break-words">{row.summary || "—"}</div>
                        {row.error && <div className="mt-0.5 text-[10px] text-red-300">{row.error}</div>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : (
            <Empty label="No activity entries yet." />
          )}
        </Panel>
      )}
      <div className="text-[10px] text-[var(--text-muted)]">
        Tip: open a job from Agent HQ to inspect its full Agent Monitor timeline.
      </div>
    </div>
  );
}

/* ------------------------------- Artifacts ------------------------------ */

type ArtifactFileRow = { path: string; name: string; size?: number; modified?: string; ext?: string; jobId?: string; jobTitle?: string };

export function ArtifactsScreen(props: ScreenProps) {
  const { data, onRefresh, onOpenArtifact, onAction } = props;
  const payload = payloadOf<{ files?: ArtifactFileRow[] }>(data, "artifacts");
  const files = payload?.files || [];
  const [query, setQuery] = useState("");
  const [kind, setKind] = useState("all");
  const kinds = useMemo(() => ["all", ...Array.from(new Set(files.map((f) => (f.ext || "").toLowerCase()).filter(Boolean)))], [files]);
  const filtered = files.filter((file) => {
    const matchesQuery = !query || `${file.name} ${file.path} ${file.jobTitle || ""}`.toLowerCase().includes(query.toLowerCase());
    const matchesKind = kind === "all" || (file.ext || "").toLowerCase() === kind;
    return matchesQuery && matchesKind;
  });

  return (
    <div className="space-y-3">
      <Panel
        title="Artifacts"
        subtitle="Deliverables written to job output folders. Open them in the right-hand viewer."
        actions={<RefreshButton onClick={() => onRefresh("artifacts")} label="Scan outputs" />}
      >
        <div className="mb-3 flex flex-wrap gap-2">
          <div className="relative min-w-[200px] flex-1">
            <RiFileSearchLine size={14} className="pointer-events-none absolute left-2.5 top-2.5 text-[var(--text-muted)]" />
            <input
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder="Filter artifacts…"
              className="w-full rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-secondary)] py-1.5 pl-8 pr-3 text-xs text-[var(--text-primary)] outline-none placeholder:text-[var(--text-muted)] focus:border-blue-500/60"
            />
          </div>
          <div className="flex flex-wrap items-center gap-1">
            {kinds.slice(0, 12).map((ext) => (
              <button
                key={ext}
                type="button"
                onClick={() => setKind(ext)}
                className={`rounded-lg px-2 py-1 text-[10px] font-semibold uppercase ${
                  kind === ext ? "bg-blue-600 text-white" : "border border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-[var(--text-secondary)]"
                }`}
              >
                {ext}
              </button>
            ))}
          </div>
        </div>
        {data.artifacts?.loading && !payload && <Loading text="Scanning job outputs…" />}
        {data.artifacts?.error && !payload && <DataError message={data.artifacts.error} onRetry={() => onRefresh("artifacts")} />}
        {filtered.length ? (
          <div className="overflow-x-auto rounded-xl border border-[var(--border-subtle)]">
            <table className="min-w-full text-left text-xs">
              <thead className="bg-white/5 text-[10px] uppercase tracking-wider text-[var(--text-muted)]">
                <tr>
                  <th className="px-2.5 py-2">Name</th>
                  <th className="px-2.5 py-2">Job</th>
                  <th className="px-2.5 py-2">Type</th>
                  <th className="px-2.5 py-2">Size</th>
                  <th className="px-2.5 py-2">Modified</th>
                  <th className="px-2.5 py-2 text-right">Actions</th>
                </tr>
              </thead>
              <tbody>
                {filtered.map((file) => (
                  <tr key={file.path} className="border-t border-[var(--border-subtle)] hover:bg-white/[0.02]">
                    <td className="max-w-[280px] px-2.5 py-2">
                      <button
                        type="button"
                        onClick={() => onOpenArtifact(file.path, file.name)}
                        className="block max-w-full truncate text-left font-medium text-[var(--text-primary)] hover:text-blue-300"
                        title={file.path}
                      >
                        {file.name}
                      </button>
                    </td>
                    <td className="max-w-[160px] truncate px-2.5 py-2 text-[var(--text-secondary)]">{file.jobTitle || file.jobId || "—"}</td>
                    <td className="px-2.5 py-2"><Badge>{file.ext || "file"}</Badge></td>
                    <td className="px-2.5 py-2 tabular-nums text-[var(--text-secondary)]">{formatBytes(file.size || 0)}</td>
                    <td className="px-2.5 py-2 text-[var(--text-muted)]">{file.modified || "—"}</td>
                    <td className="px-2.5 py-2 text-right">
                      <div className="inline-flex items-center gap-1">
                        <button
                          type="button"
                          title="Preview"
                          onClick={() => onOpenArtifact(file.path, file.name)}
                          className="rounded-lg border border-[var(--border-subtle)] p-1.5 text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
                        >
                          <RiFileSearchLine size={13} />
                        </button>
                        <button
                          type="button"
                          title="Reveal in Explorer"
                          onClick={() => onAction("reveal_artifact", { path: file.path })}
                          className="rounded-lg border border-[var(--border-subtle)] p-1.5 text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
                        >
                          <RiFolderOpenLine size={13} />
                        </button>
                        <button
                          type="button"
                          title="Open externally"
                          onClick={() => onAction("open_artifact", { path: file.path })}
                          className="rounded-lg border border-[var(--border-subtle)] p-1.5 text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
                        >
                          <RiExternalLinkLine size={13} />
                        </button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : (
          !data.artifacts?.loading && <Empty label="No artifacts found yet. Run a job and its output files will appear here." />
        )}
      </Panel>
    </div>
  );
}

/* ------------------------------- Skills ------------------------------ */

export function SkillsScreen(props: ScreenProps) {
  const { data, onRefresh, onAction, onSetting, host, actionResult } = props;
  const skills = payloadOf<SkillsPayload>(data, "skills");
  const [url, setUrl] = useState("");
  const [preview, setPreview] = useState<Record<string, unknown> | null>(null);
  const [confirmRemove, setConfirmRemove] = useState<string | null>(null);
  const [runArgs, setRunArgs] = useState<Record<string, string>>({});
  const [editName, setEditName] = useState<string | null>(null);
  const [editBody, setEditBody] = useState("");

  useEffect(() => {
    if (actionResult?.action === "skill_install_preview" && actionResult.ok && actionResult.payload) {
      const p = actionResult.payload as Record<string, unknown>;
      const prev = (p.preview as Record<string, unknown> | undefined) || p;
      setPreview(prev && typeof prev === "object" ? prev : null);
    }
    if (actionResult?.action === "skill_install" && actionResult.ok) {
      setPreview(null);
      setUrl("");
    }
    if (actionResult?.action === "skill_remove" && actionResult.ok) {
      setConfirmRemove(null);
    }
  }, [actionResult]);

  const installed = skills?.installed || [];
  const workflows = skills?.workflows || [];
  const shortcuts = skills?.shortcuts || [];

  return (
    <div className="space-y-3">
      <div className="grid gap-3 lg:grid-cols-2">
        <Panel
          title="Install a skill"
          subtitle="Paste a skill URL, preview its steps, then confirm installation. Nothing is installed until you confirm."
          actions={<RefreshButton onClick={() => onRefresh("skills")} />}
        >
          <div className="flex flex-col gap-2">
            <input
              value={url}
              onChange={(e) => setUrl(e.target.value)}
              placeholder="https://…/SKILL.md or local path"
              className="w-full rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none placeholder:text-[var(--text-muted)] focus:border-blue-500/60"
            />
            <div className="flex flex-wrap gap-1.5">
              <button
                type="button"
                disabled={!url.trim()}
                onClick={() => onAction("skill_action", { op: "install_preview", url: url.trim() })}
                className="inline-flex items-center gap-1.5 rounded-lg border border-[var(--border-subtle)] px-3 py-1.5 text-xs font-medium text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] disabled:opacity-40"
              >
                <RiFileSearchLine size={13} /> Preview
              </button>
              <button
                type="button"
                disabled={!url.trim() || !preview}
                onClick={() => onAction("skill_action", { op: "install", url: url.trim() })}
                className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-blue-500 disabled:opacity-40"
              >
                <RiUploadCloud2Line size={13} /> Install confirmed skill
              </button>
            </div>
            {preview && (
              <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3 text-xs">
                <div className="font-semibold text-[var(--text-primary)]">{String(preview.name || "Skill preview")}</div>
                {preview.description != null && <div className="mt-0.5 text-[var(--text-secondary)]">{String(preview.description)}</div>}
                {Array.isArray(preview.steps) && (
                  <ol className="mt-2 list-decimal space-y-1 pl-4 text-[11px] text-[var(--text-secondary)]">
                    {(preview.steps as unknown[]).map((step, idx) => (
                      <li key={idx}>{String(step)}</li>
                    ))}
                  </ol>
                )}
                {typeof preview.source_url === "string" && (
                  <div className="mt-1.5 break-all font-mono text-[10px] text-[var(--text-muted)]">{preview.source_url}</div>
                )}
              </div>
            )}
          </div>
        </Panel>

        <Panel title="Skill loading" subtitle="Installed skills are loaded on demand into the agent prompt when relevant.">
          <Switch
            label="Auto-learn skills from workflows"
            description="Let VoxClick learn reusable skills automatically from completed tasks."
            placement="end"
            checked={Boolean(host.learnSkillsAuto ?? skills?.learn_skills_auto)}
            onChange={(e) => onSetting("learnSkillsAuto", e.target.checked)}
          />
          <div className="mt-3 grid grid-cols-3 gap-2 text-center">
            <div className="rounded-xl bg-[var(--bg-secondary)] px-2 py-2">
              <div className="text-base font-semibold">{installed.length}</div>
              <div className="text-[10px] text-[var(--text-muted)]">installed</div>
            </div>
            <div className="rounded-xl bg-[var(--bg-secondary)] px-2 py-2">
              <div className="text-base font-semibold">{workflows.length}</div>
              <div className="text-[10px] text-[var(--text-muted)]">workflows</div>
            </div>
            <div className="rounded-xl bg-[var(--bg-secondary)] px-2 py-2">
              <div className="text-base font-semibold">{shortcuts.length}</div>
              <div className="text-[10px] text-[var(--text-muted)]">shortcuts</div>
            </div>
          </div>
        </Panel>
      </div>

      <ActionFeedbackBanner feedback={actionResult} />
      {data.skills?.loading && !skills && <Loading text="Loading skills…" />}
      {data.skills?.error && !skills && <DataError message={data.skills.error} onRetry={() => onRefresh("skills")} />}

      <Panel title="Installed skills" subtitle={`${installed.length} skill(s)`}>
        {installed.length ? (
          <div className="grid gap-2 md:grid-cols-2">
            {installed.map((skill) => (
              <div key={skill.name} className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
                <div className="flex items-start justify-between gap-2">
                  <div className="min-w-0">
                    <div className="truncate text-xs font-semibold text-[var(--text-primary)]">{skill.name}</div>
                    <div className="mt-0.5 text-[11px] text-[var(--text-secondary)]">{skill.description || "No description"}</div>
                  </div>
                  <Badge tone="info">{skill.steps?.length ?? 0} steps</Badge>
                </div>
                {skill.source_url && <div className="mt-1 truncate font-mono text-[10px] text-[var(--text-muted)]">{skill.source_url}</div>}
                <div className="mt-2.5 flex flex-wrap items-center gap-1.5">
                  <input
                    value={runArgs[skill.name] || ""}
                    onChange={(e) => setRunArgs((prev) => ({ ...prev, [skill.name]: e.target.value }))}
                    placeholder="Optional arg…"
                    className="min-w-[110px] flex-1 rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2 py-1 text-[11px] text-[var(--text-primary)] outline-none focus:border-blue-500/60"
                  />
                  <button
                    type="button"
                    onClick={() => onAction("skill_action", { op: "run", name: skill.name, arg: runArgs[skill.name] || "" })}
                    className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-2.5 py-1 text-[11px] font-medium text-white hover:bg-blue-500"
                  >
                    <RiPlayLine size={11} /> Run
                  </button>
                  <button
                    type="button"
                    onClick={() => onAction("skill_action", { op: "run", name: skill.name, arg: runArgs[skill.name] || "", dryRun: true })}
                    className="rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
                  >
                    Dry run
                  </button>
                  {confirmRemove === skill.name ? (
                    <>
                      <button
                        type="button"
                        onClick={() => onAction("skill_action", { op: "remove", name: skill.name })}
                        className="rounded-lg bg-red-600 px-2.5 py-1 text-[11px] font-medium text-white hover:bg-red-500"
                      >
                        Confirm remove
                      </button>
                      <button
                        type="button"
                        onClick={() => setConfirmRemove(null)}
                        className="rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)]"
                      >
                        Cancel
                      </button>
                    </>
                  ) : (
                    <button
                      type="button"
                      onClick={() => setConfirmRemove(skill.name)}
                      className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:text-red-300"
                    >
                      <RiDeleteBinLine size={11} /> Remove
                    </button>
                  )}
                </div>
              </div>
            ))}
          </div>
        ) : (
          <Empty label="No skills installed yet. Preview a skill URL above to get started." />
        )}
      </Panel>

      <Panel title="Workflows" subtitle="Reusable step sequences stored locally.">
        {workflows.length ? (
          <div className="space-y-2">
            {workflows.map((wf) => (
              <div key={wf.name} className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3">
                <div className="flex items-start justify-between gap-2">
                  <div className="text-xs font-semibold text-[var(--text-primary)]">{wf.name}</div>
                  <div className="flex shrink-0 gap-1.5">
                    {editName === wf.name ? (
                      <>
                        <button
                          type="button"
                          onClick={() => {
                            onAction("skill_action", { op: "edit", name: wf.name, body: editBody });
                            setEditName(null);
                          }}
                          className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-2 py-1 text-[11px] text-white"
                        >
                          <RiSaveLine size={11} /> Save
                        </button>
                        <button type="button" onClick={() => setEditName(null)} className="rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)]">
                          Cancel
                        </button>
                      </>
                    ) : (
                      <>
                        <button
                          type="button"
                          onClick={() => onAction("skill_action", { op: "run", name: wf.name })}
                          className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-2 py-1 text-[11px] text-white"
                        >
                          <RiPlayLine size={11} /> Run
                        </button>
                        <button
                          type="button"
                          onClick={() => {
                            setEditName(wf.name);
                            setEditBody(wf.body || "");
                          }}
                          className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)]"
                        >
                          <RiEditLine size={11} /> Edit
                        </button>
                      </>
                    )}
                  </div>
                </div>
                {editName === wf.name ? (
                  <textarea
                    value={editBody}
                    onChange={(e) => setEditBody(e.target.value)}
                    rows={4}
                    className="mt-2 w-full rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-2 font-mono text-[11px] text-[var(--text-primary)] outline-none focus:border-blue-500/60"
                  />
                ) : (
                  <pre className="mt-1.5 overflow-x-auto font-mono text-[11px] whitespace-pre-wrap text-[var(--text-secondary)]">{wf.body || ""}</pre>
                )}
              </div>
            ))}
          </div>
        ) : (
          <Empty label="No workflows saved yet." />
        )}
      </Panel>

      {shortcuts.length > 0 && (
        <Panel title="Shortcuts" subtitle={`${shortcuts.length} phrase shortcut(s)`}>
          <div className="space-y-1.5">
            {shortcuts.map((sc, idx) => (
              <div key={idx} className="flex items-center justify-between gap-2 rounded-lg bg-[var(--bg-secondary)] px-3 py-1.5 text-[11px]">
                <span className="text-[var(--text-primary)]">{String(sc.name || sc.template || `Shortcut ${idx + 1}`)}</span>
                <span className="truncate font-mono text-[10px] text-[var(--text-muted)]">{String(sc.template || sc.body || "")}</span>
              </div>
            ))}
          </div>
        </Panel>
      )}
    </div>
  );
}

/* ------------------------------- Schedules / Routines ------------------------------ */

export function SchedulesScreen(props: ScreenProps) {
  const { data, onRefresh, onAction, actionResult } = props;
  const routines = payloadOf<Routine[]>(data, "schedules") || [];
  const [title, setTitle] = useState("");
  const [instruction, setInstruction] = useState("");
  const [when, setWhen] = useState("");
  const [editingId, setEditingId] = useState<string | null>(null);
  const [editTitle, setEditTitle] = useState("");
  const [editInstruction, setEditInstruction] = useState("");
  const [editWhen, setEditWhen] = useState("");
  const [confirmDelete, setConfirmDelete] = useState<string | null>(null);

  const isPaused = (r: Routine) => Boolean(r.paused);
  const scheduleText = (r: Routine) =>
    r.repeat || (typeof r.when === "string" ? r.when : "") || (r.next_run ? `next: ${r.next_run}` : "manual");

  return (
    <div className="space-y-3">
      <Panel
        title="Schedules & Routines"
        subtitle="Durable background jobs run by the scheduler with JobSession logs and restart recovery."
        actions={<RefreshButton onClick={() => onRefresh("schedules")} />}
      >
        <div className="grid gap-2 md:grid-cols-3">
          <input
            value={title}
            onChange={(e) => setTitle(e.target.value)}
            placeholder="Title (e.g. Morning digest)"
            className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none placeholder:text-[var(--text-muted)] focus:border-blue-500/60"
          />
          <input
            value={instruction}
            onChange={(e) => setInstruction(e.target.value)}
            placeholder="What should the agent do?"
            className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none placeholder:text-[var(--text-muted)] focus:border-blue-500/60"
          />
          <input
            value={when}
            onChange={(e) => setWhen(e.target.value)}
            placeholder="When (e.g. every day at 08:00, weekly mon 09:00)"
            className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none placeholder:text-[var(--text-muted)] focus:border-blue-500/60"
          />
        </div>
        <div className="mt-2.5 flex flex-wrap items-center justify-between gap-2">
          <div className="text-[10px] text-[var(--text-muted)]">
            Weekly or calendar routines keep pause state and record each run under jobs/routine-*.
          </div>
          <button
            type="button"
            disabled={!title.trim() || !instruction.trim() || !when.trim()}
            onClick={() => {
              onAction("routine_action", { op: "add", title: title.trim(), instruction: instruction.trim(), when: when.trim() });
              setTitle("");
              setInstruction("");
              setWhen("");
            }}
            className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-blue-500 disabled:opacity-40"
          >
            <RiAddLine size={13} /> Add routine
          </button>
        </div>
      </Panel>

      <ActionFeedbackBanner feedback={actionResult} />
      {data.schedules?.loading && !payloadOf(data, "schedules") && <Loading text="Loading routines…" />}
      {data.schedules?.error && !payloadOf(data, "schedules") && <DataError message={data.schedules.error} onRetry={() => onRefresh("schedules")} />}

      <div className="space-y-2">
        {routines.map((routine) => {
          const id = String(routine.id);
          const editing = editingId === id;
          return (
            <div key={id} className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-4">
              <div className="flex items-start justify-between gap-3">
                <div className="min-w-0">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="text-sm font-semibold text-[var(--text-primary)]">{routine.text || routine.instruction || `Routine ${id}`}</span>
                    <Badge tone={isPaused(routine) ? "warn" : "ok"}>{isPaused(routine) ? "paused" : "active"}</Badge>
                    {routine.last_status && <Badge tone={statusTone(String(routine.last_status))}>{String(routine.last_status)}</Badge>}
                  </div>
                  {routine.instruction && <div className="mt-1 text-xs text-[var(--text-secondary)]">{routine.instruction}</div>}
                  <div className="mt-2 flex flex-wrap items-center gap-2 text-[10px] text-[var(--text-muted)]">
                    <span className="inline-flex items-center gap-1"><RiTimeLine size={11} /> {scheduleText(routine)}</span>
                    {routine.next_run && <span>next run: {String(routine.next_run)}</span>}
                    {routine.last_run && <span>last run: {String(routine.last_run)}</span>}
                  </div>
                  {routine.last_error && <div className="mt-1 text-[10px] text-red-300">{String(routine.last_error)}</div>}
                  {routine.last_result && <div className="mt-1 line-clamp-2 text-[10px] text-[var(--text-secondary)]">{String(routine.last_result)}</div>}
                </div>
                <div className="flex shrink-0 flex-wrap justify-end gap-1.5">
                  <button
                    type="button"
                    onClick={() => onAction("routine_action", { op: "run", id })}
                    className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-2.5 py-1 text-[11px] font-medium text-white hover:bg-blue-500"
                  >
                    <RiPlayLine size={11} /> Run now
                  </button>
                  <button
                    type="button"
                    onClick={() => onAction("routine_action", { op: isPaused(routine) ? "resume" : "pause", id })}
                    className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
                  >
                    {isPaused(routine) ? <RiPlayLine size={11} /> : <RiPauseLine size={11} />}
                    {isPaused(routine) ? "Resume" : "Pause"}
                  </button>
                  <button
                    type="button"
                    onClick={() => {
                      setEditingId(editing ? null : id);
                      setEditTitle(routine.text || "");
                      setEditInstruction(routine.instruction || routine.text || "");
                      setEditWhen(routine.repeat || "");
                    }}
                    className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
                  >
                    <RiEditLine size={11} /> Edit
                  </button>
                  {confirmDelete === id ? (
                    <>
                      <button
                        type="button"
                        onClick={() => { onAction("routine_action", { op: "delete", id }); setConfirmDelete(null); }}
                        className="rounded-lg bg-red-600 px-2.5 py-1 text-[11px] font-medium text-white hover:bg-red-500"
                      >
                        Confirm delete
                      </button>
                      <button type="button" onClick={() => setConfirmDelete(null)} className="rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)]">
                        Cancel
                      </button>
                    </>
                  ) : (
                    <button
                      type="button"
                      onClick={() => setConfirmDelete(id)}
                      className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:text-red-300"
                    >
                      <RiDeleteBinLine size={11} /> Delete
                    </button>
                  )}
                </div>
              </div>
              {editing && (
                <div className="mt-3 grid gap-2 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3 md:grid-cols-3">
                  <input value={editTitle} onChange={(e) => setEditTitle(e.target.value)} placeholder="Title" className="rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2.5 py-1.5 text-xs text-[var(--text-primary)] outline-none focus:border-blue-500/60" />
                  <input value={editInstruction} onChange={(e) => setEditInstruction(e.target.value)} placeholder="Instruction" className="rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2.5 py-1.5 text-xs text-[var(--text-primary)] outline-none focus:border-blue-500/60" />
                  <div className="flex gap-1.5">
                    <input value={editWhen} onChange={(e) => setEditWhen(e.target.value)} placeholder="When" className="min-w-0 flex-1 rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2.5 py-1.5 text-xs text-[var(--text-primary)] outline-none focus:border-blue-500/60" />
                    <button
                      type="button"
                      onClick={() => {
                        onAction("routine_action", { op: "update", id, title: editTitle, instruction: editInstruction, when: editWhen });
                        setEditingId(null);
                      }}
                      className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-2.5 py-1.5 text-[11px] font-medium text-white hover:bg-blue-500"
                    >
                      <RiSaveLine size={11} /> Save
                    </button>
                  </div>
                </div>
              )}
            </div>
          );
        })}
        {!routines.length && !data.schedules?.loading && (
          <Empty label="No routines yet. Create one above — for example a daily digest or weekly report." />
        )}
      </div>
    </div>
  );
}

/* ------------------------------- Memory ------------------------------ */

export function MemoryScreen(props: ScreenProps) {
  const { data, onRefresh, onAction, actionResult } = props;
  const memory = payloadOf<MemoryPayload>(data, "memory");
  const facts = memory?.facts || [];
  const lessons = (payloadOf<{ lessons?: LessonItem[] }>(data, "lessons")?.lessons || []) as LessonItem[];
  const [query, setQuery] = useState("");
  const [newText, setNewText] = useState("");
  const [editId, setEditId] = useState<string | null>(null);
  const [editText, setEditText] = useState("");
  const [lastDeleted, setLastDeleted] = useState<{ text: string } | null>(null);
  const [confirmLessonClear, setConfirmLessonClear] = useState(false);

  const factText = (fact: MemoryFact) => fact.content || fact.text || "";
  const filtered = facts.filter((fact) => !query || factText(fact).toLowerCase().includes(query.toLowerCase()));
  const groups = useMemo(() => {
    const map = new Map<string, MemoryFact[]>();
    for (const fact of filtered) {
      const cat = String(fact.category || "general");
      const list = map.get(cat) || [];
      list.push(fact);
      map.set(cat, list);
    }
    return Array.from(map.entries()).sort((a, b) => a[0].localeCompare(b[0]));
  }, [filtered]);

  return (
    <div className="space-y-3">
      <div className="grid gap-3 lg:grid-cols-2">
        <Panel title="Add a memory" subtitle="Teach VoxClick a durable fact, preference or rule.">
          <div className="flex gap-1.5">
            <input
              value={newText}
              onChange={(e) => setNewText(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === "Enter" && newText.trim()) {
                  onAction("memory_action", { op: "add", text: newText.trim() });
                  setNewText("");
                }
              }}
              placeholder="e.g. Prefers reports as XLSX with a summary sheet"
              className="min-w-0 flex-1 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none placeholder:text-[var(--text-muted)] focus:border-blue-500/60"
            />
            <button
              type="button"
              disabled={!newText.trim()}
              onClick={() => {
                onAction("memory_action", { op: "add", text: newText.trim() });
                setNewText("");
              }}
              className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3 py-2 text-xs font-medium text-white hover:bg-blue-500 disabled:opacity-40"
            >
              <RiAddLine size={13} /> Remember
            </button>
          </div>
          {lastDeleted && (
            <div className="mt-2.5 flex items-center justify-between gap-2 rounded-xl border border-amber-500/25 bg-amber-500/10 px-3 py-2 text-[11px] text-amber-200">
              <span className="truncate">Forgot: {lastDeleted.text}</span>
              <button
                type="button"
                onClick={() => {
                  onAction("memory_action", { op: "add", text: lastDeleted.text });
                  setLastDeleted(null);
                }}
                className="shrink-0 rounded-lg border border-amber-500/30 px-2 py-0.5 font-medium hover:bg-amber-500/10"
              >
                Undo
              </button>
            </div>
          )}
        </Panel>
        <Panel title="Lessons" subtitle="Reflections learned from verified job runs.">
          <div className="flex items-center justify-between gap-2">
            <span className="text-xs text-[var(--text-secondary)]">{lessons.length} learned lesson(s) stored.</span>
            {confirmLessonClear ? (
              <div className="flex gap-1.5">
                <button
                  type="button"
                  onClick={() => { onAction("memory_action", { op: "lessons_clear" }); setConfirmLessonClear(false); }}
                  className="rounded-lg bg-red-600 px-2.5 py-1 text-[11px] font-medium text-white"
                >
                  Confirm clear
                </button>
                <button type="button" onClick={() => setConfirmLessonClear(false)} className="rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)]">
                  Cancel
                </button>
              </div>
            ) : (
              <button
                type="button"
                disabled={!lessons.length}
                onClick={() => setConfirmLessonClear(true)}
                className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:text-red-300 disabled:opacity-40"
              >
                <RiDeleteBinLine size={11} /> Clear lessons
              </button>
            )}
          </div>
          {lessons.length > 0 && (
            <div className="mt-2.5 max-h-40 space-y-1.5 overflow-y-auto">
              {lessons.map((lesson, idx) => (
                <div key={idx} className="rounded-lg bg-[var(--bg-secondary)] px-3 py-2 text-[11px] text-[var(--text-secondary)]">
                  {lesson.content}
                  {typeof lesson.confidence === "number" && (
                    <span className="ml-2 text-[10px] text-[var(--text-muted)]">conf {lesson.confidence.toFixed(2)}</span>
                  )}
                </div>
              ))}
            </div>
          )}
        </Panel>
      </div>

      <ActionFeedbackBanner feedback={actionResult} />

      <Panel
        title="Memory facts"
        subtitle={`${facts.length} active fact(s), grouped by category`}
        actions={
          <div className="flex items-center gap-1.5">
            <input
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder="Search facts…"
              className="w-40 rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1.5 text-[11px] text-[var(--text-primary)] outline-none focus:border-blue-500/60"
            />
            <RefreshButton onClick={() => { onRefresh("memory"); onRefresh("lessons"); }} />
          </div>
        }
      >
        {data.memory?.loading && !memory && <Loading text="Loading memory…" />}
        {data.memory?.error && !memory && <DataError message={data.memory.error} onRetry={() => onRefresh("memory")} />}
        {groups.length ? (
          <div className="space-y-3">
            {groups.map(([category, list]) => (
              <div key={category}>
                <div className="mb-1.5 flex items-center gap-2 text-[11px] font-semibold uppercase tracking-wider text-[var(--text-muted)]">
                  <span>{category}</span>
                  <span className="rounded-full bg-white/5 px-1.5 py-0.5 text-[10px]">{list.length}</span>
                </div>
                <div className="space-y-1.5">
                  {list.map((fact) => {
                    const editing = editId === fact.id;
                    return (
                      <div key={fact.id} className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3">
                        {editing ? (
                          <div className="space-y-2">
                            <textarea
                              value={editText}
                              onChange={(e) => setEditText(e.target.value)}
                              rows={2}
                              className="w-full rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-2 text-xs text-[var(--text-primary)] outline-none focus:border-blue-500/60"
                            />
                            <div className="flex gap-1.5">
                              <button
                                type="button"
                                onClick={() => { onAction("memory_action", { op: "edit", id: fact.id, text: editText }); setEditId(null); }}
                                className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-2.5 py-1 text-[11px] text-white"
                              >
                                <RiSaveLine size={11} /> Save
                              </button>
                              <button type="button" onClick={() => setEditId(null)} className="rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)]">
                                Cancel
                              </button>
                            </div>
                          </div>
                        ) : (
                          <div className="flex items-start justify-between gap-2">
                            <div className="min-w-0">
                              <div className="text-xs leading-relaxed text-[var(--text-primary)]">{factText(fact)}</div>
                              <div className="mt-1 flex flex-wrap items-center gap-2 text-[10px] text-[var(--text-muted)]">
                                {fact.source && <span>source: {fact.source}</span>}
                                {fact.status && <span>status: {fact.status}</span>}
                                {typeof fact.confidence === "number" && <span>confidence: {fact.confidence.toFixed(2)}</span>}
                              </div>
                            </div>
                            <div className="flex shrink-0 gap-1">
                              <button
                                type="button"
                                title="Edit"
                                onClick={() => { setEditId(fact.id); setEditText(factText(fact)); }}
                                className="rounded-lg border border-[var(--border-subtle)] p-1.5 text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
                              >
                                <RiEditLine size={12} />
                              </button>
                              <button
                                type="button"
                                title="Forget"
                                onClick={() => {
                                  setLastDeleted({ text: factText(fact) });
                                  onAction("memory_action", { op: "delete", id: fact.id });
                                }}
                                className="rounded-lg border border-[var(--border-subtle)] p-1.5 text-[var(--text-secondary)] hover:text-red-300"
                              >
                                <RiDeleteBinLine size={12} />
                              </button>
                            </div>
                          </div>
                        )}
                      </div>
                    );
                  })}
                </div>
              </div>
            ))}
          </div>
        ) : (
          !data.memory?.loading && <Empty label="No memories yet. Add preferences or facts above and they will persist across sessions." />
        )}
      </Panel>
    </div>
  );
}

/* ------------------------------- Permissions ------------------------------ */

export function PermissionsScreen(props: ScreenProps) {
  const { host, data, onSetting, onAction, onRefresh, actionResult } = props;
  const approvals = (data.approvals?.payload as ApprovalScope[] | undefined) || [];
  const privacy = payloadOf<PrivacyReport>(data, "privacy");
  const connections = payloadOf<ConnectionsPayload>(data, "connections");
  const mode = host.approvalMode || "smart";
  const dial = mode === "every" ? "careful" : mode === "never" ? "hands-off" : "balanced";
  const enabledTools: EnabledTool[] = connections?.enabled_tools || [];
  const localPaths = privacy?.local_paths || [];

  const dials: Array<{ id: string; raw: "every" | "smart" | "never"; label: string; desc: string }> = [
    { id: "careful", raw: "every", label: "Careful", desc: "Ask before every mutating action or risky command." },
    { id: "balanced", raw: "smart", label: "Balanced", desc: "Auto-allow safe actions; ask only for risky ones." },
    { id: "hands-off", raw: "never", label: "Hands-off", desc: "Auto-allow actions without prompts. Use with care." },
  ];

  return (
    <div className="space-y-3">
      <Panel title="Autonomy Dial" subtitle="Controls how often VoxClick asks before acting. Applies to all mutating tools and shell commands.">
        <div className="grid gap-2 md:grid-cols-3">
          {dials.map((item) => {
            const active = dial === item.id;
            return (
              <button
                key={item.id}
                type="button"
                onClick={() => onSetting("approvalMode", item.raw)}
                className={`rounded-2xl border p-3.5 text-left transition-colors ${
                  active
                    ? "border-blue-500/60 bg-blue-500/10"
                    : "border-[var(--border-subtle)] bg-[var(--bg-secondary)] hover:bg-[var(--bg-hover)]"
                }`}
              >
                <div className="flex items-center justify-between gap-2">
                  <span className="text-sm font-semibold text-[var(--text-primary)]">{item.label}</span>
                  {active && <span className="h-2 w-2 rounded-full bg-blue-400" />}
                </div>
                <div className="mt-1 text-[11px] leading-relaxed text-[var(--text-secondary)]">{item.desc}</div>
                <div className="mt-2 font-mono text-[10px] text-[var(--text-muted)]">mode: {item.raw}</div>
              </button>
            );
          })}
        </div>
        {dial === "hands-off" && (
          <div className="mt-2.5 flex items-start gap-2 rounded-xl border border-amber-500/25 bg-amber-500/10 p-2.5 text-[11px] text-amber-200">
            <RiAlertLine size={14} className="mt-0.5 shrink-0" />
            <span>Hands-off disables confirmation prompts. Keep Blackout or native approvals in mind for untrusted content.</span>
          </div>
        )}
      </Panel>

      <Panel title="Privacy blackout" subtitle="Forces local-only providers and tools with zero outbound network calls.">
        <Switch
          label="Blackout mode"
          description="Remote vendors and network tools are blocked; routing falls back to the offline provider."
          placement="end"
          checked={host.blackout}
          onChange={(e) => onSetting("blackout", e.target.checked)}
        />
      </Panel>

      <ActionFeedbackBanner feedback={actionResult} />

      <div className="grid gap-3 lg:grid-cols-2">
        <Panel
          title="Saved Always-allow scopes"
          subtitle="Per-tool / per-scope approvals you previously granted."
          actions={
            approvals.length > 0 ? (
              <div className="flex gap-1.5">
                <RefreshButton onClick={() => onRefresh("approvals")} />
                <button
                  type="button"
                  onClick={() => onAction("approval_action", { op: "clear" })}
                  className="rounded-lg border border-[var(--border-subtle)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:text-red-300"
                >
                  Revoke all
                </button>
              </div>
            ) : (
              <RefreshButton onClick={() => onRefresh("approvals")} />
            )
          }
        >
          {approvals.length ? (
            <div className="space-y-1.5">
              {approvals.map((entry) => (
                <div key={entry.id} className="flex items-start justify-between gap-2 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2">
                  <div className="min-w-0">
                    <div className="truncate font-mono text-[11px] text-[var(--text-primary)]">{entry.key || entry.id}</div>
                    <div className="truncate text-[10px] text-[var(--text-muted)]">{entry.label || "Always allowed"}</div>
                  </div>
                  <button
                    type="button"
                    onClick={() => onAction("approval_action", { op: "revoke", id: entry.id })}
                    className="shrink-0 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:text-red-300"
                  >
                    Revoke
                  </button>
                </div>
              ))}
            </div>
          ) : (
            <Empty label="No saved always-allow scopes. Risky actions will keep asking according to the Autonomy Dial." />
          )}
        </Panel>

        <Panel
          title="Per-tool allow / ask (MCP)"
          subtitle="Enable only the MCP tools the agent may use; disabled tools stay blocked."
          actions={<RefreshButton onClick={() => onRefresh("connections")} />}
        >
          {enabledTools.length ? (
            <div className="flex flex-wrap gap-1.5">
              {enabledTools.map((tool) => (
                <span key={tool.namespaced} className="inline-flex items-center gap-1.5 rounded-lg border border-emerald-500/25 bg-emerald-500/10 px-2 py-1 text-[11px] text-emerald-200">
                  <RiCheckLine size={11} />
                  <span className="font-mono text-[10px]">{tool.namespaced}</span>
                  {tool.mutating && <Badge tone="warn">mutating</Badge>}
                </span>
              ))}
            </div>
          ) : (
            <div className="text-xs text-[var(--text-secondary)]">
              No MCP tools are explicitly enabled. Add or enable an MCP server in Integrations, then toggle its tools.
            </div>
          )}
          <div className="mt-3 text-[10px] text-[var(--text-muted)]">
            Workspace roots are confined to the job workspace directory; shell commands run with a secret-filtered environment.
          </div>
        </Panel>
      </div>

      {localPaths.length > 0 && (
        <Panel title="Workspace roots & local data" subtitle="Directories used for jobs, memory and logs.">
          <div className="space-y-1.5">
            {localPaths.map((item, idx) => (
              <div key={idx} className="flex items-center justify-between gap-2 rounded-lg bg-[var(--bg-secondary)] px-3 py-1.5 text-[11px]">
                <span className="font-medium text-[var(--text-primary)]">{item.name || "path"}</span>
                <span className="truncate font-mono text-[10px] text-[var(--text-muted)]" title={item.path}>{item.path}</span>
              </div>
            ))}
          </div>
        </Panel>
      )}
    </div>
  );
}

/* ------------------------------- Models & Usage ------------------------------ */

function formatCost(bucket?: UsageBucket | null): string {
  if (!bucket) return "$0.00";
  if (bucket.cost_display) return bucket.cost_display;
  const cost = typeof bucket.cost_usd === "number" ? bucket.cost_usd : 0;
  return `$${cost.toFixed(cost < 0.01 && cost > 0 ? 4 : 2)}`;
}

export function ModelsScreen(props: ScreenProps) {
  const { host, data, onSetting, onAction, onRefresh, actionResult } = props;
  const usage = payloadOf<UsagePayload>(data, "usage");
  const privacy = payloadOf<PrivacyReport>(data, "privacy");
  const destinations = (privacy?.destinations || {}) as Record<string, unknown>;
  const [fastModel, setFastModel] = useState(host.fastModel || "");
  const [fallbacks, setFallbacks] = useState(host.fallbackProviders || "");
  const [offline, setOffline] = useState(host.offlineProvider || "");
  useEffect(() => setFastModel(host.fastModel || ""), [host.fastModel]);
  useEffect(() => setFallbacks(host.fallbackProviders || ""), [host.fallbackProviders]);
  useEffect(() => setOffline(host.offlineProvider || ""), [host.offlineProvider]);

  const total = usage?.total;
  const session = usage?.session;
  const byProvider = usage?.by_provider || {};
  const primarySpec = String(destinations.provider || "not configured");
  const fallbackChain = splitList(fallbacks);
  const dirty =
    fastModel !== (host.fastModel || "") ||
    fallbacks !== (host.fallbackProviders || "") ||
    offline !== (host.offlineProvider || "");

  return (
    <div className="space-y-3">
      <Panel
        title="Model routing"
        subtitle="Fast tier handles routing and quick helpers; reasoning tier runs tool loops and autonomous jobs. Blackout always forces local."
        actions={<RefreshButton onClick={() => onRefresh("usage")} label="Refresh usage" />}
      >
        <div className="grid gap-3 md:grid-cols-3">
          <label className="block text-xs">
            <span className="text-[11px] font-medium text-[var(--text-primary)]">Fast model spec</span>
            <input
              value={fastModel}
              onChange={(e) => setFastModel(e.target.value)}
              placeholder="e.g. ollama:qwen2.5:7b or openrouter:…"
              className="mt-1 w-full rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none placeholder:text-[var(--text-muted)] focus:border-blue-500/60"
            />
          </label>
          <label className="block text-xs">
            <span className="text-[11px] font-medium text-[var(--text-primary)]">Fallback chain</span>
            <input
              value={fallbacks}
              onChange={(e) => setFallbacks(e.target.value)}
              placeholder="spec1, spec2, …"
              className="mt-1 w-full rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none placeholder:text-[var(--text-muted)] focus:border-blue-500/60"
            />
          </label>
          <label className="block text-xs">
            <span className="text-[11px] font-medium text-[var(--text-primary)]">Offline / blackout provider</span>
            <input
              value={offline}
              onChange={(e) => setOffline(e.target.value)}
              placeholder="e.g. ollama:llama3.1 or local"
              className="mt-1 w-full rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none placeholder:text-[var(--text-muted)] focus:border-blue-500/60"
            />
          </label>
        </div>
        <div className="mt-2.5 flex flex-wrap items-center justify-between gap-2">
          <div className="text-[10px] text-[var(--text-muted)]">
            Cost guard: set <span className="font-mono">VOXCLICK_COST_BUDGET_USD</span> to stop a job when estimated spend exceeds the limit.
          </div>
          <div className="flex items-center gap-1.5">
            <button
              type="button"
              onClick={() => onAction("open_native_settings")}
              className="rounded-lg border border-[var(--border-subtle)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
            >
              Provider keys & native settings
            </button>
            <button
              type="button"
              disabled={!dirty}
              onClick={() => {
                if (fastModel !== (host.fastModel || "")) onSetting("fastModel", fastModel);
                if (fallbacks !== (host.fallbackProviders || "")) onSetting("fallbackProviders", fallbacks);
                if (offline !== (host.offlineProvider || "")) onSetting("offlineProvider", offline);
              }}
              className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-3 py-1.5 text-[11px] font-medium text-white hover:bg-blue-500 disabled:opacity-40"
            >
              <RiSaveLine size={12} /> Save routing
            </button>
          </div>
        </div>
      </Panel>

      <Panel title="Fallback chain" subtitle="Order candidates are tried before a job fails.">
        <div className="flex flex-wrap items-center gap-2">
          <ChainChip label="Reasoning (primary)" value={primarySpec} tone="blue" />
          {fastModel.trim() && <ChainChip label="Fast" value={fastModel.trim()} tone="violet" />}
          {fallbackChain.map((spec, idx) => (
            <ChainChip key={`${spec}-${idx}`} label={`Fallback ${idx + 1}`} value={spec} tone="neutral" />
          ))}
          {offline.trim() && <ChainChip label="Local / offline" value={offline.trim()} tone="green" />}
          <span className={`inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-[10px] font-semibold ${
            host.blackout ? "border-amber-500/30 bg-amber-500/10 text-amber-300" : "border-[var(--border-subtle)] text-[var(--text-muted)]"
          }`}>
            {host.blackout ? "Blackout: remote blocked" : "Remote allowed"}
          </span>
        </div>
      </Panel>

      <ActionFeedbackBanner feedback={actionResult} />

      <div className="grid gap-3 lg:grid-cols-3">
        <UsageMeter provider={primarySpec} inputTokens={total?.input_tokens || 0} outputTokens={total?.output_tokens || 0} />
        <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-3.5">
          <div className="text-xs font-semibold text-[var(--text-primary)]">Cost & turns</div>
          <div className="mt-3 grid grid-cols-2 gap-2">
            <div className="rounded-xl bg-[var(--bg-secondary)] px-3 py-2">
              <div className="text-[10px] uppercase tracking-wider text-[var(--text-muted)]">Est. cost</div>
              <div className="mt-0.5 text-base font-semibold tabular-nums">{formatCost(total)}</div>
            </div>
            <div className="rounded-xl bg-[var(--bg-secondary)] px-3 py-2">
              <div className="text-[10px] uppercase tracking-wider text-[var(--text-muted)]">Turns</div>
              <div className="mt-0.5 text-base font-semibold tabular-nums">{total?.turns ?? 0}</div>
            </div>
          </div>
          {session && (
            <div className="mt-2.5 text-[10px] text-[var(--text-muted)]">
              This session: {session.turns ?? 0} turn(s) · {formatCost(session)}
            </div>
          )}
        </div>
        <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-3.5">
          <div className="text-xs font-semibold text-[var(--text-primary)]">Destinations</div>
          <div className="mt-2 space-y-1.5 text-[11px]">
            {["decider", "lite_mode", "app_notes", "blackout", "approval_mode"].map((key) => (
              <div key={key} className="flex items-center justify-between gap-2">
                <span className="text-[var(--text-muted)]">{key.replace(/_/g, " ")}</span>
                <span className="max-w-[140px] truncate font-mono text-[10px] text-[var(--text-secondary)]">{String(destinations[key] ?? host[key as keyof StudioHostState] ?? "—")}</span>
              </div>
            ))}
          </div>
        </div>
      </div>

      {data.usage?.loading && !usage && <Loading text="Loading usage…" />}
      {data.usage?.error && !usage && <DataError message={data.usage.error} onRetry={() => onRefresh("usage")} />}

      <Panel title="Usage by provider" subtitle="Local-only token and cost accounting.">
        {Object.keys(byProvider).length ? (
          <div className="overflow-x-auto rounded-xl border border-[var(--border-subtle)]">
            <table className="min-w-full text-left text-xs">
              <thead className="bg-white/5 text-[10px] uppercase tracking-wider text-[var(--text-muted)]">
                <tr>
                  <th className="px-2.5 py-2">Provider</th>
                  <th className="px-2.5 py-2 text-right">Turns</th>
                  <th className="px-2.5 py-2 text-right">Input</th>
                  <th className="px-2.5 py-2 text-right">Output</th>
                  <th className="px-2.5 py-2 text-right">Cost</th>
                </tr>
              </thead>
              <tbody>
                {Object.entries(byProvider).map(([vendor, bucket]) => (
                  <tr key={vendor} className="border-t border-[var(--border-subtle)]">
                    <td className="px-2.5 py-2 font-medium text-[var(--text-primary)]">{vendor}</td>
                    <td className="px-2.5 py-2 text-right tabular-nums text-[var(--text-secondary)]">{bucket.turns ?? 0}</td>
                    <td className="px-2.5 py-2 text-right tabular-nums text-[var(--text-secondary)]">{(bucket.input_tokens ?? 0).toLocaleString()}</td>
                    <td className="px-2.5 py-2 text-right tabular-nums text-[var(--text-secondary)]">{(bucket.output_tokens ?? 0).toLocaleString()}</td>
                    <td className="px-2.5 py-2 text-right tabular-nums text-[var(--text-primary)]">{formatCost(bucket)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : (
          <Empty label="No usage recorded yet. Run a chat or job and token counts will appear here." />
        )}
      </Panel>
    </div>
  );
}

function ChainChip({ label, value, tone }: { label: string; value: string; tone: "blue" | "violet" | "green" | "neutral" }) {
  const cls =
    tone === "blue"
      ? "border-blue-500/30 bg-blue-500/10"
      : tone === "violet"
        ? "border-violet-500/30 bg-violet-500/10"
        : tone === "green"
          ? "border-emerald-500/30 bg-emerald-500/10"
          : "border-[var(--border-subtle)] bg-[var(--bg-secondary)]";
  return (
    <span className={`inline-flex max-w-full items-center gap-1.5 rounded-xl border px-2.5 py-1.5 text-[11px] ${cls}`}>
      <span className="text-[10px] uppercase tracking-wider text-[var(--text-muted)]">{label}</span>
      <span className="truncate font-mono text-[10px] text-[var(--text-primary)]">{value}</span>
    </span>
  );
}

/* ------------------------------- Integrations ------------------------------ */

export function IntegrationsScreen(props: ScreenProps) {
  const { data, onRefresh, onAction, actionResult } = props;
  const connections = payloadOf<ConnectionsPayload>(data, "connections");
  const servers = connections?.servers || [];
  const enabledTools = connections?.enabled_tools || [];
  const [addKind, setAddKind] = useState<"url" | "stdio">("url");
  const [name, setName] = useState("");
  const [url, setUrl] = useState("");
  const [transport, setTransport] = useState("http");
  const [tokenEnv, setTokenEnv] = useState("");
  const [command, setCommand] = useState("");
  const [args, setArgs] = useState("");
  const [confirmRemove, setConfirmRemove] = useState<string | null>(null);

  const toolState = (serverName: string, toolName: string) =>
    Boolean(enabledTools.find((t) => t.server === serverName && t.tool === toolName));

  const submitAdd = () => {
    if (!name.trim()) return;
    if (addKind === "url") {
      if (!url.trim()) return;
      onAction("connection_add", { kind: "url", name: name.trim(), url: url.trim(), transport, tokenEnv: tokenEnv.trim() });
    } else {
      if (!command.trim()) return;
      onAction("connection_add", { kind: "stdio", name: name.trim(), command: command.trim(), args: args.split(/\s+/).filter(Boolean) });
    }
    setName("");
    setUrl("");
    setTokenEnv("");
    setCommand("");
    setArgs("");
  };

  return (
    <div className="space-y-3">
      <Panel
        title="MCP servers"
        subtitle="Connect Model Context Protocol servers. Tools stay blocked until explicitly enabled."
        actions={<RefreshButton onClick={() => onRefresh("connections")} />}
      >
        {data.connections?.loading && !connections && <Loading text="Loading MCP connections…" />}
        {data.connections?.error && !connections && <DataError message={data.connections.error} onRetry={() => onRefresh("connections")} />}
        {servers.length ? (
          <div className="space-y-2">
            {servers.map((server) => {
              const discovered = Array.isArray(server.discovered_tools) ? server.discovered_tools : [];
              const discoveredNames = discovered
                .map((t) => (t && typeof t === "object" ? String((t as Record<string, unknown>).name || "") : ""))
                .filter(Boolean);
              const candidates = Array.from(new Set([...(server.allowed_tools || []), ...discoveredNames]));
              return (
                <div key={server.name} className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
                  <div className="flex flex-wrap items-start justify-between gap-2">
                    <div className="min-w-0">
                      <div className="flex flex-wrap items-center gap-2">
                        <span className="text-xs font-semibold text-[var(--text-primary)]">{server.name}</span>
                        <Badge>{server.transport || "stdio"}</Badge>
                        <Badge tone={server.enabled ? "ok" : "warn"}>{server.enabled ? "enabled" : "disabled"}</Badge>
                      </div>
                      <div className="mt-1 truncate font-mono text-[10px] text-[var(--text-muted)]">
                        {server.url || [server.command, ...(server.args || [])].filter(Boolean).join(" ") || "no endpoint"}
                      </div>
                      {server.token_env && <div className="mt-0.5 font-mono text-[10px] text-[var(--text-muted)]">token env: {server.token_env}</div>}
                    </div>
                    <div className="flex shrink-0 flex-wrap items-center gap-1.5">
                      <Switch
                        checked={Boolean(server.enabled)}
                        onChange={(e) => onAction("connection_action", { op: e.target.checked ? "enable" : "disable", name: server.name })}
                        aria-label={`Enable ${server.name}`}
                      />
                      <button
                        type="button"
                        onClick={() => onAction("connection_action", { op: "inspect", name: server.name })}
                        className="rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
                      >
                        Inspect
                      </button>
                      {confirmRemove === server.name ? (
                        <>
                          <button
                            type="button"
                            onClick={() => { onAction("connection_action", { op: "remove", name: server.name }); setConfirmRemove(null); }}
                            className="rounded-lg bg-red-600 px-2.5 py-1 text-[11px] font-medium text-white"
                          >
                            Confirm
                          </button>
                          <button type="button" onClick={() => setConfirmRemove(null)} className="rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)]">
                            Cancel
                          </button>
                        </>
                      ) : (
                        <button
                          type="button"
                          onClick={() => setConfirmRemove(server.name)}
                          className="inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2 py-1 text-[11px] text-[var(--text-secondary)] hover:text-red-300"
                        >
                          <RiDeleteBinLine size={11} /> Remove
                        </button>
                      )}
                    </div>
                  </div>
                  {candidates.length > 0 && (
                    <div className="mt-2.5">
                      <div className="mb-1 text-[10px] uppercase tracking-wider text-[var(--text-muted)]">Tools (allow / ask)</div>
                      <div className="flex flex-wrap gap-1.5">
                        {candidates.map((toolName) => {
                          const enabled = toolState(server.name, toolName) || (server.allowed_tools || []).includes(toolName);
                          return (
                            <button
                              key={toolName}
                              type="button"
                              onClick={() => onAction("connection_tool_action", { server: server.name, tool: toolName, enable: !enabled })}
                              className={`inline-flex items-center gap-1 rounded-lg border px-2 py-1 text-[10.5px] ${
                                enabled
                                  ? "border-emerald-500/30 bg-emerald-500/10 text-emerald-200"
                                  : "border-[var(--border-subtle)] bg-[var(--bg-primary)] text-[var(--text-secondary)]"
                              }`}
                              title={enabled ? "Click to disable (ask/block)" : "Click to allow"}
                            >
                              {enabled ? <RiCheckLine size={11} /> : <RiCloseLine size={11} />}
                              <span className="font-mono">{toolName}</span>
                            </button>
                          );
                        })}
                      </div>
                    </div>
                  )}
                </div>
              );
            })}
          </div>
        ) : (
          !data.connections?.loading && <Empty label="No MCP servers configured yet. Add one below or via CLI connections add-url/add-stdio." />
        )}
      </Panel>

      <Panel title="Add MCP connection" subtitle="Stdio servers run locally with a filtered environment; URL servers are checked for unsafe addresses.">
        <div className="mb-2.5 inline-flex items-center gap-1 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-1">
          {(["url", "stdio"] as const).map((kind) => (
            <button
              key={kind}
              type="button"
              onClick={() => setAddKind(kind)}
              className={`rounded-lg px-2.5 py-1 text-[11px] font-medium ${addKind === kind ? "bg-blue-600 text-white" : "text-[var(--text-secondary)]"}`}
            >
              {kind === "url" ? "HTTP / SSE URL" : "Stdio command"}
            </button>
          ))}
        </div>
        <div className="grid gap-2 md:grid-cols-2">
          <input value={name} onChange={(e) => setName(e.target.value)} placeholder="Server name" className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none focus:border-blue-500/60" />
          {addKind === "url" ? (
            <>
              <input value={url} onChange={(e) => setUrl(e.target.value)} placeholder="https://mcp.example.com/sse" className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none focus:border-blue-500/60" />
              <input value={transport} onChange={(e) => setTransport(e.target.value)} placeholder="transport (http / sse)" className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none focus:border-blue-500/60" />
              <input value={tokenEnv} onChange={(e) => setTokenEnv(e.target.value)} placeholder="Token env var name (optional)" className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none focus:border-blue-500/60" />
            </>
          ) : (
            <>
              <input value={command} onChange={(e) => setCommand(e.target.value)} placeholder="Command (e.g. npx)" className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none focus:border-blue-500/60" />
              <input value={args} onChange={(e) => setArgs(e.target.value)} placeholder="Arguments (space separated)" className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-xs text-[var(--text-primary)] outline-none focus:border-blue-500/60" />
            </>
          )}
        </div>
        <div className="mt-2.5 flex justify-end">
          <button
            type="button"
            onClick={submitAdd}
            className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-blue-500"
          >
            <RiAddLine size={13} /> Add connection
          </button>
        </div>
      </Panel>

      <ActionFeedbackBanner feedback={actionResult} />

      <div className="grid gap-3 md:grid-cols-3">
        <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-4">
          <div className="flex items-center gap-2 text-xs font-semibold text-[var(--text-primary)]">
            <RiSparkling2Line size={14} className="text-blue-400" /> Browser bridge
          </div>
          <p className="mt-1.5 text-[11px] leading-relaxed text-[var(--text-secondary)]">
            Chrome MV3 extension connects the active tab for read/screenshot/click actions. Network actions respect Blackout.
          </p>
        </div>
        <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-4">
          <div className="flex items-center gap-2 text-xs font-semibold text-[var(--text-primary)]">
            <RiInboxLine size={14} className="text-emerald-400" /> Email & calendar
          </div>
          <p className="mt-1.5 text-[11px] leading-relaxed text-[var(--text-secondary)]">
            Connect accounts in native Settings to let routines summarize mail and schedule calendar-aware jobs.
          </p>
          <button
            type="button"
            onClick={() => onAction("open_native_settings")}
            className="mt-2 inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
          >
            <RiSettings3Line size={12} /> Configure
          </button>
        </div>
        <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-4">
          <div className="flex items-center gap-2 text-xs font-semibold text-[var(--text-primary)]">
            <RiBookOpenLine size={14} className="text-violet-400" /> Plugins & skills
          </div>
          <p className="mt-1.5 text-[11px] leading-relaxed text-[var(--text-secondary)]">
            Manage installed skills, workflows and local automation shortcuts from the Skills screen.
          </p>
          <button
            type="button"
            onClick={() => props.onNavigate("skills")}
            className="mt-2 inline-flex items-center gap-1 rounded-lg border border-[var(--border-subtle)] px-2.5 py-1 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
          >
            <RiArrowRightLine size={12} /> Open Skills
          </button>
        </div>
      </div>
    </div>
  );
}

/* ------------------------------- Settings ------------------------------ */

const VOICE_STYLES: Array<{ value: string; label: string; sample: string }> = [
  { value: "nixi", label: "Nixi (default)", sample: "Hey — I'm on it. Give me a second and I'll bring back the result." },
  { value: "conversation", label: "Conversation", sample: "Sure thing. Let me take a look and walk you through what I find." },
  { value: "operator", label: "Operator", sample: "Task received. Executing now and reporting back when complete." },
  { value: "calm", label: "Calm", sample: "All set. Here is a clear summary of what I completed for you." },
  { value: "witty", label: "Witty", sample: "Done and dusted — your files are ready before the coffee cools." },
];

export function SettingsScreen(props: ScreenProps) {
  const { host, onSetting, onAction, uiPrefs, onUiPref, data, onRefresh } = props;
  const privacy = payloadOf<PrivacyReport>(data, "privacy");
  const currentStyle = VOICE_STYLES.find((s) => s.value === (host.voiceStyle || "nixi")) || VOICE_STYLES[0];

  return (
    <div className="space-y-3">
      <Panel title="Voice & persona" subtitle="Tune how VoxClick sounds and replies.">
        <div className="grid gap-3 md:grid-cols-2">
          <div className="space-y-2.5">
            <Switch
              label="Spoken replies"
              description="Read answers aloud with your selected voice."
              placement="end"
              checked={host.voiceOn}
              onChange={(e) => onSetting("voiceOn", e.target.checked)}
            />
            <Switch
              label="Audio cues"
              description="Instant feedback chimes for listening, done and errors."
              placement="end"
              checked={Boolean(host.cuesOn ?? true)}
              onChange={(e) => onSetting("cuesOn", e.target.checked)}
            />
            <div>
              <div className="mb-1.5 text-[11px] font-medium text-[var(--text-primary)]">Persona style</div>
              <div className="flex flex-wrap gap-1.5">
                {VOICE_STYLES.map((style) => (
                  <button
                    key={style.value}
                    type="button"
                    onClick={() => onSetting("voiceStyle", style.value)}
                    className={`rounded-lg border px-2.5 py-1 text-[11px] ${
                      currentStyle.value === style.value
                        ? "border-blue-500/60 bg-blue-500/10 text-blue-200"
                        : "border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
                    }`}
                  >
                    {style.label}
                  </button>
                ))}
              </div>
            </div>
          </div>
          <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3.5">
            <div className="text-[10px] uppercase tracking-wider text-[var(--text-muted)]">Persona preview</div>
            <p className="mt-1.5 text-xs leading-relaxed text-[var(--text-primary)]">“{currentStyle.sample}”</p>
            <div className="mt-3 flex flex-wrap gap-1.5">
              <button
                type="button"
                onClick={() => onAction("speak_sample")}
                className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-2.5 py-1.5 text-[11px] font-medium text-white hover:bg-blue-500"
              >
                <RiMicLine size={12} /> Preview voice
              </button>
              <button
                type="button"
                onClick={() => onAction("play_cue", { name: "done" })}
                className="rounded-lg border border-[var(--border-subtle)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
              >
                Test cue
              </button>
              <button
                type="button"
                onClick={() => onAction("toggle_voice")}
                className="rounded-lg border border-[var(--border-subtle)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
              >
                {host.voiceOn ? "Mute" : "Unmute"}
              </button>
            </div>
          </div>
        </div>
      </Panel>

      <Panel title="Studio & notch appearance" subtitle="Visual preferences are stored locally in this Studio; notch behavior syncs to the host.">
        <div className="grid gap-3 md:grid-cols-2">
          <div className="space-y-2.5">
            <div>
              <div className="mb-1.5 text-[11px] font-medium text-[var(--text-primary)]">Theme</div>
              <SegmentedControl
                options={[
                  { value: "dark", label: "Dark" },
                  { value: "light", label: "Light" },
                  { value: "system", label: "System" },
                ]}
                value={uiPrefs.theme}
                onChange={(v) => onUiPref("theme", v as UiPrefs["theme"])}
                size="sm"
              />
            </div>
            <div>
              <div className="mb-1.5 text-[11px] font-medium text-[var(--text-primary)]">Accent</div>
              <div className="flex gap-1.5">
                {(
                  [
                    ["blue", "#3b82f6"],
                    ["violet", "#8b5cf6"],
                    ["emerald", "#10b981"],
                    ["amber", "#f59e0b"],
                  ] as const
                ).map(([key, color]) => (
                  <button
                    key={key}
                    type="button"
                    title={key}
                    onClick={() => onUiPref("accent", key)}
                    className={`h-6 w-6 rounded-full border-2 ${uiPrefs.accent === key ? "border-white" : "border-transparent"}`}
                    style={{ backgroundColor: color }}
                  />
                ))}
              </div>
            </div>
            <div>
              <div className="mb-1.5 text-[11px] font-medium text-[var(--text-primary)]">Density</div>
              <SegmentedControl
                options={[
                  { value: "comfortable", label: "Comfortable" },
                  { value: "compact", label: "Compact" },
                ]}
                value={uiPrefs.density}
                onChange={(v) => onUiPref("density", v as UiPrefs["density"])}
                size="sm"
              />
            </div>
          </div>
          <div className="space-y-2.5">
            <Switch
              label="High contrast"
              description="Increase borders and contrast for readability."
              placement="end"
              checked={uiPrefs.highContrast}
              onChange={(e) => onUiPref("highContrast", e.target.checked)}
            />
            <Switch
              label="Reduced motion"
              description="Disable decorative animations and transitions."
              placement="end"
              checked={uiPrefs.reducedMotion}
              onChange={(e) => onUiPref("reducedMotion", e.target.checked)}
            />
            <Switch
              label="Notch auto-collapse"
              description="Collapse the Dynamic Island when a response or job finishes."
              placement="end"
              checked={Boolean(host.autoCollapse ?? true)}
              onChange={(e) => onSetting("autoCollapse", e.target.checked)}
            />
            <Switch
              label="Lite mode"
              description="Prefer lightweight local paths and lower resource usage."
              placement="end"
              checked={Boolean(host.liteMode)}
              onChange={(e) => onSetting("liteMode", e.target.checked)}
            />
            <Switch
              label="Start VoxClick at login"
              description="Launch silently in the background when you sign in to Windows."
              placement="end"
              checked={Boolean(host.launchAtLogin)}
              onChange={(e) => onSetting("launchAtLogin", e.target.checked)}
            />
            <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-2.5 space-y-2">
              <div className="flex items-center justify-between text-[11px] font-medium text-[var(--text-primary)]">
                <span>System volume</span>
                <span className="font-mono text-[var(--text-secondary)]">
                  {host.systemMuted ? "Muted" : `${host.systemVolume ?? 50}%`}
                </span>
              </div>
              <div className="flex items-center gap-2">
                <input
                  type="range"
                  min={0}
                  max={100}
                  value={host.systemVolume ?? 50}
                  onChange={(e) => onSetting("systemVolume", Number(e.target.value))}
                  className="w-full accent-[var(--accent)]"
                  aria-label="System volume"
                />
                <button
                  type="button"
                  onClick={() => onSetting("systemMuted", !host.systemMuted)}
                  className="shrink-0 rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2 py-1 text-[11px] text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
                >
                  {host.systemMuted ? "Unmute" : "Mute"}
                </button>
              </div>
            </div>
          </div>
        </div>
      </Panel>

      <Panel title="Data & advanced" subtitle="Blackout, native settings and privacy summary.">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <Switch
            label="Blackout mode"
            description="Local-only models and tools with no outbound network."
            placement="end"
            checked={host.blackout}
            onChange={(e) => onSetting("blackout", e.target.checked)}
          />
          <div className="flex gap-1.5">
            <button
              type="button"
              onClick={() => onAction("open_native_settings")}
              className="inline-flex items-center gap-1.5 rounded-lg border border-[var(--border-subtle)] px-3 py-1.5 text-xs text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
            >
              <RiSettings3Line size={13} /> Native settings
            </button>
            <button
              type="button"
              onClick={() => { onRefresh("privacy"); onAction("open_native_settings"); }}
              className="hidden"
            >
              refresh
            </button>
          </div>
        </div>
        {privacy && (
          <div className="mt-3 grid grid-cols-2 gap-2 text-center md:grid-cols-4">
            <MiniStat label="Memory" value={String(privacy.memory?.active_count ?? 0)} />
            <MiniStat label="Routines" value={String(privacy.routines?.total ?? 0)} />
            <MiniStat label="Approvals" value={String(privacy.approvals_count ?? 0)} />
            <MiniStat label="MCP servers" value={String(privacy.mcp_servers?.length ?? 0)} />
          </div>
        )}
      </Panel>
    </div>
  );
}

function MiniStat({ label, value }: { label: string; value: string }) {
  return (
    <div className="rounded-xl bg-[var(--bg-secondary)] px-2 py-2">
      <div className="text-base font-semibold">{value}</div>
      <div className="text-[10px] text-[var(--text-muted)]">{label}</div>
    </div>
  );
}

/* ------------------------------- Onboarding ------------------------------ */

export function OnboardingScreen(props: ScreenProps) {
  const { host, onSetting, onAction, onNavigate } = props;
  const [step, setStep] = useState(0);
  const [name, setName] = useState(host.userName || "");
  const [micState, setMicState] = useState<"idle" | "testing" | "ok" | "error">("idle");
  const [level, setLevel] = useState(0);
  const streamRef = useRef<MediaStream | null>(null);
  const rafRef = useRef<number>(0);
  const audioCtxRef = useRef<AudioContext | null>(null);

  useEffect(() => {
    setName(host.userName || "");
  }, [host.userName]);

  useEffect(() => {
    return () => {
      stopMic();
    };
  }, []);

  const stopMic = () => {
    if (rafRef.current) cancelAnimationFrame(rafRef.current);
    rafRef.current = 0;
    try {
      streamRef.current?.getTracks().forEach((track) => track.stop());
    } catch {
      // Ignore stream cleanup errors.
    }
    streamRef.current = null;
    try {
      audioCtxRef.current?.close();
    } catch {
      // Ignore audio context cleanup errors.
    }
    audioCtxRef.current = null;
    setLevel(0);
  };

  const startMic = async () => {
    stopMic();
    setMicState("testing");
    try {
      if (!navigator.mediaDevices?.getUserMedia) throw new Error("Microphone API unavailable");
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      streamRef.current = stream;
      const AudioCtor = window.AudioContext || (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
      if (!AudioCtor) throw new Error("Audio analysis unavailable");
      const ctx = new AudioCtor();
      audioCtxRef.current = ctx;
      const source = ctx.createMediaStreamSource(stream);
      const analyser = ctx.createAnalyser();
      analyser.fftSize = 512;
      source.connect(analyser);
      const data = new Uint8Array(analyser.frequencyBinCount);
      let peak = 0;
      let started = performance.now();
      const loop = () => {
        analyser.getByteTimeDomainData(data);
        let sum = 0;
        for (let i = 0; i < data.length; i += 1) {
          const v = (data[i] - 128) / 128;
          sum += v * v;
        }
        const rms = Math.sqrt(sum / data.length);
        const pct = Math.min(100, Math.round(rms * 320));
        peak = Math.max(peak, pct);
        setLevel(pct);
        if (performance.now() - started > 900 && peak > 4) {
          setMicState("ok");
        }
        if (performance.now() - started > 5000) {
          setMicState(peak > 4 ? "ok" : "error");
          stopMic();
          return;
        }
        rafRef.current = requestAnimationFrame(loop);
      };
      started = performance.now();
      loop();
    } catch {
      setMicState("error");
      setLevel(0);
    }
  };

  const steps = ["Welcome", "Voice", "Mic check", "Autonomy"];

  return (
    <div className="mx-auto max-w-2xl space-y-3">
      <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-5">
        <div className="flex items-center justify-between gap-4">
          <div>
            <h2 className="text-base font-semibold text-[var(--text-primary)]">Set up VoxClick</h2>
            <p className="mt-0.5 text-xs text-[var(--text-secondary)]">A quick guided setup — you can change everything later in Settings.</p>
          </div>
          <div className="relative flex h-14 w-14 shrink-0 items-center justify-center">
            <span
              className="absolute inset-0 rounded-full bg-blue-500/20 transition-transform duration-150"
              style={{ transform: `scale(${1 + Math.min(0.8, level / 120)})` }}
            />
            <span className="relative flex h-10 w-10 items-center justify-center rounded-full border border-blue-400/50 bg-gradient-to-br from-blue-500/40 to-cyan-400/30">
              <RiSparkling2Line size={18} className="text-blue-200" />
            </span>
          </div>
        </div>
        <div className="mt-4 flex items-center gap-1.5">
          {steps.map((label, idx) => (
            <div key={label} className="flex flex-1 flex-col gap-1.5">
              <div className={`h-1 rounded-full ${idx <= step ? "bg-blue-500" : "bg-white/10"}`} />
              <span className={`text-[10px] ${idx === step ? "font-semibold text-[var(--text-primary)]" : "text-[var(--text-muted)]"}`}>{label}</span>
            </div>
          ))}
        </div>
      </div>

      <div className="rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-5">
        {step === 0 && (
          <div className="space-y-3">
            <div className="text-sm font-semibold text-[var(--text-primary)]">What should I call you?</div>
            <input
              value={name}
              onChange={(e) => setName(e.target.value)}
              onBlur={() => onSetting("userName", name.trim())}
              placeholder="Your name"
              className="w-full rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-3 py-2 text-sm text-[var(--text-primary)] outline-none focus:border-blue-500/60"
            />
            <p className="text-xs leading-relaxed text-[var(--text-secondary)]">
              VoxClick is a local-first Windows agent: talk or type, and it routes each request to chat, a desktop action, a web task or a full autonomous background job with files in its own workspace.
            </p>
          </div>
        )}
        {step === 1 && (
          <div className="space-y-3">
            <div className="text-sm font-semibold text-[var(--text-primary)]">Pick a voice & persona</div>
            <Switch
              label="Speak replies aloud"
              description="You can mute anytime from the notch or Settings."
              placement="end"
              checked={host.voiceOn}
              onChange={(e) => onSetting("voiceOn", e.target.checked)}
            />
            <div className="flex flex-wrap gap-1.5">
              {VOICE_STYLES.map((style) => (
                <button
                  key={style.value}
                  type="button"
                  onClick={() => onSetting("voiceStyle", style.value)}
                  className={`rounded-lg border px-2.5 py-1.5 text-xs ${
                    (host.voiceStyle || "nixi") === style.value
                      ? "border-blue-500/60 bg-blue-500/10 text-blue-200"
                      : "border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-[var(--text-secondary)]"
                  }`}
                >
                  {style.label}
                </button>
              ))}
            </div>
            <button
              type="button"
              onClick={() => onAction("speak_sample")}
              className="inline-flex items-center gap-1.5 rounded-lg border border-[var(--border-subtle)] px-3 py-1.5 text-xs text-[var(--text-secondary)] hover:bg-[var(--bg-hover)]"
            >
              <RiMicLine size={13} /> Play sample
            </button>
          </div>
        )}
        {step === 2 && (
          <div className="space-y-3">
            <div className="text-sm font-semibold text-[var(--text-primary)]">Microphone check</div>
            <p className="text-xs text-[var(--text-secondary)]">Say something and watch the mascot react. If the browser blocks audio, you can still type commands.</p>
            <div className="flex items-center gap-3">
              <button
                type="button"
                onClick={startMic}
                className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-blue-500"
              >
                <RiMicLine size={13} /> {micState === "testing" ? "Listening…" : "Test microphone"}
              </button>
              {micState === "ok" && <span className="inline-flex items-center gap-1 text-xs text-emerald-300"><RiCheckLine size={13} /> Mic is working</span>}
              {micState === "error" && <span className="inline-flex items-center gap-1 text-xs text-red-300"><RiAlertLine size={13} /> Mic unavailable or silent</span>}
            </div>
            <div className="h-2 overflow-hidden rounded-full bg-white/10">
              <div className="h-full rounded-full bg-gradient-to-r from-blue-500 to-cyan-400 transition-[width] duration-100" style={{ width: `${level}%` }} />
            </div>
          </div>
        )}
        {step === 3 && (
          <div className="space-y-3">
            <div className="text-sm font-semibold text-[var(--text-primary)]">Choose your autonomy level</div>
            <div className="grid gap-2 sm:grid-cols-3">
              {[
                { raw: "every", label: "Careful", desc: "Ask before every mutating action." },
                { raw: "smart", label: "Balanced", desc: "Ask only for risky actions." },
                { raw: "never", label: "Hands-off", desc: "Never ask; fully autonomous." },
              ].map((item) => {
                const active = (host.approvalMode || "smart") === item.raw;
                return (
                  <button
                    key={item.raw}
                    type="button"
                    onClick={() => onSetting("approvalMode", item.raw)}
                    className={`rounded-xl border p-3 text-left text-xs ${
                      active ? "border-blue-500/60 bg-blue-500/10" : "border-[var(--border-subtle)] bg-[var(--bg-secondary)]"
                    }`}
                  >
                    <div className="font-semibold text-[var(--text-primary)]">{item.label}</div>
                    <div className="mt-0.5 text-[11px] text-[var(--text-secondary)]">{item.desc}</div>
                  </button>
                );
              })}
            </div>
            <Switch
              label="Blackout mode"
              description="Start with local-only models and no network tools."
              placement="end"
              checked={host.blackout}
              onChange={(e) => onSetting("blackout", e.target.checked)}
            />
          </div>
        )}

        <div className="mt-5 flex items-center justify-between gap-2">
          <button
            type="button"
            disabled={step === 0}
            onClick={() => setStep((s) => Math.max(0, s - 1))}
            className="rounded-lg border border-[var(--border-subtle)] px-3 py-1.5 text-xs text-[var(--text-secondary)] disabled:opacity-30"
          >
            Back
          </button>
          {step < steps.length - 1 ? (
            <button
              type="button"
              onClick={() => {
                if (step === 0 && name.trim()) onSetting("userName", name.trim());
                setStep((s) => Math.min(steps.length - 1, s + 1));
              }}
              className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3.5 py-1.5 text-xs font-medium text-white hover:bg-blue-500"
            >
              Continue <RiArrowRightLine size={13} />
            </button>
          ) : (
            <button
              type="button"
              onClick={() => {
                if (name.trim()) onSetting("userName", name.trim());
                onAction("complete_onboarding");
                onNavigate("chat");
              }}
              className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3.5 py-1.5 text-xs font-medium text-white hover:bg-blue-500"
            >
              <RiCheckLine size={13} /> Finish setup
            </button>
          )}
        </div>
      </div>
    </div>
  );
}

/* ------------------------------- Router ------------------------------ */

export function ScreenView(props: ScreenProps) {
  switch (props.route) {
    case "inbox":
      return <InboxScreen {...props} />;
    case "runs":
      return <RunsScreen {...props} />;
    case "artifacts":
      return <ArtifactsScreen {...props} />;
    case "skills":
      return <SkillsScreen {...props} />;
    case "schedules":
      return <SchedulesScreen {...props} />;
    case "memory":
      return <MemoryScreen {...props} />;
    case "permissions":
      return <PermissionsScreen {...props} />;
    case "models":
      return <ModelsScreen {...props} />;
    case "integrations":
      return <IntegrationsScreen {...props} />;
    case "settings":
      return <SettingsScreen {...props} />;
    case "onboarding":
      return <OnboardingScreen {...props} />;
    default:
      return null;
  }
}

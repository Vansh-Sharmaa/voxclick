import { type ChangeEvent, type DragEvent, type ReactNode, type RefObject } from "react";
import {
  RiApps2Line,
  RiAttachmentLine,
  RiCloseLine,
  RiExternalLinkLine,
  RiFileLine,
  RiInboxLine,
  RiMusic2Line,
  RiPauseLine,
  RiPlayLine,
  RiRefreshLine,
  RiSettings3Line,
  RiSkipForwardLine,
  RiSparkling2Line,
  RiStopLine,
  RiTimeLine,
  RiUploadCloud2Line,
} from "@remixicon/react";
import { type DirectionTab } from "@/components/ui/direction-aware-tabs";
import { SidePanel } from "@/components/ui/side-panel";
import { GooeyInput } from "@/components/ui/gooey-input";
import { ThinkingLoader } from "@/components/affectui/thinking-loader-clean";
import { ToolCallCard } from "@/components/affectui/tool-call-card-clean";
import { ProgressTracker } from "@/components/affectui/progress-tracker-clean";
import { ChangeSummary } from "@/components/affectui/change-summary-clean";
import { SmartRecommendation } from "@/components/affectui/smart-recommendation-clean";
import { SegmentedControl } from "@/components/affectui/segmented-control-clean";
import { Switch } from "@/components/affectui/switch-clean";
import { AgentPlan } from "@/components/affectui/agent-plan-clean";
import { ArtifactChip } from "@/components/affectui/artifact-chip-clean";
import { UsageMeter } from "@/components/affectui/usage-meter-clean";
import { Markdown } from "@/components/ui/markdown";
import { postToHost, type StudioHostState, type StudioJobItem } from "../bridge";
import {
  ACTIVE_JOB_STATUSES,
  DONE_JOB_STATUSES,
  MODE_DESCRIPTIONS,
  WAITING_JOB_STATUSES,
  formatElapsed,
  type ArtifactRef,
  type AttachedFile,
  type ChatEntry,
  type LiveJob,
  type NotchMusic,
  type NotchState,
  type PlanStep,
  type ToolEntry,
  type WorkspaceNavTarget,
} from "./types";

type BuildNotchTabsParams = {
  hostState: StudioHostState;
  setHostState: React.Dispatch<React.SetStateAction<StudioHostState>>;
  execMode: "Dry run" | "Background" | "Drive" | "Guide";
  setExecMode: (m: "Dry run" | "Background" | "Drive" | "Guide") => void;
  expanded: boolean;
  setExpanded: React.Dispatch<React.SetStateAction<boolean>>;
  setWorkspaceTarget: (t: WorkspaceNavTarget) => void;
  briefingText: string;
  continuityText: string;
  dragOver: boolean;
  setDragOver: (v: boolean) => void;
  onDrop: (e: DragEvent<HTMLDivElement>) => void;
  fileInputRef: RefObject<HTMLInputElement | null>;
  onFileInput: (e: ChangeEvent<HTMLInputElement>) => void;
  attached: AttachedFile[];
  removeAttachment: (item: AttachedFile) => void;
  sideOpen: boolean;
  setSideOpen: React.Dispatch<React.SetStateAction<boolean>>;
  music: NotchMusic;
  submitNotchPrompt: (text: string) => void;
  phase: string | null;
  phaseDone: boolean;
  machine: NotchState;
  usage: { provider: string; inputTokens: number; outputTokens: number };
  routeInfo: { intent: string; execution: string; reason?: string } | null;
  approvalsBlock: ReactNode;
  messages: ChatEntry[];
  liveArtifacts: ArtifactRef[];
  tools: ToolEntry[];
  chatEndRef: RefObject<HTMLDivElement | null>;
  jobsView: StudioJobItem[];
  jobFilter: "all" | "active" | "waiting" | "done" | "failed";
  setJobFilter: (f: "all" | "active" | "waiting" | "done" | "failed") => void;
  counts: { active: number; waiting: number; done: number; failed: number };
  filteredJobs: StudioJobItem[];
  planSteps: PlanStep[];
  liveJob: LiveJob | null;
  nowTick: number;
  openOutput: (job: StudioJobItem | LiveJob) => void;
  cuesOnRef: React.MutableRefObject<boolean>;
};

export function buildNotchTabs(p: BuildNotchTabsParams): DirectionTab[] {
  const attachedChips =
    p.attached.length > 0 ? (
      <div className="flex flex-wrap gap-1.5">
        {p.attached.map((file) => (
          <span
            key={file.id}
            className="inline-flex max-w-[190px] items-center gap-1 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-0.5 text-[11px] text-[var(--text-primary)]"
          >
            <RiFileLine size={11} className="shrink-0 text-[var(--accent)]" />
            <span className="truncate">{file.name}</span>
            <button
              type="button"
              onClick={() => p.removeAttachment(file)}
              className="ml-0.5 rounded-full p-0.5 text-[var(--text-muted)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
              title={`Remove ${file.name}`}
              aria-label={`Remove ${file.name}`}
            >
              <RiCloseLine size={11} />
            </button>
          </span>
        ))}
      </div>
    ) : null;

  return [
    {
      id: 0,
      label: "Home",
      content: (
        <div className="space-y-2.5 text-left">
          <div className="space-y-2 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-2.5">
            <div className="flex items-center justify-between gap-2">
              <div className="min-w-0">
                <div className="text-xs font-semibold text-[var(--text-primary)]">
                  {p.hostState.blackout ? "Private Blackout Active" : "VoxClick Ready"}
                </div>
                <div className="truncate text-[11px] text-[var(--text-secondary)]">
                  {MODE_DESCRIPTIONS[p.execMode]}
                </div>
              </div>
              <div className="flex shrink-0 items-center gap-1.5">
                <button
                  type="button"
                  onClick={() => postToHost("ask_screen")}
                  className="inline-flex items-center gap-1 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1 text-[11px] text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
                  title="Snip screen region"
                  aria-label="Snip screen region"
                >
                  <RiApps2Line size={12} />
                  <span>Snip</span>
                </button>
                <button
                  type="button"
                  onClick={() => p.setExpanded((v) => !v)}
                  className="inline-flex items-center gap-1 rounded-full bg-[var(--accent)] px-2.5 py-1 text-[11px] font-medium text-white hover:opacity-90"
                  title={p.expanded ? "Compact Notch" : "Expand Workspace"}
                  aria-label={p.expanded ? "Compact Notch" : "Expand Workspace"}
                >
                  <span>{p.expanded ? "Compact" : "Workspace"}</span>
                </button>
              </div>
            </div>
            <SegmentedControl
              options={[
                { value: "Dry run", label: "Dry run" },
                { value: "Background", label: "Background" },
                { value: "Drive", label: "Drive" },
                { value: "Guide", label: "Guide" },
              ]}
              value={p.execMode}
              onChange={(v) => {
                p.setExecMode(v as "Dry run" | "Background" | "Drive" | "Guide");
                postToHost("set_exec_mode", { mode: v });
              }}
            />
          </div>

          <div className={`space-y-2 overflow-y-auto pr-0.5 ${p.expanded ? "max-h-[280px]" : "max-h-[176px]"}`}>
            <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] p-3">
              <div className="mb-1 flex items-center justify-between">
                <span className="text-[11px] font-semibold text-[var(--text-primary)]">Morning Deck</span>
                <button
                  type="button"
                  onClick={() => postToHost("fetch_briefing")}
                  className="rounded px-1 text-[11px] text-[var(--accent)] hover:underline"
                  title="Refresh briefing"
                  aria-label="Refresh morning briefing"
                >
                  Refresh
                </button>
              </div>
              <Markdown text={p.briefingText} className="text-[11px] leading-relaxed text-[var(--text-secondary)]" />
              <div className="mt-2 border-t border-[var(--border-subtle)] pt-2">
                <div className="mb-1 flex items-center justify-between">
                  <span className="text-[11px] font-semibold uppercase tracking-wide text-[var(--text-muted)]">
                    Continuity
                  </span>
                  <button
                    type="button"
                    onClick={() => postToHost("fetch_continuity")}
                    className="rounded px-1 text-[11px] text-[var(--accent)] hover:underline"
                    title="Refresh continuity"
                    aria-label="Refresh continuity"
                  >
                    Refresh
                  </button>
                </div>
                <Markdown text={p.continuityText} className="text-[11px] leading-relaxed text-[var(--text-secondary)]" />
              </div>
            </div>

            {p.expanded && (
              <SmartRecommendation
                title="Start here"
                options={[
                  {
                    id: "sum-screen",
                    label: "Summarize what's on my screen",
                    reason: "Captures current screen context and answers right here.",
                    signal: 3,
                  },
                  {
                    id: "research-export",
                    label: "Research a topic and export a report",
                    reason: "Searches, gathers sources, and saves a structured deliverable.",
                    signal: 2,
                  },
                  {
                    id: "spreadsheet",
                    label: "Turn my notes into a structured spreadsheet",
                    reason: "Plans the task, builds the sheet, and saves it to output.",
                    signal: 1,
                  },
                ]}
                onAccept={(opt) => p.submitNotchPrompt(opt.label)}
              />
            )}

            <div
              onDragOver={(e) => {
                e.preventDefault();
                p.setDragOver(true);
              }}
              onDragLeave={() => p.setDragOver(false)}
              onDrop={p.onDrop}
              className={`rounded-xl border border-dashed px-3 py-2 transition-colors ${
                p.dragOver
                  ? "border-[var(--accent)] bg-[var(--accent)]/10"
                  : "border-[var(--border-strong)] bg-[var(--bg-secondary)]"
              }`}
            >
              <div className="flex items-center justify-between gap-2">
                <div className="flex min-w-0 items-center gap-2">
                  <RiUploadCloud2Line size={14} className="shrink-0 text-[var(--accent)]" />
                  <div className="min-w-0">
                    <div className="text-[11px] font-medium text-[var(--text-primary)]">Drop shelf</div>
                    <div className="truncate text-[11px] text-[var(--text-muted)]">
                      Drop files here or attach for the next job
                    </div>
                  </div>
                </div>
                <button
                  type="button"
                  onClick={() => p.fileInputRef.current?.click()}
                  className="inline-flex shrink-0 items-center gap-1 rounded-full border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2.5 py-1 text-[11px] text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
                  title="Attach files"
                  aria-label="Attach files"
                >
                  <RiAttachmentLine size={12} />
                  <span>Attach</span>
                </button>
              </div>
              {attachedChips && <div className="mt-2">{attachedChips}</div>}
            </div>
          </div>

          <SidePanel
            panelOpen={p.sideOpen}
            handlePanelOpen={() => p.setSideOpen((v) => !v)}
            renderButton={(toggle) => (
              <button
                type="button"
                onClick={toggle}
                className="flex w-full items-center justify-between rounded-lg px-1 py-0.5 text-xs text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                title="Media controls"
                aria-label="Toggle media and quick controls"
              >
                <span className="inline-flex min-w-0 items-center gap-2">
                  <RiMusic2Line size={14} className="shrink-0 text-[var(--accent)]" />
                  <span className="max-w-[280px] truncate">
                    {p.music.title
                      ? `${p.music.title}${p.music.artist ? ` · ${p.music.artist}` : ""}`
                      : "Mini music & quick controls"}
                  </span>
                </span>
                <span className="text-[11px] text-[var(--text-muted)]">{p.sideOpen ? "Hide" : "Open"}</span>
              </button>
            )}
          >
            <div className="flex items-center justify-between gap-2 pt-1">
              <div className="flex items-center gap-1.5">
                <button
                  type="button"
                  onClick={() => postToHost("media_play_pause")}
                  className="flex h-7 w-7 items-center justify-center rounded-full border border-[var(--border-subtle)] bg-[var(--bg-primary)] text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
                  title={p.music.playing ? "Pause" : "Play"}
                  aria-label={p.music.playing ? "Pause media" : "Play media"}
                >
                  {p.music.playing ? <RiPauseLine size={14} /> : <RiPlayLine size={14} />}
                </button>
                <button
                  type="button"
                  onClick={() => postToHost("media_next")}
                  className="flex h-7 w-7 items-center justify-center rounded-full border border-[var(--border-subtle)] bg-[var(--bg-primary)] text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
                  title="Next track"
                  aria-label="Next track"
                >
                  <RiSkipForwardLine size={14} />
                </button>
              </div>
              <button
                type="button"
                onClick={() => postToHost("ask_screen")}
                className="rounded-full border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-2.5 py-1 text-[11px] text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
                title="Ask about the screen"
                aria-label="Ask about the screen"
              >
                Ask Screen
              </button>
            </div>
          </SidePanel>

          <input ref={p.fileInputRef} type="file" multiple className="hidden" onChange={p.onFileInput} aria-hidden="true" tabIndex={-1} />
          <GooeyInput
            placeholder="Ask VoxClick or describe a deliverable…"
            onVoice={() => postToHost("toggle_voice")}
            onSubmit={p.submitNotchPrompt}
          />
        </div>
      ),
    },
    {
      id: 1,
      label: "Chat",
      content: (
        <div className="space-y-2.5 text-left">
          <div className="flex items-center justify-between gap-2 px-0.5">
            <ThinkingLoader
              phases={[p.phase || (p.machine === "error" ? "Error" : p.machine === "done" ? "Done" : "Ready")]}
              done={!p.phase || p.phaseDone}
              doneLabel={p.machine === "error" ? "Error" : "Ready"}
              size="sm"
              variant="plain"
            />
            <div className="flex min-w-0 items-center gap-1.5">
              <UsageMeter
                provider={p.usage.provider}
                inputTokens={p.usage.inputTokens}
                outputTokens={p.usage.outputTokens}
                compact
              />
              <span className="truncate text-[11px] text-[var(--text-muted)]">
                {p.routeInfo ? `${p.routeInfo.intent} → ${p.routeInfo.execution}` : `Mode: ${p.hostState.coreMode}`}
              </span>
            </div>
          </div>

          {p.approvalsBlock}

          <div className={`space-y-2 overflow-y-auto pr-1 ${p.expanded ? "max-h-[320px]" : "max-h-[155px]"}`}>
            {p.messages.map((m) => (
              <div
                key={m.id}
                className={`rounded-xl border px-3 py-2 text-xs leading-relaxed ${
                  m.role === "You"
                    ? "ml-10 border-[var(--accent)]/30 bg-[var(--accent)]/15 text-[var(--text-primary)]"
                    : "mr-6 border-[var(--border-subtle)] bg-[var(--bg-primary)] text-[var(--text-primary)]"
                }`}
              >
                <div className="mb-0.5 text-[11px] font-semibold text-[var(--text-muted)]">
                  {m.role}
                  {m.streaming && <span className="ml-1.5 text-[var(--accent)]">streaming</span>}
                </div>
                {m.role === "VoxClick" ? (
                  <Markdown text={m.text} streaming={m.streaming} />
                ) : (
                  <p className="whitespace-pre-wrap">{m.text}</p>
                )}
                {m.artifacts && m.artifacts.length > 0 && (
                  <div className="mt-2 flex flex-wrap gap-1.5">
                    {m.artifacts.map((art) => (
                      <ArtifactChip
                        key={art}
                        path={art}
                        compact
                        onOpen={(path) => postToHost("open_artifact", { path })}
                      />
                    ))}
                  </div>
                )}
              </div>
            ))}
            {p.liveArtifacts.length > 0 && (
              <div className="flex flex-wrap items-center gap-1.5 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-2">
                <span className="text-[11px] font-medium text-[var(--text-secondary)]">Created</span>
                {p.liveArtifacts.map((art) => (
                  <ArtifactChip
                    key={art.path}
                    path={art.path}
                    kind={art.kind}
                    title={art.title}
                    compact
                    onOpen={(path) => postToHost("open_artifact", { path })}
                  />
                ))}
              </div>
            )}
            {p.tools.slice(-3).map((t) => (
              <ToolCallCard
                key={t.id}
                name={t.name}
                summary={t.summary}
                status={t.status}
                startedAt={t.startedAt}
              />
            ))}
            <div ref={p.chatEndRef} />
          </div>

          {attachedChips && <div className="px-0.5">{attachedChips}</div>}
          <GooeyInput
            defaultExpanded
            placeholder="Message Nixi or /job…"
            onVoice={() => postToHost("toggle_voice")}
            onSubmit={p.submitNotchPrompt}
          />
        </div>
      ),
    },
    {
      id: 2,
      label: "Jobs",
      content: (
        <div className="space-y-2.5 text-left">
          <div className="flex items-center justify-between gap-2 px-0.5">
            <span className="inline-flex items-center gap-1.5 text-[11px] font-medium text-[var(--text-secondary)]">
              <RiInboxLine size={13} className="text-[var(--accent)]" />
              <span>Agent Inbox ({p.jobsView.length})</span>
            </span>
            <button
              type="button"
              onClick={() => postToHost("refresh_jobs")}
              className="inline-flex items-center gap-1 rounded px-1 text-[11px] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
              title="Refresh jobs"
              aria-label="Refresh jobs"
            >
              <RiRefreshLine size={12} />
              <span>Refresh</span>
            </button>
          </div>

          <div className="flex flex-wrap items-center gap-1">
            {(
              [
                { id: "all", label: `All ${p.jobsView.length}` },
                { id: "active", label: `Active ${p.counts.active}` },
                { id: "waiting", label: `Needs you ${p.counts.waiting}` },
                { id: "done", label: `Done ${p.counts.done}` },
                { id: "failed", label: `Stopped ${p.counts.failed}` },
              ] as const
            ).map((chip) => (
              <button
                key={chip.id}
                type="button"
                onClick={() => p.setJobFilter(chip.id)}
                aria-pressed={p.jobFilter === chip.id}
                className={`rounded-full border px-2.5 py-0.5 text-[11px] transition-colors ${
                  p.jobFilter === chip.id
                    ? "border-[var(--accent)]/60 bg-[var(--accent)]/20 text-[var(--text-primary)]"
                    : "border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                }`}
              >
                {chip.label}
              </button>
            ))}
          </div>

          {p.expanded && (
            <div className="grid grid-cols-2 gap-2.5">
              {p.planSteps.length > 0 ? (
                <div className="col-span-2">
                  <AgentPlan
                    title="Agent Plan"
                    steps={p.planSteps}
                    compact
                    startedAt={p.liveJob?.startedAt}
                  />
                </div>
              ) : (
                <ProgressTracker
                  title="Live Pipeline"
                  steps={
                    p.tools.length > 0
                      ? p.tools.slice(-4).map((t) => ({ id: t.id, label: t.summary || t.name, done: t.status === "success" }))
                      : [{ id: "idle", label: "Ready for autonomous job", done: true }]
                  }
                />
              )}
              <div className={p.planSteps.length > 0 ? "col-span-2" : ""}>
                <ChangeSummary
                  title="Inbox Status"
                  period="Live"
                  changes={[
                    { label: "Active jobs", change: `${p.counts.active} running`, tone: p.counts.active > 0 ? "good" : "neutral" },
                    { label: "Needs you", change: `${p.counts.waiting} waiting`, tone: p.counts.waiting > 0 ? "neutral" : "good" },
                    { label: "Completed", change: `${p.counts.done} saved`, tone: "good" },
                  ]}
                />
              </div>
            </div>
          )}

          {p.filteredJobs.length === 0 ? (
            <div className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-secondary)] p-3 text-xs text-[var(--text-secondary)]">
              No jobs in this view. Type a deliverable in Chat or press <span className="font-mono text-[var(--text-primary)]">/job …</span>.
            </div>
          ) : (
            <div className={`space-y-1.5 overflow-y-auto pr-0.5 ${p.expanded ? "max-h-[210px]" : "max-h-[170px]"}`}>
              {p.filteredJobs.slice(0, p.expanded ? 10 : 5).map((job) => {
                const isActive = ACTIVE_JOB_STATUSES.has(job.status);
                const isWaiting = WAITING_JOB_STATUSES.has(job.status) || Boolean(job.waiting);
                const matchedLive = p.liveJob && (p.liveJob.id === job.id || !p.liveJob.id) ? p.liveJob : null;
                const elapsed = matchedLive && isActive ? formatElapsed(p.nowTick - matchedLive.startedAt) : "";
                const total = job.totalSteps || (matchedLive ? matchedLive.totalSteps : 0);
                const step = job.step || 0;
                const stepText = total > 0 ? `${step}/${total} steps` : step > 0 ? `${step} steps` : "";
                return (
                  <div key={job.id} className="rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-2">
                    <div className="flex items-start justify-between gap-2">
                      <div className="min-w-0 flex-1">
                        <div className="truncate text-xs font-medium text-[var(--text-primary)]">{job.title}</div>
                        <div className="mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-0.5 text-[11px] text-[var(--text-secondary)]">
                          <span
                            className={
                              isWaiting
                                ? "text-amber-400"
                                : isActive
                                  ? "text-[var(--accent)]"
                                  : DONE_JOB_STATUSES.has(job.status)
                                    ? "text-emerald-400"
                                    : "text-rose-400"
                            }
                          >
                            {job.status}
                          </span>
                          {stepText && <span>{stepText}</span>}
                          {isActive && elapsed && (
                            <span className="inline-flex items-center gap-1 font-mono">
                              <RiTimeLine size={10} />
                              {elapsed}
                            </span>
                          )}
                          {!isActive && job.updatedAt && <span>{job.updatedAt}</span>}
                        </div>
                        {isWaiting && (matchedLive ? matchedLive.waitingStep : job.waitingStep) && (
                          <div className="mt-1 truncate text-[11px] text-amber-300">
                            Waiting on: {matchedLive ? matchedLive.waitingStep : job.waitingStep}
                          </div>
                        )}
                      </div>
                      <div className="flex shrink-0 items-center gap-1">
                        {isActive && (
                          <>
                            <button
                              type="button"
                              onClick={() => postToHost("job_pause", { id: job.id })}
                              className="flex h-6 w-6 items-center justify-center rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
                              title="Pause job"
                              aria-label={`Pause ${job.title}`}
                            >
                              <RiPauseLine size={12} />
                            </button>
                            <button
                              type="button"
                              onClick={() => postToHost("job_stop", { id: job.id })}
                              className="flex h-6 w-6 items-center justify-center rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] text-[var(--text-primary)] hover:text-rose-400"
                              title="Stop job"
                              aria-label={`Stop ${job.title}`}
                            >
                              <RiStopLine size={12} />
                            </button>
                          </>
                        )}
                        {isWaiting && (
                          <button
                            type="button"
                            onClick={() => postToHost("job_resume", { id: job.id })}
                            className="rounded-full border border-amber-400/40 bg-amber-500/15 px-2.5 py-1 text-[11px] font-medium text-amber-300 hover:bg-amber-500/25"
                            title="Resume job"
                            aria-label={`Resume ${job.title}`}
                          >
                            Resume
                          </button>
                        )}
                        {(job.reportPath || job.folderPath) && (
                          <button
                            type="button"
                            onClick={() => p.openOutput(job)}
                            className="rounded-full border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1 text-[11px] text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
                            title="Open output"
                            aria-label={`Open output for ${job.title}`}
                          >
                            Open
                          </button>
                        )}
                      </div>
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </div>
      ),
    },
    {
      id: 3,
      label: "Settings",
      content: (
        <div className="space-y-2 text-left">
          <div className="flex items-center justify-between rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-2">
            <div>
              <div className="text-xs font-medium text-[var(--text-primary)]">Blackout Privacy</div>
              <div className="text-[11px] text-[var(--text-secondary)]">Local STT/LLM only</div>
            </div>
            <Switch
              checked={p.hostState.blackout}
              onChange={(e) => {
                const v = e.target.checked;
                p.setHostState((s) => ({ ...s, blackout: v }));
                postToHost("update_setting", { key: "blackout", value: v });
              }}
            />
          </div>

          <div className="flex items-center justify-between rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-2">
            <div>
              <div className="text-xs font-medium text-[var(--text-primary)]">Voice Replies</div>
              <div className="text-[11px] text-[var(--text-secondary)]">Speak confirmations</div>
            </div>
            <Switch
              checked={p.hostState.voiceOn}
              onChange={(e) => {
                const v = e.target.checked;
                p.setHostState((s) => ({ ...s, voiceOn: v }));
                postToHost("update_setting", { key: "voiceOn", value: v });
              }}
            />
          </div>

          <div className="flex items-center justify-between rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-2">
            <div>
              <div className="text-xs font-medium text-[var(--text-primary)]">Cues &amp; Haptics</div>
              <div className="text-[11px] text-[var(--text-secondary)]">Sound feedback for listen, done, error</div>
            </div>
            <Switch
              checked={p.hostState.cuesOn !== false}
              onChange={(e) => {
                const v = e.target.checked;
                p.cuesOnRef.current = v;
                p.setHostState((s) => ({ ...s, cuesOn: v }));
                postToHost("update_setting", { key: "cuesOn", value: v });
              }}
            />
          </div>

          <div className="flex items-center justify-between rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-2">
            <div>
              <div className="text-xs font-medium text-[var(--text-primary)]">Auto-collapse</div>
              <div className="text-[11px] text-[var(--text-secondary)]">Tuck the Notch away when a task finishes</div>
            </div>
            <Switch
              checked={p.hostState.autoCollapse !== false}
              onChange={(e) => {
                const v = e.target.checked;
                p.setHostState((s) => ({ ...s, autoCollapse: v }));
                postToHost("update_setting", { key: "autoCollapse", value: v });
              }}
            />
          </div>

          <div className="flex items-center justify-between rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-2">
            <div>
              <div className="text-xs font-medium text-[var(--text-primary)]">Hide from Screenshots</div>
              <div className="text-[11px] text-[var(--text-secondary)]">Invisible in screen shares &amp; captures</div>
            </div>
            <Switch
              checked={!p.hostState.showInScreenshots}
              onChange={(e) => {
                const visible = !e.target.checked;
                p.setHostState((s) => ({ ...s, showInScreenshots: visible }));
                postToHost("update_setting", { key: "showInScreenshots", value: visible });
              }}
            />
          </div>

          <div className="flex items-center justify-between rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] px-3 py-2">
            <span className="text-xs font-medium text-[var(--text-primary)]">Style</span>
            <SegmentedControl
              options={[
                { value: "nixi", label: "Nixi" },
                { value: "operator", label: "Operator" },
                { value: "calm", label: "Calm" },
                { value: "witty", label: "Witty" },
              ]}
              value={p.hostState.voiceStyle || "nixi"}
              onChange={(v) => {
                p.setHostState((s) => ({ ...s, voiceStyle: v }));
                postToHost("update_setting", { key: "voiceStyle", value: v });
              }}
            />
          </div>

          <div className="grid grid-cols-2 gap-2">
            <button
              type="button"
              onClick={() => {
                p.setExpanded(true);
                p.setWorkspaceTarget("inbox");
              }}
              className="flex items-center justify-center gap-1.5 rounded-xl border border-[var(--accent)]/40 bg-[var(--accent)]/15 py-1.5 text-xs font-medium text-[var(--text-primary)] hover:bg-[var(--accent)]/25"
              title="Open unified workspace inside Notch"
              aria-label="Open unified workspace inside Notch"
            >
              <RiSparkling2Line size={13} className="text-[var(--accent)]" />
              <span>Workspace</span>
            </button>
            <button
              type="button"
              onClick={() => postToHost("open_studio")}
              className="flex items-center justify-center gap-1.5 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] py-1.5 text-xs font-medium text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
              title="Open Studio workspace"
              aria-label="Open Studio workspace"
            >
              <RiExternalLinkLine size={13} className="text-[var(--accent)]" />
              <span>Open Studio</span>
            </button>
            <button
              type="button"
              onClick={() => {
                p.setExpanded(true);
                p.setWorkspaceTarget("settings");
              }}
              className="col-span-2 flex items-center justify-center gap-1.5 rounded-xl border border-[var(--border-subtle)] bg-[var(--bg-primary)] py-1.5 text-xs font-medium text-[var(--text-primary)] hover:bg-[var(--bg-hover)]"
              title="Open all settings inside Notch"
              aria-label="Open all settings inside Notch"
            >
              <RiSettings3Line size={13} className="text-[var(--accent)]" />
              <span>All settings</span>
            </button>
          </div>
        </div>
      ),
    },
  ];
}

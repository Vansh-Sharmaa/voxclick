import {
  useEffect,
  useRef,
  useState,
  type ChangeEvent,
  type DragEvent,
  type PointerEvent as ReactPointerEvent,
} from "react";
import {
  RiAddLine,
  RiAlertLine,
  RiApps2Line,
  RiArrowRightLine,
  RiAttachmentLine,
  RiCheckLine,
  RiCloseLine,
  RiContractLeftRightLine,
  RiExpandLeftRightLine,
  RiFileLine,
  RiInboxLine,
  RiMicLine,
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
import { DynamicIsland, type IslandSize } from "@/components/ui/dynamic-island";
import { DirectionAwareTabs, type DirectionTab } from "@/components/ui/direction-aware-tabs";
import { SidePanel } from "@/components/ui/side-panel";
import { GooeyInput } from "@/components/ui/gooey-input";
import { ThinkingLoader } from "@/components/affectui/thinking-loader-clean";
import { ToolCallCard, type ToolCallStatus } from "@/components/affectui/tool-call-card-clean";
import { DecisionInbox, type Decision } from "@/components/affectui/decision-inbox-clean";
import { ProgressTracker } from "@/components/affectui/progress-tracker-clean";
import { ChangeSummary } from "@/components/affectui/change-summary-clean";
import { SmartRecommendation } from "@/components/affectui/smart-recommendation-clean";
import { SegmentedControl } from "@/components/affectui/segmented-control-clean";
import { Switch } from "@/components/affectui/switch-clean";
import { AgentPlan } from "@/components/affectui/agent-plan-clean";
import { ApprovalCard, type ApprovalRequest } from "@/components/affectui/approval-card-clean";
import { ArtifactChip } from "@/components/affectui/artifact-chip-clean";
import { UsageMeter } from "@/components/affectui/usage-meter-clean";
import { Markdown } from "@/components/ui/markdown";
import {
  postToHost,
  type StudioHostEvent,
  type StudioHostState,
  type StudioJobItem,
} from "./bridge";

type NotchMusic = {
  playing: boolean;
  title: string;
  artist?: string;
};

type ChatEntry = {
  id: string;
  role: "You" | "VoxClick";
  text: string;
  artifacts?: string[];
  streaming?: boolean;
};

type ArtifactRef = { path: string; kind?: string; title?: string };

type NotchState =
  | "idle"
  | "listening"
  | "thinking"
  | "tool"
  | "needs_approval"
  | "streaming"
  | "done"
  | "error";

type LiveJob = {
  id: string;
  title: string;
  status: string;
  step: number;
  totalSteps: number;
  startedAt: number;
  workspace?: string;
  reportPath?: string;
  waitingStep?: string;
};

type Peek =
  | { kind: "answer"; text: string; artifacts?: string[]; at: number }
  | { kind: "waiting"; waitingStep: string; jobId?: string; at: number };

type Toast = { title: string; path: string };

type AttachedFile = { id: string; name: string };

type PlanStep = { id: string; title: string; status: string };

type ToolEntry = {
  id: string;
  name: string;
  summary?: string;
  status: ToolCallStatus;
  startedAt: number;
};

const MODE_DESCRIPTIONS: Record<string, string> = {
  "Dry run": "Shows what VoxClick would do without touching your screen.",
  Background: "Runs tasks silently without stealing focus.",
  Drive: "Full autonomous screen & keyboard control.",
  Guide: "Draws step-by-step hints on screen without clicking.",
};

const ACTIVE_JOB_STATUSES = new Set(["active", "running", "planning", "resuming", "queued"]);
const WAITING_JOB_STATUSES = new Set(["waiting"]);
const DONE_JOB_STATUSES = new Set(["done", "completed"]);
const FAILED_JOB_STATUSES = new Set(["failed", "error", "cancelled", "paused"]);

const RESIZE_STORAGE_KEY = "voxclick.notch.chatWidth";
const MIN_CHAT_WIDTH = 520;
const MAX_CHAT_WIDTH = 780;

function shortTitle(title: string): string {
  const first = (title || "").trim().split(/\s+/)[0] || "job";
  return first.toLowerCase().slice(0, 16);
}

function formatElapsed(ms: number): string {
  const secs = Math.max(0, Math.floor(ms / 1000));
  if (secs < 60) return `${secs}s`;
  const mins = Math.floor(secs / 60);
  return `${mins}m ${secs % 60}s`;
}

function baseName(path: string): string {
  const parts = (path || "").split(/[\\/]/);
  return parts[parts.length - 1] || path;
}

function jobStepLabel(job: LiveJob): string {
  if (WAITING_JOB_STATUSES.has(job.status)) {
    return job.waitingStep ? `waiting · ${job.waitingStep}` : "waiting for you";
  }
  if (job.totalSteps > 0) return `${job.step}/${job.totalSteps} steps`;
  if (job.step > 0) return `${job.step} steps`;
  return "starting";
}

function readFileBase64(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => {
      const result = String(reader.result || "");
      const comma = result.indexOf(",");
      resolve(comma >= 0 ? result.slice(comma + 1) : result);
    };
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(file);
  });
}

export default function NotchApp() {
  const [open, setOpen] = useState(false);
  const [expanded, setExpanded] = useState(false);
  const [activeTab, setActiveTab] = useState(0);
  const [sideOpen, setSideOpen] = useState(false);
  const [execMode, setExecMode] = useState<"Dry run" | "Background" | "Drive" | "Guide">("Drive");
  const [phase, setPhase] = useState<string | null>(null);
  const [phaseDone, setPhaseDone] = useState(false);
  const [lastErrorAt, setLastErrorAt] = useState<number | null>(null);
  const [lastErrorText, setLastErrorText] = useState("");
  const [lastDoneAt, setLastDoneAt] = useState<number | null>(null);
  const [nowTick, setNowTick] = useState(() => Date.now());
  const [listeningActive, setListeningActive] = useState(false);
  const [micLevel, setMicLevel] = useState(0.35);
  const [messages, setMessages] = useState<ChatEntry[]>([
    {
      id: "init",
      role: "VoxClick",
      text: "Talk, it clicks. Hold Ctrl+Space or type below — everything lives right here inside the Notch.",
    },
  ]);
  const [music, setMusic] = useState<NotchMusic>({ playing: false, title: "" });
  const [decisions, setDecisions] = useState<Decision[]>([]);
  const [approvals, setApprovals] = useState<ApprovalRequest[]>([]);
  const [approvalDeadlines, setApprovalDeadlines] = useState<Record<string, number>>({});
  const [liveArtifacts, setLiveArtifacts] = useState<ArtifactRef[]>([]);
  const [usage, setUsage] = useState({ provider: "", inputTokens: 0, outputTokens: 0 });
  const [routeInfo, setRouteInfo] = useState<{ intent: string; execution: string; reason?: string } | null>(null);
  const [liveJob, setLiveJob] = useState<LiveJob | null>(null);
  const [briefingText, setBriefingText] = useState("Click Refresh to load today's briefing.");
  const [continuityText, setContinuityText] = useState("Click Refresh to load recent continuity.");
  const [tools, setTools] = useState<ToolEntry[]>([]);
  const [planSteps, setPlanSteps] = useState<PlanStep[]>([]);
  const [peek, setPeek] = useState<Peek | null>(null);
  const [toast, setToast] = useState<Toast | null>(null);
  const [attached, setAttached] = useState<AttachedFile[]>([]);
  const [dragOver, setDragOver] = useState(false);
  const [jobFilter, setJobFilter] = useState<"all" | "active" | "waiting" | "done" | "failed">("all");
  const [expandedWidth, setExpandedWidth] = useState<number>(() => {
    try {
      const saved = Number(window.localStorage.getItem(RESIZE_STORAGE_KEY));
      if (Number.isFinite(saved) && saved >= MIN_CHAT_WIDTH && saved <= MAX_CHAT_WIDTH) return saved;
    } catch {
      // localStorage may be unavailable.
    }
    return MAX_CHAT_WIDTH;
  });
  const chatEndRef = useRef<HTMLDivElement>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);
  const streamBufferRef = useRef("");
  const openRef = useRef(open);
  const cuesOnRef = useRef(true);

  const [hostState, setHostState] = useState<StudioHostState>({
    blackout: false,
    voiceOn: true,
    voiceStyle: "nixi",
    captureMode: "default",
    smartRouter: true,
    coreMode: "Command",
    activeApp: "Desktop",
    jobs: [],
    cuesOn: true,
    autoCollapse: true,
  });

  useEffect(() => {
    openRef.current = open;
  }, [open]);
  useEffect(() => {
    cuesOnRef.current = hostState.cuesOn !== false;
  }, [hostState.cuesOn]);

  const playCue = (name: string) => {
    if (!cuesOnRef.current) return;
    postToHost("play_cue", { name });
  };

  useEffect(() => {
    const timer = window.setInterval(() => setNowTick(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, []);

  useEffect(() => {
    document.documentElement.style.background = "transparent";
    document.body.style.background = "transparent";

    window.__voxclickDispatch = (ev: StudioHostEvent | Record<string, unknown>) => {
      if (!ev || typeof ev !== "object") return;
      const e = ev as StudioHostEvent & {
        playing?: boolean;
        title?: string;
        artist?: string;
        open?: boolean;
        name?: string;
        path?: string;
      };
      switch (e.type) {
        case "state":
          setHostState((prev) => ({ ...prev, ...e.payload }));
          break;
        case "phase":
          setPhase(e.phase);
          setPhaseDone(Boolean(e.done));
          if (!e.done) {
            setLastErrorAt(null);
            setLastDoneAt(null);
          }
          break;
        case "message":
          setMessages((prev) => [
            ...prev.filter((m) => !m.streaming).slice(-24),
            { id: e.id || `${Date.now()}-${Math.random()}`, role: e.role, text: e.text },
          ]);
          if (e.role === "VoxClick") {
            setPhase(null);
            setPhaseDone(true);
          }
          break;
        case "token":
          setPhase((prev) => prev || "Writing response…");
          setPhaseDone(false);
          setLastDoneAt(null);
          streamBufferRef.current += e.delta;
          if (!openRef.current) {
            setPeek({ kind: "answer", text: streamBufferRef.current, at: Date.now() });
          }
          setMessages((prev) => {
            const last = prev[prev.length - 1];
            if (last && last.streaming) {
              return [...prev.slice(0, -1), { ...last, text: last.text + e.delta }];
            }
            return [...prev.slice(-24), { id: "streaming", role: "VoxClick", text: e.delta, streaming: true }];
          });
          break;
        case "result": {
          streamBufferRef.current = "";
          setPhase(null);
          setPhaseDone(true);
          setLiveArtifacts([]);
          setMessages((prev) => [
            ...prev.filter((m) => !m.streaming).slice(-24),
            { id: `res-${Date.now()}`, role: "VoxClick", text: e.answer, artifacts: e.artifacts },
          ]);
          const waitingObj = e.waiting && typeof e.waiting === "object" ? e.waiting : null;
          const isWaiting = e.status === "waiting" || Boolean(waitingObj && (waitingObj.step || waitingObj.url || waitingObj.page));
          if (!openRef.current) {
            if (isWaiting) {
              setPeek({
                kind: "waiting",
                waitingStep: waitingObj?.step || e.answer || "Waiting for you",
                jobId: e.job_id,
                at: Date.now(),
              });
            } else if (e.answer) {
              setPeek({ kind: "answer", text: e.answer, artifacts: e.artifacts, at: Date.now() });
            }
          }
          if (e.artifacts && e.artifacts.length > 0) {
            setToast({ title: baseName(e.artifacts[0]), path: e.artifacts[0] });
          }
          if (hostState.autoCollapse === false) setLastDoneAt(null);
          break;
        }
        case "route":
          setRouteInfo({ intent: e.intent, execution: e.execution, reason: e.reason });
          if (e.execution === "job") {
            setPhase("Spawning autonomous agent…");
            setPhaseDone(false);
            setLastDoneAt(null);
            setLastErrorAt(null);
            setLiveJob({
              id: "",
              title: e.title || e.goal || "Job",
              status: "active",
              step: 0,
              totalSteps: 0,
              startedAt: Date.now(),
            });
          }
          break;
        case "plan": {
          const steps = e.steps || [];
          setPlanSteps(steps);
          setLiveJob((prev) => {
            if (!prev && !e.jobId) return prev;
            return {
              id: e.jobId || prev?.id || "",
              title: prev?.title || "Job",
              status: prev?.status || "active",
              step: prev?.step || 0,
              totalSteps: steps.length,
              startedAt: prev?.startedAt || Date.now(),
              workspace: prev?.workspace,
              reportPath: prev?.reportPath,
              waitingStep: prev?.waitingStep,
            };
          });
          break;
        }
        case "job": {
          setHostState((state) => {
            const existing = state.jobs.find((j) => j.id === e.id);
            const updated: StudioJobItem = {
              id: e.id,
              title: e.title || existing?.title || e.id,
              status: e.status,
              updatedAt: "just now",
              reportPath: e.report || existing?.reportPath,
              folderPath: e.workspace || existing?.folderPath,
              step: e.step ?? existing?.step,
              totalSteps: existing?.totalSteps,
              waiting: e.status === "waiting",
              waitingStep: existing?.waitingStep,
            };
            return {
              ...state,
              jobs: [updated, ...state.jobs.filter((j) => j.id !== e.id)].slice(0, 12),
            };
          });
          setLiveJob((prev) => {
            const matches = prev && (!prev.id || !e.id || prev.id === e.id);
            if (!matches && !ACTIVE_JOB_STATUSES.has(e.status) && !WAITING_JOB_STATUSES.has(e.status)) {
              return prev;
            }
            const base: LiveJob = prev ?? {
              id: e.id,
              title: e.title || e.id,
              status: e.status,
              step: e.step ?? 0,
              totalSteps: 0,
              startedAt: Date.now(),
            };
            return {
              ...base,
              id: e.id || base.id,
              title: e.title || base.title,
              status: e.status,
              step: e.step ?? base.step,
              workspace: e.workspace || base.workspace,
              reportPath: e.report || base.reportPath,
            };
          });
          if (e.status === "waiting" && !openRef.current) {
            const stepText = e.title || "Waiting for you";
            setPeek({ kind: "waiting", waitingStep: stepText, jobId: e.id, at: Date.now() });
          }
          if (ACTIVE_JOB_STATUSES.has(e.status)) {
            setLastDoneAt(null);
          } else if (WAITING_JOB_STATUSES.has(e.status)) {
            setLastDoneAt(null);
          } else if (DONE_JOB_STATUSES.has(e.status)) {
            setLastDoneAt(Date.now());
          }
          break;
        }
        case "artifact": {
          const ref: ArtifactRef = { path: e.path, kind: e.kind, title: e.title };
          setLiveArtifacts((prev) => (prev.some((a) => a.path === e.path) ? prev : [...prev, ref]));
          setToast({ title: e.title || baseName(e.path), path: e.path });
          break;
        }
        case "approval": {
          const id = e.id || "approval";
          setApprovals((prev) => [
            ...prev.filter((a) => a.id !== id),
            { id, title: e.title, tool: e.tool, detail: e.detail, risk: e.risk },
          ]);
          setApprovalDeadlines((prev) => ({ ...prev, [id]: Date.now() + 60_000 }));
          break;
        }
        case "approval_resolved":
          setApprovals((prev) => prev.filter((a) => a.id !== e.id));
          setApprovalDeadlines((prev) => {
            if (!(e.id in prev)) return prev;
            const copy = { ...prev };
            delete copy[e.id];
            return copy;
          });
          break;
        case "listening": {
          const active = Boolean(e.active);
          setListeningActive(active);
          if (typeof e.level === "number" && Number.isFinite(e.level)) {
            setMicLevel(Math.max(0.05, Math.min(1, e.level)));
          } else if (active) {
            setMicLevel(0.45);
          }
          if (active) playCue("listening");
          break;
        }
        case "peek":
          if (e.kind === "artifact" && e.artifact) {
            setToast({ title: e.title || baseName(e.artifact), path: e.artifact });
          } else if (!openRef.current) {
            setPeek({
              kind: "answer",
              text: [e.title, e.detail].filter(Boolean).join("\n\n") || "Update available",
              at: Date.now(),
            });
          }
          break;
        case "model":
          setUsage({
            provider: e.provider,
            inputTokens: e.input_tokens || 0,
            outputTokens: e.output_tokens || 0,
          });
          break;
        case "done":
          setPhase(null);
          setPhaseDone(true);
          if (e.status === "failed" || e.status === "error") {
            setLastErrorAt(Date.now());
          } else if (e.status === "cancelled" || e.status === "paused") {
            setLastDoneAt(null);
          } else {
            setLastDoneAt(Date.now());
          }
          break;
        case "error":
          setPhase(null);
          setLastErrorAt(Date.now());
          setLastErrorText(e.message || e.error || "Something went wrong.");
          setMessages((prev) => [
            ...prev.filter((m) => !m.streaming).slice(-24),
            {
              id: `err-${Date.now()}`,
              role: "VoxClick",
              text: e.message || e.error || "Something went wrong.",
            },
          ]);
          break;
        case "tool":
          setTools((prev) => {
            const idx = prev.findIndex((t) => t.id === e.id);
            const item: ToolEntry = {
              id: e.id,
              name: e.name,
              summary: e.summary,
              status: e.status,
              startedAt: idx >= 0 ? prev[idx].startedAt : Date.now(),
            };
            if (idx >= 0) {
              const copy = [...prev];
              copy[idx] = item;
              return copy;
            }
            return [...prev.slice(-7), item];
          });
          if (e.status === "running") setLastDoneAt(null);
          break;
        case "decision":
          setDecisions([{ id: e.id, title: e.title, detail: e.detail, primary: e.primary, secondary: e.secondary }]);
          break;
        case "briefing":
          setBriefingText(e.text);
          break;
        case "continuity":
          setContinuityText(e.text);
          break;
        default: {
          const raw = ev as Record<string, unknown>;
          if ("playing" in raw && "title" in raw) {
            setMusic({ playing: Boolean(raw.playing), title: String(raw.title || ""), artist: String(raw.artist || "") });
          }
          if ("open" in raw && typeof raw.open === "boolean") {
            setOpen(raw.open);
          }
          break;
        }
      }
    };

    postToHost("notch_ready");
    return () => {
      delete window.__voxclickDispatch;
    };
  }, []);

  const hasApprovals = approvals.length > 0 || decisions.length > 0;
  const streamingNow = messages.some((m) => m.streaming);
  const toolRunning = tools.some((t) => t.status === "running");
  const machine: NotchState = hasApprovals
    ? "needs_approval"
    : listeningActive
      ? "listening"
      : streamingNow
        ? "streaming"
        : lastErrorAt !== null && nowTick - lastErrorAt < 5000
          ? "error"
          : toolRunning
            ? "tool"
            : phase && !phaseDone
              ? "thinking"
              : lastDoneAt !== null && nowTick - lastDoneAt < 2200
                ? "done"
                : "idle";

  const pillJob =
    liveJob && (ACTIVE_JOB_STATUSES.has(liveJob.status) || WAITING_JOB_STATUSES.has(liveJob.status))
      ? liveJob
      : null;
  const hasPeek = !open && Boolean(peek || toast);
  const activeCount = (liveJob && (ACTIVE_JOB_STATUSES.has(liveJob.status) || WAITING_JOB_STATUSES.has(liveJob.status)) ? 1 : 0);

  useEffect(() => {
    postToHost("notch_resize", {
      open,
      expanded,
      hasDecision: hasApprovals,
      hasPeek,
      sideOpen,
      activeTab,
    });
  }, [open, expanded, hasApprovals, hasPeek, sideOpen, activeTab]);

  useEffect(() => {
    if (open) setPeek(null);
  }, [open]);

  useEffect(() => {
    if (!open || activeTab !== 0) return;
    postToHost("fetch_briefing");
    postToHost("fetch_continuity");
  }, [open, activeTab]);

  useEffect(() => {
    if (!toast) return;
    const timer = window.setTimeout(() => setToast(null), 3400);
    return () => window.clearTimeout(timer);
  }, [toast]);

  useEffect(() => {
    chatEndRef.current?.scrollIntoView({ behavior: "smooth" });
  }, [messages, tools, liveArtifacts]);

  useEffect(() => {
    if (machine !== "done" || !open || expanded || hasApprovals) return;
    if (hostState.autoCollapse === false) return;
    const timer = window.setTimeout(() => {
      setOpen(false);
      setExpanded(false);
    }, 1800);
    return () => window.clearTimeout(timer);
  }, [machine, open, expanded, hasApprovals, hostState.autoCollapse]);

  const respondApproval = (id: string, decision: "allow" | "deny" | "always") => {
    postToHost("approval_respond", { id, decision });
    setApprovals((prev) => prev.filter((a) => a.id !== id));
    setApprovalDeadlines((prev) => {
      if (!(id in prev)) return prev;
      const copy = { ...prev };
      delete copy[id];
      return copy;
    });
  };

  const islandSize: IslandSize = open
    ? expanded
      ? "workspace"
      : "large"
    : hasApprovals
      ? "tall"
      : hasPeek
        ? "long"
        : pillJob
          ? "compactLong"
          : machine === "listening" || machine === "thinking" || machine === "tool" || machine === "streaming" || machine === "done"
            ? "medium"
            : music.playing && music.title
              ? "medium"
              : "default";

  const submitNotchPrompt = (text: string) => {
    const clean = text.trim();
    if (!clean) return;
    const explicitJob = clean.startsWith("/job ") || clean.toLowerCase().startsWith("job:");
    setMessages((prev) => [...prev.slice(-24), { id: `u-${Date.now()}`, role: "You", text: clean }]);
    setPhase(explicitJob ? "Running autonomous job…" : "Thinking…");
    setPhaseDone(false);
    setLastErrorAt(null);
    setLastDoneAt(null);
    setLiveArtifacts([]);
    setPlanSteps([]);
    setRouteInfo(null);
    setTools([]);
    setAttached([]);
    streamBufferRef.current = "";
    if (explicitJob) {
      setLiveJob({ id: "", title: clean.replace(/^\/job\s+|^job:\s*/i, ""), status: "active", step: 0, totalSteps: 0, startedAt: Date.now() });
    } else {
      setLiveJob(null);
    }
    setActiveTab(1);
    postToHost("submit_prompt", { text: clean, mode: explicitJob ? "Job" : hostState.coreMode });
  };

  const startChatResize = (e: ReactPointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    const startX = e.clientX;
    const startWidth = expandedWidth;
    const onMove = (moveEvent: PointerEvent) => {
      const rightEdge = window.innerWidth / 2 + startWidth / 2;
      const width = Math.max(MIN_CHAT_WIDTH, Math.min(MAX_CHAT_WIDTH, Math.floor(rightEdge - moveEvent.clientX)));
      setExpandedWidth(width);
    };
    const onUp = () => {
      window.removeEventListener("pointermove", onMove);
      window.removeEventListener("pointerup", onUp);
      setExpandedWidth((finalWidth) => {
        try {
          window.localStorage.setItem(RESIZE_STORAGE_KEY, String(finalWidth));
        } catch {
          // Ignore persistence failures.
        }
        return finalWidth;
      });
    };
    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onUp);
  };

  const handleFiles = async (files: FileList | File[]) => {
    const list = Array.from(files).slice(0, 6);
    for (const file of list) {
      if (!file || file.size <= 0 || file.size > 12 * 1024 * 1024) continue;
      try {
        const dataBase64 = await readFileBase64(file);
        postToHost("attach_upload", { name: file.name, dataBase64 });
        setAttached((prev) =>
          prev.some((a) => a.name === file.name) ? prev : [...prev, { id: `${Date.now()}-${Math.random()}`, name: file.name }],
        );
      } catch {
        // Skip unreadable files.
      }
    }
  };

  const onFileInput = (e: ChangeEvent<HTMLInputElement>) => {
    if (e.target.files && e.target.files.length > 0) {
      void handleFiles(e.target.files);
    }
    e.target.value = "";
  };

  const onDrop = (e: DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    setDragOver(false);
    if (e.dataTransfer?.files && e.dataTransfer.files.length > 0) {
      void handleFiles(e.dataTransfer.files);
    }
  };

  const removeAttachment = (item: AttachedFile) => {
    postToHost("attach_remove", { name: item.name });
    setAttached((prev) => prev.filter((a) => a.id !== item.id));
  };

  const openOutput = (job: StudioJobItem | LiveJob) => {
    const path = ("reportPath" in job ? job.reportPath : "") || ("folderPath" in job ? job.folderPath : "") || ("workspace" in job ? job.workspace : "") || "";
    if (path) postToHost("open_artifact", { path });
  };

  const jobsView: StudioJobItem[] = (() => {
    const merged = hostState.jobs.map((j) => {
      if (liveJob && liveJob.id && (j.id === liveJob.id || j.folderPath?.endsWith(`-${liveJob.id}`))) {
        return {
          ...j,
          title: liveJob.title || j.title,
          status: liveJob.status,
          step: liveJob.step || j.step,
          totalSteps: liveJob.totalSteps || j.totalSteps,
          reportPath: liveJob.reportPath || j.reportPath,
          folderPath: liveJob.workspace || j.folderPath,
          waiting: WAITING_JOB_STATUSES.has(liveJob.status) || j.waiting,
          waitingStep: liveJob.waitingStep || j.waitingStep,
        };
      }
      return j;
    });
    if (liveJob && (!liveJob.id || !merged.some((j) => j.id === liveJob.id))) {
      merged.unshift({
        id: liveJob.id || "live",
        title: liveJob.title,
        status: liveJob.status,
        updatedAt: "just now",
        step: liveJob.step,
        totalSteps: liveJob.totalSteps,
        reportPath: liveJob.reportPath,
        folderPath: liveJob.workspace,
      });
    }
    return merged;
  })();

  const counts = {
    active: jobsView.filter((j) => ACTIVE_JOB_STATUSES.has(j.status)).length,
    waiting: jobsView.filter((j) => WAITING_JOB_STATUSES.has(j.status) || j.waiting).length,
    done: jobsView.filter((j) => DONE_JOB_STATUSES.has(j.status)).length,
    failed: jobsView.filter((j) => FAILED_JOB_STATUSES.has(j.status)).length,
  };
  const filteredJobs = jobsView.filter((job) => {
    if (jobFilter === "all") return true;
    if (jobFilter === "active") return ACTIVE_JOB_STATUSES.has(job.status);
    if (jobFilter === "waiting") return WAITING_JOB_STATUSES.has(job.status) || Boolean(job.waiting);
    if (jobFilter === "done") return DONE_JOB_STATUSES.has(job.status);
    return FAILED_JOB_STATUSES.has(job.status);
  });

  const attachedChips =
    attached.length > 0 ? (
      <div className="flex flex-wrap gap-1.5">
        {attached.map((file) => (
          <span
            key={file.id}
            className="inline-flex max-w-[180px] items-center gap-1 rounded-full border border-white/10 bg-zinc-800/80 px-2 py-0.5 text-[10px] text-zinc-200"
          >
            <RiFileLine size={11} className="shrink-0 text-blue-400" />
            <span className="truncate">{file.name}</span>
            <button
              type="button"
              onClick={() => removeAttachment(file)}
              className="ml-0.5 rounded-full p-0.5 text-zinc-400 hover:bg-white/10 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
              title={`Remove ${file.name}`}
              aria-label={`Remove ${file.name}`}
            >
              <RiCloseLine size={10} />
            </button>
          </span>
        ))}
      </div>
    ) : null;

  const approvalsBlock =
    approvals.length > 0 ? (
      <div className="space-y-1.5">
        {approvals.map((req) => (
          <ApprovalCard
            key={req.id}
            request={req}
            compact={!open}
            deadline={approvalDeadlines[req.id]}
            onRespond={respondApproval}
          />
        ))}
      </div>
    ) : null;

  const tabs: DirectionTab[] = [
    {
      id: 0,
      label: "Home",
      content: (
        <div className="space-y-2.5 text-left">
          <div className="rounded-xl border border-white/10 bg-zinc-900/80 px-3 py-2 space-y-2">
            <div className="flex items-center justify-between gap-2">
              <div className="min-w-0">
                <div className="text-[11px] font-semibold text-zinc-100">
                  {hostState.blackout ? "Private Blackout Active" : "VoxClick Ready"}
                </div>
                <div className="truncate text-[10px] text-zinc-400">{MODE_DESCRIPTIONS[execMode]}</div>
              </div>
              <div className="flex shrink-0 items-center gap-1.5">
                <button
                  type="button"
                  onClick={() => postToHost("ask_screen")}
                  className="inline-flex items-center gap-1 rounded-full border border-white/10 bg-zinc-800 px-2.5 py-1 text-[11px] text-zinc-200 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                  title="Snip screen region"
                  aria-label="Snip screen region"
                >
                  <RiApps2Line size={12} />
                  <span>Snip</span>
                </button>
                <button
                  type="button"
                  onClick={() => setExpanded((v) => !v)}
                  className="inline-flex items-center gap-1 rounded-full bg-blue-600 px-2.5 py-1 text-[11px] font-medium text-white hover:bg-blue-500 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-300"
                  title={expanded ? "Compact Notch" : "Expand Notch"}
                  aria-label={expanded ? "Compact Notch" : "Expand Notch"}
                >
                  <span>{expanded ? "Compact" : "Expand"}</span>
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
              value={execMode}
              onChange={(v) => {
                setExecMode(v as "Dry run" | "Background" | "Drive" | "Guide");
                postToHost("set_exec_mode", { mode: v });
              }}
            />
          </div>

          <div className={`space-y-2 overflow-y-auto pr-0.5 ${expanded ? "max-h-[210px]" : "max-h-[132px]"}`}>
            <div className="rounded-xl border border-white/10 bg-zinc-900/85 p-3">
              <div className="mb-1 flex items-center justify-between">
                <span className="text-[11px] font-semibold text-zinc-200">Morning Deck</span>
                <button
                  type="button"
                  onClick={() => postToHost("fetch_briefing")}
                  className="rounded px-1 text-[11px] text-blue-400 hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                  title="Refresh briefing"
                  aria-label="Refresh morning briefing"
                >
                  Refresh
                </button>
              </div>
              <Markdown text={briefingText} className="text-[11px] leading-relaxed text-zinc-300" />
              <div className="mt-2 border-t border-white/10 pt-2">
                <div className="mb-1 flex items-center justify-between">
                  <span className="text-[10px] font-semibold uppercase tracking-wide text-zinc-400">Continuity</span>
                  <button
                    type="button"
                    onClick={() => postToHost("fetch_continuity")}
                    className="rounded px-1 text-[10px] text-blue-400 hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                    title="Refresh continuity"
                    aria-label="Refresh continuity"
                  >
                    Refresh
                  </button>
                </div>
                <Markdown text={continuityText} className="text-[11px] leading-relaxed text-zinc-300" />
              </div>
            </div>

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
              onAccept={(opt) => submitNotchPrompt(opt.label)}
            />

            <div
              onDragOver={(e) => {
                e.preventDefault();
                setDragOver(true);
              }}
              onDragLeave={() => setDragOver(false)}
              onDrop={onDrop}
              className={`rounded-xl border border-dashed px-3 py-2 transition-colors ${
                dragOver ? "border-blue-400/70 bg-blue-500/10" : "border-white/15 bg-zinc-900/60"
              }`}
            >
              <div className="flex items-center justify-between gap-2">
                <div className="flex min-w-0 items-center gap-2">
                  <RiUploadCloud2Line size={14} className="shrink-0 text-blue-400" />
                  <div className="min-w-0">
                    <div className="text-[11px] font-medium text-zinc-200">Drop shelf</div>
                    <div className="truncate text-[10px] text-zinc-500">Drop files here or attach for the next job</div>
                  </div>
                </div>
                <button
                  type="button"
                  onClick={() => fileInputRef.current?.click()}
                  className="inline-flex shrink-0 items-center gap-1 rounded-full border border-white/10 bg-zinc-800 px-2.5 py-1 text-[11px] text-zinc-200 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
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
            panelOpen={sideOpen}
            handlePanelOpen={() => setSideOpen((v) => !v)}
            renderButton={(toggle) => (
              <button
                type="button"
                onClick={toggle}
                className="flex w-full items-center justify-between rounded-lg px-1 py-0.5 text-xs text-zinc-300 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                title="Media controls"
                aria-label="Toggle media and quick controls"
              >
                <span className="inline-flex min-w-0 items-center gap-2">
                  <RiMusic2Line size={14} className="shrink-0 text-blue-400" />
                  <span className="max-w-[280px] truncate">
                    {music.title ? `${music.title}${music.artist ? ` · ${music.artist}` : ""}` : "Mini music & quick controls"}
                  </span>
                </span>
                <span className="text-[11px] text-zinc-400">{sideOpen ? "Hide" : "Open"}</span>
              </button>
            )}
          >
            <div className="flex items-center justify-between gap-2 pt-1">
              <div className="flex items-center gap-1.5">
                <button
                  type="button"
                  onClick={() => postToHost("media_play_pause")}
                  className="flex h-7 w-7 items-center justify-center rounded-full border border-white/10 bg-zinc-800 text-zinc-200 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                  title={music.playing ? "Pause" : "Play"}
                  aria-label={music.playing ? "Pause media" : "Play media"}
                >
                  {music.playing ? <RiPauseLine size={14} /> : <RiPlayLine size={14} />}
                </button>
                <button
                  type="button"
                  onClick={() => postToHost("media_next")}
                  className="flex h-7 w-7 items-center justify-center rounded-full border border-white/10 bg-zinc-800 text-zinc-200 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                  title="Next track"
                  aria-label="Next track"
                >
                  <RiSkipForwardLine size={14} />
                </button>
              </div>
              <button
                type="button"
                onClick={() => postToHost("ask_screen")}
                className="rounded-full border border-white/10 bg-zinc-800 px-2.5 py-1 text-[11px] text-zinc-200 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                title="Ask about the screen"
                aria-label="Ask about the screen"
              >
                Ask Screen
              </button>
            </div>
          </SidePanel>

          <input ref={fileInputRef} type="file" multiple className="hidden" onChange={onFileInput} aria-hidden="true" tabIndex={-1} />
          <GooeyInput
            placeholder="Ask VoxClick or describe a deliverable…"
            onVoice={() => postToHost("toggle_voice")}
            onSubmit={submitNotchPrompt}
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
              phases={[phase || (machine === "error" ? "Error" : machine === "done" ? "Done" : "Ready")]}
              done={!phase || phaseDone}
              doneLabel={machine === "error" ? "Error" : "Ready"}
              size="sm"
              variant="plain"
            />
            <div className="flex min-w-0 items-center gap-1.5">
              <UsageMeter
                provider={usage.provider}
                inputTokens={usage.inputTokens}
                outputTokens={usage.outputTokens}
                compact
              />
              <span className="truncate text-[10px] text-zinc-500">
                {routeInfo ? `${routeInfo.intent} → ${routeInfo.execution}` : `Mode: ${hostState.coreMode}`}
              </span>
            </div>
          </div>

          {approvalsBlock}

          <div className={`space-y-2 overflow-y-auto pr-1 ${expanded ? "max-h-[280px]" : "max-h-[145px]"}`}>
            {messages.map((m) => (
              <div
                key={m.id}
                className={`rounded-xl border px-3 py-2 text-xs leading-relaxed ${
                  m.role === "You"
                    ? "ml-10 border-blue-500/30 bg-blue-500/15 text-zinc-100"
                    : "mr-6 border-white/10 bg-zinc-900/90 text-zinc-200"
                }`}
              >
                <div className="mb-0.5 text-[10px] font-semibold text-zinc-400">
                  {m.role}
                  {m.streaming && <span className="ml-1.5 text-blue-400">streaming</span>}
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
            {liveArtifacts.length > 0 && (
              <div className="flex flex-wrap items-center gap-1.5 rounded-xl border border-white/10 bg-zinc-900/70 px-2.5 py-2">
                <span className="text-[10px] font-medium text-zinc-400">Created</span>
                {liveArtifacts.map((art) => (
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
            {tools.slice(-3).map((t) => (
              <ToolCallCard
                key={t.id}
                name={t.name}
                summary={t.summary}
                status={t.status}
                startedAt={t.startedAt}
              />
            ))}
            <div ref={chatEndRef} />
          </div>

          {attachedChips && <div className="px-0.5">{attachedChips}</div>}
          <GooeyInput
            placeholder="Message Nixi or /job…"
            onVoice={() => postToHost("toggle_voice")}
            onSubmit={submitNotchPrompt}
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
            <span className="inline-flex items-center gap-1.5 text-[11px] font-medium text-zinc-400">
              <RiInboxLine size={13} className="text-blue-400" />
              <span>Agent Inbox ({jobsView.length})</span>
            </span>
            <button
              type="button"
              onClick={() => postToHost("refresh_jobs")}
              className="inline-flex items-center gap-1 rounded px-1 text-[11px] text-zinc-400 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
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
                { id: "all", label: `All ${jobsView.length}` },
                { id: "active", label: `Active ${counts.active}` },
                { id: "waiting", label: `Needs you ${counts.waiting}` },
                { id: "done", label: `Done ${counts.done}` },
                { id: "failed", label: `Stopped ${counts.failed}` },
              ] as const
            ).map((chip) => (
              <button
                key={chip.id}
                type="button"
                onClick={() => setJobFilter(chip.id)}
                aria-pressed={jobFilter === chip.id}
                className={`rounded-full border px-2 py-0.5 text-[10px] transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60 ${
                  jobFilter === chip.id
                    ? "border-blue-400/60 bg-blue-500/20 text-blue-200"
                    : "border-white/10 bg-zinc-900/70 text-zinc-400 hover:text-zinc-200"
                }`}
              >
                {chip.label}
              </button>
            ))}
          </div>

          {expanded && (
            <div className="grid grid-cols-2 gap-2.5">
              {planSteps.length > 0 ? (
                <div className="col-span-2">
                  <AgentPlan
                    title="Agent Plan"
                    steps={planSteps}
                    compact
                    startedAt={liveJob?.startedAt}
                  />
                </div>
              ) : (
                <ProgressTracker
                  title="Live Pipeline"
                  steps={
                    tools.length > 0
                      ? tools.slice(-4).map((t) => ({ id: t.id, label: t.summary || t.name, done: t.status === "success" }))
                      : [{ id: "idle", label: "Ready for autonomous job", done: true }]
                  }
                />
              )}
              <div className={planSteps.length > 0 ? "col-span-2" : ""}>
                <ChangeSummary
                  title="Inbox Status"
                  period="Live"
                  changes={[
                    { label: "Active jobs", change: `${counts.active} running`, tone: counts.active > 0 ? "good" : "neutral" },
                    { label: "Needs you", change: `${counts.waiting} waiting`, tone: counts.waiting > 0 ? "neutral" : "good" },
                    { label: "Completed", change: `${counts.done} saved`, tone: "good" },
                  ]}
                />
              </div>
            </div>
          )}

          {filteredJobs.length === 0 ? (
            <div className="rounded-xl border border-white/10 bg-zinc-900/75 p-3 text-xs text-zinc-400">
              No jobs in this view. Type a deliverable in Chat or press <span className="font-mono text-zinc-200">/job …</span>.
            </div>
          ) : (
            <div className={`space-y-1.5 overflow-y-auto pr-0.5 ${expanded ? "max-h-[210px]" : "max-h-[170px]"}`}>
              {filteredJobs.slice(0, expanded ? 10 : 5).map((job) => {
                const isActive = ACTIVE_JOB_STATUSES.has(job.status);
                const isWaiting = WAITING_JOB_STATUSES.has(job.status) || Boolean(job.waiting);
                const liveMatch = liveJob && (liveJob.id === job.id || !liveJob.id);
                const elapsed = liveMatch && isActive ? formatElapsed(nowTick - liveJob.startedAt) : "";
                const total = job.totalSteps || (liveMatch ? liveJob.totalSteps : 0);
                const step = job.step || 0;
                const stepText = total > 0 ? `${step}/${total} steps` : step > 0 ? `${step} steps` : "";
                return (
                  <div key={job.id} className="rounded-xl border border-white/10 bg-zinc-900/85 px-3 py-2">
                    <div className="flex items-start justify-between gap-2">
                      <div className="min-w-0 flex-1">
                        <div className="truncate text-xs font-medium text-zinc-100">{job.title}</div>
                        <div className="mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-0.5 text-[10px] text-zinc-400">
                          <span
                            className={
                              isWaiting
                                ? "text-amber-300"
                                : isActive
                                  ? "text-blue-300"
                                  : DONE_JOB_STATUSES.has(job.status)
                                    ? "text-emerald-300"
                                    : "text-rose-300"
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
                        {isWaiting && (liveMatch ? liveJob.waitingStep : job.waitingStep) && (
                          <div className="mt-1 truncate text-[10px] text-amber-200/90">
                            Waiting on: {liveMatch ? liveJob.waitingStep : job.waitingStep}
                          </div>
                        )}
                      </div>
                      <div className="flex shrink-0 items-center gap-1">
                        {isActive && (
                          <>
                            <button
                              type="button"
                              onClick={() => postToHost("job_pause", { id: job.id })}
                              className="flex h-6 w-6 items-center justify-center rounded-full border border-white/10 bg-zinc-800 text-zinc-200 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                              title="Pause job"
                              aria-label={`Pause ${job.title}`}
                            >
                              <RiPauseLine size={12} />
                            </button>
                            <button
                              type="button"
                              onClick={() => postToHost("job_stop", { id: job.id })}
                              className="flex h-6 w-6 items-center justify-center rounded-full border border-white/10 bg-zinc-800 text-zinc-200 hover:text-rose-300 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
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
                            className="rounded-full border border-amber-400/40 bg-amber-500/15 px-2.5 py-1 text-[10px] font-medium text-amber-200 hover:bg-amber-500/25 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-amber-400/60"
                            title="Resume job"
                            aria-label={`Resume ${job.title}`}
                          >
                            Resume
                          </button>
                        )}
                        {(job.reportPath || job.folderPath) && (
                          <button
                            type="button"
                            onClick={() => openOutput(job)}
                            className="rounded-full border border-white/10 bg-zinc-800 px-2.5 py-1 text-[10px] text-zinc-200 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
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
          <div className="flex items-center justify-between rounded-xl border border-white/10 bg-zinc-900/85 px-3 py-2">
            <div>
              <div className="text-xs font-medium text-zinc-100">Blackout Privacy</div>
              <div className="text-[10px] text-zinc-400">Local STT/LLM only</div>
            </div>
            <Switch
              checked={hostState.blackout}
              onChange={(e) => {
                const v = e.target.checked;
                setHostState((s) => ({ ...s, blackout: v }));
                postToHost("update_setting", { key: "blackout", value: v });
              }}
            />
          </div>

          <div className="flex items-center justify-between rounded-xl border border-white/10 bg-zinc-900/85 px-3 py-2">
            <div>
              <div className="text-xs font-medium text-zinc-100">Voice Replies</div>
              <div className="text-[10px] text-zinc-400">Speak confirmations</div>
            </div>
            <Switch
              checked={hostState.voiceOn}
              onChange={(e) => {
                const v = e.target.checked;
                setHostState((s) => ({ ...s, voiceOn: v }));
                postToHost("update_setting", { key: "voiceOn", value: v });
              }}
            />
          </div>

          <div className="flex items-center justify-between rounded-xl border border-white/10 bg-zinc-900/85 px-3 py-2">
            <div>
              <div className="text-xs font-medium text-zinc-100">Cues &amp; Haptics</div>
              <div className="text-[10px] text-zinc-400">Sound feedback for listen, done, error</div>
            </div>
            <Switch
              checked={hostState.cuesOn !== false}
              onChange={(e) => {
                const v = e.target.checked;
                cuesOnRef.current = v;
                setHostState((s) => ({ ...s, cuesOn: v }));
                postToHost("update_setting", { key: "cuesOn", value: v });
              }}
            />
          </div>

          <div className="flex items-center justify-between rounded-xl border border-white/10 bg-zinc-900/85 px-3 py-2">
            <div>
              <div className="text-xs font-medium text-zinc-100">Auto-collapse</div>
              <div className="text-[10px] text-zinc-400">Tuck the Notch away when a task finishes</div>
            </div>
            <Switch
              checked={hostState.autoCollapse !== false}
              onChange={(e) => {
                const v = e.target.checked;
                setHostState((s) => ({ ...s, autoCollapse: v }));
                postToHost("update_setting", { key: "autoCollapse", value: v });
              }}
            />
          </div>

          <div className="flex items-center justify-between rounded-xl border border-white/10 bg-zinc-900/85 px-3 py-2">
            <span className="text-xs font-medium text-zinc-200">Style</span>
            <SegmentedControl
              options={[
                { value: "nixi", label: "Nixi" },
                { value: "operator", label: "Operator" },
                { value: "calm", label: "Calm" },
                { value: "witty", label: "Witty" },
              ]}
              value={hostState.voiceStyle || "nixi"}
              onChange={(v) => {
                setHostState((s) => ({ ...s, voiceStyle: v }));
                postToHost("update_setting", { key: "voiceStyle", value: v });
              }}
            />
          </div>

          <div className="grid grid-cols-2 gap-2">
            <button
              type="button"
              onClick={() => postToHost("open_studio")}
              className="flex items-center justify-center gap-1.5 rounded-xl border border-blue-500/40 bg-blue-600/20 py-1.5 text-xs font-medium text-blue-200 hover:bg-blue-600/30 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-400/60"
              title="Open Studio workspace"
              aria-label="Open Studio workspace"
            >
              <RiSparkling2Line size={13} />
              <span>Open Studio</span>
            </button>
            <button
              type="button"
              onClick={() => postToHost("open_native_settings")}
              className="flex items-center justify-center gap-1.5 rounded-xl border border-white/10 bg-zinc-900 py-1.5 text-xs font-medium text-zinc-200 hover:bg-zinc-800 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
              title="Open all settings"
              aria-label="Open all settings"
            >
              <RiSettings3Line size={13} className="text-blue-400" />
              <span>All settings</span>
            </button>
          </div>
        </div>
      ),
    },
  ];

  return (
    <div className="flex w-full select-none justify-center bg-transparent pt-1.5">
      <DynamicIsland size={islandSize} width={open && expanded ? expandedWidth : undefined}>
        {/* Header / compact strip */}
        <div
          role="button"
          tabIndex={0}
          aria-label={open ? "VoxClick notch header" : "Open VoxClick notch"}
          onClick={() => {
            if (!open) {
              setOpen(true);
              playCue("whoosh");
            }
          }}
          onKeyDown={(e) => {
            if (!open && (e.key === "Enter" || e.key === " ")) {
              e.preventDefault();
              setOpen(true);
              playCue("whoosh");
            }
          }}
          className="flex cursor-pointer items-center justify-between gap-2 px-3.5 py-2 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-blue-500/60"
        >
          <div className="flex min-w-0 items-center gap-2">
            <span
              className={`flex h-5 w-5 shrink-0 items-center justify-center rounded-full ${
                machine === "error"
                  ? "bg-rose-500/20 text-rose-400"
                  : machine === "needs_approval"
                    ? "bg-amber-500/20 text-amber-300"
                    : machine === "done"
                      ? "bg-emerald-500/20 text-emerald-400"
                      : "bg-blue-500/20 text-blue-400"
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
                <span className="text-xs font-medium text-zinc-100">Listening…</span>
                <span className="flex h-3.5 items-end gap-0.5" aria-hidden="true">
                  {[0.35, 0.6, 1, 0.75, 0.45].map((weight, idx) => (
                    <span
                      key={idx}
                      className="w-[2px] animate-pulse rounded-full bg-blue-400 transition-[height] duration-150 ease-out"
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
              <span className="text-xs font-medium text-amber-200">Approval needed</span>
            ) : machine === "error" ? (
              <span className="max-w-[230px] truncate text-xs font-medium text-rose-300">
                {lastErrorText || "Something went wrong"}
              </span>
            ) : machine === "done" ? (
              <span className="text-xs font-medium text-emerald-300">Done</span>
            ) : pillJob ? (
              <span className="truncate font-mono text-[11px] font-medium text-zinc-100">
                {shortTitle(pillJob.title)} · {jobStepLabel(pillJob)}
                {ACTIVE_JOB_STATUSES.has(pillJob.status) ? ` · ${formatElapsed(nowTick - pillJob.startedAt)}` : ""}
              </span>
            ) : music.playing && music.title ? (
              <span className="truncate text-xs font-medium text-zinc-200">{music.title}</span>
            ) : (
              <span className="text-xs font-semibold tracking-tight text-zinc-100">VoxClick</span>
            )}
          </div>

          <div className="flex shrink-0 items-center gap-1.5">
            {hostState.blackout && (
              <span className="rounded-full border border-emerald-500/30 bg-emerald-500/20 px-2 py-0.5 text-[9px] font-semibold text-emerald-400">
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
                      className="flex h-5 w-5 items-center justify-center rounded-full text-zinc-400 hover:bg-white/10 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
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
                      className="flex h-5 w-5 items-center justify-center rounded-full text-zinc-400 hover:bg-white/10 hover:text-rose-300 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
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
                    className="flex h-5 items-center rounded-full border border-amber-400/40 bg-amber-500/15 px-1.5 text-[10px] text-amber-200 hover:bg-amber-500/25 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-amber-400/60"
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
                  setExpanded((v) => !v);
                }}
                className="flex h-5 w-5 items-center justify-center rounded-full text-zinc-400 hover:bg-white/10 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                title={expanded ? "Shrink Notch" : "Expand Notch"}
                aria-label={expanded ? "Shrink Notch" : "Expand Notch"}
              >
                {expanded ? <RiContractLeftRightLine size={13} /> : <RiExpandLeftRightLine size={13} />}
              </button>
            )}
            {open && (
              <button
                type="button"
                onClick={(e) => {
                  e.stopPropagation();
                  setOpen(false);
                  setExpanded(false);
                  playCue("tuck");
                }}
                className="flex h-5 w-5 items-center justify-center rounded-full text-zinc-400 hover:bg-white/10 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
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
                  setPeek(null);
                  setToast(null);
                  setOpen(true);
                }}
                className="flex h-5 w-5 items-center justify-center rounded-full text-zinc-400 hover:bg-white/10 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                title="Open"
                aria-label="Open Notch"
              >
                <RiArrowRightLine size={13} />
              </button>
            )}
          </div>
        </div>

        {/* Closed peek surface: approvals, waiting, short answers */}
        {!open && hasApprovals && (
          <div className="space-y-2 px-3 pb-3">
            {approvalsBlock}
            {decisions.length > 0 && (
              <DecisionInbox
                decisions={decisions}
                onDecide={(d, answer) => {
                  postToHost("decision_reply", { id: d.id, answer });
                  setTimeout(() => setDecisions([]), 1200);
                }}
              />
            )}
          </div>
        )}

        {!open && !hasApprovals && peek && (
          <div className="space-y-2 px-3 pb-3">
            <div className="rounded-xl border border-white/10 bg-zinc-900/90 p-3 text-left">
              {peek.kind === "waiting" ? (
                <>
                  <div className="mb-1 flex items-center gap-1.5 text-[11px] font-semibold text-amber-200">
                    <RiTimeLine size={12} />
                    <span>Needs you</span>
                  </div>
                  <div className="max-h-[64px] overflow-y-auto text-[11px] leading-relaxed text-zinc-300">
                    {peek.waitingStep}
                  </div>
                  <div className="mt-2 flex items-center justify-end gap-1.5">
                    <button
                      type="button"
                      onClick={() => setPeek(null)}
                      className="rounded-full border border-white/10 bg-zinc-800 px-2.5 py-1 text-[11px] text-zinc-300 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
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
                          setPeek(null);
                        }}
                        className="rounded-full border border-amber-400/40 bg-amber-500/20 px-2.5 py-1 text-[11px] font-medium text-amber-100 hover:bg-amber-500/30 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-amber-400/60"
                        title="Resume job"
                        aria-label="Resume waiting job"
                      >
                        Resume
                      </button>
                    )}
                    <button
                      type="button"
                      onClick={() => {
                        setPeek(null);
                        setActiveTab(2);
                        setOpen(true);
                      }}
                      className="rounded-full bg-blue-600 px-2.5 py-1 text-[11px] font-medium text-white hover:bg-blue-500 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-300"
                      title="Open jobs"
                      aria-label="Open jobs"
                    >
                      Jobs
                    </button>
                  </div>
                </>
              ) : (
                <>
                  <div className="mb-1 text-[11px] font-semibold text-zinc-200">VoxClick</div>
                  <div className="max-h-[72px] overflow-y-auto text-[11px] leading-relaxed text-zinc-300">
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
                  <div className="mt-2 flex items-center justify-end gap-1.5">
                    <button
                      type="button"
                      onClick={() => setPeek(null)}
                      className="rounded-full border border-white/10 bg-zinc-800 px-2.5 py-1 text-[11px] text-zinc-300 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                      title="Dismiss"
                      aria-label="Dismiss reply peek"
                    >
                      Dismiss
                    </button>
                    <button
                      type="button"
                      onClick={() => {
                        setPeek(null);
                        setActiveTab(1);
                        setOpen(true);
                      }}
                      className="rounded-full bg-blue-600 px-2.5 py-1 text-[11px] font-medium text-white hover:bg-blue-500 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-300"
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

        {/* Artifact saved toast */}
        {toast && (
          <div className="px-3 pb-2">
            <div className="flex items-center justify-between gap-2 rounded-xl border border-emerald-500/30 bg-emerald-500/10 px-2.5 py-1.5">
              <span className="inline-flex min-w-0 items-center gap-1.5 text-[11px] text-emerald-100">
                <RiCheckLine size={12} className="shrink-0 text-emerald-400" />
                <span className="truncate">Saved · {toast.title}</span>
              </span>
              <div className="flex shrink-0 items-center gap-1">
                <button
                  type="button"
                  onClick={() => postToHost("open_artifact", { path: toast.path })}
                  className="rounded-full border border-white/10 bg-zinc-900/70 px-2 py-0.5 text-[10px] text-zinc-100 hover:bg-zinc-800 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                  title="Open artifact"
                  aria-label={`Open saved artifact ${toast.title}`}
                >
                  Open
                </button>
                <button
                  type="button"
                  onClick={() => setToast(null)}
                  className="flex h-4 w-4 items-center justify-center rounded-full text-zinc-400 hover:bg-white/10 hover:text-white focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500/60"
                  title="Dismiss"
                  aria-label="Dismiss artifact toast"
                >
                  <RiCloseLine size={11} />
                </button>
              </div>
            </div>
          </div>
        )}

        {/* Open 4-tab body */}
        {open && (
          <div className="px-3.5 pb-3 pt-0.5">
            <DirectionAwareTabs
              tabs={tabs}
              activeTab={activeTab}
              onChange={(id) => {
                setActiveTab(id);
                if (id === 0) {
                  postToHost("fetch_briefing");
                  postToHost("fetch_continuity");
                }
              }}
            />
            <div className="mt-2.5 flex items-center justify-between border-t border-white/10 pt-2 text-[10px] text-zinc-500">
              <span className="inline-flex items-center gap-1.5">
                <span className={`h-1.5 w-1.5 rounded-full ${activeCount > 0 ? "bg-blue-400" : "bg-emerald-400"}`} />
                <span>
                  {activeCount > 0 && pillJob
                    ? `Job running · ${jobStepLabel(pillJob)}`
                    : `Connected · ${execMode}`}
                </span>
              </span>
              <span>Approval: smart · Ctrl+Space voice</span>
            </div>
            {expanded && (
              <div
                onPointerDown={startChatResize}
                className="mt-2 flex cursor-ew-resize items-center justify-center gap-1 rounded-md py-0.5 text-[9px] text-zinc-500 hover:text-zinc-300"
                title="Drag to resize Chat width"
                aria-label="Drag to resize Chat width"
                role="separator"
                aria-orientation="horizontal"
              >
                <span className="h-1 w-8 rounded-full bg-white/15" />
                <span>Drag to resize</span>
              </div>
            )}
          </div>
        )}
      </DynamicIsland>
    </div>
  );
}

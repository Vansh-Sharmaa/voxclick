import {
  useEffect,
  useMemo,
  useRef,
  useState,
  type ChangeEvent,
  type DragEvent,
  type PointerEvent as ReactPointerEvent,
} from "react";
import { RiCommandLine } from "@remixicon/react";
import { MotionConfig } from "motion/react";
import { DynamicIsland, type IslandSize } from "@/components/ui/dynamic-island";
import { DirectionAwareTabs } from "@/components/ui/direction-aware-tabs";
import { CommandMenu, type CommandItem } from "@/components/ui/command-menu";
import { type Decision } from "@/components/affectui/decision-inbox-clean";
import { ApprovalCard, type ApprovalRequest } from "@/components/affectui/approval-card-clean";
import { ScreenView } from "./studio/Screens";
import { ViewerPane } from "./studio/Viewer";
import type {
  ActionFeedback,
  DataMap,
  JobDetailPayload,
  LessonState,
  PendingApproval,
  SettingKey,
  UiPrefs,
  ViewerPayload,
} from "./studio/types";
import {
  postToHost,
  type StudioHostEvent,
  type StudioHostState,
  type StudioJobItem,
} from "./bridge";
import {
  ACCENT_HEX,
  ACTIVE_JOB_STATUSES,
  DEFAULT_PREFS,
  DONE_JOB_STATUSES,
  FAILED_JOB_STATUSES,
  MAX_CHAT_WIDTH,
  MIN_CHAT_WIDTH,
  PREFS_KEY,
  RESIZE_STORAGE_KEY,
  WAITING_JOB_STATUSES,
  WORKSPACE_DATA_KEYS,
  WORKSPACE_NAV,
  baseName,
  jobStepLabel,
  readFileBase64,
  type ArtifactRef,
  type AttachedFile,
  type ChatEntry,
  type LiveJob,
  type NotchMusic,
  type NotchState,
  type Peek,
  type PlanStep,
  type Toast,
  type ToolEntry,
  type WorkspaceNavTarget,
} from "./notch/types";
import { NotchHeader } from "./notch/NotchHeader";
import { NotchPeek } from "./notch/NotchPeek";
import { buildNotchTabs } from "./notch/NotchTabs";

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
    return 960;
  });
  const [workspaceTarget, setWorkspaceTarget] = useState<WorkspaceNavTarget>("home");
  const [dataMap, setDataMap] = useState<DataMap>({});
  const [actionResult, setActionResult] = useState<ActionFeedback | null>(null);
  const [viewer, setViewer] = useState<ViewerPayload | null>(null);
  const [jobDetail, setJobDetail] = useState<(JobDetailPayload & { loading?: boolean; error?: string }) | null>(null);
  const [lesson, setLesson] = useState<LessonState | null>(null);
  const [viewerTab, setViewerTab] = useState<"document" | "job" | "lesson">("document");
  const [viewerOpen, setViewerOpen] = useState(false);
  const [commandOpen, setCommandOpen] = useState(false);
  const [uiPrefs, setUiPrefs] = useState<UiPrefs>(() => {
    try {
      const raw = window.localStorage.getItem(PREFS_KEY);
      if (raw) return { ...DEFAULT_PREFS, ...(JSON.parse(raw) as Partial<UiPrefs>) };
    } catch {
      // Ignore storage errors.
    }
    return DEFAULT_PREFS;
  });

  const chatEndRef = useRef<HTMLDivElement>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);
  const streamBufferRef = useRef("");
  const openRef = useRef(open);
  const cuesOnRef = useRef(true);
  const briefingLoadedRef = useRef(false);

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
    const root = document.documentElement;
    const effective =
      uiPrefs.theme === "system"
        ? (window.matchMedia?.("(prefers-color-scheme: light)").matches ? "light" : "dark")
        : uiPrefs.theme;
    root.setAttribute("data-theme", effective);
    root.setAttribute("data-contrast", uiPrefs.highContrast ? "high" : "normal");
    root.setAttribute("data-reduced-motion", uiPrefs.reducedMotion ? "true" : "false");
    root.setAttribute("data-density", uiPrefs.density);
    root.setAttribute("data-accent", uiPrefs.accent);
    root.style.setProperty("--accent", ACCENT_HEX[uiPrefs.accent]);
    try {
      window.localStorage.setItem(PREFS_KEY, JSON.stringify(uiPrefs));
    } catch {
      // Ignore storage errors.
    }
  }, [uiPrefs]);

  useEffect(() => {
    if (!expanded || workspaceTarget === "home" || workspaceTarget === "chat") return;
    const keys = WORKSPACE_DATA_KEYS[workspaceTarget] || [];
    for (const key of keys) {
      postToHost("fetch_data", { key });
    }
  }, [expanded, workspaceTarget]);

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
            setPeek({ kind: "waiting", waitingStep: e.title || "Waiting for you", jobId: e.id, at: Date.now() });
          }
          if (ACTIVE_JOB_STATUSES.has(e.status) || WAITING_JOB_STATUSES.has(e.status)) {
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
          const secs = typeof e.countdown === "number" && e.countdown > 0 ? e.countdown : 60;
          setApprovals((prev) => [
            ...prev.filter((a) => a.id !== id),
            { id, title: e.title, tool: e.tool, detail: e.detail, risk: e.risk },
          ]);
          setApprovalDeadlines((prev) => ({ ...prev, [id]: Date.now() + secs * 1000 }));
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
          setUsage({ provider: e.provider, inputTokens: e.input_tokens || 0, outputTokens: e.output_tokens || 0 });
          break;
        case "done":
          setPhase(null);
          setPhaseDone(true);
          if (e.status === "failed" || e.status === "error") setLastErrorAt(Date.now());
          else if (e.status === "cancelled" || e.status === "paused") setLastDoneAt(null);
          else setLastDoneAt(Date.now());
          break;
        case "error":
          setPhase(null);
          setLastErrorAt(Date.now());
          setLastErrorText(e.message || e.error || "Something went wrong.");
          setMessages((prev) => [
            ...prev.filter((m) => !m.streaming).slice(-24),
            { id: `err-${Date.now()}`, role: "VoxClick", text: e.message || e.error || "Something went wrong." },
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
        case "attachment": {
          const name = e.name || (e.path ? baseName(e.path) : "");
          if (name) {
            setAttached((prev) =>
              prev.some((a) => a.name === name) ? prev : [...prev, { id: `${Date.now()}-${Math.random()}`, name }],
            );
          }
          break;
        }
        case "data":
          setDataMap((prev) => ({
            ...prev,
            [e.key]: { ok: Boolean(e.ok), payload: e.payload, error: e.error, fetchedAt: Date.now() },
          }));
          break;
        case "action_result":
          setActionResult({ ok: Boolean(e.ok), action: e.action, message: e.message, detail: e.detail, at: Date.now() });
          break;
        case "viewer":
          setViewer(e as unknown as ViewerPayload);
          setViewerTab("document");
          setViewerOpen(true);
          setOpen(true);
          setExpanded(true);
          break;
        case "job_detail":
          setJobDetail({
            ...(e.payload && typeof e.payload === "object" ? (e.payload as JobDetailPayload) : {}),
            loading: false,
            error: e.ok ? undefined : e.error || "Could not load job.",
          });
          setViewerTab("job");
          setViewerOpen(true);
          setOpen(true);
          setExpanded(true);
          break;
        case "lesson":
          setLesson({
            url: e.url,
            title: e.title,
            mode: e.mode,
            action: e.action,
            say: e.say,
            active: e.active !== false,
          });
          setViewerTab("lesson");
          setViewerOpen(true);
          setOpen(true);
          setExpanded(true);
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
  const activeCount = liveJob && (ACTIVE_JOB_STATUSES.has(liveJob.status) || WAITING_JOB_STATUSES.has(liveJob.status)) ? 1 : 0;

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
        e.preventDefault();
        setOpen(true);
        setCommandOpen((prev) => !prev);
        return;
      }
      if (!open) return;
      if (e.key === "Escape" && !e.defaultPrevented && !commandOpen) {
        const activeTag = document.activeElement?.tagName;
        if (activeTag === "INPUT" || activeTag === "TEXTAREA") return;
        e.preventDefault();
        setOpen(false);
        setExpanded(false);
        playCue("tuck");
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [open, commandOpen]);

  useEffect(() => {
    postToHost("notch_resize", {
      open,
      expanded,
      hasDecision: hasApprovals,
      hasPeek,
      sideOpen,
      activeTab,
      ...(open && expanded ? { width: expandedWidth, height: 550 } : {}),
    });
  }, [open, expanded, hasApprovals, hasPeek, sideOpen, activeTab, expandedWidth]);

  useEffect(() => {
    if (open) setPeek(null);
  }, [open]);

  useEffect(() => {
    if (!open || activeTab !== 0 || briefingLoadedRef.current) return;
    briefingLoadedRef.current = true;
    postToHost("fetch_briefing");
    postToHost("fetch_continuity");
  }, [open, activeTab]);

  useEffect(() => {
    if (!toast) return;
    const timer = window.setTimeout(() => setToast(null), 3400);
    return () => window.clearTimeout(timer);
  }, [toast]);

  useEffect(() => {
    chatEndRef.current?.scrollIntoView({ behavior: uiPrefs.reducedMotion ? "auto" : "smooth" });
  }, [messages, tools, liveArtifacts, uiPrefs.reducedMotion]);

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
    if (expanded) setWorkspaceTarget("chat");
    postToHost("submit_prompt", { text: clean, mode: explicitJob ? "Job" : hostState.coreMode });
  };

  const startChatResize = (e: ReactPointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    const startWidth = expandedWidth;
    const startX = e.screenX;
    const target = e.currentTarget;
    const pointerId = e.pointerId;
    try {
      target.setPointerCapture(pointerId);
    } catch {
      // Pointer capture can fail if the pointer is already gone.
    }
    const onMove = (moveEvent: PointerEvent) => {
      const delta = moveEvent.screenX - startX;
      const width = Math.max(MIN_CHAT_WIDTH, Math.min(MAX_CHAT_WIDTH, Math.round(startWidth + delta * 2)));
      setExpandedWidth(width);
    };
    const onUp = (upEvent: PointerEvent) => {
      window.removeEventListener("pointermove", onMove);
      window.removeEventListener("pointerup", onUp);
      window.removeEventListener("pointercancel", onUp);
      try {
        target.releasePointerCapture(upEvent.pointerId);
      } catch {
        // Ignore capture release failures.
      }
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
    window.addEventListener("pointercancel", onUp);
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
    if (e.target.files && e.target.files.length > 0) void handleFiles(e.target.files);
    e.target.value = "";
  };

  const onDrop = (e: DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    setDragOver(false);
    if (e.dataTransfer?.files && e.dataTransfer.files.length > 0) void handleFiles(e.dataTransfer.files);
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

  const tabs = buildNotchTabs({
    hostState,
    setHostState,
    execMode,
    setExecMode,
    expanded,
    setExpanded,
    setWorkspaceTarget,
    briefingText,
    continuityText,
    dragOver,
    setDragOver,
    onDrop,
    fileInputRef,
    onFileInput,
    attached,
    removeAttachment,
    sideOpen,
    setSideOpen,
    music,
    submitNotchPrompt,
    phase,
    phaseDone,
    machine,
    usage,
    routeInfo,
    approvalsBlock,
    messages,
    liveArtifacts,
    tools,
    chatEndRef,
    jobsView,
    jobFilter,
    setJobFilter,
    counts,
    filteredJobs,
    planSteps,
    liveJob,
    nowTick,
    openOutput,
    cuesOnRef,
  });

  const commandItems = useMemo<CommandItem[]>(
    () => [
      ...WORKSPACE_NAV.map((item) => ({
        id: `nav-${item.id}`,
        label: `Go to ${item.label}`,
        group: "Navigation",
        run: () => {
          setOpen(true);
          setExpanded(true);
          setWorkspaceTarget(item.id);
          if (item.id === "home") setActiveTab(0);
          if (item.id === "chat") setActiveTab(1);
        },
      })),
      { id: "act-snip", label: "Ask Screen / Snip Region", group: "Actions", run: () => postToHost("ask_screen") },
      {
        id: "act-voice",
        label: hostState.voiceOn ? "Mute Voice Replies" : "Enable Voice Replies",
        group: "Actions",
        run: () => postToHost("toggle_voice"),
      },
      {
        id: "act-blackout",
        label: hostState.blackout ? "Disable Private Blackout" : "Enable Private Blackout",
        group: "Actions",
        run: () => postToHost("update_setting", { key: "blackout", value: !hostState.blackout }),
      },
      {
        id: "act-compact",
        label: expanded ? "Switch to Compact Notch" : "Expand Unified Workspace",
        group: "View",
        run: () => setExpanded((v) => !v),
      },
      {
        id: "act-studio",
        label: "Open Studio Window",
        group: "View",
        run: () => postToHost("open_studio"),
      },
    ],
    [hostState.voiceOn, hostState.blackout, expanded],
  );

  return (
    <MotionConfig reducedMotion={uiPrefs.reducedMotion ? "always" : "user"}>
      <div className="flex w-full select-none justify-center bg-transparent pt-1.5">
      <div className="inline-flex">
        <DynamicIsland size={islandSize} width={open && expanded ? expandedWidth : undefined}>
          <NotchHeader
            open={open}
            expanded={expanded}
            machine={machine}
            micLevel={micLevel}
            phase={phase}
            lastErrorText={lastErrorText}
            tools={tools}
            pillJob={pillJob}
            nowTick={nowTick}
            music={music}
            blackout={hostState.blackout}
            hasApprovals={hasApprovals}
            hasPeek={hasPeek}
            onOpen={() => {
              setOpen(true);
              playCue("whoosh");
            }}
            onToggleExpanded={() => setExpanded((v) => !v)}
            onCollapse={() => {
              setOpen(false);
              setExpanded(false);
              playCue("tuck");
            }}
            onOpenFromPeek={() => {
              setPeek(null);
              setToast(null);
              setOpen(true);
            }}
          />

          <NotchPeek
            open={open}
            hasApprovals={hasApprovals}
            approvalsBlock={approvalsBlock}
            decisions={decisions}
            peek={peek}
            toast={toast}
            onClearDecisions={() => setDecisions([])}
            onDismissPeek={() => setPeek(null)}
            onOpenJobs={() => {
              setPeek(null);
              setActiveTab(2);
              setOpen(true);
            }}
            onOpenChat={() => {
              setPeek(null);
              setActiveTab(1);
              setOpen(true);
            }}
            onDismissToast={() => setToast(null)}
          />

          {open && !expanded && (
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
              <div className="mt-2.5 flex items-center justify-between border-t border-[var(--border-subtle)] pt-2 text-[11px] text-[var(--text-muted)]">
                <span className="inline-flex items-center gap-1.5">
                  <span className={`h-1.5 w-1.5 rounded-full ${activeCount > 0 ? "bg-[var(--accent)]" : "bg-emerald-400"}`} />
                  <span>
                    {activeCount > 0 && pillJob
                      ? `Job running · ${jobStepLabel(pillJob)}`
                      : `Connected · ${execMode}`}
                  </span>
                </span>
                <span className="inline-flex items-center gap-2">
                  <button
                    type="button"
                    onClick={() => setCommandOpen(true)}
                    className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] text-[var(--text-secondary)] hover:bg-[var(--bg-hover)] hover:text-[var(--text-primary)]"
                  >
                    <RiCommandLine size={11} />
                    <span>Ctrl+K</span>
                  </button>
                  <span>Ctrl+Space voice</span>
                </span>
              </div>
            </div>
          )}

          {open && expanded && (
            <div className="px-3 pb-2.5 pt-0.5">
              <div className="flex h-[480px] min-h-0 overflow-hidden rounded-2xl border border-[var(--border-subtle)] bg-[var(--bg-full)]">
                <nav className="flex w-[164px] shrink-0 flex-col justify-between overflow-y-auto border-r border-[var(--border-subtle)] bg-[var(--bg-primary)] p-2">
                  <div className="space-y-0.5">
                    {WORKSPACE_NAV.map((item) => {
                      const Icon = item.icon;
                      const active = workspaceTarget === item.id;
                      return (
                        <button
                          key={item.id}
                          type="button"
                          onClick={() => {
                            setWorkspaceTarget(item.id);
                            if (item.id === "home") setActiveTab(0);
                            if (item.id === "chat") setActiveTab(1);
                          }}
                          className={`flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-xs font-medium transition-colors ${
                            active
                              ? "bg-[var(--bg-hover)] text-[var(--text-primary)]"
                              : "text-[var(--text-secondary)] hover:bg-[var(--bg-secondary)] hover:text-[var(--text-primary)]"
                          }`}
                        >
                          <Icon size={14} className="shrink-0" />
                          <span className="truncate">{item.label}</span>
                        </button>
                      );
                    })}
                  </div>
                  <button
                    type="button"
                    onClick={() => setCommandOpen(true)}
                    className="mt-2 flex w-full items-center justify-between rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-secondary)] px-2.5 py-1.5 text-[11px] text-[var(--text-secondary)] hover:text-[var(--text-primary)]"
                  >
                    <span className="inline-flex items-center gap-1.5">
                      <RiCommandLine size={12} />
                      <span>Commands</span>
                    </span>
                    <span className="font-mono text-[11px]">Ctrl+K</span>
                  </button>
                </nav>

                <div className="min-w-0 flex-1 overflow-y-auto p-3">
                  {workspaceTarget === "home" ? (
                    tabs[0].content
                  ) : workspaceTarget === "chat" ? (
                    tabs[1].content
                  ) : (
                    <ScreenView
                      route={workspaceTarget}
                      host={hostState}
                      data={dataMap}
                      actionResult={actionResult}
                      pendingApprovals={approvals as PendingApproval[]}
                      onRefresh={(key) => postToHost("fetch_data", { key })}
                      onAction={(act, payload) => postToHost(act, payload || {})}
                      onSetting={(key: SettingKey, value: string | boolean | number) => {
                        setHostState((prev) => ({ ...prev, [key]: value }));
                        postToHost("update_setting", { key, value });
                      }}
                      onOpenArtifact={(path, title) => postToHost("view_artifact", { path, title })}
                      onViewJob={(id) => postToHost("view_job", { id })}
                      onResumeJob={(id) => postToHost("job_resume", { id })}
                      onApprove={(id, decision) => respondApproval(id, decision)}
                      onNavigate={(r) => setWorkspaceTarget(r)}
                      uiPrefs={uiPrefs}
                      onUiPref={(k, v) => setUiPrefs((prev) => ({ ...prev, [k]: v }))}
                    />
                  )}
                </div>

                {viewerOpen && (
                  <div className="min-h-0 w-[340px] shrink-0">
                    <ViewerPane
                      activeTab={viewerTab}
                      onTabChange={setViewerTab}
                      viewer={viewer}
                      jobDetail={jobDetail}
                      lesson={lesson}
                      onOpenArtifact={(path, title) => postToHost("view_artifact", { path, title })}
                      onOpenExternal={(path) => postToHost("open_artifact", { path })}
                      onReveal={(path) => postToHost("reveal_artifact", { path })}
                      onPrint={(path) => postToHost("print_artifact", { path })}
                      onJobAction={(act, id) => {
                        if (act === "pause") postToHost("job_pause", { id });
                        else if (act === "stop") postToHost("job_stop", { id });
                        else if (act === "resume" && id) postToHost("job_resume", { id });
                      }}
                      onLessonControl={(control) => postToHost("lesson_control", { control })}
                      onClosePane={() => setViewerOpen(false)}
                    />
                  </div>
                )}
              </div>

              <div className="mt-2 flex items-center justify-between text-[11px] text-[var(--text-muted)]">
                <span className="inline-flex items-center gap-1.5">
                  <span className={`h-1.5 w-1.5 rounded-full ${activeCount > 0 ? "bg-[var(--accent)]" : "bg-emerald-400"}`} />
                  <span>
                    {activeCount > 0 && pillJob
                      ? `Job running · ${jobStepLabel(pillJob)}`
                      : `Unified Notch Workspace · ${execMode}`}
                  </span>
                </span>
                <div
                  onPointerDown={startChatResize}
                  className="flex cursor-ew-resize items-center gap-1 rounded-md px-2 py-0.5 hover:text-[var(--text-primary)]"
                  title="Drag to resize Workspace width"
                  aria-label="Drag to resize Workspace width"
                  role="separator"
                  aria-orientation="horizontal"
                >
                  <span className="h-1 w-8 rounded-full bg-[var(--border-strong)]" />
                  <span>Resize</span>
                </div>
              </div>
            </div>
          )}
        </DynamicIsland>
      </div>
      <CommandMenu open={commandOpen} onOpenChange={setCommandOpen} commands={commandItems} />
      </div>
    </MotionConfig>
  );
}
